using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using ZDPI.Common.Ipc;

namespace ZDPI.Service.Ipc;

public class NamedPipeServer : IDisposable
{
    private readonly Func<IpcRequest, Task<IpcResponse>> _requestHandler;
    private readonly Action<string> _logger;
    private CancellationTokenSource? _cts;
    private Task? _serverTask;

    public NamedPipeServer(Func<IpcRequest, Task<IpcResponse>> requestHandler, Action<string> logger)
    {
        _requestHandler = requestHandler;
        _logger = logger;
    }

    public void Start()
    {
        _cts = new CancellationTokenSource();
        _serverTask = Task.Run(() => ServerLoopAsync(_cts.Token));
        _logger("IPC Named Pipe Server đã bắt đầu lắng nghe.");
    }

    public void Stop()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
        _logger("IPC Named Pipe Server đã dừng.");
    }

    private async Task ServerLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                // Create pipe with access for authenticated users and administrators only.
                // WorldSid (Everyone) is intentionally excluded to prevent sandboxed or
                // unauthenticated processes from sending Start/Stop/UpdateConfig to the SYSTEM service.
                var pipeSecurity = new PipeSecurity();
                var sidUsers = new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null);
                var sidAdmin = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);

                pipeSecurity.AddAccessRule(new PipeAccessRule(sidUsers, PipeAccessRights.ReadWrite, AccessControlType.Allow));
                pipeSecurity.AddAccessRule(new PipeAccessRule(sidAdmin, PipeAccessRights.FullControl, AccessControlType.Allow));

                var pipe = NamedPipeServerStreamAcl.Create(
                    IpcConstants.PipeName,
                    PipeDirection.InOut,
                    NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous,
                    inBufferSize: 65536,
                    outBufferSize: 65536,
                    pipeSecurity: pipeSecurity);

                await pipe.WaitForConnectionAsync(ct);

                // Pass pipe ownership to connection handler task (do NOT dispose here)
                _ = HandleClientConnectionAsync(pipe, ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger($"Lỗi IPC Server Loop: {ex.Message}");
                await Task.Delay(500, ct);
            }
        }
    }

    private async Task HandleClientConnectionAsync(NamedPipeServerStream pipe, CancellationToken ct)
    {
        try
        {
            using (pipe)
            {
                using var reader = new StreamReader(pipe, Encoding.UTF8, leaveOpen: true);
                using var writer = new StreamWriter(pipe, Encoding.UTF8, leaveOpen: true) { AutoFlush = true };

                string? requestLine = await reader.ReadLineAsync(ct);
                if (string.IsNullOrWhiteSpace(requestLine)) return;

                var request = JsonSerializer.Deserialize<IpcRequest>(requestLine);
                if (request == null) return;

                var response = await _requestHandler(request);
                string responseLine = JsonSerializer.Serialize(response);

                await writer.WriteLineAsync(responseLine.AsMemory(), ct);
                await writer.FlushAsync(ct);
            }
        }
        catch (Exception ex)
        {
            _logger($"Lỗi xử lý IPC request: {ex.Message}");
        }
    }

    public void Dispose()
    {
        Stop();
    }
}

using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using ZDPI.Common.Ipc;
using ZDPI.Common.Models;

namespace ZDPI.App.Services;

public class IpcClient
{
    private const int TimeoutMs = 5000;

    public async Task<bool> IsServiceAvailableAsync()
    {
        try
        {
            var res = await SendCommandAsync<object, string>(IpcCommandType.Ping, null);
            return res.Success;
        }
        catch
        {
            return false;
        }
    }

    public async Task<ServiceStatusDto?> GetStatusAsync()
    {
        var res = await SendCommandAsync<object, ServiceStatusDto>(IpcCommandType.GetStatus, null);
        return res.Success ? res.GetData<ServiceStatusDto>() : null;
    }

    public async Task<ServiceStatusDto?> StartAsync(BypassMode mode)
    {
        var res = await SendCommandAsync<BypassMode, ServiceStatusDto>(IpcCommandType.Start, mode);
        return res.Success ? res.GetData<ServiceStatusDto>() : null;
    }

    public async Task<ServiceStatusDto?> StopAsync()
    {
        var res = await SendCommandAsync<object, ServiceStatusDto>(IpcCommandType.Stop, null);
        return res.Success ? res.GetData<ServiceStatusDto>() : null;
    }

    public async Task<AppConfig?> UpdateConfigAsync(AppConfig config)
    {
        var res = await SendCommandAsync<AppConfig, AppConfig>(IpcCommandType.UpdateConfig, config);
        return res.Success ? res.GetData<AppConfig>() : null;
    }

    public async Task<TrafficStats?> GetStatsAsync()
    {
        var res = await SendCommandAsync<object, TrafficStats>(IpcCommandType.GetStats, null);
        return res.Success ? res.GetData<TrafficStats>() : null;
    }

    private async Task<IpcResponse> SendCommandAsync<TPayload, TResult>(IpcCommandType command, TPayload? payload)
    {
        string requestId = Guid.NewGuid().ToString("N");
        try
        {
            using var client = new NamedPipeClientStream(".", IpcConstants.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);

            using var cts = new CancellationTokenSource(TimeoutMs);
            await client.ConnectAsync(cts.Token);

            using var reader = new StreamReader(client, Encoding.UTF8, leaveOpen: true);
            using var writer = new StreamWriter(client, Encoding.UTF8, leaveOpen: true) { AutoFlush = true };

            var request = IpcRequest.Create(command, payload);
            requestId = request.Id;
            string requestLine = JsonSerializer.Serialize(request);

            await writer.WriteLineAsync(requestLine.AsMemory(), cts.Token);
            await writer.FlushAsync(cts.Token);

            string? responseLine = await reader.ReadLineAsync(cts.Token);
            if (string.IsNullOrWhiteSpace(responseLine))
            {
                return IpcResponse.Fail(request.Id, "Không nhận được phản hồi từ ZDPI Service");
            }

            var response = JsonSerializer.Deserialize<IpcResponse>(responseLine);
            return response ?? IpcResponse.Fail(request.Id, "Lỗi phân tích phản hồi IPC");
        }
        catch (Exception ex)
        {
            return IpcResponse.Fail(requestId, ex.Message);
        }
    }
}

using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Text.Json;
using ZDPI.Common.Ipc;
using ZDPI.Common.Models;
using ZDPI.Core.Engine;
using ZDPI.Service.Ipc;

namespace ZDPI.Service;

public class ZdpiServiceWorker : BackgroundService
{
    private readonly ILogger<ZdpiServiceWorker> _logger;
    private readonly PacketFilterEngine _filterEngine = new();
    private readonly ProcessEngine _processEngine = new();
    private NamedPipeServer? _ipcServer;
    private AppConfig _config = new();
    private ServiceState _state = ServiceState.Stopped;
    private DateTime? _startedAt;
    private string? _lastError;
    private readonly string _configFilePath;
    private readonly object _stateLock = new();

    public ZdpiServiceWorker(ILogger<ZdpiServiceWorker> logger)
    {
        _logger = logger;
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        string zdpiDir = Path.Combine(appData, "ZDPI");
        Directory.CreateDirectory(zdpiDir);
        _configFilePath = Path.Combine(zdpiDir, "config.json");

        LoadConfig();

        _filterEngine.OnLog += msg => _logger.LogInformation("{Msg}", msg);
        _processEngine.OnLog += msg => _logger.LogInformation("{Msg}", msg);
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("ZDPI Background Service khởi động.");

        _ipcServer = new NamedPipeServer(HandleIpcRequestAsync, msg => _logger.LogInformation("{Msg}", msg));
        _ipcServer.Start();

        if (_config.AutoConnectOnLaunch)
        {
            _logger.LogInformation("Tự động kích hoạt DPI Bypass theo cấu hình...");
            StartEngine();
        }

        return Task.CompletedTask;
    }

    public override Task StopAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("ZDPI Background Service đang dừng...");
        _ipcServer?.Stop();
        StopEngine();
        return base.StopAsync(cancellationToken);
    }

    private Task<IpcResponse> HandleIpcRequestAsync(IpcRequest request)
    {
        try
        {
            switch (request.Command)
            {
                case IpcCommandType.Ping:
                    return Task.FromResult(IpcResponse.Ok(request.Id, "PONG"));

                case IpcCommandType.GetStatus:
                    return Task.FromResult(IpcResponse.Ok(request.Id, GetCurrentStatus()));

                case IpcCommandType.Start:
                    var requestedMode = request.GetPayload<BypassMode?>();
                    if (requestedMode.HasValue)
                    {
                        _config.Mode = requestedMode.Value;
                    }
                    StartEngine();
                    return Task.FromResult(IpcResponse.Ok(request.Id, GetCurrentStatus()));

                case IpcCommandType.Stop:
                    StopEngine();
                    return Task.FromResult(IpcResponse.Ok(request.Id, GetCurrentStatus()));

                case IpcCommandType.UpdateConfig:
                    var newConfig = request.GetPayload<AppConfig>();
                    if (newConfig != null)
                    {
                        _config = newConfig;
                        SaveConfig();
                        if (_state == ServiceState.Running)
                        {
                            _filterEngine.UpdateConfig(_config);
                        }
                    }
                    return Task.FromResult(IpcResponse.Ok(request.Id, _config));

                case IpcCommandType.GetStats:
                    return Task.FromResult(IpcResponse.Ok(request.Id, GetTrafficStats()));

                default:
                    return Task.FromResult(IpcResponse.Fail(request.Id, "Lệnh không hợp lệ"));
            }
        }
        catch (Exception ex)
        {
            return Task.FromResult(IpcResponse.Fail(request.Id, ex.Message));
        }
    }

    private void StartEngine()
    {
        lock (_stateLock)
        {
            if (_state == ServiceState.Running) return;

            _state = ServiceState.Starting;
            _lastError = null;

            try
            {
                // First try Native C# WinDivert PacketFilterEngine
                _filterEngine.Start(_config);
                _state = ServiceState.Running;
                _startedAt = DateTime.UtcNow;
                _logger.LogInformation("ZDPI Bypass Engine đã kích hoạt thành công.");
            }
            catch (Exception ex)
            {
                _logger.LogWarning("Không thể khởi động Native Engine ({Error}). Đang thử chế độ Process Engine...", ex.Message);
                try
                {
                    string baseDir = AppDomain.CurrentDomain.BaseDirectory;
                    string exePath = Path.Combine(baseDir, "driver", "goodbyedpi.exe");
                    if (!File.Exists(exePath))
                        exePath = Path.Combine(baseDir, "resources", "driver", "goodbyedpi.exe");

                    // Security: only launch binaries from trusted locations
                    string fullExePath = Path.GetFullPath(exePath);
                    if (!IsPathTrusted(fullExePath))
                    {
                        throw new InvalidOperationException(
                            $"Từ chối khởi động binary không tin cậy tại: {fullExePath}. " +
                            "Binary phải nằm trong thư mục cài đặt ZDPI.");
                    }

                    _processEngine.Start(fullExePath, _config);
                    _state = ServiceState.Running;
                    _startedAt = DateTime.UtcNow;
                }
                catch (Exception pEx)
                {
                    _state = ServiceState.Error;
                    _lastError = $"Lỗi khởi động: {ex.Message} | Process error: {pEx.Message}";
                    _logger.LogError("Lỗi toàn bộ Engine: {Error}", _lastError);
                }
            }

            // Apply secure DNS if requested (best-effort; non-fatal on failure)
            if (_state == ServiceState.Running && _config.EnableSecureDns)
            {
                try { ApplySecureDns(_config.DnsServer); }
                catch (Exception dnsEx)
                {
                    _logger.LogWarning("Không thể đặt DNS bảo mật: {Error}", dnsEx.Message);
                }
            }
        }
    }

    private void StopEngine()
    {
        lock (_stateLock)
        {
            if (_state == ServiceState.Stopped) return;

            _state = ServiceState.Stopping;
            try
            {
                _filterEngine.Stop();
                _processEngine.Stop();
            }
            catch (Exception ex)
            {
                _logger.LogError("Lỗi khi dừng Engine: {Error}", ex.Message);
            }
            finally
            {
                // Restore DNS to DHCP (best-effort; non-fatal on failure)
                if (_config.EnableSecureDns)
                {
                    try { RestoreDns(); }
                    catch (Exception dnsEx)
                    {
                        _logger.LogWarning("Không thể khôi phục DNS: {Error}", dnsEx.Message);
                    }
                }

                _state = ServiceState.Stopped;
                _startedAt = null;
            }
        }
    }

    private ServiceStatusDto GetCurrentStatus()
    {
        lock (_stateLock)
        {
            return new ServiceStatusDto
            {
                State = _state,
                CurrentMode = _config.Mode,
                StartedAt = _startedAt,
                ErrorMessage = _lastError,
                Stats = GetTrafficStats()
            };
        }
    }

    private TrafficStats GetTrafficStats()
    {
        if (_filterEngine.IsRunning) return _filterEngine.Stats;
        if (_processEngine.IsRunning) return _processEngine.Stats;
        return new TrafficStats();
    }

    private void LoadConfig()
    {
        try
        {
            if (File.Exists(_configFilePath))
            {
                string json = File.ReadAllText(_configFilePath);
                _config = JsonSerializer.Deserialize<AppConfig>(json) ?? new AppConfig();
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Không thể tải file cấu hình tại {Path}: {Error}", _configFilePath, ex.Message);
        }
    }

    private void SaveConfig()
    {
        try
        {
            string json = JsonSerializer.Serialize(_config, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(_configFilePath, json);
        }
        catch (Exception ex)
        {
            _logger.LogError("Không thể lưu cấu hình vào {Path}: {Error}", _configFilePath, ex.Message);
        }
    }

    /// <summary>
    /// Returns true if <paramref name="fullPath"/> is located under a directory that only
    /// SYSTEM or Administrators can write to (ProgramFiles, ProgramData\ZDPI, or the
    /// service's own BaseDirectory). Prevents DLL/EXE planting attacks.
    /// </summary>
    private static bool IsPathTrusted(string fullPath)
    {
        static string Norm(string p) => Path.GetFullPath(p).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).ToUpperInvariant();

        string filePath = Norm(fullPath);

        string[] trustedRoots =
        [
            Norm(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)),
            Norm(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)),
            Norm(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "ZDPI")),
            Norm(AppDomain.CurrentDomain.BaseDirectory),
        ];

        foreach (string root in trustedRoots)
        {
            if (filePath.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Sets the primary active network adapter's DNS to <paramref name="dnsServer"/>
    /// using <c>netsh</c>. Runs as SYSTEM so no elevation is needed.
    /// </summary>
    private void ApplySecureDns(string dnsServer)
    {
        string? adapterName = GetPrimaryAdapterName();
        if (adapterName == null)
        {
            _logger.LogWarning("Không tìm thấy adapter mạng đang hoạt động để đặt DNS.");
            return;
        }

        RunNetsh($"interface ip set dns \"{adapterName}\" static {dnsServer} primary");
        _logger.LogInformation("Đã đặt DNS bảo mật ({Dns}) trên adapter '{Adapter}'.", dnsServer, adapterName);
    }

    /// <summary>
    /// Restores the primary active adapter's DNS back to DHCP auto-discovery.
    /// </summary>
    private void RestoreDns()
    {
        string? adapterName = GetPrimaryAdapterName();
        if (adapterName == null) return;

        RunNetsh($"interface ip set dns \"{adapterName}\" dhcp");
        _logger.LogInformation("Đã khôi phục DNS về DHCP tự động trên adapter '{Adapter}'.", adapterName);
    }

    /// <summary>Returns the name of the first up/running Ethernet or Wi-Fi adapter with a default gateway.</summary>
    private static string? GetPrimaryAdapterName()
    {
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up) continue;
            if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;

            var props = nic.GetIPProperties();
            if (props.GatewayAddresses.Count == 0) continue;

            return nic.Name;
        }
        return null;
    }

    private static void RunNetsh(string arguments)
    {
        var psi = new ProcessStartInfo("netsh", arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = false,
            RedirectStandardError = false,
        };
        using var proc = Process.Start(psi);
        proc?.WaitForExit(5000);
    }
}

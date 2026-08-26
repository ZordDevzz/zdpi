using System.Diagnostics;
using System.IO;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZDPI.App.Services;
using ZDPI.Common.Models;
using ZDPI.Core.Engine;

namespace ZDPI.App.ViewModels;

public partial class MainViewModel : ObservableObject, IDisposable
{
    private readonly IpcClient _ipcClient = new();
    private readonly PacketFilterEngine _inProcessFilterEngine = new();
    private readonly DispatcherTimer _pollTimer;
    private bool _isUpdatingFromPoll = false;
    private bool _disposed = false;
    // Counts 1-second ticks while disconnected; triggers a service recheck every 5 s.
    private int _disconnectedPollCounter = 0;

    [ObservableProperty]
    private bool _isConnected;

    [ObservableProperty]
    private bool _isConnecting;

    [ObservableProperty]
    private string _statusText = "ĐÃ TẮT";

    [ObservableProperty]
    private string _statusSubtext = "Nhấn để bật bảo vệ & Bypass DPI";

    [ObservableProperty]
    private BypassMode _selectedMode = BypassMode.Standard;

    [ObservableProperty]
    private long _packetsBypassedCount = 0;

    [ObservableProperty]
    private string _bytesFormatted = "0 KB";

    [ObservableProperty]
    private bool _isServiceInstalled = false;

    [ObservableProperty]
    private bool _isServiceRunning = false;

    [ObservableProperty]
    private bool _isSettingsOpen = false;

    [ObservableProperty]
    private bool _isInstallingService = false;

    [ObservableProperty]
    private string _serviceStatusMessage = "Đang kiểm tra kết nối Service...";

    // ── Settings-panel observable properties ──────────────────────────────────

    /// <summary>Newline-separated blacklist domains, bound to the settings TextBox.</summary>
    [ObservableProperty]
    private string _blacklistText = string.Empty;

    /// <summary>Newline-separated whitelist domains, bound to the settings TextBox.</summary>
    [ObservableProperty]
    private string _whitelistText = string.Empty;

    /// <summary>SNI split offset (Custom mode), bound as text for TextBox.</summary>
    [ObservableProperty]
    private string _sniSplitOffsetText = "2";

    /// <summary>Fake packet TTL (Custom mode), bound as text for TextBox.</summary>
    [ObservableProperty]
    private string _fakePacketTtlText = "2";

    public AppConfig Config { get; set; } = new();

    public MainViewModel()
    {
        _pollTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        _pollTimer.Tick += async (s, e) => await PollStatusAsync();
    }

    public async Task InitializeAsync()
    {
        LoadConfig();

        bool hasRegistry = AutoStartManager.IsAutoStartEnabled();
        if (Config.AutoStartWithWindows && !hasRegistry)
        {
            AutoStartManager.SetAutoStart(true);
        }
        else if (!Config.AutoStartWithWindows && hasRegistry)
        {
            AutoStartManager.SetAutoStart(false);
        }

        IsServiceInstalled = ServiceManager.IsServiceInstalled();
        IsServiceRunning = ServiceManager.IsServiceRunning();

        await CheckServiceAndSyncStatusAsync();
        _pollTimer.Start();
    }

    private void LoadConfig()
    {
        try
        {
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            string configFilePath = Path.Combine(appData, "ZDPI", "config.json");
            if (File.Exists(configFilePath))
            {
                string json = File.ReadAllText(configFilePath);
                var loaded = System.Text.Json.JsonSerializer.Deserialize<AppConfig>(json);
                if (loaded != null)
                {
                    Config = loaded;
                    SelectedMode = Config.Mode;
                }
            }

            // Sync text-box observable properties from loaded config
            BlacklistText = string.Join(Environment.NewLine, Config.BlacklistDomains ?? []);
            WhitelistText = string.Join(Environment.NewLine, Config.WhitelistDomains ?? []);
            SniSplitOffsetText = Config.SniSplitOffset.ToString();
            FakePacketTtlText = Config.FakePacketTtl.ToString();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[ZDPI] LoadConfig error: {ex.Message}");
            ServiceStatusMessage = $"Lỗi đọc cấu hình: {ex.Message}";
        }
    }

    private async Task CheckServiceAndSyncStatusAsync()
    {
        bool serviceAvailable = await _ipcClient.IsServiceAvailableAsync();
        bool scInstalled = ServiceManager.IsServiceInstalled();
        bool scRunning = ServiceManager.IsServiceRunning();

        IsServiceInstalled = scInstalled;
        IsServiceRunning = serviceAvailable || scRunning;

        if (serviceAvailable)
        {
            ServiceStatusMessage = "Windows Service đang hoạt động (Quyền SYSTEM).";
            var status = await _ipcClient.GetStatusAsync();
            if (status != null)
            {
                UpdateUiFromStatus(status);
            }
        }
        else if (scRunning)
        {
            ServiceStatusMessage = "Windows Service đang chạy, đang kết nối IPC...";
        }
        else
        {
            if (ServiceManager.IsRunningAsAdmin())
            {
                ServiceStatusMessage = "Chạy trực tiếp (Admin Mode).";
                IsConnected = _inProcessFilterEngine.IsRunning;
                UpdateStatusText(IsConnected);
            }
            else
            {
                ServiceStatusMessage = "Cần cài đặt Service hoặc chạy với quyền Administrator.";
                IsConnected = false;
                UpdateStatusText(false);
            }
        }
    }

    [RelayCommand]
    private async Task ToggleConnectionAsync()
    {
        if (IsConnecting) return;

        IsConnecting = true;
        StatusSubtext = IsConnected ? "Đang tắt kết nối..." : "Đang kích hoạt Bypass...";

        try
        {
            if (IsServiceRunning)
            {
                if (IsConnected)
                {
                    var status = await _ipcClient.StopAsync();
                    if (status != null) UpdateUiFromStatus(status);
                }
                else
                {
                    var status = await _ipcClient.StartAsync(SelectedMode);
                    if (status != null) UpdateUiFromStatus(status);
                }
            }
            else
            {
                // Fallback In-Process
                if (ServiceManager.IsRunningAsAdmin())
                {
                    if (IsConnected)
                    {
                        _inProcessFilterEngine.Stop();
                        IsConnected = false;
                    }
                    else
                    {
                        Config.Mode = SelectedMode;
                        _inProcessFilterEngine.Start(Config);
                        IsConnected = true;
                    }
                    UpdateStatusText(IsConnected);
                }
                else
                {
                    ServiceStatusMessage = "Vui lòng cài đặt Windows Service để bật DPI Bypass mà không cần chạy Admin!";
                    IsConnected = false;
                    UpdateStatusText(false);
                }
            }
        }
        catch (Exception ex)
        {
            ServiceStatusMessage = $"Lỗi: {ex.Message}";
            IsConnected = false;
            UpdateStatusText(false);
        }
        finally
        {
            IsConnecting = false;
        }
    }

    [RelayCommand]
    private async Task SetModeAsync(BypassMode mode)
    {
        SelectedMode = mode;
        Config.Mode = mode;
        if (IsServiceRunning)
        {
            await _ipcClient.UpdateConfigAsync(Config);
            if (IsConnected)
            {
                await _ipcClient.StartAsync(mode); // re-apply
            }
        }
        else if (_inProcessFilterEngine.IsRunning)
        {
            _inProcessFilterEngine.UpdateConfig(Config);
        }
    }

    [RelayCommand]
    private async Task ToggleSettingsAsync()
    {
        if (IsSettingsOpen)
        {
            // Settings panel is closing -> persist changes
            await SaveSettingsAsync();
            IsSettingsOpen = false;
        }
        else
        {
            IsSettingsOpen = true;
        }
    }

    public async Task SaveSettingsAsync()
    {
        try
        {
            // Parse text-box values back into Config before saving
            Config.BlacklistDomains = BlacklistText
                .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(d => d.Trim())
                .Where(d => d.Length > 0)
                .ToList();

            Config.WhitelistDomains = WhitelistText
                .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(d => d.Trim())
                .Where(d => d.Length > 0)
                .ToList();

            if (int.TryParse(SniSplitOffsetText, out int sniOffset) && sniOffset > 0)
                Config.SniSplitOffset = sniOffset;

            if (int.TryParse(FakePacketTtlText, out int fakeTtl) && fakeTtl > 0)
                Config.FakePacketTtl = fakeTtl;

            AutoStartManager.SetAutoStart(Config.AutoStartWithWindows);

            if (IsServiceRunning)
            {
                await _ipcClient.UpdateConfigAsync(Config);
            }
            else if (_inProcessFilterEngine.IsRunning)
            {
                _inProcessFilterEngine.UpdateConfig(Config);
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[ZDPI] SaveSettingsAsync error: {ex.Message}");
            ServiceStatusMessage = $"Lỗi lưu cài đặt: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task InstallServiceAsync()
    {
        if (IsInstallingService) return;
        IsInstallingService = true;

        try
        {
            ServiceStatusMessage = "Đang yêu cầu quyền Administrator để cài đặt Service...";
            var (success, message) = await ServiceManager.InstallAndStartServiceAsync();
            if (!success)
            {
                ServiceStatusMessage = message;
            }
            else
            {
                // Poll until the service is up (max 10 s, 500 ms interval) instead of blind delay
                for (int attempt = 1; attempt <= 20; attempt++)
                {
                    ServiceStatusMessage = $"Đang đợi Service khởi động... ({attempt}/20)";
                    await Task.Delay(500);
                    if (ServiceManager.IsServiceRunning()) break;
                }
            }
            await CheckServiceAndSyncStatusAsync();
        }
        finally
        {
            IsInstallingService = false;
        }
    }

    private async Task PollStatusAsync()
    {
        if (_isUpdatingFromPoll) return;
        _isUpdatingFromPoll = true;

        try
        {
            if (IsServiceRunning)
            {
                _disconnectedPollCounter = 0;
                var stats = await _ipcClient.GetStatsAsync();
                if (stats != null)
                {
                    PacketsBypassedCount = stats.TotalPacketsBypassed;
                    BytesFormatted = FormatBytes(stats.TotalBytesCaptured);
                }
                else
                {
                    // IPC ping failed, check status again
                    await CheckServiceAndSyncStatusAsync();
                }
            }
            else if (_inProcessFilterEngine.IsRunning)
            {
                _disconnectedPollCounter = 0;
                PacketsBypassedCount = _inProcessFilterEngine.Stats.TotalPacketsBypassed;
                BytesFormatted = FormatBytes(_inProcessFilterEngine.Stats.TotalBytesCaptured);
            }
            else
            {
                // Neither service nor in-process engine is active.
                // Throttle: only probe ServiceController every 5 ticks (≈5 s) to avoid noise.
                _disconnectedPollCounter++;
                if (_disconnectedPollCounter >= 5)
                {
                    _disconnectedPollCounter = 0;
                    if (ServiceManager.IsServiceRunning())
                        await CheckServiceAndSyncStatusAsync();
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[ZDPI] PollStatusAsync error: {ex.Message}");
        }
        finally
        {
            _isUpdatingFromPoll = false;
        }
    }

    private void UpdateUiFromStatus(ServiceStatusDto status)
    {
        IsConnected = status.State == ServiceState.Running;
        SelectedMode = status.CurrentMode;
        PacketsBypassedCount = status.Stats.TotalPacketsBypassed;
        BytesFormatted = FormatBytes(status.Stats.TotalBytesCaptured);
        UpdateStatusText(IsConnected);
    }

    private void UpdateStatusText(bool connected)
    {
        if (connected)
        {
            StatusText = "ĐÃ KẾT NỐI";
            StatusSubtext = SelectedMode switch
            {
                BypassMode.Standard => "Chế độ Cơ bản (TCP SNI Split)",
                BypassMode.Aggressive => "Chế độ Nâng cao (Fake Packet + SNI Split)",
                BypassMode.Custom => "Chế độ Tùy chỉnh",
                _ => "Bảo vệ kết nối & Bypass DPI đang hoạt động"
            };
        }
        else
        {
            StatusText = "ĐÃ TẮT";
            StatusSubtext = "Nhấn để bật bảo vệ & Bypass DPI";
        }
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{(bytes / 1024.0):F1} KB";
        if (bytes < 1024 * 1024 * 1024) return $"{(bytes / (1024.0 * 1024.0)):F1} MB";
        return $"{(bytes / (1024.0 * 1024.0 * 1024.0)):F2} GB";
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _pollTimer.Stop();
        _inProcessFilterEngine.Dispose();
        GC.SuppressFinalize(this);
    }
}

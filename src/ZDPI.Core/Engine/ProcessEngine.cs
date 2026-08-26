using System.Diagnostics;
using ZDPI.Common.Models;

namespace ZDPI.Core.Engine;

public class ProcessEngine : IDisposable
{
    private Process? _process;
    private readonly object _lock = new();
    private volatile bool _isRunning = false;
    private readonly TrafficStats _stats = new();

    public event Action<string>? OnLog;
    public bool IsRunning => _isRunning;
    public TrafficStats Stats => _stats;

    public void Start(string exePath, AppConfig config)
    {
        lock (_lock)
        {
            if (_isRunning) return;

            if (!File.Exists(exePath))
            {
                throw new FileNotFoundException($"Không tìm thấy file goodbyedpi.exe tại: {exePath}");
            }

            string arguments = BuildArguments(config);

            var startInfo = new ProcessStartInfo
            {
                FileName = exePath,
                Arguments = arguments,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = Path.GetDirectoryName(exePath) ?? ""
            };

            _process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
            _process.OutputDataReceived += (s, e) =>
            {
                if (!string.IsNullOrWhiteSpace(e.Data))
                {
                    OnLog?.Invoke($"[GoodbyeDPI] {e.Data}");
                    if (e.Data.Contains("Filter activated", StringComparison.OrdinalIgnoreCase) ||
                        e.Data.Contains("Redirecting", StringComparison.OrdinalIgnoreCase))
                    {
                        Interlocked.Increment(ref _stats.TotalPacketsBypassed);
                    }
                }
            };
            _process.ErrorDataReceived += (s, e) =>
            {
                if (!string.IsNullOrWhiteSpace(e.Data))
                {
                    OnLog?.Invoke($"[GoodbyeDPI Error] {e.Data}");
                }
            };

            _process.Start();
            _process.BeginOutputReadLine();
            _process.BeginErrorReadLine();

            _isRunning = true;
            OnLog?.Invoke($"Đã khởi động GoodbyeDPI Process với tham số: {arguments}");
        }
    }

    public void Stop()
    {
        lock (_lock)
        {
            if (!_isRunning) return;
            _isRunning = false;

            if (_process != null && !_process.HasExited)
            {
                try
                {
                    _process.Kill(entireProcessTree: true);
                    _process.WaitForExit(2000);
                }
                catch (Exception ex)
                {
                    OnLog?.Invoke($"[GoodbyeDPI Stop Warning] {ex.Message}");
                }
                finally
                {
                    _process.Dispose();
                    _process = null;
                }
            }

            OnLog?.Invoke("GoodbyeDPI Process đã dừng.");
        }
    }

    private string BuildArguments(AppConfig config)
    {
        // Standard: -1 -a -q
        // Aggressive: -2 -a -q -e 2
        var args = new List<string>();

        switch (config.Mode)
        {
            case BypassMode.Standard:
                args.Add("-1"); // Mode 1: Most compatible
                args.Add("-a"); // Additional TCP segmentation
                args.Add("-q"); // Quiet mode
                break;

            case BypassMode.Aggressive:
                args.Add("-2"); // Mode 2: Better for heavy DPI
                args.Add("-a");
                args.Add("-r"); // Replace Host with hoSt
                args.Add("-s"); // Additional space after Host header
                args.Add("-e 2"); // Fake packet with TTL 2
                args.Add("-q");
                break;

            case BypassMode.Custom:
                args.Add($"-e {config.FakePacketTtl}");
                if (config.EnableHttpHeaderEvade)
                {
                    args.Add("-r");
                    args.Add("-s");
                }
                args.Add("-a");
                args.Add("-q");
                break;
        }

        if (config.EnableSecureDns && !string.IsNullOrWhiteSpace(config.DnsServer))
        {
            args.Add($"--dns-addr {config.DnsServer}");
        }

        return string.Join(" ", args);
    }

    public void Dispose()
    {
        Stop();
    }
}

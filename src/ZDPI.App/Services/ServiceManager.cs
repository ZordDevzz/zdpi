using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.ServiceProcess;

namespace ZDPI.App.Services;

public static class ServiceManager
{
    public const string ServiceName = "ZDPI_Service";

    public static bool IsRunningAsAdmin()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var principal = new WindowsPrincipal(identity);
        return principal.IsInRole(WindowsBuiltInRole.Administrator);
    }

    public static bool IsServiceInstalled()
    {
        try
        {
            using var sc = new ServiceController(ServiceName);
            var status = sc.Status;
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool IsServiceRunning()
    {
        try
        {
            using var sc = new ServiceController(ServiceName);
            return sc.Status == ServiceControllerStatus.Running;
        }
        catch
        {
            return false;
        }
    }

    public static string? FindServiceExecutable()
    {
        string baseDir = AppDomain.CurrentDomain.BaseDirectory;
        
        string[] candidatePaths = new[]
        {
            Path.Combine(baseDir, "ZDPI.Service.exe"),
            Path.Combine(baseDir, "Service", "ZDPI.Service.exe"),
            Path.Combine(baseDir, "..", "Service", "ZDPI.Service.exe"),
            Path.Combine(baseDir, "..", "ZDPI.Service", "ZDPI.Service.exe"),
            Path.Combine(baseDir, "..", "ZDPI.Service", "bin", "Debug", "net10.0-windows", "ZDPI.Service.exe"),
            Path.Combine(baseDir, "..", "ZDPI.Service", "bin", "Release", "net10.0-windows", "win-x64", "ZDPI.Service.exe"),
            Path.Combine(baseDir, "..", "..", "..", "..", "publish", "Service", "ZDPI.Service.exe"),
            Path.Combine(baseDir, "..", "..", "publish", "Service", "ZDPI.Service.exe")
        };

        foreach (var path in candidatePaths)
        {
            try
            {
                string fullPath = Path.GetFullPath(path);
                if (File.Exists(fullPath))
                {
                    return fullPath;
                }
            }
            catch { }
        }

        return null;
    }

    public static async Task<(bool Success, string Message)> InstallAndStartServiceAsync(string? serviceExePath = null)
    {
        string? exePath = serviceExePath ?? FindServiceExecutable();
        if (string.IsNullOrEmpty(exePath) || !File.Exists(exePath))
        {
            return (false, "Không tìm thấy file ZDPI.Service.exe trên hệ thống.");
        }

        string fullPath = Path.GetFullPath(exePath);

        return await Task.Run(() =>
        {
            try
            {
                // Execute a single elevated cmd command to stop old service, create new service with binPath and start it
                string cmdArgs = $"/c \"sc.exe stop {ServiceName} & sc.exe delete {ServiceName} & ping 127.0.0.1 -n 2 >nul & sc.exe create {ServiceName} binPath= \"\\\"{fullPath}\\\"\" start= auto DisplayName= \"ZDPI Background Service\" & sc.exe description {ServiceName} \"ZDPI Windows Packet-Filter DPI Evasion Service\" & sc.exe start {ServiceName}\"";

                var psi = new ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = cmdArgs,
                    Verb = "runas",
                    UseShellExecute = true,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                };

                using var proc = Process.Start(psi);
                if (proc == null)
                {
                    return (false, "Không thể khởi động tiến trình cài đặt.");
                }

                proc.WaitForExit(10000);
                return (true, "Đã gửi lệnh cài đặt và khởi động Service.");
            }
            catch (System.ComponentModel.Win32Exception wEx) when (wEx.NativeErrorCode == 1223)
            {
                return (false, "Người dùng đã hủy yêu cầu cấp quyền Administrator (UAC).");
            }
            catch (Exception ex)
            {
                return (false, $"Lỗi cài đặt Service: {ex.Message}");
            }
        });
    }

    public static async Task<(bool Success, string Message)> UninstallServiceAsync()
    {
        return await Task.Run(() =>
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = $"/c \"sc.exe stop {ServiceName} & sc.exe delete {ServiceName}\"",
                    Verb = "runas",
                    UseShellExecute = true,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                };

                using var proc = Process.Start(psi);
                proc?.WaitForExit(5000);
                return (true, "Đã gỡ cài đặt Service.");
            }
            catch (System.ComponentModel.Win32Exception wEx) when (wEx.NativeErrorCode == 1223)
            {
                return (false, "Người dùng đã hủy yêu cầu UAC.");
            }
            catch (Exception ex)
            {
                return (false, $"Lỗi gỡ cài đặt: {ex.Message}");
            }
        });
    }
}

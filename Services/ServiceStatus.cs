using System.Diagnostics;
using System.IO;
using System.Net.Sockets;

namespace SibansosLauncher.Services;

public sealed record ServiceStatus(bool IsRunning, int Port, string Detail, bool IsRequired);

/// <summary>Pemeriksaan status Apache/MySQL: proses berjalan dan/atau port dapat dihubungi.</summary>
public static class ServiceStatusChecker
{
    public static bool IsProcessRunning(string processName)
    {
        try { return Process.GetProcessesByName(processName).Length > 0; }
        catch { return false; }
    }

    public static async Task<bool> CanConnectTcpAsync(string host, int port, int timeoutMs = 2500)
    {
        using var client = new TcpClient();
        try
        {
            using var cts = new CancellationTokenSource(timeoutMs);
            await client.ConnectAsync(host, port, cts.Token);
            return client.Connected;
        }
        catch
        {
            return false;
        }
    }

    public static Task<ServiceStatus> CheckApacheAsync(XamppInfo xampp)
    {
        var port = XamppDetector.ParseHttpdPort(Path.Combine(xampp.RootPath, "apache", "conf", "httpd.conf"));
        var running = IsProcessRunning("httpd");
        var detail = running
            ? $"Aktif — port {port}"
            : "Belum berjalan (tidak wajib untuk aplikasi ini)";
        return Task.FromResult(new ServiceStatus(running, port, detail, IsRequired: false));
    }

    public static async Task<ServiceStatus> CheckMySqlAsync(XamppInfo xampp)
    {
        var port = XamppDetector.ParseMySqlPort(xampp);
        var reachable = await CanConnectTcpAsync("127.0.0.1", port);
        var running = reachable || IsProcessRunning("mysqld");
        var detail = reachable
            ? $"Aktif — port {port}"
            : running ? $"Proses berjalan, port {port} belum bisa dihubungi" : "Belum berjalan";
        return new ServiceStatus(reachable, port, detail, IsRequired: true);
    }
}

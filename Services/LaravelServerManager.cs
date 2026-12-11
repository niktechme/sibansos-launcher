using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace SibansosLauncher.Services;

/// <summary>
/// Mengelola proses `php artisan serve`: dijalankan sebagai anak, diikat ke Windows
/// Job Object (KILL_ON_JOB_CLOSE) agar seluruh pohon proses mati bersama saat STOP
/// atau launcher ditutup. Akses keluar hanya lewat metode ini.
/// </summary>
public sealed class LaravelServerManager : IDisposable
{
    private readonly JobObject _job = new();
    private Process? _process;
    private StreamWriter? _logWriter;
    private readonly List<string> _recentLines = [];
    private readonly object _linesLock = new();

    public bool IsRunning => _process is { HasExited: false };

    public string? Url { get; private set; }

    /// <summary>Baris output terbaru dari server (stdout+stderr), untuk panel pesan/log.</summary>
    public event Action<string>? OutputReceived;

    /// <summary>Terpicu saat proses server berhenti (termasuk berhenti tak terduga).</summary>
    public event Action? Exited;

    public bool IsPortFree(int port)
    {
        var listener = new TcpListener(IPAddress.Loopback, port);
        try
        {
            listener.Start();
            listener.Stop();
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Menjalankan server lalu menunggu sampai endpoint aplikasi membalas HTTP.
    /// Melempar InvalidOperationException berpesan ramah bila gagal.
    /// </summary>
    public async Task<string> StartAsync(string appDir, string phpExe, int port, CancellationToken cancellationToken = default)
    {
        if (IsRunning)
        {
            throw new InvalidOperationException("Server aplikasi sudah berjalan.");
        }

        var artisan = Path.Combine(appDir, "artisan");
        if (!File.Exists(artisan))
        {
            throw new InvalidOperationException("Folder aplikasi tidak ditemukan atau tidak lengkap (file artisan tidak ada).");
        }

        if (!File.Exists(phpExe))
        {
            throw new InvalidOperationException("PHP dari XAMPP tidak ditemukan.");
        }

        if (!IsPortFree(port))
        {
            throw new InvalidOperationException($"Port {port} sedang dipakai aplikasi lain. Tutup aplikasi tersebut, lalu coba START lagi. Launcher tidak mematikan aplikasi lain.");
        }

        var logDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SibansosLauncher", "logs");
        Directory.CreateDirectory(logDir);
        _logWriter = new StreamWriter(
            Path.Combine(logDir, $"server-{DateTime.Now:yyyyMMdd-HHmmss}.log"), append: false) { AutoFlush = true };

        var psi = new ProcessStartInfo
        {
            FileName = phpExe,
            Arguments = $"artisan serve --host=127.0.0.1 --port={port}",
            WorkingDirectory = appDir,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };

        _process = Process.Start(psi)
            ?? throw new InvalidOperationException("Server aplikasi gagal dimulai.");
        _job.Assign(_process.Handle);

        _process.OutputDataReceived += OnOutput;
        _process.ErrorDataReceived += OnOutput;
        _process.BeginOutputReadLine();
        _process.BeginErrorReadLine();
        _process.Exited += OnProcessExited;

        Url = $"http://127.0.0.1:{port}";
        var healthy = await WaitUntilHealthyAsync(Url, TimeSpan.FromSeconds(35), cancellationToken);
        if (!healthy)
        {
            var tail = RecentTail();
            Stop();
            throw new InvalidOperationException(
                "Server aplikasi tidak kunjung siap dalam 35 detik." + tail);
        }

        return Url;
    }

    public void Stop()
    {
        try { _job.Terminate(); } catch { /* abaikan */ }

        try
        {
            if (_process is { HasExited: false })
            {
                _process.WaitForExit(5000);
            }
        }
        catch { /* abaikan */ }

        CleanupProcess();
    }

    private async Task<bool> WaitUntilHealthyAsync(string url, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + timeout;
        using var handler = new HttpClientHandler { AllowAutoRedirect = true };
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(3) };

        while (DateTime.UtcNow < deadline)
        {
            if (_process is null || _process.HasExited)
            {
                return false;
            }

            try
            {
                using var response = await client.GetAsync(url, cancellationToken);
                if ((int)response.StatusCode < 500)
                {
                    return true;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                // Belum siap — coba lagi sebentar.
            }

            await Task.Delay(600, cancellationToken);
        }

        return false;
    }

    private string RecentTail()
    {
        lock (_linesLock)
        {
            if (_recentLines.Count == 0)
            {
                return "";
            }

            var last = _recentLines[^1];
            return $" Baris terakhir server: {last}";
        }
    }

    private void OnOutput(object sender, DataReceivedEventArgs e)
    {
        if (string.IsNullOrEmpty(e.Data))
        {
            return;
        }

        lock (_linesLock)
        {
            _recentLines.Add(e.Data);
            if (_recentLines.Count > 60)
            {
                _recentLines.RemoveAt(0);
            }
        }

        try { _logWriter?.WriteLine(e.Data); } catch { /* abaikan */ }
        OutputReceived?.Invoke(e.Data);
    }

    private void OnProcessExited(object? sender, EventArgs e)
    {
        CleanupProcess();
        Exited?.Invoke();
    }

    private void CleanupProcess()
    {
        try { _process?.Dispose(); } catch { /* abaikan */ }
        _process = null;

        try { _logWriter?.Dispose(); } catch { /* abaikan */ }
        _logWriter = null;
    }

    public void Dispose()
    {
        try { Stop(); } catch { /* abaikan */ }
        _job.Dispose();
    }

    /// <summary>Job Object Windows: semua proses anak mati saat job ditutup/dimatikan.</summary>
    private sealed class JobObject : IDisposable
    {
        private const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x2000;

        // Catatan: flag KILL_ON_JOB_CLOSE harus diset lewat
        // JobObjectExtendedLimitInformation (kelas 9). Kelas Basic (2)
        // mengembalikan ERROR_INVALID_PARAMETER (87) untuk flag ini.
        private const int JobObjectExtendedLimitInformation = 9;

        private IntPtr _handle;

        public JobObject()
        {
            _handle = CreateJobObject(IntPtr.Zero, null);
            if (_handle == IntPtr.Zero)
            {
                throw new InvalidOperationException(
                    $"Gagal membuat job proses Windows (error {Marshal.GetLastWin32Error()}).");
            }

            var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION
            {
                BasicLimitInformation = new JOBOBJECT_BASIC_LIMIT_INFORMATION
                {
                    LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE,
                },
            };
            var size = Marshal.SizeOf(info);
            if (!SetInformationJobObject(_handle, JobObjectExtendedLimitInformation, ref info, size))
            {
                throw new InvalidOperationException(
                    $"Gagal mengkonfigurasi job proses Windows (error {Marshal.GetLastWin32Error()}, ukuranInfo={size}).");
            }
        }

        public void Assign(IntPtr processHandle)
        {
            if (!AssignProcessToJobObject(_handle, processHandle))
            {
                throw new InvalidOperationException("Gagal memasang proses server ke job.");
            }
        }

        public void Terminate()
        {
            TerminateJobObject(_handle, 1);
        }

        public void Dispose()
        {
            if (_handle != IntPtr.Zero)
            {
                CloseHandle(_handle);
                _handle = IntPtr.Zero;
            }
        }

        // Layout persis struktur Win32 (JOBOBJECT_EXTENDED_LIMIT_INFORMATION).
        [StructLayout(LayoutKind.Sequential)]
        private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
        {
            public long PerProcessUserTimeLimit;
            public long PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize;
            public UIntPtr MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass;
            public uint SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct IO_COUNTERS
        {
            public ulong ReadOperationCount;
            public ulong WriteOperationCount;
            public ulong OtherOperationCount;
            public ulong ReadTransferCount;
            public ulong WriteTransferCount;
            public ulong OtherTransferCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
            public IO_COUNTERS IoInfo;
            public UIntPtr ProcessMemoryLimit;
            public UIntPtr JobMemoryLimit;
            public UIntPtr PeakProcessMemoryUsed;
            public UIntPtr PeakJobMemoryUsed;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateJobObject(IntPtr securityAttributes, string? name);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetInformationJobObject(
            IntPtr job, int infoClass, ref JOBOBJECT_EXTENDED_LIMIT_INFORMATION info, int infoLength);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool TerminateJobObject(IntPtr job, uint exitCode);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr handle);
    }
}

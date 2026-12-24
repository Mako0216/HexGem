using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace HexGem.Services;

/// <summary>
/// Thread-safe, crash-proof diagnostic logger with rolling file output,
/// in-memory ring buffer, live UI update notifications, rotating PNG capture
/// dumps, and read-only token elevation queries.
/// </summary>
public static class DiagnosticLogger
{
    private const long MaxLogFileBytes = 2L * 1024 * 1024;
    private const int RingBufferCapacity = 250;
    private const string LogFileName = "haidou_diag.log";
    private const string LogBackupFileName = "haidou_diag.log.bak";
    private const string CapturesFolderName = "captures";

    private static readonly object _sync = new();
    private static readonly string _logDir;
    private static readonly string _logFilePath;
    private static readonly string _capturesDir;
    private static readonly Queue<string> _ringBuffer = new(RingBufferCapacity);

    public static event Action? LogUpdated;

    static DiagnosticLogger()
    {
        string baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        _logDir = Path.Combine(baseDir, "HexGem", "logs");
        _logFilePath = Path.Combine(_logDir, LogFileName);
        _capturesDir = Path.Combine(_logDir, CapturesFolderName);

        try
        {
            Directory.CreateDirectory(_logDir);
            Directory.CreateDirectory(_capturesDir);
        }
        catch { }
    }

    public static string LogDir => _logDir;
    public static string LogFilePath => _logFilePath;
    public static string CapturesDir => _capturesDir;

    public static void Info(string category, string message) => Write("INFO", category, message, null);
    public static void Warn(string category, string message) => Write("WARN", category, message, null);
    public static void Error(string category, string message, Exception? ex = null) => Write("ERROR", category, message, ex);

    public static IReadOnlyList<string> GetRecentLines(int maxCount = 120)
    {
        try
        {
            if (maxCount <= 0) return Array.Empty<string>();
            lock (_sync)
            {
                int take = Math.Min(maxCount, _ringBuffer.Count);
                if (take == 0) return Array.Empty<string>();
                string[] arr = _ringBuffer.ToArray();
                var result = new string[take];
                Array.Copy(arr, arr.Length - take, result, 0, take);
                return result;
            }
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    public static string GetRecentText(int maxCount = 80)
    {
        try
        {
            IReadOnlyList<string> lines = GetRecentLines(maxCount);
            return lines.Count == 0 ? string.Empty : string.Join(Environment.NewLine, lines);
        }
        catch
        {
            return string.Empty;
        }
    }

    public static string? SaveCapturePng(string prefix, Bitmap bitmap, int maxFilesToKeep = 12)
    {
        if (bitmap is null) return null;

        try
        {
            Directory.CreateDirectory(_capturesDir);
            string safePrefix = SanitizeFileName(string.IsNullOrWhiteSpace(prefix) ? "capture" : prefix);
            string fileName = $"{DateTime.Now:HHmmss_fff}_{safePrefix}.png";
            string fullPath = Path.Combine(_capturesDir, fileName);
            string tempPath = fullPath + ".tmp";

            try
            {
                bitmap.Save(tempPath, ImageFormat.Png);
                if (File.Exists(fullPath))
                {
                    try { File.Delete(fullPath); } catch { }
                }
                File.Move(tempPath, fullPath);
            }
            finally
            {
                try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
            }

            PruneCaptures(maxFilesToKeep);
            return fullPath;
        }
        catch
        {
            return null;
        }
    }

    private static void PruneCaptures(int maxFilesToKeep)
    {
        try
        {
            if (maxFilesToKeep < 0) maxFilesToKeep = 0;
            var files = new DirectoryInfo(_capturesDir)
                .GetFiles("*.png", SearchOption.TopDirectoryOnly)
                .OrderBy(f => f.LastWriteTimeUtc)
                .ThenBy(f => f.Name, StringComparer.Ordinal)
                .ToList();

            int excess = files.Count - maxFilesToKeep;
            for (int i = 0; i < excess; i++)
            {
                try { files[i].Delete(); } catch { }
            }
        }
        catch { }
    }

    public static void ClearLogs()
    {
        try
        {
            lock (_sync)
            {
                _ringBuffer.Clear();
                try { if (File.Exists(_logFilePath)) File.Delete(_logFilePath); } catch { }
                try
                {
                    string bak = Path.Combine(_logDir, LogBackupFileName);
                    if (File.Exists(bak)) File.Delete(bak);
                }
                catch { }
            }
        }
        catch { }

        RaiseLogUpdated();
    }

    public static string IsCurrentProcessElevated()
    {
        try
        {
            return IsPidElevated((uint)Environment.ProcessId);
        }
        catch
        {
            return "AccessDenied/Unknown";
        }
    }

    public static string IsPidElevated(uint pid)
    {
        IntPtr hProcess = IntPtr.Zero;
        IntPtr hToken = IntPtr.Zero;
        IntPtr pElevation = IntPtr.Zero;

        try
        {
            const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
            const uint TOKEN_QUERY = 0x0008;
            const int TokenElevation = 20;

            hProcess = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (hProcess == IntPtr.Zero)
                return "AccessDenied/Unknown";

            if (!OpenProcessToken(hProcess, TOKEN_QUERY, out hToken) || hToken == IntPtr.Zero)
                return "AccessDenied/Unknown";

            int size = Marshal.SizeOf<TOKEN_ELEVATION>();
            pElevation = Marshal.AllocHGlobal(size);
            try
            {
                if (!GetTokenInformation(hToken, TokenElevation, pElevation, size, out int returned) || returned < size)
                    return "AccessDenied/Unknown";

                TOKEN_ELEVATION elevation = Marshal.PtrToStructure<TOKEN_ELEVATION>(pElevation);
                return elevation.TokenIsElevated != 0 ? "True" : "False";
            }
            finally
            {
                if (pElevation != IntPtr.Zero)
                {
                    try { Marshal.FreeHGlobal(pElevation); } catch { }
                }
            }
        }
        catch
        {
            return "AccessDenied/Unknown";
        }
        finally
        {
            if (hToken != IntPtr.Zero) { try { CloseHandle(hToken); } catch { } }
            if (hProcess != IntPtr.Zero) { try { CloseHandle(hProcess); } catch { } }
        }
    }

    private static void Write(string level, string category, string message, Exception? ex)
    {
        try
        {
            string line = FormatLine(level, category, message);
            lock (_sync)
            {
                EnqueueLine(line);
                try
                {
                    if (!Directory.Exists(_logDir)) Directory.CreateDirectory(_logDir);
                    RollIfNeeded();
                    File.AppendAllText(_logFilePath, line + Environment.NewLine, Encoding.UTF8);
                }
                catch { }

                if (ex is not null)
                {
                    string exLine = FormatLine(level, category, $"  {ex.GetType().Name}: {ex.Message}");
                    EnqueueLine(exLine);
                    try { File.AppendAllText(_logFilePath, exLine + Environment.NewLine, Encoding.UTF8); } catch { }
                }
            }

            RaiseLogUpdated();
        }
        catch { }
    }

    private static void EnqueueLine(string line)
    {
        _ringBuffer.Enqueue(line);
        while (_ringBuffer.Count > RingBufferCapacity)
            _ringBuffer.Dequeue();
    }

    private static string FormatLine(string level, string category, string message)
    {
        string ts = DateTime.Now.ToString("HH:mm:ss.fff");
        string cat = string.IsNullOrWhiteSpace(category) ? "GENERAL" : category.Trim();
        return $"[{ts}] [{level}] [{cat}] {message}";
    }

    private static void RollIfNeeded()
    {
        try
        {
            var fi = new FileInfo(_logFilePath);
            if (!fi.Exists || fi.Length <= MaxLogFileBytes) return;

            string bak = Path.Combine(_logDir, LogBackupFileName);
            try { if (File.Exists(bak)) File.Delete(bak); } catch { }
            try
            {
                File.Move(_logFilePath, bak);
            }
            catch
            {
                try
                {
                    using var fs = new FileStream(_logFilePath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
                    fs.SetLength(0);
                }
                catch { }
            }
        }
        catch { }
    }

    private static void RaiseLogUpdated()
    {
        Action? handler = LogUpdated;
        if (handler is null) return;
        try { handler(); } catch { }
    }

    private static string SanitizeFileName(string name)
    {
        try
        {
            char[] invalid = Path.GetInvalidFileNameChars();
            var sb = new StringBuilder(name.Length);
            foreach (char c in name)
                sb.Append(Array.IndexOf(invalid, c) >= 0 ? '_' : c);
            string result = sb.ToString().Trim();
            if (result.Length == 0) result = "capture";
            if (result.Length > 64) result = result.Substring(0, 64);
            return result;
        }
        catch { return "capture"; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TOKEN_ELEVATION
    {
        public int TokenIsElevated;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(IntPtr ProcessHandle, uint DesiredAccess, out IntPtr TokenHandle);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(
        IntPtr TokenHandle,
        int TokenInformationClass,
        IntPtr TokenInformation,
        int TokenInformationLength,
        out int ReturnLength);
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using HexGem.Models;
using Microsoft.Win32;

namespace HexGem.Services;

public sealed record LcuCredentials(int Pid, int Port, string Password, string Protocol)
{
    public string BaseUri => $"{Protocol}://127.0.0.1:{Port}";
}

public sealed record LiveGameParsed(
    string? RawChampionId,
    string? LocalizedChampionName,
    string? GameMode,
    double GameTime);

public enum GameProbeState
{
    None,
    ClientRunning,
    ChampSelect,
    InGame
}

public sealed record GameProbeResult(
    GameProbeState State,
    LcuCredentials? Lcu = null,
    LiveGameParsed? LiveGame = null,
    (int ChampionKey, bool IsLockedIn)? ChampSelect = null,
    string? Message = null,
    bool IsLeagueProcessRunning = false,
    string? DetectedInstallDir = null);

public static class GameDetectorService
{
    private const string LiveClientUrl = "https://127.0.0.1:2999/liveclientdata/allgamedata";
    private const uint ProcessQueryLimitedInformation = 0x1000;

    private static readonly string[] RelativeLockfileSubpaths =
    {
        @"WeGameApps\英雄联盟\LeagueClient\lockfile",
        @"英雄联盟\LeagueClient\lockfile",
        @"Program Files\WeGameApps\英雄联盟\LeagueClient\lockfile",
        @"Program Files\Tencent\英雄联盟\LeagueClient\lockfile",
        @"Program Files (x86)\Tencent\英雄联盟\LeagueClient\lockfile",
        @"Tencent\英雄联盟\LeagueClient\lockfile",
        @"Games\WeGameApps\英雄联盟\LeagueClient\lockfile",
        @"Games\英雄联盟\LeagueClient\lockfile",
        @"Game\WeGameApps\英雄联盟\LeagueClient\lockfile",
        @"Game\英雄联盟\LeagueClient\lockfile",
        @"Riot Games\League of Legends\lockfile"
    };

    private static readonly string[] FallbackDriveRoots = { @"D:\", @"C:\", @"E:\", @"F:\", @"G:\" };

    private static readonly HttpClient LoopbackHttpClient = CreateLoopbackHttpClient();
    private static string? _lastDiagnosticKey;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageName(
        IntPtr hProcess,
        int dwFlags,
        StringBuilder lpExeName,
        ref int lpdwSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    private static HttpClient CreateLoopbackHttpClient()
    {
        var handler = new HttpClientHandler
        {
            // Never route local 127.0.0.1 LCU/LiveClient requests through system proxy / accelerator
            UseProxy = false,
            ServerCertificateCustomValidationCallback = (req, _, _, _) =>
                req.RequestUri?.Host is "127.0.0.1" or "localhost"
        };
        return new HttpClient(handler) { Timeout = TimeSpan.FromMilliseconds(1800) };
    }

    public static LcuCredentials? ParseLockfile(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;

        string[] parts = raw.Trim().Split(':');
        if (parts.Length < 5) return null;

        if (!int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int pid) || pid <= 0)
            return null;

        if (!int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int port) ||
            port <= 0 || port > 65535)
            return null;

        string protocol = parts[^1].Trim().ToLowerInvariant();
        if (protocol is not ("https" or "http")) return null;

        string password = string.Join(':', parts.Skip(3).Take(parts.Length - 4));
        if (string.IsNullOrEmpty(password)) return null;

        return new LcuCredentials(pid, port, password, protocol);
    }

    public static LcuCredentials? ParseCommandLine(string? cmdLine)
    {
        if (string.IsNullOrWhiteSpace(cmdLine)) return null;

        Match portMatch = Regex.Match(cmdLine, @"--app-port=""?(\d+)""?");
        Match tokenMatch = Regex.Match(cmdLine, @"--remoting-auth-token=""?([^\s""']+)""?");
        if (!portMatch.Success || !tokenMatch.Success) return null;

        if (!int.TryParse(portMatch.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int port) ||
            port <= 0 || port > 65535)
            return null;

        return new LcuCredentials(0, port, tokenMatch.Groups[1].Value, "https");
    }

    public static (int ChampionKey, bool IsLockedIn)? ParseChampSelectJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;

        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;

            if (!root.TryGetProperty("localPlayerCellId", out JsonElement cellEl) ||
                cellEl.ValueKind != JsonValueKind.Number ||
                !cellEl.TryGetInt32(out int localCellId))
                return null;

            if (!root.TryGetProperty("myTeam", out JsonElement teamEl) ||
                teamEl.ValueKind != JsonValueKind.Array)
                return null;

            foreach (JsonElement player in teamEl.EnumerateArray())
            {
                if (player.ValueKind != JsonValueKind.Object) continue;
                if (!player.TryGetProperty("cellId", out JsonElement cidEl) ||
                    cidEl.ValueKind != JsonValueKind.Number ||
                    !cidEl.TryGetInt32(out int cellId) ||
                    cellId != localCellId)
                    continue;

                if (player.TryGetProperty("championId", out JsonElement champEl) &&
                    champEl.ValueKind == JsonValueKind.Number &&
                    champEl.TryGetInt32(out int championId) &&
                    championId > 0)
                {
                    return (championId, true);
                }

                if (player.TryGetProperty("championPickIntent", out JsonElement intentEl) &&
                    intentEl.ValueKind == JsonValueKind.Number &&
                    intentEl.TryGetInt32(out int intentId) &&
                    intentId > 0)
                {
                    return (intentId, false);
                }

                return null;
            }
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static string? ExtractChampionIdFromRawName(string? rawChampionName)
    {
        if (string.IsNullOrWhiteSpace(rawChampionName)) return null;
        Match m = Regex.Match(rawChampionName, @"game_character_displayname_([A-Za-z0-9_]+)", RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value : rawChampionName.Trim();
    }

    public static LiveGameParsed? ParseLiveGameJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;

        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;

            string? gameMode = null;
            double gameTime = 0;
            if (root.TryGetProperty("gameData", out JsonElement gd) && gd.ValueKind == JsonValueKind.Object)
            {
                if (gd.TryGetProperty("gameMode", out JsonElement gmEl) && gmEl.ValueKind == JsonValueKind.String)
                    gameMode = gmEl.GetString();
                if (gd.TryGetProperty("gameTime", out JsonElement gtEl) && gtEl.ValueKind == JsonValueKind.Number)
                    gtEl.TryGetDouble(out gameTime);
            }

            if (!root.TryGetProperty("activePlayer", out JsonElement active) || active.ValueKind != JsonValueKind.Object)
                return null;

            var activeNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string prop in new[] { "riotId", "summonerName", "riotIdGameName" })
            {
                if (active.TryGetProperty(prop, out JsonElement el) && el.ValueKind == JsonValueKind.String)
                {
                    string? val = el.GetString();
                    if (!string.IsNullOrWhiteSpace(val)) activeNames.Add(val.Trim());
                }
            }
            if (activeNames.Count == 0) return null;

            if (!root.TryGetProperty("allPlayers", out JsonElement allPlayers) || allPlayers.ValueKind != JsonValueKind.Array)
                return null;

            foreach (JsonElement player in allPlayers.EnumerateArray())
            {
                if (player.ValueKind != JsonValueKind.Object) continue;

                bool matched = false;
                foreach (string prop in new[] { "riotId", "summonerName", "riotIdGameName" })
                {
                    if (player.TryGetProperty(prop, out JsonElement el) && el.ValueKind == JsonValueKind.String)
                    {
                        string? val = el.GetString();
                        if (!string.IsNullOrWhiteSpace(val) && activeNames.Contains(val.Trim()))
                        {
                            matched = true;
                            break;
                        }
                    }
                }
                if (!matched) continue;

                string? rawChampId = null;
                if (player.TryGetProperty("rawChampionName", out JsonElement rcEl) && rcEl.ValueKind == JsonValueKind.String)
                    rawChampId = ExtractChampionIdFromRawName(rcEl.GetString());

                string? localizedName = null;
                if (player.TryGetProperty("championName", out JsonElement cnEl) && cnEl.ValueKind == JsonValueKind.String)
                    localizedName = cnEl.GetString();

                return new LiveGameParsed(rawChampId, localizedName, gameMode, gameTime);
            }

            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static async Task<GameProbeResult> ProbeOnceAsync(string? customLolDir, CancellationToken ct)
    {
        LiveGameParsed? live = await TryGetLiveGameAsync(ct).ConfigureAwait(false);
        if (live is not null)
        {
            return new GameProbeResult(GameProbeState.InGame, LiveGame: live, IsLeagueProcessRunning: true);
        }

        var procInfo = GetRunningLeagueProcessInfo();
        (LcuCredentials? creds, string? detectedDir) = await DiscoverLiveLockfileAsync(customLolDir, procInfo, ct).ConfigureAwait(false);

        if (creds is null && procInfo.HasRunningProcess)
        {
            creds = await QueryCommandLineFallbackAsync(ct).ConfigureAwait(false);
            if (creds is not null && !await IsLocalPortOpenAsync(creds.Port, ct).ConfigureAwait(false))
                creds = null;
        }

        if (creds is null)
        {
            if (procInfo.HasRunningProcess)
            {
                LogDiscoveryOnce(
                    $"probe-proc-blocked:{string.Join('|', procInfo.Directories)}",
                    $"League process running (dirs={string.Join("; ", procInfo.Directories)}) but LCU lockfile/cmdline inaccessible.");
            }
            return new GameProbeResult(
                GameProbeState.None,
                IsLeagueProcessRunning: procInfo.HasRunningProcess,
                DetectedInstallDir: procInfo.Directories.FirstOrDefault());
        }

        (int ChampionKey, bool IsLockedIn)? champ = await TryGetChampSelectAsync(creds, ct).ConfigureAwait(false);
        if (champ is not null)
        {
            return new GameProbeResult(
                GameProbeState.ChampSelect,
                Lcu: creds,
                ChampSelect: champ,
                IsLeagueProcessRunning: true,
                DetectedInstallDir: detectedDir);
        }

        return new GameProbeResult(
            GameProbeState.ClientRunning,
            Lcu: creds,
            IsLeagueProcessRunning: true,
            DetectedInstallDir: detectedDir);
    }

    internal static IReadOnlyList<string> BuildCandidateLockfilePaths(
        string? customLolDir,
        IEnumerable<string>? processDirectories = null,
        IEnumerable<string>? registryDirectories = null,
        IEnumerable<string>? driveRoots = null)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();

        void AddPath(string? p)
        {
            if (string.IsNullOrWhiteSpace(p)) return;
            string cleaned = p.Trim().Trim('"');
            if (seen.Add(cleaned))
                result.Add(cleaned);
        }

        void AddDirectoryVariants(string? rawDir)
        {
            if (string.IsNullOrWhiteSpace(rawDir)) return;
            string trimmed = rawDir.Trim().Trim('"');
            if (trimmed.EndsWith("lockfile", StringComparison.OrdinalIgnoreCase))
            {
                AddPath(trimmed);
                trimmed = Path.GetDirectoryName(trimmed) ?? string.Empty;
            }
            else if (trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                trimmed = Path.GetDirectoryName(trimmed) ?? string.Empty;
            }

            if (string.IsNullOrWhiteSpace(trimmed)) return;
            AddPath(Path.Combine(trimmed, "lockfile"));
            AddPath(Path.Combine(trimmed, "LeagueClient", "lockfile"));

            string? parent = Path.GetDirectoryName(trimmed.TrimEnd('\\', '/'));
            if (!string.IsNullOrWhiteSpace(parent))
            {
                AddPath(Path.Combine(parent, "lockfile"));
                AddPath(Path.Combine(parent, "LeagueClient", "lockfile"));
            }
        }

        // 1. Highest priority: directories of live running LeagueClientUx / LeagueClient processes
        if (processDirectories is not null)
        {
            foreach (string dir in processDirectories)
                AddDirectoryVariants(dir);
        }

        // 2. User-configured directory in Settings
        AddDirectoryVariants(customLolDir);

        // 3. Registry / RiotClientInstalls.json discovered directories
        if (registryDirectories is not null)
        {
            foreach (string dir in registryDirectories)
                AddDirectoryVariants(dir);
        }

        // 4. All local fixed drives with common WeGame / Tencent / Riot paths
        IEnumerable<string> roots = driveRoots ?? GetLocalFixedDriveRoots();
        foreach (string root in roots)
        {
            if (string.IsNullOrWhiteSpace(root)) continue;
            foreach (string sub in RelativeLockfileSubpaths)
                AddPath(Path.Combine(root, sub));
        }

        return result;
    }

    private static async Task<LiveGameParsed?> TryGetLiveGameAsync(CancellationToken ct)
    {
        try
        {
            using HttpResponseMessage resp = await LoopbackHttpClient
                .GetAsync(LiveClientUrl, HttpCompletionOption.ResponseContentRead, ct)
                .ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;

            string body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return ParseLiveGameJson(body);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { return null; }
    }

    private static async Task<(int ChampionKey, bool IsLockedIn)?> TryGetChampSelectAsync(
        LcuCredentials creds,
        CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"{creds.BaseUri}/lol-champ-select/v1/session");
            string auth = Convert.ToBase64String(Encoding.ASCII.GetBytes($"riot:{creds.Password}"));
            req.Headers.Authorization = new AuthenticationHeaderValue("Basic", auth);

            using HttpResponseMessage resp = await LoopbackHttpClient
                .SendAsync(req, HttpCompletionOption.ResponseContentRead, ct)
                .ConfigureAwait(false);

            if (!resp.IsSuccessStatusCode) return null;

            string body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return ParseChampSelectJson(body);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { return null; }
    }

    private sealed record RunningLeagueProcessInfo(bool HasRunningProcess, List<string> Directories);

    private static RunningLeagueProcessInfo GetRunningLeagueProcessInfo()
    {
        var dirs = new List<string>();
        var seenDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool hasAny = false;

        if (!OperatingSystem.IsWindows())
            return new RunningLeagueProcessInfo(false, dirs);

        foreach (string procName in new[] { "LeagueClientUx", "LeagueClient" })
        {
            Process[] procs;
            try { procs = Process.GetProcessesByName(procName); }
            catch { continue; }

            foreach (Process proc in procs)
            {
                try
                {
                    hasAny = true;
                    string? exePath = TryGetProcessImagePath(proc);
                    string? dir = !string.IsNullOrWhiteSpace(exePath) ? Path.GetDirectoryName(exePath) : null;
                    if (!string.IsNullOrWhiteSpace(dir) && seenDirs.Add(dir))
                        dirs.Add(dir);
                }
                catch { }
                finally
                {
                    try { proc.Dispose(); } catch { }
                }
            }
        }

        return new RunningLeagueProcessInfo(hasAny, dirs);
    }

    private static string? TryGetProcessImagePath(Process proc)
    {
        // Fast non-admin-friendly Win32 query (works even when target process is elevated)
        if (OperatingSystem.IsWindows())
        {
            IntPtr handle = IntPtr.Zero;
            try
            {
                handle = OpenProcess(ProcessQueryLimitedInformation, false, proc.Id);
                if (handle != IntPtr.Zero)
                {
                    var sb = new StringBuilder(1024);
                    int size = sb.Capacity;
                    if (QueryFullProcessImageName(handle, 0, sb, ref size) && size > 0)
                        return sb.ToString();
                }
            }
            catch { }
            finally
            {
                if (handle != IntPtr.Zero)
                    try { CloseHandle(handle); } catch { }
            }
        }

        try { return proc.MainModule?.FileName; }
        catch { return null; }
    }

    private static async Task<(LcuCredentials? Creds, string? Dir)> DiscoverLiveLockfileAsync(
        string? customLolDir,
        RunningLeagueProcessInfo procInfo,
        CancellationToken ct)
    {
        IReadOnlyList<string> candidates = BuildCandidateLockfilePaths(
            customLolDir,
            procInfo.Directories,
            DiscoverRegistryAndInstallDirs());

        foreach (string path in candidates)
        {
            ct.ThrowIfCancellationRequested();
            LcuCredentials? creds = TryReadLockfile(path);
            if (creds is null) continue;

            // Validate that this lockfile is actually live (not stale from a previous crash/install)
            if (await IsLocalPortOpenAsync(creds.Port, ct).ConfigureAwait(false))
            {
                return (creds, Path.GetDirectoryName(path));
            }
        }

        return (null, null);
    }

    private static IReadOnlyList<string> DiscoverRegistryAndInstallDirs()
    {
        var dirs = new List<string>();
        if (!OperatingSystem.IsWindows()) return dirs;

        try
        {
            string?[] regSpecs =
            {
                TryReadRegistryString(Registry.CurrentUser, @"Software\Tencent\LOL", "InstallPath"),
                TryReadRegistryString(Registry.CurrentUser, @"Software\Tencent\LOL", "Path"),
                TryReadRegistryString(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Tencent\LOL", "InstallPath"),
                TryReadRegistryString(Registry.LocalMachine, @"SOFTWARE\Tencent\LOL", "InstallPath"),
                TryReadRegistryString(Registry.CurrentUser, @"Software\WeGame\Apps\26", "InstallPath"),
                TryReadRegistryString(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\英雄联盟", "InstallLocation")
            };
            foreach (string? d in regSpecs)
            {
                if (!string.IsNullOrWhiteSpace(d))
                    dirs.Add(d.Trim());
            }
        }
        catch { }

        try
        {
            string riotInstalls = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "Riot Games",
                "RiotClientInstalls.json");
            if (File.Exists(riotInstalls))
            {
                using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(riotInstalls));
                if (doc.RootElement.TryGetProperty("associated_client", out JsonElement assoc) &&
                    assoc.ValueKind == JsonValueKind.Object)
                {
                    foreach (JsonProperty prop in assoc.EnumerateObject())
                    {
                        if (!string.IsNullOrWhiteSpace(prop.Name))
                            dirs.Add(prop.Name.Trim());
                    }
                }
            }
        }
        catch { }

        return dirs;
    }

    private static string? TryReadRegistryString(RegistryKey root, string subKey, string valueName)
    {
        try
        {
            if (!OperatingSystem.IsWindows()) return null;
            using RegistryKey? key = root.OpenSubKey(subKey);
            return key?.GetValue(valueName) as string;
        }
        catch { return null; }
    }

    private static IReadOnlyList<string> GetLocalFixedDriveRoots()
    {
        try
        {
            var roots = DriveInfo.GetDrives()
                .Where(d => d.DriveType == DriveType.Fixed && d.IsReady)
                .Select(d => d.RootDirectory.FullName)
                .ToList();
            if (roots.Count > 0) return roots;
        }
        catch { }

        return FallbackDriveRoots;
    }

    private static LcuCredentials? TryReadLockfile(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(fs, Encoding.UTF8);
            return ParseLockfile(reader.ReadToEnd());
        }
        catch { return null; }
    }

    private static async Task<bool> IsLocalPortOpenAsync(int port, CancellationToken ct)
    {
        if (port <= 0 || port > 65535) return false;
        try
        {
            using var client = new TcpClient();
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(350);
            await client.ConnectAsync("127.0.0.1", port, timeoutCts.Token).ConfigureAwait(false);
            return client.Connected;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { return false; }
    }

    private static async Task<LcuCredentials?> QueryCommandLineFallbackAsync(CancellationToken ct)
    {
        string? raw = await QueryRawCommandLineAsync(ct).ConfigureAwait(false);
        return ParseCommandLine(raw);
    }

    private static async Task<string?> QueryRawCommandLineAsync(CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows()) return null;

        // Use -EncodedCommand (UTF-16LE Base64) to avoid any Windows shell quote-escaping issues
        const string psScript =
            "$p = Get-CimInstance Win32_Process -Filter \"Name='LeagueClientUx.exe' OR Name='LeagueClient.exe'\" | Where-Object { $_.CommandLine -match '--app-port=' } | Select-Object -First 1 -ExpandProperty CommandLine; if ($p) { Write-Output $p }";
        string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(psScript));

        Process? psi = null;
        try
        {
            psi = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = "powershell.exe",
                    Arguments = $"-NoProfile -NonInteractive -WindowStyle Hidden -EncodedCommand {encoded}",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                }
            };
            psi.Start();
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(3500);
            string output = await psi.StandardOutput.ReadToEndAsync(timeoutCts.Token).ConfigureAwait(false);
            await psi.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            return string.IsNullOrWhiteSpace(output) ? null : output.Trim();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            try { if (psi is { HasExited: false }) psi.Kill(entireProcessTree: true); } catch { }
            throw;
        }
        catch
        {
            try { if (psi is { HasExited: false }) psi.Kill(entireProcessTree: true); } catch { }
            return null;
        }
        finally { psi?.Dispose(); }
    }

    private static void LogDiscoveryOnce(string key, string message)
    {
        if (string.Equals(_lastDiagnosticKey, key, StringComparison.Ordinal)) return;
        _lastDiagnosticKey = key;
        DiagnosticLogger.Info("LCU", message);
    }
}

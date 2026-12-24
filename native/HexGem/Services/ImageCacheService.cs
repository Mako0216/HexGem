using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace HexGem.Services;

/// <summary>
/// High-performance two-tier image cache (L1 frozen BitmapSource in RAM + L2 persistent SSD disk cache)
/// backed by pooled HTTP/2-capable HttpClient with direct no-proxy fallback, request deduplication,
/// and bounded concurrency.
/// </summary>
public sealed class ImageCacheService : IDisposable
{
    private const int MaxConcurrentDownloads = 12;
    private const int MaxMemoryEntries = 900;

    public static ImageCacheService Shared { get; } = new();

    private readonly string _diskCacheDir;
    private readonly HttpClient _http;
    private readonly HttpClient? _directFallbackHttp;
    private readonly bool _ownsHttp;
    private readonly SemaphoreSlim _downloadGate = new(MaxConcurrentDownloads, MaxConcurrentDownloads);
    private readonly ConcurrentDictionary<string, BitmapSource> _memoryCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, Task<BitmapSource?>> _inflight = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, DateTime> _failedUntilUtc = new(StringComparer.OrdinalIgnoreCase);
    private long _lastWarnLogTicks;

    public ImageCacheService(string? customCacheDir = null, HttpClient? customHttpClient = null)
    {
        _diskCacheDir = string.IsNullOrWhiteSpace(customCacheDir)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "HexGem",
                "img_cache")
            : customCacheDir;

        if (customHttpClient is not null)
        {
            _http = customHttpClient;
            _directFallbackHttp = null;
            _ownsHttp = false;
        }
        else
        {
            _http = CreateClient(useProxy: true);
            _directFallbackHttp = CreateClient(useProxy: false);
            _ownsHttp = true;
        }
    }

    private static HttpClient CreateClient(bool useProxy)
    {
        var handler = new SocketsHttpHandler
        {
            UseProxy = useProxy,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            MaxConnectionsPerServer = 16,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
            EnableMultipleHttp2Connections = true,
            ConnectTimeout = TimeSpan.FromSeconds(6)
        };
        var client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(10),
            DefaultRequestVersion = HttpVersion.Version20,
            DefaultVersionPolicy = HttpVersionPolicy.RequestVersionOrLower
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("HexGem/1.0");
        return client;
    }

    public bool TryGetCachedInMemory(string? url, int decodeWidth, out BitmapSource? bitmap)
    {
        bitmap = null;
        if (string.IsNullOrWhiteSpace(url)) return false;
        return _memoryCache.TryGetValue(BuildMemoryKey(url.Trim(), decodeWidth), out bitmap);
    }

    public Task<BitmapSource?> GetImageAsync(string? url, int decodeWidth = 0, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(url))
            return Task.FromResult<BitmapSource?>(null);

        string trimmed = url.Trim();
        string memKey = BuildMemoryKey(trimmed, decodeWidth);

        if (_memoryCache.TryGetValue(memKey, out BitmapSource? cached))
            return Task.FromResult<BitmapSource?>(cached);

        // Local file or pack URI: decode directly without disk cache
        if (!trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return Task.FromResult(DecodeLocalUri(trimmed, decodeWidth, memKey));
        }

        // Brief negative cooldown (5s) on failed URLs so scrolling doesn't hammer dead icons while recovering fast
        if (_failedUntilUtc.TryGetValue(trimmed, out DateTime retryAfter) && DateTime.UtcNow < retryAfter)
            return Task.FromResult<BitmapSource?>(null);

        // Deduplicate concurrent requests for the exact same URL + size
        Task<BitmapSource?> task = _inflight.GetOrAdd(memKey, _ => LoadRemoteAndCacheAsync(trimmed, decodeWidth, memKey));
        return ct.CanBeCanceled ? task.WaitAsync(ct) : task;
    }

    private async Task<BitmapSource?> LoadRemoteAndCacheAsync(string url, int decodeWidth, string memKey)
    {
        try
        {
            string diskPath = GetDiskCachePath(url);

            // L2: Persistent SSD disk cache hit -> decode on background thread (zero network!)
            if (File.Exists(diskPath))
            {
                try
                {
                    byte[] diskBytes = await File.ReadAllBytesAsync(diskPath).ConfigureAwait(false);
                    if (diskBytes.Length > 0)
                    {
                        BitmapSource? fromDisk = DecodeBytes(diskBytes, decodeWidth);
                        if (fromDisk is not null)
                        {
                            StoreInMemory(memKey, fromDisk);
                            return fromDisk;
                        }
                    }
                }
                catch { }
            }

            // Network download with automatic direct no-proxy fallback if system proxy changes or drops in-game
            await _downloadGate.WaitAsync().ConfigureAwait(false);
            byte[]? bytes;
            try
            {
                bytes = await TryFetchBytesAsync(_http, url).ConfigureAwait(false);
                if (bytes is null && _directFallbackHttp is not null)
                    bytes = await TryFetchBytesAsync(_directFallbackHttp, url).ConfigureAwait(false);
            }
            finally
            {
                _downloadGate.Release();
            }

            if (bytes is null || bytes.Length == 0)
            {
                _failedUntilUtc[url] = DateTime.UtcNow.AddSeconds(5);
                LogFailureThrottled($"Failed to download image: {url}");
                return null;
            }

            BitmapSource? decoded = DecodeBytes(bytes, decodeWidth);
            if (decoded is null)
            {
                _failedUntilUtc[url] = DateTime.UtcNow.AddSeconds(15);
                LogFailureThrottled($"Failed to decode image ({bytes.Length} bytes): {url}");
                return null;
            }

            StoreInMemory(memKey, decoded);
            _failedUntilUtc.TryRemove(url, out _);

            // Persist to L2 SSD cache (best-effort atomic write)
            TryWriteDiskCache(diskPath, bytes);
            return decoded;
        }
        catch (Exception ex)
        {
            _failedUntilUtc[url] = DateTime.UtcNow.AddSeconds(5);
            LogFailureThrottled($"Image fetch exception ({ex.GetType().Name}): {url}");
            return null;
        }
        finally
        {
            _inflight.TryRemove(memKey, out _);
        }
    }

    private static async Task<byte[]?> TryFetchBytesAsync(HttpClient client, string url)
    {
        try
        {
            using HttpResponseMessage resp = await client
                .GetAsync(url, HttpCompletionOption.ResponseContentRead)
                .ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            byte[] data = await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
            return data.Length > 0 ? data : null;
        }
        catch
        {
            return null;
        }
    }

    private void LogFailureThrottled(string message)
    {
        long now = Environment.TickCount64;
        long prev = Interlocked.Read(ref _lastWarnLogTicks);
        if (now - prev >= 5000 && Interlocked.CompareExchange(ref _lastWarnLogTicks, now, prev) == prev)
            DiagnosticLogger.Warn("IMG", message);
    }

    private BitmapSource? DecodeLocalUri(string uriText, int decodeWidth, string memKey)
    {
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.UriSource = new Uri(uriText, UriKind.RelativeOrAbsolute);
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            if (decodeWidth > 0) bmp.DecodePixelWidth = decodeWidth;
            bmp.EndInit();
            bmp.Freeze();
            StoreInMemory(memKey, bmp);
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    internal static BitmapSource? DecodeBytes(byte[] bytes, int decodeWidth)
    {
        try
        {
            using var ms = new MemoryStream(bytes, writable: false);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.StreamSource = ms;
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            if (decodeWidth > 0) bmp.DecodePixelWidth = decodeWidth;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    private void StoreInMemory(string key, BitmapSource bmp)
    {
        if (_memoryCache.Count >= MaxMemoryEntries)
            _memoryCache.Clear();
        _memoryCache[key] = bmp;
    }

    private void TryWriteDiskCache(string diskPath, byte[] bytes)
    {
        try
        {
            Directory.CreateDirectory(_diskCacheDir);
            string tmp = diskPath + "." + Environment.CurrentManagedThreadId + ".tmp";
            File.WriteAllBytes(tmp, bytes);
            File.Move(tmp, diskPath, overwrite: true);
        }
        catch { }
    }

    internal string GetDiskCachePath(string url)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(url));
        return Path.Combine(_diskCacheDir, Convert.ToHexString(hash).ToLowerInvariant() + ".img");
    }

    private static string BuildMemoryKey(string url, int decodeWidth) =>
        decodeWidth > 0 ? $"{decodeWidth}|{url}" : url;

    public void Dispose()
    {
        _downloadGate.Dispose();
        if (_ownsHttp)
        {
            _http.Dispose();
            _directFallbackHttp?.Dispose();
        }
    }
}

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using TerraFX.Interop.Windows;
using static TerraFX.Interop.Windows.Windows;

namespace DalamudRepoBrowser.Services;

/// <summary>
/// On-demand, compact plugin icon cache.
/// Downscales remote plugin icons to 48x48 RGBA via native WIC and stores them Brotli-compressed
/// with a 16 MB disk LRU cap and a 160-texture (~1.4 MB) VRAM LRU cap.
/// </summary>
internal sealed class PluginIconCache : IDisposable
{
    public const int IconPixelSize = 48;
    public const long MaxDiskCacheBytes = 16 * 1024 * 1024; // 16 MB disk LRU cap
    private const long TrimTargetDiskBytes = 12 * 1024 * 1024; // Evict down to 12 MB
    private const int MaxMemoryTextures = 160;
    private const int MaxRawDownloadBytes = 1536 * 1024; // Skip >1.5 MB icons
    private const int RawRgbaBytes = IconPixelSize * IconPixelSize * 4;

    private static readonly byte[] CacheMagic = [(byte)'A', (byte)'F', (byte)'4', (byte)'8'];

    private readonly ITextureProvider textureProvider;
    private readonly IPluginLog log;
    private readonly HttpClient httpClient;
    private readonly string cacheDir;

    private readonly SemaphoreSlim downloadGate = new(3, 3);
    private readonly object lruLock = new();
    private readonly object diskTrimLock = new();
    private readonly Dictionary<string, LinkedListNode<TextureEntry>> memoryCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly LinkedList<TextureEntry> lruOrder = new();
    private readonly ConcurrentDictionary<string, byte> inFlight = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte> failedUrls = new(StringComparer.OrdinalIgnoreCase);

    private long cachedDiskBytes;
    private int cachedDiskFiles;
    private long lastStatsRefreshTicks;
    private int disposed;

    private sealed class TextureEntry(string url, IDalamudTextureWrap texture)
    {
        public string Url { get; } = url;
        public IDalamudTextureWrap Texture { get; } = texture;
    }

    public PluginIconCache(IDalamudPluginInterface pluginInterface, ITextureProvider textureProvider, IPluginLog log)
    {
        this.textureProvider = textureProvider;
        this.log = log;
        cacheDir = Path.Combine(pluginInterface.ConfigDirectory.FullName, "icon-cache-48");

        httpClient = new HttpClient(new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
        })
        {
            Timeout = TimeSpan.FromSeconds(8),
        };
        var asmVer = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "4.0.0";
        httpClient.DefaultRequestHeaders.UserAgent.ParseAdd($"DalamudRepoBrowser/{asmVer}");

        RefreshDiskStats(force: true);
    }

    /// <summary>
    /// Non-blocking icon lookup for ImGui draw frames.
    /// Returns true with a valid texture wrap if already loaded in VRAM; otherwise queues an async load.
    /// </summary>
    public bool TryGetIcon(string? iconUrl, out IDalamudTextureWrap? texture)
    {
        texture = null;
        if (Volatile.Read(ref disposed) != 0 || string.IsNullOrWhiteSpace(iconUrl))
        {
            return false;
        }

        var url = iconUrl.Trim();
        if (!RepoUrlHelper.IsValidHttpUrl(url) || failedUrls.ContainsKey(url))
        {
            return false;
        }

        lock (lruLock)
        {
            if (memoryCache.TryGetValue(url, out var node))
            {
                if (node != lruOrder.First)
                {
                    lruOrder.Remove(node);
                    lruOrder.AddFirst(node);
                }

                texture = node.Value.Texture;
                return true;
            }
        }

        if (inFlight.TryAdd(url, 1))
        {
            _ = Task.Run(() => LoadIconAsync(url));
        }

        return false;
    }

    /// <summary>
    /// Returns current disk cache size, cached file count, and maximum disk budget.
    /// </summary>
    public (long TotalBytes, int FileCount, long MaxBytes) GetCacheStats()
    {
        RefreshDiskStats(force: false);
        return (Volatile.Read(ref cachedDiskBytes), Volatile.Read(ref cachedDiskFiles), MaxDiskCacheBytes);
    }

    /// <summary>
    /// Clears all in-memory GPU textures and deletes the tiny disk icon cache.
    /// </summary>
    public void ClearCache()
    {
        ClearMemoryTextures();
        failedUrls.Clear();

        lock (diskTrimLock)
        {
            try
            {
                if (Directory.Exists(cacheDir))
                {
                    foreach (var file in Directory.EnumerateFiles(cacheDir, "*.i48"))
                    {
                        try
                        {
                            File.Delete(file);
                        }
                        catch
                        {
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                log.Debug(ex, "Failed clearing icon cache directory.");
            }

            Interlocked.Exchange(ref cachedDiskBytes, 0);
            Interlocked.Exchange(ref cachedDiskFiles, 0);
            Volatile.Write(ref lastStatsRefreshTicks, Environment.TickCount64);
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
        {
            return;
        }

        ClearMemoryTextures();
        httpClient.Dispose();
        downloadGate.Dispose();
    }

    private void ClearMemoryTextures()
    {
        List<IDalamudTextureWrap> toDispose;
        lock (lruLock)
        {
            toDispose = new List<IDalamudTextureWrap>(lruOrder.Count);
            foreach (var entry in lruOrder)
            {
                toDispose.Add(entry.Texture);
            }

            memoryCache.Clear();
            lruOrder.Clear();
        }

        foreach (var tex in toDispose)
        {
            try
            {
                tex.Dispose();
            }
            catch
            {
            }
        }
    }

    private async Task LoadIconAsync(string url)
    {
        try
        {
            if (Volatile.Read(ref disposed) != 0)
            {
                return;
            }

            var cachePath = GetCacheFilePath(url);

            // Fast path: load 32x32 Brotli-compressed RGBA from disk cache
            if (TryReadDiskCache(cachePath, out var cachedRgba))
            {
                var tex = await textureProvider.CreateFromRawAsync(
                    RawImageSpecification.Rgba32(IconPixelSize, IconPixelSize),
                    cachedRgba,
                    $"AetherfeedIcon:{Path.GetFileNameWithoutExtension(cachePath)}").ConfigureAwait(false);
                StoreTexture(url, tex);
                return;
            }

            // Network path: download, downscale to 32x32 via WIC, compress & cache under 512 KB budget
            await downloadGate.WaitAsync().ConfigureAwait(false);
            byte[]? rawBytes;
            try
            {
                if (Volatile.Read(ref disposed) != 0)
                {
                    return;
                }

                rawBytes = await DownloadBytesCappedAsync(url).ConfigureAwait(false);
            }
            finally
            {
                downloadGate.Release();
            }

            if (rawBytes is null || rawBytes.Length < 16 || Volatile.Read(ref disposed) != 0)
            {
                failedUrls[url] = 1;
                return;
            }

            if (TryDecodeAndScaleRgba32(rawBytes, out var rgba32))
            {
                WriteDiskCacheAndTrim(cachePath, rgba32);
                var tex = await textureProvider.CreateFromRawAsync(
                    RawImageSpecification.Rgba32(IconPixelSize, IconPixelSize),
                    rgba32,
                    $"AetherfeedIcon:{Path.GetFileNameWithoutExtension(cachePath)}").ConfigureAwait(false);
                StoreTexture(url, tex);
                return;
            }

            // Fallback: let Dalamud decode in memory (only if image is reasonably small)
            if (rawBytes.Length <= 256 * 1024)
            {
                var tex = await textureProvider.CreateFromImageAsync(rawBytes, "AetherfeedIconFallback").ConfigureAwait(false);
                StoreTexture(url, tex);
                return;
            }

            failedUrls[url] = 1;
        }
        catch (Exception ex)
        {
            failedUrls[url] = 1;
            log.Verbose(ex, $"Skipping icon {url}");
        }
        finally
        {
            inFlight.TryRemove(url, out _);
        }
    }

    private void StoreTexture(string url, IDalamudTextureWrap texture)
    {
        if (Volatile.Read(ref disposed) != 0)
        {
            texture.Dispose();
            return;
        }

        IDalamudTextureWrap? evicted = null;
        lock (lruLock)
        {
            if (memoryCache.TryGetValue(url, out var existing))
            {
                evicted = texture;
            }
            else
            {
                var node = new LinkedListNode<TextureEntry>(new TextureEntry(url, texture));
                lruOrder.AddFirst(node);
                memoryCache[url] = node;

                if (lruOrder.Count > MaxMemoryTextures && lruOrder.Last is { } oldest)
                {
                    lruOrder.RemoveLast();
                    memoryCache.Remove(oldest.Value.Url);
                    evicted = oldest.Value.Texture;
                }
            }
        }

        if (evicted is not null)
        {
            try
            {
                evicted.Dispose();
            }
            catch
            {
            }
        }
    }

    private async Task<byte[]?> DownloadBytesCappedAsync(string url)
    {
        using var response = await httpClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        if (response.Content.Headers.ContentLength is > MaxRawDownloadBytes)
        {
            return null;
        }

        await using var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
        using var ms = new MemoryStream();
        var buffer = new byte[8192];
        var total = 0;
        int read;
        while ((read = await stream.ReadAsync(buffer).ConfigureAwait(false)) > 0)
        {
            total += read;
            if (total > MaxRawDownloadBytes)
            {
                return null;
            }

            ms.Write(buffer, 0, read);
        }

        return ms.ToArray();
    }

    private string GetCacheFilePath(string url)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(url));
        var name = Convert.ToHexString(hash.AsSpan(0, 8)).ToLowerInvariant();
        return Path.Combine(cacheDir, $"{name}.i48");
    }

    private static bool TryReadDiskCache(string path, out byte[] rgba32)
    {
        rgba32 = Array.Empty<byte>();
        try
        {
            if (!File.Exists(path))
            {
                return false;
            }

            var fileBytes = File.ReadAllBytes(path);
            if (fileBytes.Length <= CacheMagic.Length + 4
                || fileBytes[0] != CacheMagic[0]
                || fileBytes[1] != CacheMagic[1]
                || fileBytes[2] != CacheMagic[2]
                || fileBytes[3] != CacheMagic[3])
            {
                return false;
            }

            using var input = new MemoryStream(fileBytes, CacheMagic.Length, fileBytes.Length - CacheMagic.Length);
            using var brotli = new BrotliStream(input, CompressionMode.Decompress);
            var decoded = new byte[RawRgbaBytes];
            var offset = 0;
            while (offset < decoded.Length)
            {
                var n = brotli.Read(decoded, offset, decoded.Length - offset);
                if (n <= 0)
                {
                    break;
                }

                offset += n;
            }

            if (offset != RawRgbaBytes)
            {
                return false;
            }

            try
            {
                File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
            }
            catch
            {
            }

            rgba32 = decoded;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void WriteDiskCacheAndTrim(string path, byte[] rgba32)
    {
        lock (diskTrimLock)
        {
            try
            {
                Directory.CreateDirectory(cacheDir);

                using var ms = new MemoryStream(2048);
                ms.Write(CacheMagic, 0, CacheMagic.Length);
                using (var brotli = new BrotliStream(ms, CompressionLevel.SmallestSize, leaveOpen: true))
                {
                    brotli.Write(rgba32, 0, rgba32.Length);
                }

                var compressed = ms.ToArray();
                var tempPath = path + ".tmp";
                File.WriteAllBytes(tempPath, compressed);
                File.Move(tempPath, path, overwrite: true);

                EnforceDiskBudgetUnlocked();
            }
            catch (Exception ex)
            {
                log.Verbose(ex, "Failed writing icon disk cache entry.");
            }
        }
    }

    private void EnforceDiskBudgetUnlocked()
    {
        if (!Directory.Exists(cacheDir))
        {
            Interlocked.Exchange(ref cachedDiskBytes, 0);
            Interlocked.Exchange(ref cachedDiskFiles, 0);
            return;
        }

        var files = new DirectoryInfo(cacheDir).GetFiles("*.i48");
        long total = 0;
        foreach (var f in files)
        {
            total += f.Length;
        }

        var count = files.Length;
        if (total > MaxDiskCacheBytes)
        {
            Array.Sort(files, (a, b) => a.LastWriteTimeUtc.CompareTo(b.LastWriteTimeUtc));
            foreach (var f in files)
            {
                if (total <= TrimTargetDiskBytes)
                {
                    break;
                }

                try
                {
                    var len = f.Length;
                    f.Delete();
                    total -= len;
                    count--;
                }
                catch
                {
                }
            }
        }

        Interlocked.Exchange(ref cachedDiskBytes, Math.Max(0, total));
        Interlocked.Exchange(ref cachedDiskFiles, Math.Max(0, count));
        Volatile.Write(ref lastStatsRefreshTicks, Environment.TickCount64);
    }

    private void RefreshDiskStats(bool force)
    {
        var now = Environment.TickCount64;
        if (!force && now - Volatile.Read(ref lastStatsRefreshTicks) < 5000)
        {
            return;
        }

        lock (diskTrimLock)
        {
            try
            {
                if (!Directory.Exists(cacheDir))
                {
                    Interlocked.Exchange(ref cachedDiskBytes, 0);
                    Interlocked.Exchange(ref cachedDiskFiles, 0);
                }
                else
                {
                    var files = new DirectoryInfo(cacheDir).GetFiles("*.i48");
                    long total = 0;
                    foreach (var f in files)
                    {
                        total += f.Length;
                    }

                    Interlocked.Exchange(ref cachedDiskBytes, total);
                    Interlocked.Exchange(ref cachedDiskFiles, files.Length);
                }
            }
            catch
            {
            }

            Volatile.Write(ref lastStatsRefreshTicks, now);
        }
    }

    /// <summary>
    /// Decodes an image buffer (PNG/JPG/WebP/GIF/BMP/ICO) and downscales it cleanly to 32x32 RGBA32
    /// using Windows Imaging Component (WIC) with high-quality Fant filtering.
    /// </summary>
    internal static unsafe bool TryDecodeAndScaleRgba32(byte[] encodedBytes, out byte[] rgba32)
    {
        rgba32 = Array.Empty<byte>();
        if (encodedBytes.Length == 0)
        {
            return false;
        }

        var coInitHr = CoInitializeEx(null, (uint)COINIT.COINIT_MULTITHREADED);
        var needUninit = coInitHr.SUCCEEDED;
        try
        {
            using var factory = default(ComPtr<IWICImagingFactory>);
            var clsid = CLSID.CLSID_WICImagingFactory;
            var iid = IID.IID_IWICImagingFactory;
            if (CoCreateInstance(&clsid, null, (uint)CLSCTX.CLSCTX_INPROC_SERVER, &iid, (void**)factory.GetAddressOf()).FAILED)
            {
                return false;
            }

            using var wicStream = default(ComPtr<IWICStream>);
            if (factory.Get()->CreateStream(wicStream.GetAddressOf()).FAILED)
            {
                return false;
            }

            fixed (byte* srcPtr = encodedBytes)
            {
                if (wicStream.Get()->InitializeFromMemory(srcPtr, checked((uint)encodedBytes.Length)).FAILED)
                {
                    return false;
                }

                using var decoder = default(ComPtr<IWICBitmapDecoder>);
                if (factory.Get()->CreateDecoderFromStream(
                        (IStream*)wicStream.Get(),
                        null,
                        WICDecodeOptions.WICDecodeMetadataCacheOnDemand,
                        decoder.GetAddressOf()).FAILED)
                {
                    return false;
                }

                using var frame = default(ComPtr<IWICBitmapFrameDecode>);
                if (decoder.Get()->GetFrame(0, frame.GetAddressOf()).FAILED)
                {
                    return false;
                }

                uint origW = 0;
                uint origH = 0;
                if (frame.Get()->GetSize(&origW, &origH).FAILED || origW == 0 || origH == 0 || origW > 4096 || origH > 4096)
                {
                    return false;
                }

                using var scaler = default(ComPtr<IWICBitmapScaler>);
                if (factory.Get()->CreateBitmapScaler(scaler.GetAddressOf()).FAILED)
                {
                    return false;
                }

                if (scaler.Get()->Initialize(
                        (IWICBitmapSource*)frame.Get(),
                        IconPixelSize,
                        IconPixelSize,
                        WICBitmapInterpolationMode.WICBitmapInterpolationModeFant).FAILED)
                {
                    return false;
                }

                using var converter = default(ComPtr<IWICFormatConverter>);
                if (factory.Get()->CreateFormatConverter(converter.GetAddressOf()).FAILED)
                {
                    return false;
                }

                var rgbaFormat = GUID.GUID_WICPixelFormat32bppRGBA;
                if (converter.Get()->Initialize(
                        (IWICBitmapSource*)scaler.Get(),
                        &rgbaFormat,
                        WICBitmapDitherType.WICBitmapDitherTypeNone,
                        null,
                        0.0,
                        WICBitmapPaletteType.WICBitmapPaletteTypeCustom).FAILED)
                {
                    return false;
                }

                var output = new byte[RawRgbaBytes];
                fixed (byte* outPtr = output)
                {
                    if (converter.Get()->CopyPixels(null, IconPixelSize * 4, (uint)output.Length, outPtr).FAILED)
                    {
                        return false;
                    }
                }

                rgba32 = output;
                return true;
            }
        }
        catch
        {
            return false;
        }
        finally
        {
            if (needUninit)
            {
                CoUninitialize();
            }
        }
    }
}

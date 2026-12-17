using System.Collections.Concurrent;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using FokusShot.Core;

namespace FokusShot.Translation;

public sealed record InstalledOfflineModel(
    string PairKey,
    string FromLang,
    string ToLang,
    string ConfigPath,
    string Architecture,
    string ReleaseStatus,
    long TotalBytesOnDisk,
    DateTime InstalledUtc);

public sealed record OfflineDownloadProgress(
    string PairKey,
    double Fraction,
    long DownloadedBytes,
    long? TotalBytes,
    string StageText);

internal sealed class OfflineModelManifest
{
    public string PairKey { get; set; } = string.Empty;
    public string FromLang { get; set; } = string.Empty;
    public string ToLang { get; set; } = string.Empty;
    public string Architecture { get; set; } = string.Empty;
    public string ReleaseStatus { get; set; } = string.Empty;
    public List<string> RequiredFiles { get; set; } = new();
    public DateTime InstalledUtc { get; set; }
}

public sealed class OfflineModelManager
{
    private const long MaxDecompressedFileBytes = 256L * 1024 * 1024;
    private static readonly Regex ValidPairKeyRegex = new(@"^[a-z0-9_]{2,12}-[a-z0-9_]{2,12}$", RegexOptions.Compiled);
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    private static readonly TimeSpan RegistryCacheTtl = TimeSpan.FromHours(24);
    private static readonly HttpClient Http = CreateHttpClient();

    public static OfflineModelManager Shared { get; } = new();

    private readonly string _modelsRootDir;
    private readonly string _registryCachePath;
    private readonly SemaphoreSlim _registryLock = new(1, 1);
    private readonly ConcurrentDictionary<string, byte> _activeDownloads = new(StringComparer.OrdinalIgnoreCase);

    private OfflineRegistryData? _memoryRegistryCache;
    private DateTime _memoryRegistryLoadedUtc;

    public event Action<string>? BeforeModelDelete;

    public OfflineModelManager(string? customRootDir = null)
    {
        _modelsRootDir = !string.IsNullOrWhiteSpace(customRootDir)
            ? customRootDir
            : Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "FokusShot",
                "models");
        _registryCachePath = Path.Combine(_modelsRootDir, "registry-cache.json");
    }

    public string ModelsRootDir => _modelsRootDir;

    private static HttpClient CreateHttpClient()
    {
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = false
        };
        var client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromMinutes(10)
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"FokusShot/1.0 (+{AppLinks.GitHubRepoUrl})");
        return client;
    }

    internal static Task<HttpResponseMessage> GetWithValidatedRedirectsAsync(
        HttpClient client,
        string url,
        HttpCompletionOption completionOption,
        CancellationToken ct) =>
        ValidatedRedirectHttp.GetAsync(
            client,
            url,
            OfflineModelRegistry.IsAllowedBaseUrl,
            static () => LocalizationService.Get("OfflineMgr_UrlBlocked"),
            static () => LocalizationService.Get("OfflineMgr_TooManyRedirects"),
            completionOption,
            ct);

    public IReadOnlyList<InstalledOfflineModel> GetInstalledModels()
    {
        var result = new List<InstalledOfflineModel>();
        if (!Directory.Exists(_modelsRootDir))
            return result;

        foreach (string dir in Directory.EnumerateDirectories(_modelsRootDir))
        {
            string folderName = Path.GetFileName(dir);
            if (folderName.EndsWith(".downloading", StringComparison.OrdinalIgnoreCase))
                continue;

            if (TryReadInstalledModel(dir, folderName.ToLowerInvariant(), out var model))
                result.Add(model);
        }

        return result
            .OrderBy(m => m.PairKey, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public HashSet<string> GetInstalledPairs()
    {
        var pairs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var model in GetInstalledModels())
        {
            pairs.Add(model.PairKey);
        }
        return pairs;
    }

    public static bool IsValidPairKey(string? pairKey)
    {
        if (string.IsNullOrWhiteSpace(pairKey))
            return false;

        return ValidPairKeyRegex.IsMatch(pairKey.Trim().ToLowerInvariant());
    }

    private string ResolvePairDirectory(string pairKey, string suffix = "")
    {
        string normalized = pairKey.Trim().ToLowerInvariant();
        if (!IsValidPairKey(normalized))
            throw new ArgumentException(LocalizationService.Get("OfflineMgr_PairRequired"), nameof(pairKey));

        string rootFull = Path.GetFullPath(_modelsRootDir);
        string rootWithSep = rootFull.EndsWith(Path.DirectorySeparatorChar) || rootFull.EndsWith(Path.AltDirectorySeparatorChar)
            ? rootFull
            : rootFull + Path.DirectorySeparatorChar;

        string targetFull = Path.GetFullPath(Path.Combine(rootFull, normalized + suffix));
        if (!targetFull.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException(LocalizationService.Get("OfflineMgr_PairRequired"), nameof(pairKey));

        return targetFull;
    }

    public bool IsModelInstalled(string pairKey) => TryGetConfigPath(pairKey, out _);

    public bool TryGetConfigPath(string pairKey, out string configPath)
    {
        configPath = string.Empty;
        if (!IsValidPairKey(pairKey))
            return false;

        string normalized = pairKey.Trim().ToLowerInvariant();
        string dir = ResolvePairDirectory(normalized);
        if (!TryReadInstalledModel(dir, normalized, out var model))
            return false;

        configPath = model.ConfigPath;
        return true;
    }

    public async Task<OfflineRegistryData> GetRegistryAsync(bool forceRefresh = false, CancellationToken ct = default)
    {
        await _registryLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!forceRefresh &&
                _memoryRegistryCache is not null &&
                DateTime.UtcNow - _memoryRegistryLoadedUtc < RegistryCacheTtl)
            {
                return _memoryRegistryCache;
            }

            if (!forceRefresh && File.Exists(_registryCachePath))
            {
                var fileInfo = new FileInfo(_registryCachePath);
                if (DateTime.UtcNow - fileInfo.LastWriteTimeUtc < RegistryCacheTtl)
                {
                    try
                    {
                        string cachedJson = await File.ReadAllTextAsync(_registryCachePath, ct).ConfigureAwait(false);
                        var parsed = OfflineModelRegistry.ParseRegistryJson(cachedJson);
                        _memoryRegistryCache = parsed;
                        _memoryRegistryLoadedUtc = DateTime.UtcNow;
                        return parsed;
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        AppLogger.Warn($"Failed to parse cached model registry: {ex.Message}");
                    }
                }
            }

            try
            {
                using var registryResponse = await GetWithValidatedRedirectsAsync(
                    Http,
                    OfflineModelRegistry.RegistryUrl,
                    HttpCompletionOption.ResponseContentRead,
                    ct).ConfigureAwait(false);
                registryResponse.EnsureSuccessStatusCode();
                string json = await registryResponse.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                var parsed = OfflineModelRegistry.ParseRegistryJson(json);

                Directory.CreateDirectory(_modelsRootDir);
                await File.WriteAllTextAsync(_registryCachePath, json, Utf8NoBom, ct).ConfigureAwait(false);

                _memoryRegistryCache = parsed;
                _memoryRegistryLoadedUtc = DateTime.UtcNow;
                return parsed;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                if (File.Exists(_registryCachePath))
                {
                    try
                    {
                        AppLogger.Warn($"Could not refresh model registry, using stale cache: {ex.Message}");
                        string staleJson = await File.ReadAllTextAsync(_registryCachePath, ct).ConfigureAwait(false);
                        var parsed = OfflineModelRegistry.ParseRegistryJson(staleJson);
                        _memoryRegistryCache = parsed;
                        _memoryRegistryLoadedUtc = DateTime.UtcNow;
                        return parsed;
                    }
                    catch (Exception staleEx) when (staleEx is not OperationCanceledException)
                    {
                        AppLogger.Warn($"Failed to parse stale model registry cache: {staleEx.Message}");
                    }
                }

                throw new InvalidOperationException(
                    LocalizationService.Format("OfflineMgr_CatalogFailed", ex.Message), ex);
            }
        }
        finally
        {
            _registryLock.Release();
        }
    }

    public async Task<InstalledOfflineModel> DownloadModelAsync(
        string pairKey,
        IProgress<OfflineDownloadProgress>? progress = null,
        CancellationToken ct = default)
    {
        if (!IsValidPairKey(pairKey))
            throw new ArgumentException(LocalizationService.Get("OfflineMgr_PairRequired"), nameof(pairKey));

        string normalizedPair = pairKey.Trim().ToLowerInvariant();
        if (!_activeDownloads.TryAdd(normalizedPair, 0))
            throw new InvalidOperationException(LocalizationService.Format("OfflineMgr_AlreadyDownloading", OfflineModelCatalog.FormatPairShort(normalizedPair)));

        string tempDir = ResolvePairDirectory(normalizedPair, ".downloading");
        string finalDir = ResolvePairDirectory(normalizedPair);

        try
        {
            progress?.Report(new OfflineDownloadProgress(normalizedPair, 0.0, 0, null, LocalizationService.Get("OfflineMgr_FetchingList")));

            var registry = await GetRegistryAsync(forceRefresh: false, ct).ConfigureAwait(false);
            if (!registry.BestCandidates.TryGetValue(normalizedPair, out var candidate))
            {
                // Refresh once in case cache is outdated
                registry = await GetRegistryAsync(forceRefresh: true, ct).ConfigureAwait(false);
                if (!registry.BestCandidates.TryGetValue(normalizedPair, out candidate))
                {
                    throw new InvalidOperationException(
                        LocalizationService.Format("OfflineMgr_PairNotInRegistry", OfflineModelCatalog.FormatPairShort(normalizedPair)));
                }
            }

            Directory.CreateDirectory(_modelsRootDir);
            CleanupDirectory(tempDir);
            Directory.CreateDirectory(tempDir);

            var downloadItems = BuildDownloadItems(candidate);
            long totalExpectedCompressedBytes = 0;
            long totalDownloadedBytes = 0;

            for (int i = 0; i < downloadItems.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var item = downloadItems[i];
                string url = $"{registry.BaseUrl}/{item.RemotePath}";
                string gzPath = Path.Combine(tempDir, item.ArchiveFileName);
                string outPath = Path.Combine(tempDir, item.DecompressedFileName);

                using var response = await GetWithValidatedRedirectsAsync(
                    Http,
                    url,
                    HttpCompletionOption.ResponseHeadersRead,
                    ct).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();

                long? contentLen = response.Content.Headers.ContentLength;
                if (contentLen.HasValue)
                {
                    if (contentLen.Value > MaxDecompressedFileBytes)
                    {
                        throw new InvalidDataException(
                            LocalizationService.Format("OfflineMgr_SizeMismatch", MaxDecompressedFileBytes, contentLen.Value));
                    }
                    totalExpectedCompressedBytes += contentLen.Value;
                }

                long? estimatedTotal = totalExpectedCompressedBytes > 0
                    ? totalExpectedCompressedBytes
                    : (candidate.ModelUncompressedSize > 0 ? (long)(candidate.ModelUncompressedSize * 0.8) : null);

                await using (var remoteStream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
                await using (var fileStream = new FileStream(gzPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
                {
                    var buffer = new byte[65536];
                    long archiveWritten = 0;
                    int bytesRead;
                    while ((bytesRead = await remoteStream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                    {
                        archiveWritten += bytesRead;
                        if (archiveWritten > MaxDecompressedFileBytes)
                        {
                            throw new InvalidDataException(
                                LocalizationService.Format("OfflineMgr_SizeMismatch", MaxDecompressedFileBytes, archiveWritten));
                        }

                        await fileStream.WriteAsync(buffer.AsMemory(0, bytesRead), ct).ConfigureAwait(false);
                        totalDownloadedBytes += bytesRead;

                        double itemFrac = contentLen.HasValue && contentLen.Value > 0
                            ? Math.Clamp((double)fileStream.Length / contentLen.Value, 0.0, 1.0)
                            : 0.5;
                        double overallFrac = ComputeMonotonicProgress(i, downloadItems.Count, itemFrac, isExtracting: false);

                        progress?.Report(new OfflineDownloadProgress(
                            normalizedPair,
                            overallFrac,
                            totalDownloadedBytes,
                            estimatedTotal,
                            LocalizationService.Format("OfflineMgr_DownloadingStep", i + 1, downloadItems.Count)));
                    }
                }

                progress?.Report(new OfflineDownloadProgress(
                    normalizedPair,
                    ComputeMonotonicProgress(i, downloadItems.Count, 1.0, isExtracting: true),
                    totalDownloadedBytes,
                    estimatedTotal,
                    LocalizationService.Get("OfflineMgr_Extracting")));

                if (item.ExpectedSize > MaxDecompressedFileBytes)
                {
                    throw new InvalidDataException(
                        LocalizationService.Format("OfflineMgr_SizeMismatch", MaxDecompressedFileBytes, item.ExpectedSize));
                }

                if (item.RemotePath.EndsWith(".gz", StringComparison.OrdinalIgnoreCase))
                {
                    long maxDecompressed = item.ExpectedSize > 0
                        ? item.ExpectedSize
                        : MaxDecompressedFileBytes;
                    await DecompressGzipBoundedAsync(gzPath, outPath, maxDecompressed, ct).ConfigureAwait(false);
                    File.Delete(gzPath);
                }
                else if (!string.Equals(gzPath, outPath, StringComparison.OrdinalIgnoreCase))
                {
                    File.Move(gzPath, outPath, overwrite: true);
                }

                await VerifyDownloadedFileAsync(outPath, item.ExpectedSize, item.ExpectedHash, ct).ConfigureAwait(false);
            }

            ct.ThrowIfCancellationRequested();
            progress?.Report(new OfflineDownloadProgress(normalizedPair, 0.96, totalDownloadedBytes, totalExpectedCompressedBytes > 0 ? totalExpectedCompressedBytes : null, LocalizationService.Get("OfflineMgr_VerifyingChecksum")));

            string modelFileName = GetDecompressedFileName(candidate.ModelPath);

            string shortlistFileName = GetDecompressedFileName(candidate.ShortlistPath);
            string srcVocabFileName = candidate.VocabPath is not null
                ? GetDecompressedFileName(candidate.VocabPath)
                : GetDecompressedFileName(candidate.SrcVocabPath!);
            string trgVocabFileName = candidate.VocabPath is not null
                ? GetDecompressedFileName(candidate.VocabPath)
                : GetDecompressedFileName(candidate.TrgVocabPath!);

            string configYaml = OfflineModelRegistry.BuildBergamotConfigYaml(
                modelFileName,
                shortlistFileName,
                srcVocabFileName,
                trgVocabFileName);
            await File.WriteAllTextAsync(Path.Combine(tempDir, "config.yml"), configYaml, Utf8NoBom, ct).ConfigureAwait(false);

            var requiredFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                modelFileName,
                shortlistFileName,
                srcVocabFileName,
                trgVocabFileName
            };

            var manifest = new OfflineModelManifest
            {
                PairKey = normalizedPair,
                FromLang = candidate.FromLang,
                ToLang = candidate.ToLang,
                Architecture = candidate.Architecture,
                ReleaseStatus = candidate.ReleaseStatus,
                RequiredFiles = requiredFiles.ToList(),
                InstalledUtc = DateTime.UtcNow
            };
            string manifestJson = JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true });
            await File.WriteAllTextAsync(Path.Combine(tempDir, "manifest.json"), manifestJson, Utf8NoBom, ct).ConfigureAwait(false);

            BeforeModelDelete?.Invoke(normalizedPair);
            DeleteDirectoryOrThrow(finalDir);
            Directory.Move(tempDir, finalDir);

            progress?.Report(new OfflineDownloadProgress(normalizedPair, 1.0, totalDownloadedBytes, totalExpectedCompressedBytes > 0 ? totalExpectedCompressedBytes : null, LocalizationService.Get("OfflineMgr_Done")));

            if (!TryReadInstalledModel(finalDir, normalizedPair, out var installed))
                throw new InvalidDataException(LocalizationService.Get("OfflineMgr_VerifyFailed"));

            return installed;
        }
        finally
        {
            CleanupDirectory(tempDir);
            _activeDownloads.TryRemove(normalizedPair, out _);
        }
    }

    public void DeleteModel(string pairKey)
    {
        if (!IsValidPairKey(pairKey))
            throw new ArgumentException(LocalizationService.Get("OfflineMgr_PairRequired"), nameof(pairKey));

        string normalized = pairKey.Trim().ToLowerInvariant();
        string finalDir = ResolvePairDirectory(normalized);
        BeforeModelDelete?.Invoke(normalized);

        DeleteDirectoryOrThrow(finalDir);
    }

    internal static double ComputeMonotonicProgress(int fileIndex, int fileCount, double fileDownloadFraction, bool isExtracting)
    {
        int count = Math.Max(1, fileCount);
        int idx = Math.Clamp(fileIndex, 0, count - 1);
        double sliceStart = (double)idx / count * 0.95;
        double sliceWidth = (1.0 / count) * 0.95;

        if (isExtracting)
            return Math.Clamp(sliceStart + sliceWidth * 0.95, 0.01, 0.95);

        double frac = Math.Clamp(fileDownloadFraction, 0.0, 1.0);
        return Math.Clamp(sliceStart + frac * sliceWidth * 0.85, 0.01, 0.95);
    }

    private static List<(string RemotePath, string ArchiveFileName, string DecompressedFileName, long ExpectedSize, string ExpectedHash)> BuildDownloadItems(OfflineModelCandidate candidate)
    {
        var items = new List<(string RemotePath, string ArchiveFileName, string DecompressedFileName, long ExpectedSize, string ExpectedHash)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddItem(string? remotePath, long expectedSize, string expectedHash)
        {
            if (string.IsNullOrWhiteSpace(remotePath))
                return;
            string archiveName = Path.GetFileName(remotePath);
            string outName = GetDecompressedFileName(remotePath);
            if (seen.Add(outName))
            {
                items.Add((remotePath, archiveName, outName, expectedSize, expectedHash));
            }
        }

        if (!string.IsNullOrWhiteSpace(candidate.VocabPath))
        {
            AddItem(candidate.VocabPath, candidate.VocabUncompressedSize, candidate.VocabUncompressedHash);
        }
        else
        {
            AddItem(candidate.SrcVocabPath, candidate.SrcVocabUncompressedSize, candidate.SrcVocabUncompressedHash);
            AddItem(candidate.TrgVocabPath, candidate.TrgVocabUncompressedSize, candidate.TrgVocabUncompressedHash);
        }

        AddItem(candidate.ShortlistPath, candidate.ShortlistUncompressedSize, candidate.ShortlistUncompressedHash);
        AddItem(candidate.ModelPath, candidate.ModelUncompressedSize, candidate.ModelUncompressedHash);
        return items;
    }

    private static string GetDecompressedFileName(string remotePath)
    {
        string fileName = Path.GetFileName(remotePath);
        return fileName.EndsWith(".gz", StringComparison.OrdinalIgnoreCase)
            ? fileName[..^3]
            : fileName;
    }

    private static async Task DecompressGzipBoundedAsync(string gzPath, string outPath, long maxBytes, CancellationToken ct)
    {
        await using var gzIn = new FileStream(gzPath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        await using var gzip = new GZipStream(gzIn, CompressionMode.Decompress);
        await using var decompressedOut = new FileStream(outPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);

        var buffer = new byte[65536];
        long totalWritten = 0;
        int bytesRead;
        while ((bytesRead = await gzip.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            totalWritten += bytesRead;
            if (totalWritten > maxBytes)
            {
                throw new InvalidDataException(
                    LocalizationService.Format("OfflineMgr_SizeMismatch", maxBytes, totalWritten));
            }

            await decompressedOut.WriteAsync(buffer.AsMemory(0, bytesRead), ct).ConfigureAwait(false);
        }
    }

    internal static async Task VerifyDownloadedFileAsync(string filePath, long expectedSize, string expectedHash, CancellationToken ct)
    {
        var info = new FileInfo(filePath);
        if (!info.Exists || info.Length == 0)
            throw new InvalidDataException(LocalizationService.Get("OfflineMgr_FileEmpty"));

        if (info.Length > MaxDecompressedFileBytes)
        {
            throw new InvalidDataException(
                LocalizationService.Format("OfflineMgr_SizeMismatch", MaxDecompressedFileBytes, info.Length));
        }

        if (expectedSize > 0 && info.Length != expectedSize)
        {
            throw new InvalidDataException(
                LocalizationService.Format("OfflineMgr_SizeMismatch", expectedSize, info.Length));
        }

        if (string.IsNullOrWhiteSpace(expectedHash))
        {
            throw new InvalidDataException(LocalizationService.Get("OfflineMgr_HashMissing"));
        }

        await using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        byte[] hashBytes = await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false);
        string actualHash = Convert.ToHexString(hashBytes);
        if (!string.Equals(actualHash, expectedHash.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(LocalizationService.Get("OfflineMgr_HashMismatch"));
        }
    }

    private static bool TryReadInstalledModel(string dir, string pairKey, out InstalledOfflineModel model)
    {
        model = null!;
        if (!Directory.Exists(dir))
            return false;

        string configPath = Path.Combine(dir, "config.yml");
        string manifestPath = Path.Combine(dir, "manifest.json");
        if (!File.Exists(configPath) || !File.Exists(manifestPath))
            return false;

        try
        {
            string json = File.ReadAllText(manifestPath);
            var manifest = JsonSerializer.Deserialize<OfflineModelManifest>(json);
            if (manifest is null || manifest.RequiredFiles.Count == 0)
                return false;

            foreach (string req in manifest.RequiredFiles)
            {
                string reqPath = Path.Combine(dir, req);
                var fi = new FileInfo(reqPath);
                if (!fi.Exists || fi.Length == 0)
                    return false;
            }

            long totalBytes = 0;
            foreach (string file in Directory.EnumerateFiles(dir))
            {
                totalBytes += new FileInfo(file).Length;
            }

            var (from, to) = OfflineModelCatalog.SplitPairKey(pairKey);
            model = new InstalledOfflineModel(
                pairKey,
                string.IsNullOrWhiteSpace(manifest.FromLang) ? from : manifest.FromLang,
                string.IsNullOrWhiteSpace(manifest.ToLang) ? to : manifest.ToLang,
                configPath,
                manifest.Architecture,
                manifest.ReleaseStatus,
                totalBytes,
                manifest.InstalledUtc);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void DeleteDirectoryOrThrow(string path)
    {
        if (!Directory.Exists(path))
            return;

        Exception? lastEx = null;
        for (int attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                if (!Directory.Exists(path))
                    return;

                Directory.Delete(path, recursive: true);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                lastEx = ex;
                if (attempt < 4)
                    Thread.Sleep(60);
            }
        }

        if (Directory.Exists(path))
        {
            AppLogger.Warn($"Failed to delete locked model directory '{path}': {lastEx?.Message}");
            throw new InvalidOperationException(LocalizationService.Get("OfflineMgr_DeleteLocked"), lastEx);
        }
    }

    private static void CleanupDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Failed to cleanup directory '{path}': {ex.Message}");
        }
    }
}

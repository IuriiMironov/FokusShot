using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FokusShot.Core;

public enum AppInstallKind
{
    Portable,
    Installed
}

public sealed record UpdateCheckResult(
    bool IsUpdateAvailable,
    string CurrentVersion,
    string LatestVersion,
    string ReleaseUrl,
    string? ReleaseNotes,
    string? AssetName,
    string? AssetDownloadUrl,
    long? AssetSizeBytes,
    string? ChecksumsDownloadUrl,
    AppInstallKind InstallKind)
{
    public bool CanAutoInstall =>
        !string.IsNullOrWhiteSpace(AssetName) &&
        !string.IsNullOrWhiteSpace(AssetDownloadUrl) &&
        !string.IsNullOrWhiteSpace(ChecksumsDownloadUrl) &&
        UpdateService.IsAllowedGitHubUrl(AssetDownloadUrl) &&
        UpdateService.IsAllowedGitHubUrl(ChecksumsDownloadUrl);
}

public sealed record UpdateDownloadProgress(
    long DownloadedBytes,
    long? TotalBytes,
    double Fraction,
    string StageKey);

public sealed record UpdateApplyResult(
    bool StartedInstaller,
    bool NeedsManualInstall,
    string? DownloadedFilePath,
    string? ErrorMessage);

public readonly record struct SemVer(int Major, int Minor, int Patch, string? Prerelease, int Revision = 0) : IComparable<SemVer>
{
    public int CompareTo(SemVer other)
    {
        int cmp = Major.CompareTo(other.Major);
        if (cmp != 0) return cmp;
        cmp = Minor.CompareTo(other.Minor);
        if (cmp != 0) return cmp;
        cmp = Patch.CompareTo(other.Patch);
        if (cmp != 0) return cmp;
        cmp = Revision.CompareTo(other.Revision);
        if (cmp != 0) return cmp;

        bool thisStable = string.IsNullOrEmpty(Prerelease);
        bool otherStable = string.IsNullOrEmpty(other.Prerelease);
        if (thisStable && otherStable) return 0;
        if (thisStable) return 1;
        if (otherStable) return -1;

        var leftParts = Prerelease!.Split('.');
        var rightParts = other.Prerelease!.Split('.');
        int count = Math.Min(leftParts.Length, rightParts.Length);
        for (int i = 0; i < count; i++)
        {
            bool leftNum = int.TryParse(leftParts[i], NumberStyles.None, CultureInfo.InvariantCulture, out int l);
            bool rightNum = int.TryParse(rightParts[i], NumberStyles.None, CultureInfo.InvariantCulture, out int r);

            if (leftNum && rightNum)
            {
                cmp = l.CompareTo(r);
            }
            else if (leftNum != rightNum)
            {
                cmp = leftNum ? -1 : 1;
            }
            else
            {
                cmp = string.Compare(leftParts[i], rightParts[i], StringComparison.OrdinalIgnoreCase);
            }

            if (cmp != 0) return cmp;
        }

        return leftParts.Length.CompareTo(rightParts.Length);
    }
}

public static class UpdateService
{
    private const string InnoUninstallerFileName = "unins000.exe";
    private const string ChecksumsFileName = "SHA256SUMS.txt";
    public static readonly TimeSpan AutoCheckInterval = TimeSpan.FromHours(24);

    private static readonly HttpClient SharedHttpClient = CreateHttpClient();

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
        client.DefaultRequestHeaders.UserAgent.Add(
            new ProductInfoHeaderValue("FokusShot", AppLinks.AppVersionNumber));
        client.DefaultRequestHeaders.Accept.Add(
            new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return client;
    }

    public static AppInstallKind DetectInstallKind(string? appDirectory = null)
    {
        string dir = string.IsNullOrWhiteSpace(appDirectory)
            ? AppContext.BaseDirectory
            : appDirectory;

        try
        {
            return File.Exists(Path.Combine(dir, InnoUninstallerFileName))
                ? AppInstallKind.Installed
                : AppInstallKind.Portable;
        }
        catch
        {
            return AppInstallKind.Portable;
        }
    }

    public static bool ShouldRunAutoCheck(AppSettings settings, DateTime utcNow)
    {
        if (!settings.AutoCheckUpdates)
            return false;

        if (settings.LastUpdateCheckUtc is not { } lastUtc)
            return true;

        DateTime normalizedLast = lastUtc.Kind == DateTimeKind.Utc
            ? lastUtc
            : lastUtc.ToUniversalTime();

        return utcNow - normalizedLast >= AutoCheckInterval;
    }

    public static bool IsVersionSkipped(AppSettings settings, string? latestVersion)
    {
        if (string.IsNullOrWhiteSpace(settings.SkippedUpdateVersion) ||
            string.IsNullOrWhiteSpace(latestVersion))
        {
            return false;
        }

        return string.Equals(
            NormalizeVersionString(settings.SkippedUpdateVersion),
            NormalizeVersionString(latestVersion),
            StringComparison.OrdinalIgnoreCase);
    }

    public static string NormalizeVersionString(string raw)
    {
        string trimmed = raw.Trim();
        int plusIdx = trimmed.IndexOf('+');
        if (plusIdx > 0)
            trimmed = trimmed[..plusIdx];
        return trimmed.TrimStart('v', 'V').Trim();
    }

    public static bool TryParseSemVer(string? raw, out SemVer version)
    {
        version = default;
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        string cleaned = NormalizeVersionString(raw);
        if (string.IsNullOrWhiteSpace(cleaned))
            return false;

        string? prerelease = null;
        int dashIdx = cleaned.IndexOf('-');
        string corePart = cleaned;
        if (dashIdx >= 0)
        {
            corePart = cleaned[..dashIdx];
            prerelease = cleaned[(dashIdx + 1)..];
            if (string.IsNullOrWhiteSpace(prerelease))
                return false;
        }

        string[] parts = corePart.Split('.');
        if (parts.Length < 2 || parts.Length > 4)
            return false;

        if (!int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int major) ||
            !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int minor))
        {
            return false;
        }

        int patch = 0;
        if (parts.Length >= 3 &&
            !int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out patch))
        {
            return false;
        }

        int revision = 0;
        if (parts.Length >= 4 &&
            !int.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out revision))
        {
            return false;
        }

        version = new SemVer(major, minor, patch, prerelease, revision);
        return true;
    }

    public static bool IsNewerVersion(string? latestRaw, string? currentRaw)
    {
        if (!TryParseSemVer(latestRaw, out var latest) ||
            !TryParseSemVer(currentRaw, out var current))
        {
            return false;
        }

        return latest.CompareTo(current) > 0;
    }

    public static bool IsAllowedGitHubUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) ||
            !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) ||
            !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string host = uri.Host;
        string path = uri.AbsolutePath;
        if (path.Contains("..", StringComparison.Ordinal))
            return false;

        const string repoPath = AppLinks.GitHubRepoPath;
        if (string.Equals(host, "github.com", StringComparison.OrdinalIgnoreCase))
        {
            return string.Equals(path, repoPath, StringComparison.OrdinalIgnoreCase) ||
                   path.StartsWith(repoPath + "/", StringComparison.OrdinalIgnoreCase);
        }

        if (string.Equals(host, "api.github.com", StringComparison.OrdinalIgnoreCase))
        {
            return path.StartsWith("/repos" + repoPath + "/", StringComparison.OrdinalIgnoreCase);
        }

        if (string.Equals(host, "raw.githubusercontent.com", StringComparison.OrdinalIgnoreCase))
        {
            return path.StartsWith(repoPath + "/", StringComparison.OrdinalIgnoreCase);
        }

        return string.Equals(host, "objects.githubusercontent.com", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(host, "release-assets.githubusercontent.com", StringComparison.OrdinalIgnoreCase);
    }

    internal static Task<HttpResponseMessage> GetWithValidatedRedirectsAsync(
        HttpClient client,
        string url,
        HttpCompletionOption completionOption,
        CancellationToken ct) =>
        ValidatedRedirectHttp.GetAsync(
            client,
            url,
            IsAllowedGitHubUrl,
            static () => LocalizationService.Get("Update_Err_InvalidUrl"),
            static () => LocalizationService.Get("Update_Err_InvalidUrl"),
            completionOption,
            ct);

    public static async Task<UpdateCheckResult> CheckForUpdatesAsync(CancellationToken ct = default)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(15));

        using var response = await GetWithValidatedRedirectsAsync(
            SharedHttpClient,
            AppLinks.GitHubLatestReleaseApiUrl,
            HttpCompletionOption.ResponseContentRead,
            timeoutCts.Token).ConfigureAwait(false);

        response.EnsureSuccessStatusCode();
        string json = await response.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);

        return ParseGitHubReleaseJson(json, AppLinks.AppVersionNumber, DetectInstallKind());
    }

    internal static UpdateCheckResult ParseGitHubReleaseJson(
        string json,
        string currentVersion,
        AppInstallKind installKind)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        string normalizedCurrent = NormalizeVersionString(currentVersion);
        bool isDraft = root.TryGetProperty("draft", out var draftProp) && draftProp.ValueKind == JsonValueKind.True;
        bool isPrerelease = root.TryGetProperty("prerelease", out var preProp) && preProp.ValueKind == JsonValueKind.True;

        string tagName = root.TryGetProperty("tag_name", out var tagProp) && tagProp.ValueKind == JsonValueKind.String
            ? tagProp.GetString() ?? string.Empty
            : string.Empty;

        string latestVersion = NormalizeVersionString(tagName);
        if (string.IsNullOrWhiteSpace(latestVersion))
            latestVersion = normalizedCurrent;

        string? htmlUrl = root.TryGetProperty("html_url", out var urlProp) && urlProp.ValueKind == JsonValueKind.String
            ? urlProp.GetString()
            : null;
        string releaseUrl = IsAllowedGitHubUrl(htmlUrl) ? htmlUrl!.Trim() : AppLinks.GitHubReleasesUrl;

        string? body = root.TryGetProperty("body", out var bodyProp) && bodyProp.ValueKind == JsonValueKind.String
            ? bodyProp.GetString()?.Trim()
            : null;

        bool isNewer = !isDraft && !isPrerelease && IsNewerVersion(latestVersion, normalizedCurrent);

        string? selectedAssetName = null;
        string? selectedAssetUrl = null;
        long? selectedAssetSize = null;
        string? checksumsUrl = null;

        if (root.TryGetProperty("assets", out var assetsProp) && assetsProp.ValueKind == JsonValueKind.Array)
        {
            var assets = new List<(string Name, string Url, long? Size)>();
            foreach (var item in assetsProp.EnumerateArray())
            {
                string? name = item.TryGetProperty("name", out var nProp) && nProp.ValueKind == JsonValueKind.String
                    ? nProp.GetString()
                    : null;
                string? dlUrl = item.TryGetProperty("browser_download_url", out var uProp) && uProp.ValueKind == JsonValueKind.String
                    ? uProp.GetString()
                    : null;
                long? size = item.TryGetProperty("size", out var sProp) && sProp.ValueKind == JsonValueKind.Number && sProp.TryGetInt64(out long sVal)
                    ? sVal
                    : null;

                if (string.IsNullOrWhiteSpace(name) || !IsAllowedGitHubUrl(dlUrl))
                    continue;

                if (string.Equals(name, ChecksumsFileName, StringComparison.OrdinalIgnoreCase))
                {
                    checksumsUrl = dlUrl!.Trim();
                    continue;
                }

                assets.Add((name.Trim(), dlUrl!.Trim(), size));
            }

            var chosen = SelectPreferredAsset(assets, installKind);
            if (chosen is not null)
            {
                selectedAssetName = chosen.Value.Name;
                selectedAssetUrl = chosen.Value.Url;
                selectedAssetSize = chosen.Value.Size;
            }
        }

        return new UpdateCheckResult(
            IsUpdateAvailable: isNewer,
            CurrentVersion: normalizedCurrent,
            LatestVersion: latestVersion,
            ReleaseUrl: releaseUrl,
            ReleaseNotes: body,
            AssetName: selectedAssetName,
            AssetDownloadUrl: selectedAssetUrl,
            AssetSizeBytes: selectedAssetSize,
            ChecksumsDownloadUrl: checksumsUrl,
            InstallKind: installKind);
    }

    private static (string Name, string Url, long? Size)? SelectPreferredAsset(
        List<(string Name, string Url, long? Size)> assets,
        AppInstallKind installKind)
    {
        if (assets.Count == 0)
            return null;

        if (installKind == AppInstallKind.Installed)
        {
            var exact = assets.FirstOrDefault(a =>
                a.Name.EndsWith("-win-x64-Setup.exe", StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrEmpty(exact.Name)) return exact;

            var anySetup = assets.FirstOrDefault(a =>
                a.Name.EndsWith("Setup.exe", StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrEmpty(anySetup.Name)) return anySetup;

            var anyExe = assets.FirstOrDefault(a =>
                a.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrEmpty(anyExe.Name)) return anyExe;

            return null;
        }

        var portable = assets.FirstOrDefault(a =>
            a.Name.EndsWith("-win-x64-portable.zip", StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrEmpty(portable.Name)) return portable;

        var standalone = assets.FirstOrDefault(a =>
            a.Name.EndsWith("-win-x64-standalone.zip", StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrEmpty(standalone.Name)) return standalone;

        var anyZip = assets.FirstOrDefault(a =>
            a.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) &&
            !a.Name.Contains("framework-dependent", StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrEmpty(anyZip.Name)) return anyZip;

        return null;
    }

    internal static Dictionary<string, string> ParseSha256Sums(string content)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(content))
            return result;

        string normalized = content.TrimStart('\uFEFF');
        using var reader = new StringReader(normalized);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            string trimmed = line.Trim();
            if (string.IsNullOrEmpty(trimmed) || trimmed.StartsWith('#'))
                continue;

            int sep = trimmed.IndexOfAny(new[] { ' ', '\t' });
            if (sep <= 0)
                continue;

            string hash = trimmed[..sep].Trim();
            string filePart = trimmed[sep..].Trim().TrimStart('*').Trim();
            if (hash.Length == 64 && IsHexString(hash) && !string.IsNullOrWhiteSpace(filePart))
            {
                string fileName = Path.GetFileName(filePart);
                if (!string.IsNullOrWhiteSpace(fileName))
                    result[fileName] = hash.ToLowerInvariant();
            }
        }

        return result;
    }

    private static bool IsHexString(string value)
    {
        foreach (char c in value)
        {
            bool ok = (c >= '0' && c <= '9') ||
                      (c >= 'a' && c <= 'f') ||
                      (c >= 'A' && c <= 'F');
            if (!ok) return false;
        }
        return true;
    }

    public static async Task<string> ComputeFileSha256Async(string filePath, CancellationToken ct = default)
    {
        await using var stream = new FileStream(
            filePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 81920,
            useAsync: true);
        byte[] hashBytes = await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false);
        return Convert.ToHexString(hashBytes).ToLowerInvariant();
    }

    public static bool CanWriteToDirectory(string directory)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
                return false;

            string probePath = Path.Combine(directory, $".fokusshot-write-probe-{Guid.NewGuid():N}.tmp");
            File.WriteAllText(probePath, "ok");
            File.Delete(probePath);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static async Task<UpdateApplyResult> DownloadAndApplyUpdateAsync(
        UpdateCheckResult update,
        IProgress<UpdateDownloadProgress>? progress = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(update.AssetDownloadUrl) ||
            string.IsNullOrWhiteSpace(update.AssetName))
        {
            return new UpdateApplyResult(false, true, null, LocalizationService.Get("Update_Err_NoAsset"));
        }

        if (!IsAllowedGitHubUrl(update.AssetDownloadUrl))
        {
            return new UpdateApplyResult(false, false, null, LocalizationService.Get("Update_Err_InvalidUrl"));
        }

        if (string.IsNullOrWhiteSpace(update.ChecksumsDownloadUrl) ||
            !IsAllowedGitHubUrl(update.ChecksumsDownloadUrl))
        {
            return new UpdateApplyResult(false, false, null, LocalizationService.Get("Update_Err_ChecksumFetchFailed"));
        }

        string safeVersion = SanitizePathSegment(update.LatestVersion);
        string safeAssetName = Path.GetFileName(update.AssetName);
        if (string.IsNullOrWhiteSpace(safeAssetName))
        {
            return new UpdateApplyResult(false, false, null, LocalizationService.Get("Update_Err_NoAsset"));
        }

        string updateRoot = Path.Combine(Path.GetTempPath(), "FokusShot-Update", $"v{safeVersion}");
        string targetFile = Path.Combine(updateRoot, safeAssetName);
        string partFile = targetFile + ".part";

        try
        {
            Directory.CreateDirectory(updateRoot);
            progress?.Report(new UpdateDownloadProgress(0, update.AssetSizeBytes, 0, "Update_Stage_Downloading"));
            await DownloadFileAsync(update.AssetDownloadUrl, partFile, update.AssetSizeBytes, progress, ct).ConfigureAwait(false);

            if (File.Exists(targetFile))
                File.Delete(targetFile);
            File.Move(partFile, targetFile);

            progress?.Report(new UpdateDownloadProgress(
                update.AssetSizeBytes ?? 0,
                update.AssetSizeBytes,
                1.0,
                "Update_Stage_Verifying"));

            await VerifyChecksumAsync(update.ChecksumsDownloadUrl, safeAssetName, targetFile, ct).ConfigureAwait(false);

            progress?.Report(new UpdateDownloadProgress(
                update.AssetSizeBytes ?? 0,
                update.AssetSizeBytes,
                1.0,
                "Update_Stage_Preparing"));

            ct.ThrowIfCancellationRequested();

            if (update.InstallKind == AppInstallKind.Installed &&
                targetFile.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                return StartSetupInstaller(targetFile, updateRoot, ct);
            }

            if (targetFile.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                return PrepareAndStartPortableUpdate(targetFile, updateRoot, AppContext.BaseDirectory, ct);
            }

            return new UpdateApplyResult(false, true, targetFile, null);
        }
        catch (OperationCanceledException)
        {
            TryDeleteFile(partFile);
            throw;
        }
        catch (Exception ex)
        {
            TryDeleteFile(partFile);
            AppLogger.Error("Failed to download or apply update.", ex);
            return new UpdateApplyResult(false, false, null, ex.Message);
        }
    }

    private static async Task DownloadFileAsync(
        string url,
        string destinationPath,
        long? fallbackTotalBytes,
        IProgress<UpdateDownloadProgress>? progress,
        CancellationToken ct)
    {
        using var response = await GetWithValidatedRedirectsAsync(
            SharedHttpClient,
            url,
            HttpCompletionOption.ResponseHeadersRead,
            ct).ConfigureAwait(false);

        response.EnsureSuccessStatusCode();

        long? totalBytes = response.Content.Headers.ContentLength ?? fallbackTotalBytes;
        await using var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using var destination = new FileStream(
            destinationPath,
            FileMode.Create,
            FileAccess.Write,
            FileShare.None,
            bufferSize: 81920,
            useAsync: true);

        byte[] buffer = new byte[81920];
        long downloaded = 0;
        var lastReport = Stopwatch.StartNew();

        int bytesRead;
        while ((bytesRead = await source.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false)) > 0)
        {
            await destination.WriteAsync(buffer.AsMemory(0, bytesRead), ct).ConfigureAwait(false);
            downloaded += bytesRead;

            if (lastReport.ElapsedMilliseconds >= 100)
            {
                double fraction = totalBytes is { } total && total > 0
                    ? Math.Clamp((double)downloaded / total, 0.0, 1.0)
                    : 0.0;
                progress?.Report(new UpdateDownloadProgress(downloaded, totalBytes, fraction, "Update_Stage_Downloading"));
                lastReport.Restart();
            }
        }

        await destination.FlushAsync(ct).ConfigureAwait(false);
        progress?.Report(new UpdateDownloadProgress(downloaded, totalBytes ?? downloaded, 1.0, "Update_Stage_Downloading"));
    }

    internal static async Task VerifyChecksumAsync(
        string checksumsUrl,
        string assetFileName,
        string downloadedFilePath,
        CancellationToken ct,
        HttpClient? httpClient = null)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(20));

        string content;
        try
        {
            var client = httpClient ?? SharedHttpClient;
            using var response = await GetWithValidatedRedirectsAsync(
                client,
                checksumsUrl,
                HttpCompletionOption.ResponseContentRead,
                timeoutCts.Token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            content = await response.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            TryDeleteFile(downloadedFilePath);
            throw;
        }
        catch (Exception ex)
        {
            AppLogger.Error($"Could not fetch {ChecksumsFileName} for verification.", ex);
            TryDeleteFile(downloadedFilePath);
            throw new InvalidDataException(LocalizationService.Get("Update_Err_ChecksumFetchFailed"), ex);
        }

        var map = ParseSha256Sums(content);
        if (!map.TryGetValue(assetFileName, out string? expectedHash))
        {
            AppLogger.Error($"{ChecksumsFileName} does not contain an entry for '{assetFileName}'.");
            TryDeleteFile(downloadedFilePath);
            throw new InvalidDataException(LocalizationService.Format("Update_Err_ChecksumMissing", assetFileName));
        }

        string actualHash = await ComputeFileSha256Async(downloadedFilePath, ct).ConfigureAwait(false);
        if (!string.Equals(actualHash, expectedHash, StringComparison.OrdinalIgnoreCase))
        {
            TryDeleteFile(downloadedFilePath);
            throw new InvalidDataException(LocalizationService.Get("Update_Err_ChecksumMismatch"));
        }
    }

    private static UpdateApplyResult StartSetupInstaller(
        string installerPath,
        string updateRoot,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        string scriptPath = Path.Combine(updateRoot, "launch-setup.ps1");
        string script = BuildSetupLaunchScript(Environment.ProcessId, installerPath, updateRoot);
        WriteAndStartHiddenPowerShellScript(scriptPath, script, ct);

        return new UpdateApplyResult(true, false, installerPath, null);
    }

    private static UpdateApplyResult PrepareAndStartPortableUpdate(
        string zipPath,
        string updateRoot,
        string targetAppDir,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        if (!CanWriteToDirectory(targetAppDir))
        {
            return new UpdateApplyResult(false, true, zipPath, null);
        }

        string extractDir = Path.Combine(updateRoot, "extracted");
        if (Directory.Exists(extractDir))
            Directory.Delete(extractDir, recursive: true);
        Directory.CreateDirectory(extractDir);

        ExtractZipSafely(zipPath, extractDir);
        ct.ThrowIfCancellationRequested();

        string extractedExe = Path.Combine(extractDir, "FokusShot.exe");
        if (!File.Exists(extractedExe))
        {
            return new UpdateApplyResult(false, true, zipPath, LocalizationService.Get("Update_Err_InvalidArchive"));
        }

        string scriptPath = Path.Combine(updateRoot, "apply-update.ps1");
        string cleanTargetDir = targetAppDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string script = BuildPortableApplyScript(
            Environment.ProcessId,
            extractDir,
            cleanTargetDir,
            updateRoot,
            zipPath,
            LocalizationService.Get("Update_WindowTitle"),
            LocalizationService.Format("Update_Err_PortableApplyFailed", zipPath));

        WriteAndStartHiddenPowerShellScript(scriptPath, script, ct);
        return new UpdateApplyResult(true, false, zipPath, null);
    }

    private static void WriteAndStartHiddenPowerShellScript(string scriptPath, string script, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        File.WriteAllText(scriptPath, script, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        ct.ThrowIfCancellationRequested();

        var psi = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{scriptPath}\"",
            UseShellExecute = false,
            CreateNoWindow = true
        };

        Process.Start(psi);
    }

    internal static void ExtractZipSafely(string zipPath, string destinationDir)
    {
        string fullDest = Path.GetFullPath(destinationDir);
        if (!fullDest.EndsWith(Path.DirectorySeparatorChar))
            fullDest += Path.DirectorySeparatorChar;

        using var archive = ZipFile.OpenRead(zipPath);
        foreach (var entry in archive.Entries)
        {
            string entryDest = Path.GetFullPath(Path.Combine(fullDest, entry.FullName));
            if (!entryDest.StartsWith(fullDest, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Archive contains an unsafe path.");

            if (string.IsNullOrEmpty(entry.Name))
            {
                Directory.CreateDirectory(entryDest);
                continue;
            }

            string? parentDir = Path.GetDirectoryName(entryDest);
            if (!string.IsNullOrEmpty(parentDir))
                Directory.CreateDirectory(parentDir);

            entry.ExtractToFile(entryDest, overwrite: true);
        }
    }

    private static string EscapePsSingleQuoted(string s) => s.Replace("'", "''");

    private static string BuildWaitForParentExitSnippet(int parentPid) => $$"""
$parentPid = {{parentPid}}
for ($i = 0; $i -lt 60; $i++) {
    if (-not (Get-Process -Id $parentPid -ErrorAction SilentlyContinue)) {
        break
    }
    Start-Sleep -Milliseconds 500
}
""";

    internal static string BuildSetupLaunchScript(
        int parentPid,
        string installerPath,
        string cleanupRoot)
    {
        string installer = EscapePsSingleQuoted(installerPath);
        string tmp = EscapePsSingleQuoted(cleanupRoot);
        string waitSnippet = BuildWaitForParentExitSnippet(parentPid);

        return $$"""
$ErrorActionPreference = 'Stop'
$installerPath = '{{installer}}'
$cleanupDir = '{{tmp}}'

{{waitSnippet}}

Start-Sleep -Milliseconds 250
if (Test-Path $installerPath) {
    $proc = Start-Process -FilePath $installerPath -ArgumentList '/SILENT','/SUPPRESSMSGBOXES','/NORESTART','/CLOSEAPPLICATIONS','/SP-','/LAUNCHAFTERUPDATE' -PassThru
    if ($proc) {
        $proc.WaitForExit()
    }
}

try {
    if (Test-Path $cleanupDir) {
        Remove-Item -Path $cleanupDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}
catch {
}
""";
    }

    internal static string BuildPortableApplyScript(
        int parentPid,
        string extractDir,
        string targetDir,
        string cleanupRoot,
        string? zipPath = null,
        string? errorTitle = null,
        string? errorMessage = null)
    {
        string src = EscapePsSingleQuoted(extractDir);
        string dst = EscapePsSingleQuoted(targetDir);
        string tmp = EscapePsSingleQuoted(cleanupRoot);
        string title = EscapePsSingleQuoted(errorTitle ?? "FokusShot");
        string message = EscapePsSingleQuoted(
            errorMessage ?? $"Could not replace files. Downloaded update: {zipPath ?? cleanupRoot}");
        string waitSnippet = BuildWaitForParentExitSnippet(parentPid);

        return $$"""
$ErrorActionPreference = 'Stop'
$sourceDir = '{{src}}'
$targetDir = '{{dst}}'
$cleanupDir = '{{tmp}}'
$errTitle = '{{title}}'
$errMessage = '{{message}}'

{{waitSnippet}}

$copied = $false
for ($attempt = 0; $attempt -lt 12; $attempt++) {
    try {
        Get-ChildItem -Path $sourceDir -Force | ForEach-Object {
            Copy-Item -Path $_.FullName -Destination $targetDir -Recurse -Force
        }
        $copied = $true
        break
    }
    catch {
        Start-Sleep -Milliseconds 500
    }
}

$exePath = Join-Path $targetDir 'FokusShot.exe'
if ($copied) {
    if (Test-Path $exePath) {
        Start-Process -FilePath $exePath -WorkingDirectory $targetDir
    }
    try {
        Start-Sleep -Milliseconds 500
        if (Test-Path $cleanupDir) {
            Remove-Item -Path $cleanupDir -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
    catch {
    }
}
else {
    if ((-not (Get-Process -Id $parentPid -ErrorAction SilentlyContinue)) -and (Test-Path $exePath)) {
        Start-Process -FilePath $exePath -WorkingDirectory $targetDir
    }
    try {
        Add-Type -AssemblyName System.Windows.Forms
        [System.Windows.Forms.MessageBox]::Show(
            $errMessage,
            $errTitle,
            [System.Windows.Forms.MessageBoxButtons]::OK,
            [System.Windows.Forms.MessageBoxIcon]::Error) | Out-Null
    }
    catch {
    }
}
""";
    }

    private static string SanitizePathSegment(string value)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(value.Length);
        foreach (char c in value)
        {
            sb.Append(Array.IndexOf(invalid, c) >= 0 ? '_' : c);
        }
        return sb.Length == 0 ? "latest" : sb.ToString();
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // Ignore cleanup errors.
        }
    }
}

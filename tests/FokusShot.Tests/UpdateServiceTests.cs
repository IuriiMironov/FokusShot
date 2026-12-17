using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text;
using FokusShot.Core;
using Xunit;

namespace FokusShot.Tests;

public class UpdateServiceTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("FokusShot-update-");

    public void Dispose() => _dir.Delete(recursive: true);

    [Theory]
    [InlineData("v1.0.1", "1.0.0", true)]
    [InlineData("1.1.0", "1.0.9", true)]
    [InlineData("2.0.0", "1.9.9", true)]
    [InlineData("1.0.0", "1.0.0", false)]
    [InlineData("v1.0.0+abc123", "1.0.0", false)]
    [InlineData("0.9.9", "1.0.0", false)]
    [InlineData("1.1.0", "1.1.0-beta.1", true)]
    [InlineData("1.1.0-beta.2", "1.1.0-beta.1", true)]
    [InlineData("1.1.0-beta.1", "1.1.0", false)]
    [InlineData("1.0.0.1", "1.0.0", true)]
    [InlineData("1.0.0.0", "1.0.0", false)]
    [InlineData("1.0.0.abc", "1.0.0", false)]
    [InlineData("1.0.0.1.2", "1.0.0", false)]
    [InlineData("invalid", "1.0.0", false)]
    [InlineData("", "1.0.0", false)]
    public void IsNewerVersion_ComparesSemVerCorrectly(string latest, string current, bool expected)
    {
        Assert.Equal(expected, UpdateService.IsNewerVersion(latest, current));
    }

    [Fact]
    public void ParseGitHubReleaseJson_InstalledSelectsSetupExeAndChecksums()
    {
        string json = """
            {
              "tag_name": "v1.2.0",
              "html_url": "https://github.com/IuriiMironov/FokusShot/releases/tag/v1.2.0",
              "draft": false,
              "prerelease": false,
              "body": "- Added auto updates\n- Bug fixes",
              "assets": [
                {
                  "name": "FokusShot-v1.2.0-win-x64-portable.zip",
                  "browser_download_url": "https://github.com/IuriiMironov/FokusShot/releases/download/v1.2.0/FokusShot-v1.2.0-win-x64-portable.zip",
                  "size": 70000000
                },
                {
                  "name": "FokusShot-v1.2.0-win-x64-Setup.exe",
                  "browser_download_url": "https://github.com/IuriiMironov/FokusShot/releases/download/v1.2.0/FokusShot-v1.2.0-win-x64-Setup.exe",
                  "size": 65000000
                },
                {
                  "name": "SHA256SUMS.txt",
                  "browser_download_url": "https://github.com/IuriiMironov/FokusShot/releases/download/v1.2.0/SHA256SUMS.txt",
                  "size": 256
                }
              ]
            }
            """;

        var result = UpdateService.ParseGitHubReleaseJson(json, "1.0.0", AppInstallKind.Installed);

        Assert.True(result.IsUpdateAvailable);
        Assert.True(result.CanAutoInstall);
        Assert.Equal("1.0.0", result.CurrentVersion);
        Assert.Equal("1.2.0", result.LatestVersion);
        Assert.Equal("FokusShot-v1.2.0-win-x64-Setup.exe", result.AssetName);
        Assert.Equal(65000000, result.AssetSizeBytes);
        Assert.NotNull(result.ChecksumsDownloadUrl);
        Assert.Contains("Added auto updates", result.ReleaseNotes);
    }

    [Fact]
    public void ParseGitHubReleaseJson_PortableSelectsPortableZipAndRejectsNonGitHubUrls()
    {
        string json = """
            {
              "tag_name": "v1.2.0",
              "html_url": "https://evil.example.com/release",
              "draft": false,
              "prerelease": false,
              "assets": [
                {
                  "name": "FokusShot-v1.2.0-win-x64-Setup.exe",
                  "browser_download_url": "https://github.com/IuriiMironov/FokusShot/releases/download/v1.2.0/FokusShot-v1.2.0-win-x64-Setup.exe",
                  "size": 65000000
                },
                {
                  "name": "FokusShot-v1.2.0-win-x64-portable.zip",
                  "browser_download_url": "https://github.com/IuriiMironov/FokusShot/releases/download/v1.2.0/FokusShot-v1.2.0-win-x64-portable.zip",
                  "size": 70000000
                },
                {
                  "name": "SHA256SUMS.txt",
                  "browser_download_url": "https://evil.example.com/SHA256SUMS.txt",
                  "size": 100
                }
              ]
            }
            """;

        var result = UpdateService.ParseGitHubReleaseJson(json, "1.0.0", AppInstallKind.Portable);

        Assert.True(result.IsUpdateAvailable);
        Assert.Equal("FokusShot-v1.2.0-win-x64-portable.zip", result.AssetName);
        Assert.Equal(AppLinks.GitHubReleasesUrl, result.ReleaseUrl);
        Assert.Null(result.ChecksumsDownloadUrl);
    }

    [Fact]
    public void ParseGitHubReleaseJson_IgnoresPrereleaseAndDraft()
    {
        string json = """
            {
              "tag_name": "v2.0.0",
              "html_url": "https://github.com/IuriiMironov/FokusShot/releases/tag/v2.0.0",
              "draft": false,
              "prerelease": true,
              "assets": []
            }
            """;

        var result = UpdateService.ParseGitHubReleaseJson(json, "1.0.0", AppInstallKind.Installed);
        Assert.False(result.IsUpdateAvailable);
    }

    [Fact]
    public void ParseSha256Sums_ParsesStandardAndBomFormats()
    {
        string hash1 = new string('a', 64);
        string hash2 = new string('B', 64);
        string content = $"\uFEFF{hash1}  FokusShot-v1.1.0-win-x64-Setup.exe\n" +
                         $"{hash2} *FokusShot-v1.1.0-win-x64-portable.zip\n" +
                         "not-a-valid-line\n";

        var map = UpdateService.ParseSha256Sums(content);

        Assert.Equal(2, map.Count);
        Assert.Equal(hash1, map["FokusShot-v1.1.0-win-x64-Setup.exe"]);
        Assert.Equal(hash2.ToLowerInvariant(), map["FokusShot-v1.1.0-win-x64-portable.zip"]);
    }

    [Fact]
    public async Task ComputeFileSha256Async_ReturnsExpectedDigest()
    {
        string path = Path.Combine(_dir.FullName, "sample.txt");
        await File.WriteAllBytesAsync(path, Encoding.UTF8.GetBytes("hello"));

        string actual = await UpdateService.ComputeFileSha256Async(path);
        Assert.Equal("2cf24dba5fb0a30e26e83b2ac5b9e29e1b161e5c1fa7425e73043362938b9824", actual);
    }

    [Fact]
    public void DetectInstallKind_DistinguishesInstalledAndPortable()
    {
        Assert.Equal(AppInstallKind.Portable, UpdateService.DetectInstallKind(_dir.FullName));

        File.WriteAllText(Path.Combine(_dir.FullName, "unins000.exe"), "stub");
        Assert.Equal(AppInstallKind.Installed, UpdateService.DetectInstallKind(_dir.FullName));
    }

    [Fact]
    public void ShouldRunAutoCheck_And_IsVersionSkipped_WorkAsExpected()
    {
        var now = new DateTime(2026, 12, 17, 12, 0, 0, DateTimeKind.Utc);
        var settings = new AppSettings();

        Assert.True(UpdateService.ShouldRunAutoCheck(settings, now));

        settings.LastUpdateCheckUtc = now.AddHours(-12);
        Assert.False(UpdateService.ShouldRunAutoCheck(settings, now));

        settings.LastUpdateCheckUtc = now.AddHours(-25);
        Assert.True(UpdateService.ShouldRunAutoCheck(settings, now));

        settings.AutoCheckUpdates = false;
        Assert.False(UpdateService.ShouldRunAutoCheck(settings, now));

        settings.SkippedUpdateVersion = "v1.2.0";
        Assert.True(UpdateService.IsVersionSkipped(settings, "1.2.0"));
        Assert.False(UpdateService.IsVersionSkipped(settings, "1.3.0"));
    }

    [Fact]
    public void ExtractZipSafely_ExtractsNormalArchiveAndBlocksZipSlip()
    {
        string safeZip = Path.Combine(_dir.FullName, "safe.zip");
        using (var archive = ZipFile.Open(safeZip, ZipArchiveMode.Create))
        {
            var entry = archive.CreateEntry("FokusShot.exe");
            using var writer = new StreamWriter(entry.Open());
            writer.Write("exe-bytes");
        }

        string safeOut = Path.Combine(_dir.FullName, "safe-out");
        UpdateService.ExtractZipSafely(safeZip, safeOut);
        Assert.True(File.Exists(Path.Combine(safeOut, "FokusShot.exe")));

        string evilZip = Path.Combine(_dir.FullName, "evil.zip");
        using (var archive = ZipFile.Open(evilZip, ZipArchiveMode.Create))
        {
            var entry = archive.CreateEntry("../../escape.txt");
            using var writer = new StreamWriter(entry.Open());
            writer.Write("bad");
        }

        string evilOut = Path.Combine(_dir.FullName, "evil-out");
        Assert.Throws<InvalidDataException>(() => UpdateService.ExtractZipSafely(evilZip, evilOut));
    }

    [Fact]
    public void AppSettings_ClonePreservesUpdateFields()
    {
        var checkTime = new DateTime(2026, 12, 17, 10, 0, 0, DateTimeKind.Utc);
        var original = new AppSettings
        {
            AutoCheckUpdates = false,
            LastUpdateCheckUtc = checkTime,
            SkippedUpdateVersion = "1.5.0"
        };

        var copy = original.Clone();
        Assert.False(copy.AutoCheckUpdates);
        Assert.Equal(checkTime, copy.LastUpdateCheckUtc);
        Assert.Equal("1.5.0", copy.SkippedUpdateVersion);
    }

    [Fact]
    public async Task VerifyChecksumAsync_FailsClosedOnFetchErrorMissingEntryOrMismatch()
    {
        string assetName = "FokusShot-v1.2.0-win-x64-Setup.exe";
        string sampleFile = Path.Combine(_dir.FullName, assetName);
        await File.WriteAllBytesAsync(sampleFile, Encoding.UTF8.GetBytes("hello"));
        string goodHash = "2cf24dba5fb0a30e26e83b2ac5b9e29e1b161e5c1fa7425e73043362938b9824";

        // 1. Valid checksum passes and keeps file.
        using (var okClient = new HttpClient(new StubMessageHandler(_ =>
                   new HttpResponseMessage(HttpStatusCode.OK)
                   {
                       Content = new StringContent($"{goodHash}  {assetName}\n", Encoding.UTF8)
                   })))
        {
            await UpdateService.VerifyChecksumAsync(
                "https://github.com/IuriiMironov/FokusShot/releases/download/v1.2.0/SHA256SUMS.txt",
                assetName,
                sampleFile,
                CancellationToken.None,
                okClient);
            Assert.True(File.Exists(sampleFile));
        }

        // 2. HTTP failure deletes file and throws InvalidDataException.
        using (var failClient = new HttpClient(new StubMessageHandler(_ =>
                   new HttpResponseMessage(HttpStatusCode.InternalServerError))))
        {
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                UpdateService.VerifyChecksumAsync(
                    "https://github.com/IuriiMironov/FokusShot/releases/download/v1.2.0/SHA256SUMS.txt",
                    assetName,
                    sampleFile,
                    CancellationToken.None,
                    failClient));
            Assert.False(File.Exists(sampleFile));
        }

        // 3. Missing entry in SHA256SUMS.txt deletes file and throws InvalidDataException.
        await File.WriteAllBytesAsync(sampleFile, Encoding.UTF8.GetBytes("hello"));
        using (var missingClient = new HttpClient(new StubMessageHandler(_ =>
                   new HttpResponseMessage(HttpStatusCode.OK)
                   {
                       Content = new StringContent($"{goodHash}  other-file.zip\n", Encoding.UTF8)
                   })))
        {
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                UpdateService.VerifyChecksumAsync(
                    "https://github.com/IuriiMironov/FokusShot/releases/download/v1.2.0/SHA256SUMS.txt",
                    assetName,
                    sampleFile,
                    CancellationToken.None,
                    missingClient));
            Assert.False(File.Exists(sampleFile));
        }

        // 4. Mismatched hash deletes file and throws InvalidDataException.
        await File.WriteAllBytesAsync(sampleFile, Encoding.UTF8.GetBytes("hello"));
        string badHash = new string('0', 64);
        using (var badClient = new HttpClient(new StubMessageHandler(_ =>
                   new HttpResponseMessage(HttpStatusCode.OK)
                   {
                       Content = new StringContent($"{badHash}  {assetName}\n", Encoding.UTF8)
                   })))
        {
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                UpdateService.VerifyChecksumAsync(
                    "https://github.com/IuriiMironov/FokusShot/releases/download/v1.2.0/SHA256SUMS.txt",
                    assetName,
                    sampleFile,
                    CancellationToken.None,
                    badClient));
            Assert.False(File.Exists(sampleFile));
        }
    }

    [Fact]
    public void BuildUpdateScripts_WaitForParentExitAndHandleFailuresSafely()
    {
        string setupScript = UpdateService.BuildSetupLaunchScript(
            12345,
            @"C:\Temp\FokusShot-v1.2.0-win-x64-Setup.exe",
            @"C:\Temp\FokusShot-Update\v1.2.0");

        Assert.Contains("$parentPid = 12345", setupScript);
        Assert.Contains("Get-Process -Id $parentPid", setupScript);
        Assert.Contains("/LAUNCHAFTERUPDATE", setupScript);
        Assert.Contains("WaitForExit()", setupScript);

        string portableScript = UpdateService.BuildPortableApplyScript(
            12345,
            @"C:\Temp\FokusShot-Update\v1.2.0\extracted",
            @"C:\Apps\FokusShot",
            @"C:\Temp\FokusShot-Update\v1.2.0",
            @"C:\Temp\FokusShot-Update\v1.2.0\FokusShot-v1.2.0-win-x64-portable.zip",
            "FokusShot Update",
            "Replace failed");

        Assert.Contains("$parentPid = 12345", portableScript);
        Assert.Contains("if ($copied)", portableScript);
        Assert.Contains("else", portableScript);
        Assert.Contains("MessageBox", portableScript);
        // Cleanup only runs inside the success branch so the downloaded archive is preserved on failure.
        string normalizedPortable = portableScript.Replace("\r\n", "\n");
        int elseIdx = normalizedPortable.IndexOf("\nelse {\n", StringComparison.Ordinal);
        int cleanupIdx = normalizedPortable.IndexOf("Remove-Item -Path $cleanupDir", StringComparison.Ordinal);
        Assert.True(elseIdx > 0 && cleanupIdx > 0 && cleanupIdx < elseIdx);
    }

    [Fact]
    public async Task AutoUpdate_FailsClosedWhenChecksumsMissingAndBlocksUntrustedReposOrRedirects()
    {
        Assert.True(UpdateService.IsAllowedGitHubUrl("https://github.com/IuriiMironov/FokusShot/releases/download/v1.2.0/Setup.exe"));
        Assert.True(UpdateService.IsAllowedGitHubUrl("https://objects.githubusercontent.com/github-production-release-asset/123"));
        Assert.False(UpdateService.IsAllowedGitHubUrl("https://github.com/otheruser/FokusShot/releases/download/v1.2.0/Setup.exe"));
        Assert.False(UpdateService.IsAllowedGitHubUrl("https://raw.githubusercontent.com/otheruser/repo/main/file"));

        var missingChecksumsUpdate = new UpdateCheckResult(
            IsUpdateAvailable: true,
            CurrentVersion: "1.0.0",
            LatestVersion: "1.2.0",
            ReleaseUrl: AppLinks.GitHubReleasesUrl,
            ReleaseNotes: null,
            AssetName: "FokusShot-v1.2.0-win-x64-Setup.exe",
            AssetDownloadUrl: "https://github.com/IuriiMironov/FokusShot/releases/download/v1.2.0/FokusShot-v1.2.0-win-x64-Setup.exe",
            AssetSizeBytes: 100,
            ChecksumsDownloadUrl: null,
            InstallKind: AppInstallKind.Installed);

        Assert.False(missingChecksumsUpdate.CanAutoInstall);
        var applyResult = await UpdateService.DownloadAndApplyUpdateAsync(missingChecksumsUpdate);
        Assert.False(applyResult.StartedInstaller);
        Assert.False(string.IsNullOrWhiteSpace(applyResult.ErrorMessage));

        using var evilRedirectClient = new HttpClient(new StubMessageHandler(_ =>
        {
            var resp = new HttpResponseMessage(HttpStatusCode.Found);
            resp.Headers.Location = new Uri("https://evil.example.com/payload.exe");
            return resp;
        }));
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            UpdateService.GetWithValidatedRedirectsAsync(
                evilRedirectClient,
                "https://github.com/IuriiMironov/FokusShot/releases/download/v1.2.0/SHA256SUMS.txt",
                HttpCompletionOption.ResponseContentRead,
                CancellationToken.None));
    }

    private sealed class StubMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(handler(request));
    }
}

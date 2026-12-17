using System.Diagnostics;
using System.Reflection;

namespace FokusShot.Core;

public static class AppLinks
{
    public const string AuthorEmail = "IuriiMironov@proton.me";
    public const string GitHubRepoOwner = "IuriiMironov";
    public const string GitHubRepoName = "FokusShot";

    /// <summary>Repository path segment, e.g. <c>/IuriiMironov/FokusShot</c>.</summary>
    public const string GitHubRepoPath = "/" + GitHubRepoOwner + "/" + GitHubRepoName;

    public const string GitHubRepoUrl = "https://github.com" + GitHubRepoPath;
    public const string GitHubReleasesUrl = GitHubRepoUrl + "/releases";
    public const string GitHubLatestReleaseApiUrl = "https://api.github.com/repos" + GitHubRepoPath + "/releases/latest";
    public const string BoostyDonateUrl = "https://boosty.to/iuriimironov/donate";

    public static string AppVersionNumber { get; } = ReadAppVersionNumber();
    public static string AppVersionDisplay { get; } = $"FokusShot v{AppVersionNumber}";

    private static string ReadAppVersionNumber()
    {
        var assembly = Assembly.GetExecutingAssembly();
        string? raw = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(raw))
        {
            int plusIdx = raw.IndexOf('+');
            string clean = (plusIdx > 0 ? raw[..plusIdx] : raw).Trim().TrimStart('v', 'V');
            if (!string.IsNullOrWhiteSpace(clean))
                return clean;
        }

        return assembly.GetName().Version?.ToString(3) ?? "1.0.0";
    }

    public static bool IsAllowedExternalUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return false;

        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri))
            return false;

        if (string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase))
        {
            return !string.IsNullOrWhiteSpace(uri.Host);
        }

        return string.Equals(uri.Scheme, Uri.UriSchemeMailto, StringComparison.OrdinalIgnoreCase);
    }

    public static void OpenExternalUrl(string url)
    {
        if (!IsAllowedExternalUrl(url))
        {
            AppLogger.Warn($"Blocked opening disallowed external URL: '{url}'");
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(url.Trim()) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppLogger.Error($"Failed to open external URL: {url}", ex);
        }
    }
}

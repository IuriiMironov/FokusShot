using System.IO;
using System.Net;
using System.Net.Http;

namespace FokusShot.Core;

/// <summary>
/// Performs HTTP GET requests on a client with auto-redirect disabled, following redirects
/// manually and validating every hop (including the initial URL) against an allow-list.
/// </summary>
internal static class ValidatedRedirectHttp
{
    public const int DefaultMaxRedirects = 5;

    public static async Task<HttpResponseMessage> GetAsync(
        HttpClient client,
        string url,
        Func<string, bool> isAllowedUrl,
        Func<string> blockedUrlMessage,
        Func<string> tooManyRedirectsMessage,
        HttpCompletionOption completionOption,
        CancellationToken ct,
        int maxRedirects = DefaultMaxRedirects)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(isAllowedUrl);
        ArgumentNullException.ThrowIfNull(blockedUrlMessage);
        ArgumentNullException.ThrowIfNull(tooManyRedirectsMessage);

        string currentUrl = url;
        for (int redirect = 0; ; redirect++)
        {
            if (!isAllowedUrl(currentUrl))
                throw new InvalidDataException(blockedUrlMessage());

            var response = await client.GetAsync(currentUrl, completionOption, ct).ConfigureAwait(false);
            if (!IsRedirect(response.StatusCode) || response.Headers.Location is not { } location)
                return response;

            response.Dispose();

            if (redirect >= maxRedirects)
                throw new InvalidDataException(tooManyRedirectsMessage());

            var nextUri = location.IsAbsoluteUri
                ? location
                : new Uri(new Uri(currentUrl), location);
            currentUrl = nextUri.AbsoluteUri;
        }
    }

    private static bool IsRedirect(HttpStatusCode statusCode) =>
        statusCode is HttpStatusCode.MovedPermanently
            or HttpStatusCode.Found
            or HttpStatusCode.SeeOther
            or HttpStatusCode.TemporaryRedirect
            or HttpStatusCode.PermanentRedirect;
}

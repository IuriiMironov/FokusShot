using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using FokusShot.Core;

namespace FokusShot.Translation;

public sealed class TranslatorRateLimitException : InvalidOperationException
{
    public TranslatorRateLimitException(string message) : base(message)
    {
    }
}

public sealed partial class GoogleTranslateProvider : ITranslatorProvider
{
    private const string BatchSeparator = "\n[[[7913]]]\n";
    private const int MaxChunkChars = 2000;

    private static readonly object CooldownLock = new();
    private static DateTime _rateLimitedUntilUtc = DateTime.MinValue;

    private static readonly HttpClient Http = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(12)
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0.0.0 Safari/537.36");
        return client;
    }

    private readonly HttpClient _http;

    public GoogleTranslateProvider() : this(Http) { }

    internal GoogleTranslateProvider(HttpClient http) => _http = http;

    public async Task<ProviderTranslationResult> TranslateBatchAsync(
        IReadOnlyList<string> texts,
        string targetLanguage,
        CancellationToken cancellationToken = default,
        string? sourceLanguageHint = null)
    {
        if (texts.Count == 0)
            return new ProviderTranslationResult(Array.Empty<string>(), string.Empty, "Google");

        lock (CooldownLock)
        {
            if (DateTime.UtcNow < _rateLimitedUntilUtc)
            {
                throw new TranslatorRateLimitException(
                    LocalizationService.Get("Provider_Google_RateLimit"));
            }
        }

        var results = new string[texts.Count];
        var languages = new string[texts.Count];
        Array.Fill(languages, string.Empty);

        int index = 0;
        int requestCount = 0;
        while (index < texts.Count)
        {
            var chunkIndices = new List<int>();
            int totalLen = 0;

            while (index < texts.Count)
            {
                int itemLen = (texts[index] ?? string.Empty).Length;
                int extra = chunkIndices.Count == 0 ? 0 : BatchSeparator.Length;
                if (chunkIndices.Count > 0 && totalLen + extra + itemLen > MaxChunkChars)
                    break;

                chunkIndices.Add(index);
                totalLen += extra + itemLen;
                index++;

                if (itemLen > MaxChunkChars)
                    break;
            }

            if (requestCount > 0)
                await Task.Delay(300, cancellationToken).ConfigureAwait(false);
            requestCount++;

            if (chunkIndices.Count == 1)
            {
                int i = chunkIndices[0];
                var (translated, detected) = await TranslateSingleAsync(texts[i], targetLanguage, cancellationToken).ConfigureAwait(false);
                results[i] = translated;
                languages[i] = detected;
            }
            else
            {
                var combined = string.Join(BatchSeparator, chunkIndices.Select(i => texts[i]));
                var (translatedCombined, _) = await TranslateSingleAsync(combined, targetLanguage, cancellationToken).ConfigureAwait(false);

                var parts = TrySplitBatch(translatedCombined, chunkIndices.Count);
                if (parts is not null)
                {
                    for (int k = 0; k < chunkIndices.Count; k++)
                        results[chunkIndices[k]] = parts[k];
                }
                else
                {
                    for (int k = 0; k < chunkIndices.Count; k++)
                    {
                        if (k > 0)
                            await Task.Delay(350, cancellationToken).ConfigureAwait(false);

                        int i = chunkIndices[k];
                        var (singleTranslated, singleDetected) = await TranslateSingleAsync(texts[i], targetLanguage, cancellationToken).ConfigureAwait(false);
                        results[i] = singleTranslated;
                        languages[i] = singleDetected;
                    }
                }
            }
        }

        return new ProviderTranslationResult(results, ProviderTranslationResult.CommonLanguage(languages), "Google")
        {
            ItemLanguages = languages
        };
    }

    private async Task<(string TranslatedText, string DetectedLanguage)> TranslateSingleAsync(
        string text,
        string targetLanguage,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(text))
            return (string.Empty, string.Empty);

        string tl = Uri.EscapeDataString(string.IsNullOrWhiteSpace(targetLanguage) ? "ru" : targetLanguage);
        string escapedQuery = Uri.EscapeDataString(text);

        cancellationToken.ThrowIfCancellationRequested();
        string json;
        try
        {
            HttpResponseMessage response;
            if (escapedQuery.Length <= 1400)
            {
                string url = $"https://translate.googleapis.com/translate_a/single?client=gtx&sl=auto&tl={tl}&dt=t&q={escapedQuery}";
                response = await _http.GetAsync(url, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                string url = $"https://translate.googleapis.com/translate_a/single?client=gtx&sl=auto&tl={tl}&dt=t";
                using var content = new FormUrlEncodedContent(new[]
                {
                    new KeyValuePair<string, string>("q", text)
                });
                response = await _http.PostAsync(url, content, cancellationToken).ConfigureAwait(false);
            }

            using (response)
            {
                if (response.StatusCode == HttpStatusCode.TooManyRequests)
                {
                    lock (CooldownLock)
                    {
                        _rateLimitedUntilUtc = DateTime.UtcNow.AddMinutes(5);
                    }
                    AppLogger.Warn("Google Translate returned HTTP 429; enabling 5-minute cooldown.");
                    throw new TranslatorRateLimitException(LocalizationService.Get("Provider_Google_RateLimit"));
                }

                if (!response.IsSuccessStatusCode)
                {
                    throw new InvalidOperationException(LocalizationService.Format("Provider_Google_HttpError", (int)response.StatusCode, response.ReasonPhrase ?? string.Empty));
                }

                json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException(LocalizationService.Get("Provider_Google_Timeout"));
        }
        catch (HttpRequestException ex)
        {
            throw new InvalidOperationException(LocalizationService.Format("Provider_Google_NoAccess", ex.Message), ex);
        }

        (string TranslatedText, string DetectedLanguage) parsed;
        try
        {
            parsed = ParseGoogleResponse(json);
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException(LocalizationService.Get("Provider_InvalidResponse"), ex);
        }

        if (string.IsNullOrWhiteSpace(parsed.TranslatedText))
            throw new InvalidOperationException(LocalizationService.Get("Provider_InvalidResponse"));
        return parsed;
    }

    public static (string TranslatedText, string DetectedLanguage) ParseGoogleResponse(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return (string.Empty, string.Empty);

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() == 0)
            return (string.Empty, string.Empty);

        var sb = new StringBuilder();
        var sentences = root[0];
        if (sentences.ValueKind == JsonValueKind.Array)
        {
            foreach (var chunk in sentences.EnumerateArray())
            {
                if (chunk.ValueKind == JsonValueKind.Array && chunk.GetArrayLength() > 0 &&
                    chunk[0].ValueKind == JsonValueKind.String)
                {
                    sb.Append(chunk[0].GetString());
                }
            }
        }

        string detectedLang = string.Empty;
        if (root.GetArrayLength() > 2 && root[2].ValueKind == JsonValueKind.String)
        {
            detectedLang = root[2].GetString() ?? string.Empty;
        }

        return (sb.ToString().Trim(), detectedLang);
    }

    public static string[]? TrySplitBatch(string translatedCombined, int expectedCount)
    {
        if (expectedCount <= 0) return Array.Empty<string>();
        if (expectedCount == 1) return new[] { translatedCombined.Trim() };

        var parts = SeparatorSplitRegex().Split(translatedCombined);
        if (parts.Length == expectedCount)
        {
            for (int i = 0; i < parts.Length; i++)
                parts[i] = parts[i].Trim();
            return parts;
        }

        var softParts = SoftLineSeparatorSplitRegex().Split(translatedCombined);
        if (softParts.Length == expectedCount)
        {
            for (int i = 0; i < softParts.Length; i++)
                softParts[i] = softParts[i].Trim();
            return softParts;
        }

        return null;
    }

    [GeneratedRegex(@"\s*\[\s*\[\s*\[\s*7913\s*\]\s*\]\s*\]\s*")]
    private static partial Regex SeparatorSplitRegex();

    [GeneratedRegex(@"(?:\r?\n|^)\s*[\[\(\s]*7913[\]\)\s]*\s*(?:\r?\n|$)")]
    private static partial Regex SoftLineSeparatorSplitRegex();
}

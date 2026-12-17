using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using FokusShot.Core;

namespace FokusShot.Translation;

public sealed class MyMemoryTranslateProvider : ITranslatorProvider
{
    private const string BatchSeparator = "\n[[[7913]]]\n";
    private const int MaxBatchChars = 380;
    private const int MaxSingleRequestChars = 420;

    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(12)
    };

    private readonly HttpClient _http;

    public MyMemoryTranslateProvider() : this(Http) { }

    internal MyMemoryTranslateProvider(HttpClient http) => _http = http;

    public async Task<ProviderTranslationResult> TranslateBatchAsync(
        IReadOnlyList<string> texts,
        string targetLanguage,
        CancellationToken cancellationToken = default,
        string? sourceLanguageHint = null)
    {
        if (texts.Count == 0)
            return new ProviderTranslationResult(Array.Empty<string>(), string.Empty, "MyMemory");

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
                if (chunkIndices.Count > 0 && totalLen + extra + itemLen > MaxBatchChars)
                    break;

                chunkIndices.Add(index);
                totalLen += extra + itemLen;
                index++;

                if (itemLen > MaxBatchChars)
                    break;
            }

            if (chunkIndices.Count == 1)
            {
                int i = chunkIndices[0];
                string single = texts[i] ?? string.Empty;
                if (single.Length <= MaxSingleRequestChars)
                {
                    if (requestCount > 0)
                        await Task.Delay(250, cancellationToken).ConfigureAwait(false);
                    requestCount++;

                    var (tr, det, _) = await TranslateSingleAsync(single, targetLanguage, cancellationToken).ConfigureAwait(false);
                    results[i] = tr;
                    languages[i] = det;
                }
                else
                {
                    var subParts = SplitLongText(single, MaxSingleRequestChars);
                    var sb = new StringBuilder();
                    var partLanguages = new List<string>();
                    foreach (var part in subParts)
                    {
                        if (requestCount > 0)
                            await Task.Delay(250, cancellationToken).ConfigureAwait(false);
                        requestCount++;

                        var (tr, det, _) = await TranslateSingleAsync(part, targetLanguage, cancellationToken).ConfigureAwait(false);
                        if (sb.Length > 0 && tr.Length > 0)
                            sb.Append(' ');
                        sb.Append(tr);
                        partLanguages.Add(det);
                    }
                    results[i] = sb.ToString().Trim();
                    languages[i] = ProviderTranslationResult.CommonLanguage(partLanguages);
                }
            }
            else
            {
                if (requestCount > 0)
                    await Task.Delay(250, cancellationToken).ConfigureAwait(false);
                requestCount++;

                var combined = string.Join(BatchSeparator, chunkIndices.Select(i => texts[i] ?? string.Empty));
                var (translatedCombined, _, isSameLanguage) = await TranslateSingleAsync(combined, targetLanguage, cancellationToken).ConfigureAwait(false);

                var parts = isSameLanguage
                    ? null
                    : GoogleTranslateProvider.TrySplitBatch(translatedCombined, chunkIndices.Count);
                if (parts is not null)
                {
                    for (int k = 0; k < chunkIndices.Count; k++)
                        results[chunkIndices[k]] = parts[k];
                }
                else
                {
                    foreach (int i in chunkIndices)
                    {
                        await Task.Delay(250, cancellationToken).ConfigureAwait(false);
                        requestCount++;

                        var (tr, det, _) = await TranslateSingleAsync(texts[i] ?? string.Empty, targetLanguage, cancellationToken).ConfigureAwait(false);
                        results[i] = tr;
                        languages[i] = det;
                    }
                }
            }
        }

        return new ProviderTranslationResult(results, ProviderTranslationResult.CommonLanguage(languages), "MyMemory")
        {
            ItemLanguages = languages
        };
    }

    private async Task<(string TranslatedText, string DetectedLanguage, bool IsSameLanguage)> TranslateSingleAsync(
        string text,
        string targetLanguage,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(text))
            return (string.Empty, string.Empty, false);

        string mappedTarget = MapTargetLanguage(targetLanguage);
        string url = $"https://api.mymemory.translated.net/get?q={Uri.EscapeDataString(text)}&langpair={Uri.EscapeDataString($"autodetect|{mappedTarget}")}";

        cancellationToken.ThrowIfCancellationRequested();
        HttpStatusCode statusCode;
        bool isSuccessStatusCode;
        string? reasonPhrase;
        string json;
        try
        {
            using var response = await _http.GetAsync(url, cancellationToken).ConfigureAwait(false);
            statusCode = response.StatusCode;
            isSuccessStatusCode = response.IsSuccessStatusCode;
            reasonPhrase = response.ReasonPhrase;

            if (statusCode == HttpStatusCode.TooManyRequests)
                throw new TranslatorRateLimitException(LocalizationService.Get("Provider_MyMemory_RateLimit"));

            json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException(LocalizationService.Get("Provider_MyMemory_Timeout"));
        }
        catch (HttpRequestException ex)
        {
            throw new InvalidOperationException(LocalizationService.Format("Provider_MyMemory_NoAccess", ex.Message), ex);
        }

        if (!isSuccessStatusCode)
        {
            if (!string.IsNullOrWhiteSpace(json))
            {
                try
                {
                    var errParsed = ParseMyMemoryResponse(json);
                    if (statusCode == HttpStatusCode.Forbidden && errParsed.ResponseStatus == 403 &&
                        !errParsed.QuotaFinished && IsSameLanguageResponse(errParsed))
                        return (text, mappedTarget, true);
                }
                catch
                {
                    // Ignore non-JSON error body.
                }
            }
            throw new InvalidOperationException(LocalizationService.Format("Provider_MyMemory_HttpError", (int)statusCode, reasonPhrase ?? string.Empty));
        }

        (string TranslatedText, string DetectedLanguage, bool QuotaFinished, int ResponseStatus, string ResponseDetails) parsed;
        try
        {
            parsed = ParseMyMemoryResponse(json);
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException(LocalizationService.Get("Provider_InvalidResponse"), ex);
        }

        if (parsed.QuotaFinished || parsed.ResponseStatus == 429 ||
            parsed.TranslatedText.StartsWith("MYMEMORY WARNING:", StringComparison.OrdinalIgnoreCase))
            throw new TranslatorRateLimitException(LocalizationService.Get("Provider_MyMemory_QuotaExceeded"));

        if (parsed.ResponseStatus is 200 or 403 && IsSameLanguageResponse(parsed))
            return (text, mappedTarget, true);

        if (parsed.ResponseStatus != 200)
        {
            string details = string.IsNullOrWhiteSpace(parsed.ResponseDetails)
                ? LocalizationService.Get("Provider_MyMemory_UnknownError")
                : parsed.ResponseDetails;
            throw new InvalidOperationException(LocalizationService.Format("Provider_MyMemory_BadStatus", parsed.ResponseStatus, details));
        }

        if (string.IsNullOrWhiteSpace(parsed.TranslatedText) ||
            parsed.TranslatedText.StartsWith("QUERY LENGTH LIMIT EXCEEDED", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(LocalizationService.Get("Provider_InvalidResponse"));

        return (parsed.TranslatedText, parsed.DetectedLanguage, false);
    }

    public static bool IsSameLanguageResponse((string TranslatedText, string DetectedLanguage, bool QuotaFinished, int ResponseStatus, string ResponseDetails) parsed) =>
        parsed.ResponseDetails.Contains("PLEASE SELECT TWO DISTINCT LANGUAGES", StringComparison.OrdinalIgnoreCase) ||
        parsed.TranslatedText.Contains("PLEASE SELECT TWO DISTINCT LANGUAGES", StringComparison.OrdinalIgnoreCase);

    public static (string TranslatedText, string DetectedLanguage, bool QuotaFinished, int ResponseStatus, string ResponseDetails) ParseMyMemoryResponse(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return (string.Empty, string.Empty, false, 0, string.Empty);

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        string translated = string.Empty;
        string detected = string.Empty;
        if (root.TryGetProperty("responseData", out var data) && data.ValueKind == JsonValueKind.Object)
        {
            if (data.TryGetProperty("translatedText", out var trEl) && trEl.ValueKind == JsonValueKind.String)
                translated = trEl.GetString() ?? string.Empty;

            if (data.TryGetProperty("detectedLanguage", out var detEl) && detEl.ValueKind == JsonValueKind.String)
                detected = detEl.GetString() ?? string.Empty;
        }

        bool quotaFinished = root.TryGetProperty("quotaFinished", out var qfEl) &&
                             qfEl.ValueKind == JsonValueKind.True;

        int status = 0;
        if (root.TryGetProperty("responseStatus", out var stEl))
        {
            if (stEl.ValueKind == JsonValueKind.Number && stEl.TryGetInt32(out int numStatus))
                status = numStatus;
            else if (stEl.ValueKind == JsonValueKind.String && int.TryParse(stEl.GetString(), out int strStatus))
                status = strStatus;
        }

        string details = string.Empty;
        if (root.TryGetProperty("responseDetails", out var detMsgEl) && detMsgEl.ValueKind == JsonValueKind.String)
            details = detMsgEl.GetString() ?? string.Empty;

        translated = WebUtility.HtmlDecode(translated)
            .Replace('\u00A0', ' ')
            .Trim();

        return (translated, detected, quotaFinished, status, details);
    }

    public static List<string> SplitLongText(string text, int maxChunkLen = 400)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(text))
            return result;

        int pos = 0;
        int limit = Math.Max(40, maxChunkLen);
        while (pos < text.Length)
        {
            while (pos < text.Length && char.IsWhiteSpace(text[pos]))
                pos++;
            if (pos >= text.Length)
                break;

            if (text.Length - pos <= limit)
            {
                result.Add(text[pos..].Trim());
                break;
            }

            int end = pos + limit;
            int split = -1;

            // Prefer splitting after sentence punctuation
            for (int i = end - 1; i >= pos + limit / 2; i--)
            {
                if (text[i] is '.' or '!' or '?' or ';' or '\n')
                {
                    split = i + 1;
                    break;
                }
            }

            // Otherwise split at whitespace
            if (split < 0)
            {
                for (int i = end - 1; i > pos; i--)
                {
                    if (char.IsWhiteSpace(text[i]))
                    {
                        split = i;
                        break;
                    }
                }
            }

            if (split <= pos)
                split = end;

            string part = text[pos..split].Trim();
            if (!string.IsNullOrEmpty(part))
                result.Add(part);

            pos = split;
        }

        return result;
    }

    private static string MapTargetLanguage(string targetLanguage)
    {
        if (string.IsNullOrWhiteSpace(targetLanguage))
            return "ru";

        return targetLanguage.Trim();
    }
}

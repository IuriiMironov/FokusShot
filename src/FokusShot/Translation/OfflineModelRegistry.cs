using System.IO;
using System.Text;
using System.Text.Json;
using FokusShot.Core;

namespace FokusShot.Translation;

public sealed record OfflineModelPairInfo(
    string PairKey,
    string FromLang,
    string ToLang,
    string DisplayName,
    int EstimatedSizeMb);

public sealed record OfflineModelCandidate(
    string PairKey,
    string FromLang,
    string ToLang,
    string Architecture,
    string ReleaseStatus,
    string ModelPath,
    long ModelUncompressedSize,
    string ModelUncompressedHash,
    string ShortlistPath,
    string? VocabPath,
    string? SrcVocabPath,
    string? TrgVocabPath,
    long ShortlistUncompressedSize = 0,
    string ShortlistUncompressedHash = "",
    long VocabUncompressedSize = 0,
    string VocabUncompressedHash = "",
    long SrcVocabUncompressedSize = 0,
    string SrcVocabUncompressedHash = "",
    long TrgVocabUncompressedSize = 0,
    string TrgVocabUncompressedHash = "");

public sealed record OfflineRegistryData(
    string BaseUrl,
    IReadOnlyDictionary<string, OfflineModelCandidate> BestCandidates);

public static class OfflineModelCatalog
{
    public static readonly IReadOnlyList<OfflineModelPairInfo> CorePairs = new[]
    {
        new OfflineModelPairInfo("en-ru", "en", "ru", "English → Russian (EN → RU)", 45),
        new OfflineModelPairInfo("ru-en", "ru", "en", "Russian → English (RU → EN)", 35)
    };

    public static readonly IReadOnlyList<OfflineModelPairInfo> ExtraPairs = new[]
    {
        new OfflineModelPairInfo("de-en", "de", "en", "German → English (DE → EN)", 35),
        new OfflineModelPairInfo("en-de", "en", "de", "English → German (EN → DE)", 35),
        new OfflineModelPairInfo("fr-en", "fr", "en", "French → English (FR → EN)", 35),
        new OfflineModelPairInfo("en-fr", "en", "fr", "English → French (EN → FR)", 35),
        new OfflineModelPairInfo("es-en", "es", "en", "Spanish → English (ES → EN)", 35),
        new OfflineModelPairInfo("en-es", "en", "es", "English → Spanish (EN → ES)", 35),
        new OfflineModelPairInfo("it-en", "it", "en", "Italian → English (IT → EN)", 35),
        new OfflineModelPairInfo("en-it", "en", "it", "English → Italian (EN → IT)", 35),
        new OfflineModelPairInfo("pt-en", "pt", "en", "Portuguese → English (PT → EN)", 35),
        new OfflineModelPairInfo("en-pt", "en", "pt", "English → Portuguese (EN → PT)", 35),
        new OfflineModelPairInfo("pl-en", "pl", "en", "Polish → English (PL → EN)", 35),
        new OfflineModelPairInfo("en-pl", "en", "pl", "English → Polish (EN → PL)", 35),
        new OfflineModelPairInfo("uk-en", "uk", "en", "Ukrainian → English (UK → EN)", 35),
        new OfflineModelPairInfo("en-uk", "en", "uk", "English → Ukrainian (EN → UK)", 35),
        new OfflineModelPairInfo("tr-en", "tr", "en", "Turkish → English (TR → EN)", 35),
        new OfflineModelPairInfo("en-tr", "en", "tr", "English → Turkish (EN → TR)", 35),
        new OfflineModelPairInfo("zh-en", "zh", "en", "Chinese (Simp.) → English (ZH → EN)", 40),
        new OfflineModelPairInfo("en-zh", "en", "zh", "English → Chinese (Simp.) (EN → ZH)", 40),
        new OfflineModelPairInfo("ja-en", "ja", "en", "Japanese → English (JA → EN)", 40),
        new OfflineModelPairInfo("en-ja", "en", "ja", "English → Japanese (EN → JA)", 40),
        new OfflineModelPairInfo("ko-en", "ko", "en", "Korean → English (KO → EN)", 40),
        new OfflineModelPairInfo("en-ko", "en", "ko", "English → Korean (EN → KO)", 40)
    };

    private static readonly Dictionary<string, OfflineModelPairInfo> ByKey = CorePairs
        .Concat(ExtraPairs)
        .ToDictionary(p => p.PairKey, StringComparer.OrdinalIgnoreCase);

    public static string FormatPairShort(string pairKey)
    {
        var (from, to) = SplitPairKey(pairKey);
        if (string.IsNullOrEmpty(from) || string.IsNullOrEmpty(to))
            return pairKey.ToUpperInvariant();

        return $"{FormatLangBadge(from)} → {FormatLangBadge(to)}";
    }

    public static string GetDisplayName(string pairKey)
    {
        var (from, to) = SplitPairKey(pairKey);
        if (!string.IsNullOrEmpty(from) && !string.IsNullOrEmpty(to))
        {
            string fromName = GetModelLanguageDisplayName(from);
            string toName = GetModelLanguageDisplayName(to);
            return $"{fromName} → {toName} ({FormatLangBadge(from)} → {FormatLangBadge(to)})";
        }

        if (ByKey.TryGetValue(pairKey, out var info))
            return info.DisplayName;

        return FormatPairShort(pairKey);
    }

    private static string GetModelLanguageDisplayName(string modelCode) => modelCode switch
    {
        "en" => LocalizationService.Get("ModelLang_en"),
        "zh" => TranslationLanguages.GetDisplayName("zh-CN"),
        _ => TranslationLanguages.GetDisplayName(modelCode)
    };

    public static OfflineModelPairInfo? FindInfo(string pairKey) =>
        ByKey.TryGetValue(pairKey, out var info) ? info : null;

    public static (string FromLang, string ToLang) SplitPairKey(string pairKey)
    {
        if (string.IsNullOrWhiteSpace(pairKey))
            return (string.Empty, string.Empty);

        int idx = pairKey.IndexOf('-');
        if (idx <= 0 || idx >= pairKey.Length - 1)
            return (string.Empty, string.Empty);

        return (pairKey[..idx].Trim().ToLowerInvariant(), pairKey[(idx + 1)..].Trim().ToLowerInvariant());
    }

    private static string FormatLangBadge(string code) => code switch
    {
        "zh" => "ZH",
        "zh_hant" => "ZH-TW",
        _ => code.ToUpperInvariant()
    };
}

public static class OfflineModelRegistry
{
    public const string RegistryUrl =
        "https://storage.googleapis.com/moz-fx-translations-data--303e-prod-translations-data/db/models.json";

    public static bool IsAllowedBaseUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) ||
            !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) ||
            !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(uri.Host, "storage.googleapis.com", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string path = uri.AbsolutePath;
        if (path.Contains("..", StringComparison.Ordinal))
            return false;

        string trimmedPath = path.TrimEnd('/');
        return string.Equals(trimmedPath, "/moz-fx-translations-data--303e-prod-translations-data", StringComparison.OrdinalIgnoreCase) ||
               trimmedPath.StartsWith("/moz-fx-translations-data--303e-prod-translations-data/", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(trimmedPath, "/moz-fx-translations-data", StringComparison.OrdinalIgnoreCase) ||
               trimmedPath.StartsWith("/moz-fx-translations-data/", StringComparison.OrdinalIgnoreCase);
    }

    public static OfflineRegistryData ParseRegistryJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            throw new InvalidDataException(LocalizationService.Get("OfflineReg_Empty"));

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException(LocalizationService.Get("OfflineReg_InvalidJson"));

        string baseUrl = root.TryGetProperty("baseUrl", out var baseUrlEl) && baseUrlEl.ValueKind == JsonValueKind.String
            ? (baseUrlEl.GetString() ?? string.Empty).TrimEnd('/')
            : string.Empty;

        if (!IsAllowedBaseUrl(baseUrl))
        {
            throw new InvalidDataException(LocalizationService.Get("OfflineReg_NoBaseUrl"));
        }

        var bestCandidates = new Dictionary<string, OfflineModelCandidate>(StringComparer.OrdinalIgnoreCase);

        if (root.TryGetProperty("models", out var modelsEl) && modelsEl.ValueKind == JsonValueKind.Object)
        {
            foreach (var pairProp in modelsEl.EnumerateObject())
            {
                if (pairProp.Value.ValueKind != JsonValueKind.Array)
                    continue;

                string pairKey = pairProp.Name.Trim().ToLowerInvariant();
                var (fromLang, toLang) = OfflineModelCatalog.SplitPairKey(pairKey);
                if (string.IsNullOrEmpty(fromLang) || string.IsNullOrEmpty(toLang))
                    continue;

                OfflineModelCandidate? best = null;
                int bestScore = int.MinValue;

                foreach (var entry in pairProp.Value.EnumerateArray())
                {
                    if (!TryParseCandidate(pairKey, fromLang, toLang, entry, out var candidate))
                        continue;

                    int score = ScoreCandidate(candidate);
                    if (score > bestScore)
                    {
                        bestScore = score;
                        best = candidate;
                    }
                }

                if (best is not null)
                    bestCandidates[pairKey] = best;
            }
        }

        return new OfflineRegistryData(baseUrl, bestCandidates);
    }

    public static string BuildBergamotConfigYaml(
        string modelFileName,
        string shortlistFileName,
        string srcVocabFileName,
        string trgVocabFileName)
    {
        string gemmPrecision = modelFileName.Contains("alphas", StringComparison.OrdinalIgnoreCase)
            ? "int8shiftAlphaAll"
            : "int8shiftAll";

        var sb = new StringBuilder();
        sb.Append("relative-paths: true\n");
        sb.Append("models:\n");
        sb.Append("  - ").Append(modelFileName).Append('\n');
        sb.Append("vocabs:\n");
        sb.Append("  - ").Append(srcVocabFileName).Append('\n');
        sb.Append("  - ").Append(trgVocabFileName).Append('\n');
        sb.Append("shortlist:\n");
        sb.Append("  - ").Append(shortlistFileName).Append('\n');
        sb.Append("  - false\n");
        sb.Append("beam-size: 1\n");
        sb.Append("normalize: 1.0\n");
        sb.Append("word-penalty: 0\n");
        sb.Append("max-length-break: 128\n");
        sb.Append("mini-batch-words: 1024\n");
        sb.Append("workspace: 128\n");
        sb.Append("max-length-factor: 2.0\n");
        sb.Append("skip-cost: true\n");
        sb.Append("cpu-threads: 0\n");
        sb.Append("quiet: true\n");
        sb.Append("quiet-translation: true\n");
        sb.Append("gemm-precision: ").Append(gemmPrecision).Append('\n');
        return sb.ToString();
    }

    private static bool TryParseCandidate(
        string pairKey,
        string fromLang,
        string toLang,
        JsonElement entry,
        out OfflineModelCandidate candidate)
    {
        candidate = null!;
        if (entry.ValueKind != JsonValueKind.Object)
            return false;

        if (!entry.TryGetProperty("files", out var files) || files.ValueKind != JsonValueKind.Object)
            return false;

        if (!TryReadFileEntry(files, "model", out string modelPath, out long modelSize, out string modelHash))
            return false;

        if (!TryReadFileEntry(files, "lexicalShortlist", out string shortlistPath, out long shortlistSize, out string shortlistHash))
            return false;

        TryReadFileEntry(files, "vocab", out string? vocabPath, out long vocabSize, out string vocabHash);
        TryReadFileEntry(files, "srcVocab", out string? srcVocabPath, out long srcVocabSize, out string srcVocabHash);
        TryReadFileEntry(files, "trgVocab", out string? trgVocabPath, out long trgVocabSize, out string trgVocabHash);

        bool hasSingleVocab = !string.IsNullOrWhiteSpace(vocabPath);
        bool hasSplitVocab = !string.IsNullOrWhiteSpace(srcVocabPath) && !string.IsNullOrWhiteSpace(trgVocabPath);
        if (!hasSingleVocab && !hasSplitVocab)
            return false;

        string arch = entry.TryGetProperty("architecture", out var archEl) && archEl.ValueKind == JsonValueKind.String
            ? archEl.GetString() ?? string.Empty
            : string.Empty;

        string status = entry.TryGetProperty("releaseStatus", out var statusEl) && statusEl.ValueKind == JsonValueKind.String
            ? statusEl.GetString() ?? string.Empty
            : string.Empty;

        candidate = new OfflineModelCandidate(
            pairKey,
            fromLang,
            toLang,
            arch,
            status,
            modelPath,
            modelSize,
            modelHash,
            shortlistPath,
            hasSingleVocab ? vocabPath : null,
            hasSplitVocab ? srcVocabPath : null,
            hasSplitVocab ? trgVocabPath : null,
            shortlistSize,
            shortlistHash,
            hasSingleVocab ? vocabSize : 0,
            hasSingleVocab ? vocabHash : string.Empty,
            hasSplitVocab ? srcVocabSize : 0,
            hasSplitVocab ? srcVocabHash : string.Empty,
            hasSplitVocab ? trgVocabSize : 0,
            hasSplitVocab ? trgVocabHash : string.Empty);
        return true;
    }

    private static bool TryReadFileEntry(
        JsonElement files,
        string propertyName,
        out string path,
        out long uncompressedSize,
        out string uncompressedHash)
    {
        path = string.Empty;
        uncompressedSize = 0;
        uncompressedHash = string.Empty;

        if (!files.TryGetProperty(propertyName, out var fileObj) || fileObj.ValueKind != JsonValueKind.Object)
            return false;

        if (!fileObj.TryGetProperty("path", out var pathEl) || pathEl.ValueKind != JsonValueKind.String)
            return false;

        string? rawPath = pathEl.GetString();
        if (string.IsNullOrWhiteSpace(rawPath) ||
            rawPath.Contains("..", StringComparison.Ordinal) ||
            rawPath.Contains('\\', StringComparison.Ordinal) ||
            rawPath.IndexOfAny(new[] { '?', '#', ':', '[', ']', '{', '}', '&', '*', '!', '\'', '"', ',', '|', '>', '%', '@', '`' }) >= 0 ||
            rawPath.Any(ch => char.IsControl(ch) || char.IsWhiteSpace(ch)))
        {
            return false;
        }

        string fileName = Path.GetFileName(rawPath);
        if (string.IsNullOrWhiteSpace(fileName) ||
            fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            return false;
        }

        string decompressedName = fileName.EndsWith(".gz", StringComparison.OrdinalIgnoreCase)
            ? fileName[..^3]
            : fileName;
        if (string.IsNullOrWhiteSpace(decompressedName) ||
            decompressedName is "." or ".." ||
            string.Equals(decompressedName, "config.yml", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(decompressedName, "manifest.json", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        path = rawPath.TrimStart('/');

        if (fileObj.TryGetProperty("uncompressedSize", out var sizeEl) && sizeEl.ValueKind == JsonValueKind.Number)
            sizeEl.TryGetInt64(out uncompressedSize);

        if (fileObj.TryGetProperty("uncompressedHash", out var hashEl) && hashEl.ValueKind == JsonValueKind.String)
            uncompressedHash = (hashEl.GetString() ?? string.Empty).Trim();

        // Downloads are verified fail-closed against this hash, so an entry without it
        // could never be installed. Reject it here instead of listing an unusable model.
        if (string.IsNullOrWhiteSpace(uncompressedHash))
        {
            path = string.Empty;
            uncompressedSize = 0;
            uncompressedHash = string.Empty;
            return false;
        }

        return true;
    }

    private static int ScoreCandidate(OfflineModelCandidate candidate)
    {
        int statusScore = candidate.ReleaseStatus switch
        {
            "Release Desktop" => 400,
            "Release" => 300,
            _ when candidate.ReleaseStatus.StartsWith("Release", StringComparison.OrdinalIgnoreCase) => 200,
            _ => 100
        };

        int archScore = candidate.Architecture switch
        {
            "base" => 30,
            "base-memory" => 20,
            "tiny" => 10,
            _ => 0
        };

        return statusScore + archScore;
    }
}

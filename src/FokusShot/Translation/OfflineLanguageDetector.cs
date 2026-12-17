namespace FokusShot.Translation;

public abstract record OfflineTranslationRoute
{
    public sealed record SameLanguage : OfflineTranslationRoute;
    public sealed record Direct(string PairKey) : OfflineTranslationRoute;
    public sealed record Pivot(string FirstPairKey, string SecondPairKey) : OfflineTranslationRoute;
    public sealed record MissingModels(IReadOnlyList<string> RequiredPairs) : OfflineTranslationRoute;
}

public static class OfflineLanguageDetector
{
    private static readonly HashSet<char> UkrainianLetters = new()
    {
        'і', 'І', 'ї', 'Ї', 'є', 'Є', 'ґ', 'Ґ'
    };

    private static readonly HashSet<char> KazakhLetters = new()
    {
        'ә', 'Ә', 'ғ', 'Ғ', 'қ', 'Қ', 'ң', 'Ң', 'ө', 'Ө', 'ұ', 'Ұ', 'ү', 'Ү', 'һ', 'Һ'
    };

    private static readonly HashSet<string> LatinScriptLanguages = new(StringComparer.OrdinalIgnoreCase)
    {
        "en", "de", "fr", "es", "it", "pt", "pl", "tr", "nl", "sv", "da", "nb", "no", "fi",
        "cs", "sk", "sl", "hr", "bs", "ro", "hu", "et", "lv", "lt", "ca", "gl", "eu", "id", "ms", "vi", "tl", "af", "sq", "az"
    };

    public static string NormalizeToModelCode(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
            return string.Empty;

        string trimmed = code.Trim().ToLowerInvariant().Replace('_', '-');
        if (trimmed is "auto" or "cyrillic" or "latin" or "cjk")
            return "auto";

        if (trimmed is "korean")
            return "ko";

        if (trimmed is "zh-tw" or "zh-hk" or "zh-hant" or "zh-mo")
            return "zh_hant";

        if (trimmed == "zh" || trimmed.StartsWith("zh-", StringComparison.Ordinal))
            return "zh";

        int dash = trimmed.IndexOf('-');
        return dash > 0 ? trimmed[..dash] : trimmed;
    }

    public static string DetectSourceLanguage(string text, string? explicitOcrLanguageHint, string? targetLanguageCode = null)
    {
        string normalizedHint = NormalizeToModelCode(explicitOcrLanguageHint);
        if (string.Equals(normalizedHint, "auto", StringComparison.Ordinal))
            normalizedHint = string.Empty;

        if (string.IsNullOrWhiteSpace(text))
            return string.IsNullOrEmpty(normalizedHint) ? "en" : normalizedHint;

        int totalLetters = 0;
        int cyrillicLetters = 0;
        int latinLetters = 0;
        int kanaCount = 0;
        int hangulCount = 0;
        int cjkCount = 0;
        bool hasUkrainian = false;
        bool hasKazakh = false;

        foreach (char ch in text)
        {
            if (!char.IsLetter(ch))
                continue;

            totalLetters++;

            if (UkrainianLetters.Contains(ch))
            {
                hasUkrainian = true;
                cyrillicLetters++;
            }
            else if (KazakhLetters.Contains(ch))
            {
                hasKazakh = true;
                cyrillicLetters++;
            }
            else if (ch is >= '\u0400' and <= '\u04FF')
            {
                cyrillicLetters++;
            }
            else if ((ch >= 'A' && ch <= 'Z') || (ch >= 'a' && ch <= 'z') || (ch >= '\u00C0' && ch <= '\u024F'))
            {
                latinLetters++;
            }
            else if ((ch >= '\u3040' && ch <= '\u309F') || (ch >= '\u30A0' && ch <= '\u30FF'))
            {
                kanaCount++;
            }
            else if ((ch >= '\uAC00' && ch <= '\uD7AF') || (ch >= '\u1100' && ch <= '\u11FF') || (ch >= '\u3130' && ch <= '\u318F'))
            {
                hangulCount++;
            }
            else if ((ch >= '\u4E00' && ch <= '\u9FFF') || (ch >= '\u3400' && ch <= '\u4DBF'))
            {
                cjkCount++;
            }
        }

        if (totalLetters == 0)
            return string.IsNullOrEmpty(normalizedHint) ? "en" : normalizedHint;

        if (kanaCount > 0)
            return "ja";

        if (hangulCount > 0)
            return "ko";

        if (cjkCount > 0 && cjkCount >= latinLetters && cjkCount >= cyrillicLetters)
            return normalizedHint == "zh_hant" ? "zh_hant" : "zh";

        if (hasKazakh)
            return "kk";

        if (hasUkrainian)
            return "uk";

        if ((double)cyrillicLetters / totalLetters >= 0.45)
        {
            if (normalizedHint is "uk" or "bg" or "sr" or "be" or "ru" or "kk")
                return normalizedHint;
            return "ru";
        }

        if (latinLetters > 0)
        {
            if (!string.IsNullOrEmpty(normalizedHint) && LatinScriptLanguages.Contains(normalizedHint))
                return normalizedHint;

            // If target is already Latin (not "en") and OCR hint wasn't set, default Latin input is English.
            return "en";
        }

        return string.IsNullOrEmpty(normalizedHint) ? "en" : normalizedHint;
    }

    public static OfflineTranslationRoute ResolveRoute(
        string sourceCode,
        string targetCode,
        IReadOnlySet<string> installedPairs)
    {
        string src = NormalizeToModelCode(sourceCode);
        string trg = NormalizeToModelCode(targetCode);

        if (string.IsNullOrEmpty(src) || string.IsNullOrEmpty(trg) || string.Equals(src, trg, StringComparison.OrdinalIgnoreCase))
            return new OfflineTranslationRoute.SameLanguage();

        string directPair = $"{src}-{trg}";
        if (installedPairs.Contains(directPair))
            return new OfflineTranslationRoute.Direct(directPair);

        if (!string.Equals(src, "en", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(trg, "en", StringComparison.OrdinalIgnoreCase))
        {
            string firstPair = $"{src}-en";
            string secondPair = $"en-{trg}";

            bool hasFirst = installedPairs.Contains(firstPair);
            bool hasSecond = installedPairs.Contains(secondPair);

            if (hasFirst && hasSecond)
                return new OfflineTranslationRoute.Pivot(firstPair, secondPair);

            var missing = new List<string>(2);
            if (!hasFirst) missing.Add(firstPair);
            if (!hasSecond) missing.Add(secondPair);
            return new OfflineTranslationRoute.MissingModels(missing);
        }

        return new OfflineTranslationRoute.MissingModels(new[] { directPair });
    }
}

using System.Text;

namespace FokusShot.Translation;

public enum TranslationSkipReason
{
    None,
    NoLetters,
    AlreadyTargetLanguage
}

public static class TranslationFilter
{
    private static readonly HashSet<char> NonRussianCyrillicLetters = new()
    {
        'і', 'І', 'ї', 'Ї', 'є', 'Є', 'ґ', 'Ґ',
        'ә', 'Ә', 'ғ', 'Ғ', 'қ', 'Қ', 'ң', 'Ң',
        'ө', 'Ө', 'ұ', 'Ұ', 'ү', 'Ү', 'һ', 'Һ'
    };

    public static bool ShouldSkipTranslationBeforeRequest(string text, string targetLanguageCode) =>
        GetSkipReason(text, targetLanguageCode) != TranslationSkipReason.None;

    public static TranslationSkipReason GetSkipReason(string text, string targetLanguageCode)
    {
        if (string.IsNullOrWhiteSpace(text))
            return TranslationSkipReason.NoLetters;

        if (!text.EnumerateRunes().Any(Rune.IsLetter))
            return TranslationSkipReason.NoLetters;

        string baseTarget = NormalizeBaseLanguage(targetLanguageCode);
        bool isTarget = baseTarget switch
        {
            "ru" => ShouldSkipAsRussian(text),
            // Han alone is ambiguous between Chinese and Japanese. Let the provider decide.
            "zh" => false,
            "ja" => text.Any(IsKana) && !text.Any(IsKoreanChar) && IsPredominantlyScript(text, IsJapaneseChar),
            "ko" => text.Any(IsKoreanChar) && !text.Any(IsKana) && !text.Any(IsCjkIdeograph) &&
                    IsPredominantlyScript(text, IsKoreanChar),
            _ => false
        };

        return isTarget ? TranslationSkipReason.AlreadyTargetLanguage : TranslationSkipReason.None;
    }

    private static bool ShouldSkipAsRussian(string text)
    {
        int totalLetters = 0;
        int russianLetters = 0;

        foreach (Rune rune in text.EnumerateRunes())
        {
            if (!Rune.IsLetter(rune))
                continue;

            if (rune.IsBmp)
            {
                char ch = (char)rune.Value;
                if (NonRussianCyrillicLetters.Contains(ch))
                    return false;

                totalLetters++;
                if (IsRussianLetter(ch))
                    russianLetters++;
            }
            else
            {
                totalLetters++;
            }
        }

        if (totalLetters == 0)
            return false;

        double russianRatio = (double)russianLetters / totalLetters;
        if (russianRatio >= 0.80)
            return true;

        if (russianRatio < 0.50)
            return false;

        // Between 50% and 80% Russian letters: skip only if all non-Russian tokens look like technical identifiers/acronyms/files
        return AllNonRussianTokensLookTechnical(text);
    }

    private static bool AllNonRussianTokensLookTechnical(string text)
    {
        var tokens = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        foreach (string raw in tokens)
        {
            string token = raw.Trim('(', ')', '[', ']', '{', '}', ',', ';', ':', '"', '\'', '«', '»', '!', '?', '.');
            if (string.IsNullOrEmpty(token))
                continue;

            bool hasNonRussianLetter = false;
            bool hasDotOrUnderscoreOrDigit = false;
            int upperCount = 0;
            int lowerCount = 0;
            int camelTransitions = 0;

            for (int i = 0; i < token.Length; i++)
            {
                char ch = token[i];
                if (ch is '.' or '_' or '/' or '\\' or '-' || char.IsDigit(ch))
                    hasDotOrUnderscoreOrDigit = true;

                if (char.IsLetter(ch) && !IsRussianLetter(ch))
                {
                    hasNonRussianLetter = true;
                    if (char.IsUpper(ch)) upperCount++;
                    else if (char.IsLower(ch)) lowerCount++;

                    if (i > 0 && char.IsLower(token[i - 1]) && char.IsUpper(ch))
                        camelTransitions++;
                }
            }

            if (!hasNonRussianLetter)
                continue;

            bool isAcronym = upperCount >= 2 && lowerCount == 0;
            bool isCamelCase = camelTransitions >= 1;
            if (!hasDotOrUnderscoreOrDigit && !isAcronym && !isCamelCase)
                return false;
        }

        return true;
    }

    public static bool IsEffectivelyUnchanged(string sourceText, string translatedText)
    {
        string normSrc = NormalizeSpaces(sourceText);
        string normDst = NormalizeSpaces(translatedText);
        if (string.IsNullOrEmpty(normDst))
            return true;

        return string.Equals(normSrc, normDst, StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsSameLanguage(string? detectedCode, string? targetCode)
    {
        string a = NormalizeBaseLanguage(detectedCode);
        string b = NormalizeBaseLanguage(targetCode);
        if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b))
            return false;

        return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeBaseLanguage(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
            return string.Empty;

        string trimmed = code.Trim();
        int dash = trimmed.IndexOfAny(new[] { '-', '_' });
        return (dash > 0 ? trimmed[..dash] : trimmed).ToLowerInvariant();
    }

    private static bool IsPredominantlyScript(
        string text,
        Func<char, bool> isTargetLetter,
        HashSet<char>? forbidLetters = null)
    {
        int totalLetters = 0;
        int targetLetters = 0;
        int currentNonTargetRun = 0;
        int maxNonTargetRun = 0;

        foreach (Rune rune in text.EnumerateRunes())
        {
            if (!Rune.IsLetter(rune))
            {
                currentNonTargetRun = 0;
                continue;
            }

            bool isTarget = false;
            if (rune.IsBmp)
            {
                char ch = (char)rune.Value;
                if (forbidLetters is not null && forbidLetters.Contains(ch))
                    return false;

                isTarget = isTargetLetter(ch);
            }

            totalLetters++;
            if (isTarget)
            {
                targetLetters++;
                currentNonTargetRun = 0;
            }
            else
            {
                currentNonTargetRun++;
                if (currentNonTargetRun > maxNonTargetRun)
                    maxNonTargetRun = currentNonTargetRun;
            }
        }

        if (totalLetters == 0)
            return false;

        if (maxNonTargetRun >= 2)
            return false;

        return (double)targetLetters / totalLetters >= 0.80;
    }

    private static bool IsRussianLetter(char ch) =>
        (ch >= 'А' && ch <= 'Я') ||
        (ch >= 'а' && ch <= 'я') ||
        ch == 'Ё' || ch == 'ё';

    private static bool IsCjkIdeograph(char ch) =>
        (ch >= '\u4E00' && ch <= '\u9FFF') ||
        (ch >= '\u3400' && ch <= '\u4DBF');

    private static bool IsKana(char ch) =>
        ch is >= '\u3041' and <= '\u3096' or >= '\u30A1' and <= '\u30FA' or >= '\uFF66' and <= '\uFF9D';

    private static bool IsJapaneseChar(char ch) => IsKana(ch) || ch == '\u30FC' || IsCjkIdeograph(ch);

    private static bool IsKoreanChar(char ch) =>
        (ch >= '\uAC00' && ch <= '\uD7AF') ||
        (ch >= '\u1100' && ch <= '\u11FF') ||
        (ch >= '\u3130' && ch <= '\u318F');

    private static string NormalizeSpaces(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return string.Empty;

        var sb = new StringBuilder(value.Length);
        bool prevSpace = true;
        foreach (char ch in value.Trim())
        {
            if (char.IsWhiteSpace(ch))
            {
                if (!prevSpace)
                {
                    sb.Append(' ');
                    prevSpace = true;
                }
            }
            else
            {
                sb.Append(ch);
                prevSpace = false;
            }
        }
        return sb.ToString();
    }
}

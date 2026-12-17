using System.Windows;
using FokusShot.Core;

namespace FokusShot.Translation;

public sealed record TranslateLanguageOption(string Code, string DisplayName);

public sealed record OcrLanguageOption(string Tag, string DisplayName);

public sealed record OcrLineBox(string Text, Rect BoundsPx);

public sealed class TextBlockRegion
{
    public string SourceText { get; set; } = string.Empty;
    public string TranslatedText { get; set; } = string.Empty;
    public bool SkipOverlay { get; set; }
    public Rect BoundsPx { get; set; }
    public Rect RenderedBoundsPx { get; set; } = Rect.Empty;
    public double AverageLineHeightPx { get; set; }
    public List<OcrLineBox> Lines { get; set; } = new();

    internal void ApplyTranslation(string translation)
    {
        TranslatedText = translation;
        SkipOverlay = TranslationFilter.IsEffectivelyUnchanged(SourceText, translation);
    }
}

public sealed record OcrOutput(
    IReadOnlyList<OcrLineBox> Lines,
    string UsedLanguageTag,
    string UsedLanguageName);

public sealed record ProviderTranslationResult(
    IReadOnlyList<string> TranslatedTexts,
    string DetectedSourceLanguage,
    string ProviderName = "")
{
    // A language detected for a combined request cannot be attributed to every block.
    public IReadOnlyList<string>? ItemLanguages { get; init; }

    internal static string CommonLanguage(IEnumerable<string> languages)
    {
        string? common = null;
        foreach (string language in languages)
        {
            if (string.IsNullOrWhiteSpace(language) ||
                (common is not null && !TranslationFilter.IsSameLanguage(common, language)))
                return string.Empty;

            common ??= language;
        }
        return common ?? string.Empty;
    }

    internal static void ValidateTranslations(IReadOnlyList<string>? translations, int expected)
    {
        if (translations is null || translations.Count != expected || translations.Any(string.IsNullOrWhiteSpace))
            throw new InvalidOperationException(LocalizationService.Get("Provider_InvalidResponse"));
    }
}

public static class TranslationLanguages
{
    private static readonly (string Code, string Key)[] LanguageEntries =
    {
        ("ru", "Lang_ru"),
        ("en", "Lang_en"),
        ("de", "Lang_de"),
        ("fr", "Lang_fr"),
        ("es", "Lang_es"),
        ("it", "Lang_it"),
        ("pt", "Lang_pt"),
        ("pl", "Lang_pl"),
        ("uk", "Lang_uk"),
        ("kk", "Lang_kk"),
        ("tr", "Lang_tr"),
        ("zh-CN", "Lang_zhCN"),
        ("ja", "Lang_ja"),
        ("ko", "Lang_ko")
    };

    public static IReadOnlyList<TranslateLanguageOption> TargetLanguages =>
        LanguageEntries
            .Select(e => new TranslateLanguageOption(e.Code, LocalizationService.Get(e.Key)))
            .ToArray();

    public static string GetDisplayName(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
            return LocalizationService.Get("Lang_Unknown");

        foreach (var (langCode, key) in LanguageEntries)
        {
            if (string.Equals(langCode, code, StringComparison.OrdinalIgnoreCase))
                return LocalizationService.Get(key);
        }

        return code.ToUpperInvariant();
    }
}

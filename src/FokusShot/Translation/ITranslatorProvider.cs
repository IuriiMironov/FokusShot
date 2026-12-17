namespace FokusShot.Translation;

public interface ITranslatorProvider
{
    Task<ProviderTranslationResult> TranslateBatchAsync(
        IReadOnlyList<string> texts,
        string targetLanguage,
        CancellationToken cancellationToken = default,
        string? sourceLanguageHint = null);
}

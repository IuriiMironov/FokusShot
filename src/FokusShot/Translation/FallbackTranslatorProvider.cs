using System.Collections.Concurrent;
using FokusShot.Core;

namespace FokusShot.Translation;

public sealed class FallbackTranslatorProvider : ITranslatorProvider
{
    private const int MaxCacheEntries = 500;

    private static readonly ConcurrentDictionary<(string Text, string TargetLang, string Scope), (string Translated, string Detected)> SharedCache = new();

    private readonly IReadOnlyList<ITranslatorProvider> _providers;
    private readonly string _cacheScope;
    private readonly ConcurrentDictionary<(string Text, string TargetLang, string Scope), (string Translated, string Detected)> _cache;

    public FallbackTranslatorProvider()
        : this(enableFallback: true)
    {
    }

    public FallbackTranslatorProvider(bool enableFallback)
        : this(
            enableFallback
                ? new ITranslatorProvider[] { new GoogleTranslateProvider(), new MyMemoryTranslateProvider() }
                : new ITranslatorProvider[] { new GoogleTranslateProvider() },
            cacheScope: enableFallback ? "online_fb" : "online_only",
            SharedCache)
    {
    }

    public FallbackTranslatorProvider(
        ITranslatorProvider primary,
        ITranslatorProvider? fallback,
        ConcurrentDictionary<(string Text, string TargetLang, string Scope), (string Translated, string Detected)>? customCache = null)
        : this(
            fallback is null ? new[] { primary } : new[] { primary, fallback },
            cacheScope: "custom",
            customCache)
    {
    }

    public FallbackTranslatorProvider(
        IReadOnlyList<ITranslatorProvider> providers,
        string cacheScope = "default",
        ConcurrentDictionary<(string Text, string TargetLang, string Scope), (string Translated, string Detected)>? customCache = null)
    {
        if (providers.Count == 0)
            throw new ArgumentException("At least one translator provider is required.", nameof(providers));

        _providers = providers;
        _cacheScope = string.IsNullOrWhiteSpace(cacheScope) ? "default" : cacheScope;
        _cache = customCache ?? new ConcurrentDictionary<(string Text, string TargetLang, string Scope), (string Translated, string Detected)>();
    }

    public IReadOnlyList<ITranslatorProvider> Providers => _providers;

    public static void ClearSharedCache() => SharedCache.Clear();

    public static FallbackTranslatorProvider CreateFromSettings(
        AppSettings settings,
        OfflineModelManager? modelManager = null)
    {
        var manager = modelManager ?? OfflineModelManager.Shared;
        var primaryKind = settings.PrimaryTranslator is TranslatorProviderKind.Google or TranslatorProviderKind.Offline
            ? settings.PrimaryTranslator
            : TranslatorProviderKind.Google;

        var list = new List<ITranslatorProvider>(2)
        {
            CreateSingleProvider(primaryKind, manager)
        };

        var fallbackKind = settings.FallbackTranslator;
        if (fallbackKind != TranslatorProviderKind.None &&
            fallbackKind != primaryKind &&
            Enum.IsDefined(fallbackKind))
        {
            list.Add(CreateSingleProvider(fallbackKind, manager));
        }

        string scope = $"{primaryKind}_{fallbackKind}";
        return new FallbackTranslatorProvider(list, scope, SharedCache);
    }

    public const string CacheProviderKey = "Cache";

    private static ITranslatorProvider CreateSingleProvider(TranslatorProviderKind kind, OfflineModelManager manager) =>
        kind switch
        {
            TranslatorProviderKind.Offline => new OfflineTranslatorProvider(manager),
            TranslatorProviderKind.MyMemory => new MyMemoryTranslateProvider(),
            _ => new GoogleTranslateProvider()
        };

    public async Task<ProviderTranslationResult> TranslateBatchAsync(
        IReadOnlyList<string> texts,
        string targetLanguage,
        CancellationToken cancellationToken = default,
        string? sourceLanguageHint = null)
    {
        if (texts.Count == 0)
            return new ProviderTranslationResult(Array.Empty<string>(), string.Empty, CacheProviderKey);

        string normalizedLang = string.IsNullOrWhiteSpace(targetLanguage) ? "ru" : targetLanguage.Trim().ToLowerInvariant();
        string hintScope = string.IsNullOrWhiteSpace(sourceLanguageHint) ? string.Empty : sourceLanguageHint.Trim().ToLowerInvariant();
        string fullScope = string.IsNullOrEmpty(hintScope) ? _cacheScope : $"{_cacheScope}|{hintScope}";

        var results = new string[texts.Count];
        var uncachedIndices = new List<int>();
        var uncachedTexts = new List<string>();
        var languages = new string[texts.Count];
        Array.Fill(languages, string.Empty);
        var detected = new List<string>();

        for (int i = 0; i < texts.Count; i++)
        {
            string source = texts[i] ?? string.Empty;
            if (string.IsNullOrWhiteSpace(source))
            {
                results[i] = string.Empty;
                continue;
            }

            if (_cache.TryGetValue((source, normalizedLang, fullScope), out var cached) &&
                !string.IsNullOrWhiteSpace(cached.Translated))
            {
                results[i] = cached.Translated;
                languages[i] = cached.Detected;
                detected.Add(cached.Detected);
            }
            else
            {
                uncachedIndices.Add(i);
                uncachedTexts.Add(source);
            }
        }

        if (uncachedTexts.Count == 0)
            return new ProviderTranslationResult(results, ProviderTranslationResult.CommonLanguage(detected), CacheProviderKey)
            {
                ItemLanguages = languages
            };

        ProviderTranslationResult? batchResult = null;
        var errors = new List<Exception>();

        for (int p = 0; p < _providers.Count; p++)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var candidate = await _providers[p]
                    .TranslateBatchAsync(uncachedTexts, targetLanguage, cancellationToken, sourceLanguageHint)
                    .ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                ProviderTranslationResult.ValidateTranslations(candidate?.TranslatedTexts, uncachedTexts.Count);
                if (candidate!.ItemLanguages is { } items && items.Count != uncachedTexts.Count)
                    throw new InvalidOperationException(LocalizationService.Get("Provider_InvalidResponse"));
                batchResult = candidate;
                break;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                errors.Add(ex);
                if (p < _providers.Count - 1)
                {
                    AppLogger.Warn($"Translator provider #{p + 1} failed, trying next provider: {ex.Message}");
                }
            }
        }

        if (batchResult is null)
        {
            if (errors.Count == 1)
                throw errors[0];

            string combinedMessage = string.Join(LocalizationService.Get("Provider_FallbackSeparator"), errors.Select(e => e.Message).Distinct());
            throw new InvalidOperationException(combinedMessage, errors[^1]);
        }

        if (batchResult.ItemLanguages is { } itemLanguages)
            detected.AddRange(itemLanguages);
        else
            detected.Add(batchResult.DetectedSourceLanguage);

        if (_cache.Count > MaxCacheEntries)
            _cache.Clear();

        for (int k = 0; k < uncachedIndices.Count; k++)
        {
            int targetIdx = uncachedIndices[k];
            string src = uncachedTexts[k];
            string translated = batchResult.TranslatedTexts[k];
            string language = batchResult.ItemLanguages?[k]
                ?? (uncachedTexts.Count == 1 ? batchResult.DetectedSourceLanguage : string.Empty);

            results[targetIdx] = translated;
            languages[targetIdx] = language;
            _cache[(src, normalizedLang, fullScope)] = (translated, language);
        }

        return new ProviderTranslationResult(results, ProviderTranslationResult.CommonLanguage(detected), batchResult.ProviderName)
        {
            ItemLanguages = languages
        };
    }
}

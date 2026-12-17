using System.Collections.Concurrent;
using System.IO;
using System.Runtime.CompilerServices;
using BergamotTranslatorSharp;
using FokusShot.Core;

namespace FokusShot.Translation;

public sealed class OfflineModelMissingException : InvalidOperationException
{
    public IReadOnlyList<string> MissingPairs { get; }

    public OfflineModelMissingException(string message, IReadOnlyList<string> missingPairs)
        : base(message)
    {
        MissingPairs = missingPairs;
    }
}

public sealed class OfflineTranslatorProvider : ITranslatorProvider
{
    public const string ProviderDisplayName = "Offline";

    internal sealed class CachedEngine : IDisposable
    {
        private readonly IDisposable _service;
        private readonly Func<IReadOnlyList<string>, string[]> _translateFunc;
        private readonly SemaphoreSlim _translateGate = new(1, 1);
        private readonly object _stateLock = new();
        private int _activeUsers;
        private bool _disposeRequested;
        private bool _serviceDisposed;

        public CachedEngine(BlockingService service)
            : this(service, inputs => service.Translate(inputs).ToArray())
        {
        }

        internal CachedEngine(IDisposable service, Func<IReadOnlyList<string>, string[]> translateFunc)
        {
            _service = service;
            _translateFunc = translateFunc;
        }

        public bool TryAcquire()
        {
            lock (_stateLock)
            {
                if (_disposeRequested || _serviceDisposed)
                    return false;

                _activeUsers++;
                return true;
            }
        }

        public void Release()
        {
            bool disposeNow = false;
            lock (_stateLock)
            {
                if (_activeUsers > 0)
                    _activeUsers--;

                if (_activeUsers == 0 && _disposeRequested && !_serviceDisposed)
                {
                    _serviceDisposed = true;
                    disposeNow = true;
                }
            }

            if (disposeNow)
                DisposeServiceSafely();
        }

        public async Task<string[]> TranslateAsync(IReadOnlyList<string> inputs, CancellationToken cancellationToken)
        {
            await _translateGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                return await Task.Run(() =>
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    return _translateFunc(inputs);
                }, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _translateGate.Release();
            }
        }

        public void Dispose()
        {
            bool disposeNow = false;
            lock (_stateLock)
            {
                _disposeRequested = true;
                if (_activeUsers == 0 && !_serviceDisposed)
                {
                    _serviceDisposed = true;
                    disposeNow = true;
                }
            }

            if (disposeNow)
                DisposeServiceSafely();
        }

        private void DisposeServiceSafely()
        {
            try
            {
                _service.Dispose();
            }
            catch
            {
                // Ignore native dispose errors during shutdown/unload.
            }

            try
            {
                _translateGate.Dispose();
            }
            catch
            {
                // Ignore semaphore dispose errors during shutdown/unload.
            }
        }
    }

    private sealed record CachedEngineEntry(string PairKey, string ConfigPath, CachedEngine Engine);

    private static readonly ConcurrentDictionary<string, CachedEngineEntry> SharedEngines = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object SharedLoadLock = new();
    private static readonly ConditionalWeakTable<OfflineModelManager, object> SubscribedManagers = new();

    private readonly OfflineModelManager _modelManager;

    public OfflineTranslatorProvider()
        : this(OfflineModelManager.Shared)
    {
    }

    public OfflineTranslatorProvider(OfflineModelManager modelManager)
    {
        _modelManager = modelManager;
        EnsureSubscribed(modelManager);
    }

    private static void EnsureSubscribed(OfflineModelManager manager)
    {
        lock (SharedLoadLock)
        {
            if (!SubscribedManagers.TryGetValue(manager, out _))
            {
                manager.BeforeModelDelete += UnloadEngine;
                SubscribedManagers.Add(manager, new object());
            }
        }
    }

    public static void UnloadEngine(string pairKey)
    {
        if (string.IsNullOrWhiteSpace(pairKey))
            return;

        string normalized = pairKey.Trim().ToLowerInvariant();
        List<CachedEngine>? toDispose = null;
        lock (SharedLoadLock)
        {
            foreach (var kv in SharedEngines.ToArray())
            {
                if (string.Equals(kv.Value.PairKey, normalized, StringComparison.OrdinalIgnoreCase) &&
                    SharedEngines.TryRemove(kv.Key, out var removed))
                {
                    toDispose ??= new List<CachedEngine>();
                    toDispose.Add(removed.Engine);
                }
            }
        }

        if (toDispose is not null)
        {
            foreach (var engine in toDispose)
                engine.Dispose();
        }
    }

    public static void DisposeAllEngines()
    {
        List<CachedEngine>? toDispose = null;
        lock (SharedLoadLock)
        {
            foreach (string key in SharedEngines.Keys.ToArray())
            {
                if (SharedEngines.TryRemove(key, out var removed))
                {
                    toDispose ??= new List<CachedEngine>();
                    toDispose.Add(removed.Engine);
                }
            }
        }

        if (toDispose is not null)
        {
            foreach (var engine in toDispose)
                engine.Dispose();
        }
    }

    public async Task<ProviderTranslationResult> TranslateBatchAsync(
        IReadOnlyList<string> texts,
        string targetLanguage,
        CancellationToken cancellationToken = default,
        string? sourceLanguageHint = null)
    {
        if (texts.Count == 0)
            return new ProviderTranslationResult(Array.Empty<string>(), string.Empty, ProviderDisplayName);

        string targetCode = OfflineLanguageDetector.NormalizeToModelCode(targetLanguage);
        if (string.IsNullOrEmpty(targetCode))
            targetCode = "ru";

        var installedPairs = _modelManager.GetInstalledPairs();
        var results = new string[texts.Count];

        var directGroups = new Dictionary<string, List<(int Index, string Text)>>(StringComparer.OrdinalIgnoreCase);
        var pivotGroups = new Dictionary<(string First, string Second), List<(int Index, string Text)>>();
        var missingPairs = new List<string>();
        var languages = new string[texts.Count];
        Array.Fill(languages, string.Empty);
        string? missingSourceLang = null;

        for (int i = 0; i < texts.Count; i++)
        {
            string source = texts[i] ?? string.Empty;
            if (string.IsNullOrWhiteSpace(source))
            {
                results[i] = string.Empty;
                continue;
            }

            string detected = OfflineLanguageDetector.DetectSourceLanguage(source, sourceLanguageHint, targetCode);
            languages[i] = detected;

            var route = OfflineLanguageDetector.ResolveRoute(detected, targetCode, installedPairs);
            switch (route)
            {
                case OfflineTranslationRoute.SameLanguage:
                    results[i] = source;
                    break;

                case OfflineTranslationRoute.Direct direct:
                    if (!directGroups.TryGetValue(direct.PairKey, out var dList))
                    {
                        dList = new List<(int, string)>();
                        directGroups[direct.PairKey] = dList;
                    }
                    dList.Add((i, source));
                    break;

                case OfflineTranslationRoute.Pivot pivot:
                    var key = (pivot.FirstPairKey, pivot.SecondPairKey);
                    if (!pivotGroups.TryGetValue(key, out var pList))
                    {
                        pList = new List<(int, string)>();
                        pivotGroups[key] = pList;
                    }
                    pList.Add((i, source));
                    break;

                case OfflineTranslationRoute.MissingModels missing:
                    missingSourceLang ??= detected;
                    foreach (string req in missing.RequiredPairs)
                    {
                        if (!missingPairs.Contains(req, StringComparer.OrdinalIgnoreCase))
                            missingPairs.Add(req);
                    }
                    break;
            }
        }

        if (missingPairs.Count > 0)
        {
            string direction = $"{(missingSourceLang ?? "AUTO").ToUpperInvariant()} → {targetCode.ToUpperInvariant()}";
            string missingFormatted = string.Join(", ", missingPairs.Select(OfflineModelCatalog.FormatPairShort));
            throw new OfflineModelMissingException(
                LocalizationService.Format("Provider_Offline_MissingForDirection", direction, missingFormatted),
                missingPairs);
        }

        foreach (var (pairKey, items) in directGroups)
        {
            var batch = items.Select(x => x.Text).ToArray();
            var translated = await TranslateWithPairAsync(pairKey, batch, cancellationToken).ConfigureAwait(false);
            for (int k = 0; k < items.Count; k++)
            {
                results[items[k].Index] = translated[k];
            }
        }

        foreach (var ((firstPair, secondPair), items) in pivotGroups)
        {
            var batch = items.Select(x => x.Text).ToArray();
            var intermediate = await TranslateWithPairAsync(firstPair, batch, cancellationToken).ConfigureAwait(false);
            var translated = await TranslateWithPairAsync(secondPair, intermediate, cancellationToken).ConfigureAwait(false);
            for (int k = 0; k < items.Count; k++)
            {
                results[items[k].Index] = translated[k];
            }
        }

        return new ProviderTranslationResult(results, ProviderTranslationResult.CommonLanguage(languages), ProviderDisplayName)
        {
            ItemLanguages = languages
        };
    }

    private async Task<string[]> TranslateWithPairAsync(
        string pairKey,
        IReadOnlyList<string> inputs,
        CancellationToken cancellationToken)
    {
        if (inputs.Count == 0)
            return Array.Empty<string>();

        CachedEngine engine;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!_modelManager.TryGetConfigPath(pairKey, out string configPath))
            {
                throw new OfflineModelMissingException(
                    LocalizationService.Format("Provider_Offline_ModelNotFound", OfflineModelCatalog.FormatPairShort(pairKey)),
                    new[] { pairKey });
            }

            string normalizedConfigPath = Path.GetFullPath(configPath);
            engine = GetOrCreateEngine(pairKey, normalizedConfigPath);
            if (engine.TryAcquire())
                break;

            lock (SharedLoadLock)
            {
                if (SharedEngines.TryGetValue(normalizedConfigPath, out var current) &&
                    ReferenceEquals(current.Engine, engine))
                {
                    SharedEngines.TryRemove(normalizedConfigPath, out _);
                }
            }
        }

        try
        {
            var translated = await engine.TranslateAsync(inputs, cancellationToken).ConfigureAwait(false);
            ProviderTranslationResult.ValidateTranslations(translated, inputs.Count);
            return translated;
        }
        finally
        {
            engine.Release();
        }
    }

    private static CachedEngine GetOrCreateEngine(string pairKey, string normalizedConfigPath)
    {
        if (SharedEngines.TryGetValue(normalizedConfigPath, out var existing))
            return existing.Engine;

        lock (SharedLoadLock)
        {
            if (SharedEngines.TryGetValue(normalizedConfigPath, out existing))
                return existing.Engine;

            AppLogger.Info($"Loading offline Bergamot model '{pairKey}' from '{normalizedConfigPath}'.");
            var service = new BlockingService(normalizedConfigPath);
            var created = new CachedEngine(service);
            SharedEngines[normalizedConfigPath] = new CachedEngineEntry(
                pairKey.Trim().ToLowerInvariant(),
                normalizedConfigPath,
                created);
            return created;
        }
    }
}

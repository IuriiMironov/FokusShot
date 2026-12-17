using System.IO;
using FokusShot.Core;
using FokusShot.Translation;
using Xunit;

namespace FokusShot.Tests;

public class OfflineTranslationTests
{
    private sealed class CountingTranslator : ITranslatorProvider
    {
        private readonly Func<IReadOnlyList<string>, string, string?, ProviderTranslationResult> _handler;
        public int CallCount { get; private set; }
        public string? LastHint { get; private set; }

        public CountingTranslator(Func<IReadOnlyList<string>, string, string?, ProviderTranslationResult> handler)
        {
            _handler = handler;
        }

        public Task<ProviderTranslationResult> TranslateBatchAsync(
            IReadOnlyList<string> texts,
            string targetLanguage,
            CancellationToken cancellationToken = default,
            string? sourceLanguageHint = null)
        {
            CallCount++;
            LastHint = sourceLanguageHint;
            return Task.FromResult(_handler(texts, targetLanguage, sourceLanguageHint));
        }
    }

    [Fact]
    public void ParseRegistryJson_PrefersReleaseDesktopAndSupportsSplitVocabs()
    {
        const string sampleJson = """
        {
          "baseUrl": "https://storage.googleapis.com/moz-fx-translations-data/",
          "models": {
            "en-ru": [
              {
                "architecture": "tiny",
                "releaseStatus": "",
                "files": {
                  "model": { "path": "models/en-ru/tiny/model.enru.intgemm.alphas.bin.gz", "uncompressedSize": 100, "uncompressedHash": "aaa" },
                  "lexicalShortlist": { "path": "models/en-ru/tiny/lex.bin.gz", "uncompressedHash": "h" },
                  "vocab": { "path": "models/en-ru/tiny/vocab.spm.gz", "uncompressedHash": "h" }
                }
              },
              {
                "architecture": "base-memory",
                "releaseStatus": "Release Android",
                "files": {
                  "model": { "path": "models/en-ru/android/model.enru.intgemm.alphas.bin.gz", "uncompressedSize": 200, "uncompressedHash": "bbb" },
                  "lexicalShortlist": { "path": "models/en-ru/android/lex.bin.gz", "uncompressedHash": "h" },
                  "vocab": { "path": "models/en-ru/android/vocab.spm.gz", "uncompressedHash": "h" }
                }
              },
              {
                "architecture": "base",
                "releaseStatus": "Release Desktop",
                "files": {
                  "model": { "path": "models/en-ru/desktop/model.enru.intgemm.alphas.bin.gz", "uncompressedSize": 42992955, "uncompressedHash": "ccc" },
                  "lexicalShortlist": { "path": "models/en-ru/desktop/lex.50.50.enru.s2t.bin.gz", "uncompressedHash": "h" },
                  "vocab": { "path": "models/en-ru/desktop/vocab.enru.spm.gz", "uncompressedHash": "h" }
                }
              }
            ],
            "en-ja": [
              {
                "architecture": "base",
                "releaseStatus": "Release",
                "files": {
                  "model": { "path": "models/en-ja/model.enja.intgemm8.bin.gz", "uncompressedSize": 300, "uncompressedHash": "ddd" },
                  "lexicalShortlist": { "path": "models/en-ja/lex.50.50.enja.s2t.bin.gz", "uncompressedHash": "h" },
                  "srcVocab": { "path": "models/en-ja/srcvocab.enja.spm.gz", "uncompressedHash": "h" },
                  "trgVocab": { "path": "models/en-ja/trgvocab.enja.spm.gz", "uncompressedHash": "h" }
                }
              }
            ],
            "broken-pair": [
              {
                "architecture": "base",
                "releaseStatus": "Release",
                "files": {
                  "model": { "path": "models/broken/model.bin.gz", "uncompressedHash": "h" }
                }
              }
            ]
          }
        }
        """;

        var data = OfflineModelRegistry.ParseRegistryJson(sampleJson);
        Assert.Equal("https://storage.googleapis.com/moz-fx-translations-data", data.BaseUrl);
        Assert.True(data.BestCandidates.TryGetValue("en-ru", out var enRu));
        Assert.Equal("Release Desktop", enRu.ReleaseStatus);
        Assert.Equal("base", enRu.Architecture);
        Assert.Equal("models/en-ru/desktop/model.enru.intgemm.alphas.bin.gz", enRu.ModelPath);
        Assert.Equal(42992955, enRu.ModelUncompressedSize);
        Assert.Equal("ccc", enRu.ModelUncompressedHash);
        Assert.Equal("models/en-ru/desktop/vocab.enru.spm.gz", enRu.VocabPath);
        Assert.Null(enRu.SrcVocabPath);

        Assert.True(data.BestCandidates.TryGetValue("en-ja", out var enJa));
        Assert.Null(enJa.VocabPath);
        Assert.Equal("models/en-ja/srcvocab.enja.spm.gz", enJa.SrcVocabPath);
        Assert.Equal("models/en-ja/trgvocab.enja.spm.gz", enJa.TrgVocabPath);

        Assert.False(data.BestCandidates.ContainsKey("broken-pair"));
    }

    [Fact]
    public void ParseRegistryJson_RejectsCandidatesWithMissingFileHashes()
    {
        const string json = """
        {
          "baseUrl": "https://storage.googleapis.com/moz-fx-translations-data/",
          "models": {
            "en-ru": [
              {
                "architecture": "base",
                "releaseStatus": "Release Desktop",
                "files": {
                  "model": { "path": "models/en-ru/model.bin.gz", "uncompressedSize": 10 },
                  "lexicalShortlist": { "path": "models/en-ru/lex.bin.gz", "uncompressedHash": "l" },
                  "vocab": { "path": "models/en-ru/vocab.spm.gz", "uncompressedHash": "v" }
                }
              }
            ],
            "de-en": [
              {
                "architecture": "base",
                "releaseStatus": "Release Desktop",
                "files": {
                  "model": { "path": "models/de-en/model.bin.gz", "uncompressedHash": "m" },
                  "lexicalShortlist": { "path": "models/de-en/lex.bin.gz", "uncompressedHash": "l" },
                  "vocab": { "path": "models/de-en/vocab.spm.gz", "uncompressedHash": "   " }
                }
              }
            ],
            "fr-en": [
              {
                "architecture": "base",
                "releaseStatus": "Release Desktop",
                "files": {
                  "model": { "path": "models/fr-en/model.bin.gz", "uncompressedHash": " m " },
                  "lexicalShortlist": { "path": "models/fr-en/lex.bin.gz", "uncompressedHash": "l" },
                  "vocab": { "path": "models/fr-en/vocab.spm.gz", "uncompressedHash": "v" }
                }
              }
            ]
          }
        }
        """;

        var data = OfflineModelRegistry.ParseRegistryJson(json);
        Assert.False(data.BestCandidates.ContainsKey("en-ru"));
        Assert.False(data.BestCandidates.ContainsKey("de-en"));
        Assert.True(data.BestCandidates.TryGetValue("fr-en", out var frEn));
        Assert.Equal("m", frEn.ModelUncompressedHash);
    }

    [Fact]
    public void BuildBergamotConfigYaml_SetsGemmPrecisionAndVocabsCorrectly()
    {
        string alphaYaml = OfflineModelRegistry.BuildBergamotConfigYaml(
            "model.enru.intgemm.alphas.bin",
            "lex.50.50.enru.s2t.bin",
            "vocab.enru.spm",
            "vocab.enru.spm");

        Assert.Contains("gemm-precision: int8shiftAlphaAll", alphaYaml);
        Assert.Contains("  - model.enru.intgemm.alphas.bin", alphaYaml);
        Assert.Contains("  - vocab.enru.spm\n  - vocab.enru.spm", alphaYaml);
        Assert.Contains("  - lex.50.50.enru.s2t.bin\n  - false", alphaYaml);

        string nonAlphaYaml = OfflineModelRegistry.BuildBergamotConfigYaml(
            "model.enja.intgemm8.bin",
            "lex.50.50.enja.s2t.bin",
            "srcvocab.enja.spm",
            "trgvocab.enja.spm");

        Assert.Contains("gemm-precision: int8shiftAll", nonAlphaYaml);
        Assert.Contains("  - srcvocab.enja.spm\n  - trgvocab.enja.spm", nonAlphaYaml);
    }

    [Fact]
    public void OfflineLanguageDetector_DetectsScriptsAndHonorsOcrHintForLatin()
    {
        Assert.Equal("zh", OfflineLanguageDetector.NormalizeToModelCode("zh-CN"));
        Assert.Equal("zh_hant", OfflineLanguageDetector.NormalizeToModelCode("zh-TW"));
        Assert.Equal("de", OfflineLanguageDetector.NormalizeToModelCode("de-DE"));

        Assert.Equal("en", OfflineLanguageDetector.DetectSourceLanguage("Save changes", "auto"));
        Assert.Equal("de", OfflineLanguageDetector.DetectSourceLanguage("Einstellungen speichern", "de-DE"));
        Assert.Equal("ru", OfflineLanguageDetector.DetectSourceLanguage("Сохранить изменения", "auto"));
        Assert.Equal("uk", OfflineLanguageDetector.DetectSourceLanguage("Налаштування інтерфейсу", "auto"));
        Assert.Equal("kk", OfflineLanguageDetector.DetectSourceLanguage("Баптауларды сақтау", "auto"));
        Assert.Equal("ja", OfflineLanguageDetector.DetectSourceLanguage("設定を保存します", "auto"));
        Assert.Equal("ko", OfflineLanguageDetector.DetectSourceLanguage("설정을 저장합니다", "auto"));
        Assert.Equal("zh", OfflineLanguageDetector.DetectSourceLanguage("保存设置", "auto"));
    }

    [Fact]
    public void OfflineLanguageDetector_ResolvesDirectPivotAndMissingRoutes()
    {
        var installed = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "en-ru",
            "ru-en",
            "de-en"
        };

        var same = OfflineLanguageDetector.ResolveRoute("ru", "ru", installed);
        Assert.IsType<OfflineTranslationRoute.SameLanguage>(same);

        var direct = OfflineLanguageDetector.ResolveRoute("en", "ru", installed);
        var directTyped = Assert.IsType<OfflineTranslationRoute.Direct>(direct);
        Assert.Equal("en-ru", directTyped.PairKey);

        var pivot = OfflineLanguageDetector.ResolveRoute("de", "ru", installed);
        var pivotTyped = Assert.IsType<OfflineTranslationRoute.Pivot>(pivot);
        Assert.Equal("de-en", pivotTyped.FirstPairKey);
        Assert.Equal("en-ru", pivotTyped.SecondPairKey);

        var missingPivot = OfflineLanguageDetector.ResolveRoute("fr", "ru", installed);
        var missingPivotTyped = Assert.IsType<OfflineTranslationRoute.MissingModels>(missingPivot);
        Assert.Equal(new[] { "fr-en" }, missingPivotTyped.RequiredPairs);

        var missingDirect = OfflineLanguageDetector.ResolveRoute("en", "de", installed);
        var missingDirectTyped = Assert.IsType<OfflineTranslationRoute.MissingModels>(missingDirect);
        Assert.Equal(new[] { "en-de" }, missingDirectTyped.RequiredPairs);
    }

    [Fact]
    public void FallbackTranslatorProvider_CreateFromSettings_BuildsExpectedChains()
    {
        var googleMyMemory = FallbackTranslatorProvider.CreateFromSettings(new AppSettings
        {
            PrimaryTranslator = TranslatorProviderKind.Google,
            FallbackTranslator = TranslatorProviderKind.MyMemory
        });
        Assert.Equal(2, googleMyMemory.Providers.Count);
        Assert.IsType<GoogleTranslateProvider>(googleMyMemory.Providers[0]);
        Assert.IsType<MyMemoryTranslateProvider>(googleMyMemory.Providers[1]);

        var googleOffline = FallbackTranslatorProvider.CreateFromSettings(new AppSettings
        {
            PrimaryTranslator = TranslatorProviderKind.Google,
            FallbackTranslator = TranslatorProviderKind.Offline
        });
        Assert.Equal(2, googleOffline.Providers.Count);
        Assert.IsType<GoogleTranslateProvider>(googleOffline.Providers[0]);
        Assert.IsType<OfflineTranslatorProvider>(googleOffline.Providers[1]);

        var googleOnly = FallbackTranslatorProvider.CreateFromSettings(new AppSettings
        {
            PrimaryTranslator = TranslatorProviderKind.Google,
            FallbackTranslator = TranslatorProviderKind.None
        });
        Assert.Single(googleOnly.Providers);
        Assert.IsType<GoogleTranslateProvider>(googleOnly.Providers[0]);

        var offlineGoogle = FallbackTranslatorProvider.CreateFromSettings(new AppSettings
        {
            PrimaryTranslator = TranslatorProviderKind.Offline,
            FallbackTranslator = TranslatorProviderKind.Google
        });
        Assert.Equal(2, offlineGoogle.Providers.Count);
        Assert.IsType<OfflineTranslatorProvider>(offlineGoogle.Providers[0]);
        Assert.IsType<GoogleTranslateProvider>(offlineGoogle.Providers[1]);

        var offlineMyMemory = FallbackTranslatorProvider.CreateFromSettings(new AppSettings
        {
            PrimaryTranslator = TranslatorProviderKind.Offline,
            FallbackTranslator = TranslatorProviderKind.MyMemory
        });
        Assert.Equal(2, offlineMyMemory.Providers.Count);
        Assert.IsType<OfflineTranslatorProvider>(offlineMyMemory.Providers[0]);
        Assert.IsType<MyMemoryTranslateProvider>(offlineMyMemory.Providers[1]);

        var offlineStrict = FallbackTranslatorProvider.CreateFromSettings(new AppSettings
        {
            PrimaryTranslator = TranslatorProviderKind.Offline,
            FallbackTranslator = TranslatorProviderKind.None
        });
        Assert.Single(offlineStrict.Providers);
        Assert.IsType<OfflineTranslatorProvider>(offlineStrict.Providers[0]);

        var duplicateIgnored = FallbackTranslatorProvider.CreateFromSettings(new AppSettings
        {
            PrimaryTranslator = TranslatorProviderKind.Offline,
            FallbackTranslator = TranslatorProviderKind.Offline
        });
        Assert.Single(duplicateIgnored.Providers);
        Assert.IsType<OfflineTranslatorProvider>(duplicateIgnored.Providers[0]);
    }

    [Fact]
    public async Task FallbackTranslatorProvider_PropagatesSourceHintAndFallsThroughThreeProviders()
    {
        var first = new CountingTranslator((_, _, _) => throw new TranslatorRateLimitException("429"));
        var second = new CountingTranslator((_, _, _) => throw new OfflineModelMissingException("missing", new[] { "de-en" }));
        var third = new CountingTranslator((texts, _, _) =>
            new ProviderTranslationResult(texts.Select(t => $"OK:{t}").ToArray(), "de", "MyMemory"));

        var chain = new FallbackTranslatorProvider(new ITranslatorProvider[] { first, second, third }, cacheScope: "test");
        var res = await chain.TranslateBatchAsync(new[] { "Hallo" }, "ru", sourceLanguageHint: "de-DE");

        Assert.Equal("MyMemory", res.ProviderName);
        Assert.Equal(new[] { "OK:Hallo" }, res.TranslatedTexts);
        Assert.Equal(1, first.CallCount);
        Assert.Equal(1, second.CallCount);
        Assert.Equal(1, third.CallCount);
        Assert.Equal("de-DE", second.LastHint);
    }

    [Fact]
    public void SettingsService_RoundTripsAndMigratesLegacyTranslatorProperties()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "FokusShotOfflineTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            string settingsFile = Path.Combine(tempDir, "settings.json");
            var svc = new SettingsService(settingsFile);

            var initial = new AppSettings
            {
                PrimaryTranslator = TranslatorProviderKind.Offline,
                FallbackTranslator = TranslatorProviderKind.Google
            };

            var cloned = initial.Clone();
            Assert.Equal(TranslatorProviderKind.Offline, cloned.PrimaryTranslator);
            Assert.Equal(TranslatorProviderKind.Google, cloned.FallbackTranslator);

            svc.Save(initial);
            var loaded = svc.Load();

            Assert.Equal(TranslatorProviderKind.Offline, loaded.PrimaryTranslator);
            Assert.Equal(TranslatorProviderKind.Google, loaded.FallbackTranslator);

            // Duplicate fallback normalizes to None
            svc.Save(new AppSettings
            {
                PrimaryTranslator = TranslatorProviderKind.Offline,
                FallbackTranslator = TranslatorProviderKind.Offline
            });
            var normalizedDup = svc.Load();
            Assert.Equal(TranslatorProviderKind.Offline, normalizedDup.PrimaryTranslator);
            Assert.Equal(TranslatorProviderKind.None, normalizedDup.FallbackTranslator);

            // Legacy migration: Fallback -> Google + Offline
            File.WriteAllText(settingsFile, """
                {
                  "OfflineTranslatorMode": "Fallback",
                  "EnableFallbackTranslator": true
                }
                """);
            var migratedFallback = svc.Load();
            Assert.Equal(TranslatorProviderKind.Google, migratedFallback.PrimaryTranslator);
            Assert.Equal(TranslatorProviderKind.Offline, migratedFallback.FallbackTranslator);

            // Legacy migration: Primary + strict offline -> Offline + None
            File.WriteAllText(settingsFile, """
                {
                  "OfflineTranslatorMode": "Primary",
                  "OfflineFallbackToOnlineIfModelMissing": false,
                  "EnableFallbackTranslator": true
                }
                """);
            var migratedStrict = svc.Load();
            Assert.Equal(TranslatorProviderKind.Offline, migratedStrict.PrimaryTranslator);
            Assert.Equal(TranslatorProviderKind.None, migratedStrict.FallbackTranslator);

            // Legacy migration: Disabled + EnableFallbackTranslator=false -> Google + None
            File.WriteAllText(settingsFile, """
                {
                  "OfflineTranslatorMode": "Disabled",
                  "EnableFallbackTranslator": false
                }
                """);
            var migratedNoFb = svc.Load();
            Assert.Equal(TranslatorProviderKind.Google, migratedNoFb.PrimaryTranslator);
            Assert.Equal(TranslatorProviderKind.None, migratedNoFb.FallbackTranslator);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void ParseRegistryJson_RejectsUntrustedBaseUrlAndParsesAllFileHashes()
    {
        const string httpJson = """
        {
          "baseUrl": "http://storage.googleapis.com/moz-fx-translations-data",
          "models": {}
        }
        """;
        Assert.Throws<InvalidDataException>(() => OfflineModelRegistry.ParseRegistryJson(httpJson));

        const string untrustedHostJson = """
        {
          "baseUrl": "https://evil.example.com/models",
          "models": {}
        }
        """;
        Assert.Throws<InvalidDataException>(() => OfflineModelRegistry.ParseRegistryJson(untrustedHostJson));

        const string foreignBucketJson = """
        {
          "baseUrl": "https://storage.googleapis.com/other-bucket",
          "models": {}
        }
        """;
        Assert.Throws<InvalidDataException>(() => OfflineModelRegistry.ParseRegistryJson(foreignBucketJson));

        const string validAndTraversalJson = """
        {
          "baseUrl": "https://storage.googleapis.com/moz-fx-translations-data",
          "models": {
            "en-ru": [
              {
                "architecture": "base",
                "releaseStatus": "Release Desktop",
                "files": {
                  "model": { "path": "models/en-ru/model.bin.gz", "uncompressedSize": 1000, "uncompressedHash": "mhash" },
                  "lexicalShortlist": { "path": "models/en-ru/lex.bin.gz", "uncompressedSize": 250, "uncompressedHash": "lhash" },
                  "vocab": { "path": "models/en-ru/vocab.spm.gz", "uncompressedSize": 120, "uncompressedHash": "vhash" }
                }
              }
            ],
            "de-en": [
              {
                "architecture": "base",
                "releaseStatus": "Release Desktop",
                "files": {
                  "model": { "path": "../../escape/model.bin.gz", "uncompressedSize": 1000, "uncompressedHash": "mhash" },
                  "lexicalShortlist": { "path": "models/de-en/lex.bin.gz", "uncompressedHash": "h" },
                  "vocab": { "path": "models/de-en/vocab.spm.gz", "uncompressedHash": "h" }
                }
              }
            ],
            "fr-en": [
              {
                "architecture": "base",
                "releaseStatus": "Release Desktop",
                "files": {
                  "model": { "path": "models/fr-en/model.bin.gz\nevil: true", "uncompressedHash": "h" },
                  "lexicalShortlist": { "path": "models/fr-en/lex.bin.gz", "uncompressedHash": "h" },
                  "vocab": { "path": "models/fr-en/vocab.spm.gz", "uncompressedHash": "h" }
                }
              }
            ],
            "es-en": [
              {
                "architecture": "base",
                "releaseStatus": "Release Desktop",
                "files": {
                  "model": { "path": "models/es-en/model.bin.gz?sig=1", "uncompressedHash": "h" },
                  "lexicalShortlist": { "path": "models/es-en/lex.bin.gz", "uncompressedHash": "h" },
                  "vocab": { "path": "models/es-en/vocab.spm.gz", "uncompressedHash": "h" }
                }
              }
            ]
          }
        }
        """;

        var data = OfflineModelRegistry.ParseRegistryJson(validAndTraversalJson);
        Assert.True(data.BestCandidates.TryGetValue("en-ru", out var enRu));
        Assert.Equal(250, enRu.ShortlistUncompressedSize);
        Assert.Equal("lhash", enRu.ShortlistUncompressedHash);
        Assert.Equal(120, enRu.VocabUncompressedSize);
        Assert.Equal("vhash", enRu.VocabUncompressedHash);
        Assert.False(data.BestCandidates.ContainsKey("de-en"));
        Assert.False(data.BestCandidates.ContainsKey("fr-en"));
        Assert.False(data.BestCandidates.ContainsKey("es-en"));
    }

    [Fact]
    public void OfflineModelManager_RejectsInvalidAndPathTraversalPairKeys()
    {
        Assert.True(OfflineModelManager.IsValidPairKey("en-ru"));
        Assert.True(OfflineModelManager.IsValidPairKey("zh_hant-en"));
        Assert.False(OfflineModelManager.IsValidPairKey(""));
        Assert.False(OfflineModelManager.IsValidPairKey(".."));
        Assert.False(OfflineModelManager.IsValidPairKey("../secret"));
        Assert.False(OfflineModelManager.IsValidPairKey("en/ru"));
        Assert.False(OfflineModelManager.IsValidPairKey(@"en\ru"));

        string tempRoot = Path.Combine(Path.GetTempPath(), "FokusShotMgrSec_" + Guid.NewGuid().ToString("N"));
        string siblingDir = tempRoot + "_victim";
        Directory.CreateDirectory(tempRoot);
        Directory.CreateDirectory(siblingDir);
        try
        {
            var manager = new OfflineModelManager(Path.Combine(tempRoot, "models"));
            Assert.False(manager.TryGetConfigPath("../_victim", out _));
            Assert.Throws<ArgumentException>(() => manager.DeleteModel("../_victim"));
            Assert.True(Directory.Exists(siblingDir));
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
            if (Directory.Exists(siblingDir))
                Directory.Delete(siblingDir, recursive: true);
        }
    }

    private sealed class TrackedDisposableService : IDisposable
    {
        public bool IsDisposed { get; private set; }
        public int DisposeCount { get; private set; }

        public void Dispose()
        {
            IsDisposed = true;
            DisposeCount++;
        }
    }

    [Fact]
    public async Task CachedEngine_DefersDisposeUntilInFlightTranslationCompletes()
    {
        var service = new TrackedDisposableService();
        using var started = new ManualResetEventSlim(false);
        using var allowFinish = new ManualResetEventSlim(false);

        var engine = new OfflineTranslatorProvider.CachedEngine(service, inputs =>
        {
            started.Set();
            Assert.True(allowFinish.Wait(TimeSpan.FromSeconds(5)));
            Assert.False(service.IsDisposed);
            return inputs.Select(x => $"tr:{x}").ToArray();
        });

        Assert.True(engine.TryAcquire());
        Task<string[]> translateTask = Task.Run(async () =>
        {
            try
            {
                return await engine.TranslateAsync(new[] { "hello" }, CancellationToken.None);
            }
            finally
            {
                engine.Release();
            }
        });

        Assert.True(started.Wait(TimeSpan.FromSeconds(5)));

        // Unloading while translation is in-flight must NOT dispose the underlying service yet
        engine.Dispose();
        Assert.False(service.IsDisposed);
        Assert.False(engine.TryAcquire());

        allowFinish.Set();
        var result = await translateTask;
        Assert.Equal(new[] { "tr:hello" }, result);
        Assert.True(service.IsDisposed);
        Assert.Equal(1, service.DisposeCount);

        // Disposing a fresh idle engine disposes immediately
        var idleService = new TrackedDisposableService();
        var idleEngine = new OfflineTranslatorProvider.CachedEngine(idleService, _ => Array.Empty<string>());
        idleEngine.Dispose();
        Assert.True(idleService.IsDisposed);
        Assert.Equal(1, idleService.DisposeCount);
        Assert.False(idleEngine.TryAcquire());
    }

    [Fact]
    public void ComputeMonotonicProgress_NeverDecreasesAcrossMultipleFiles()
    {
        double prev = 0.0;
        const int fileCount = 3;
        for (int fileIdx = 0; fileIdx < fileCount; fileIdx++)
        {
            foreach (double frac in new[] { 0.0, 0.25, 0.5, 0.75, 1.0 })
            {
                double p = OfflineModelManager.ComputeMonotonicProgress(fileIdx, fileCount, frac, isExtracting: false);
                Assert.InRange(p, 0.01, 0.95);
                Assert.True(p >= prev, $"Progress regressed from {prev} to {p} at file={fileIdx}, frac={frac}");
                prev = p;
            }

            double extractP = OfflineModelManager.ComputeMonotonicProgress(fileIdx, fileCount, 1.0, isExtracting: true);
            Assert.InRange(extractP, 0.01, 0.95);
            Assert.True(extractP >= prev, $"Extract progress regressed from {prev} to {extractP} at file={fileIdx}");
            prev = extractP;
        }
    }

    [Fact]
    public void DeleteModel_ThrowsWhenModelFilesAreLocked()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "FokusShotLockTest_" + Guid.NewGuid().ToString("N"));
        string pairDir = Path.Combine(tempRoot, "en-ru");
        Directory.CreateDirectory(pairDir);
        string lockedFile = Path.Combine(pairDir, "model.bin");

        try
        {
            var manager = new OfflineModelManager(tempRoot);
            using (var lockStream = new FileStream(lockedFile, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            {
                lockStream.WriteByte(1);
                lockStream.Flush();

                Assert.Throws<InvalidOperationException>(() => manager.DeleteModel("en-ru"));
                Assert.True(Directory.Exists(pairDir));
            }

            // Once unlocked, DeleteModel succeeds
            manager.DeleteModel("en-ru");
            Assert.False(Directory.Exists(pairDir));
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task OfflineModelSecurity_RejectsPrefixSpoofedBucketReservedNamesAndMissingHash()
    {
        Assert.False(OfflineModelRegistry.IsAllowedBaseUrl("https://storage.googleapis.com/moz-fx-translations-data-evil/models"));
        Assert.True(OfflineModelRegistry.IsAllowedBaseUrl("https://storage.googleapis.com/moz-fx-translations-data--303e-prod-translations-data/models"));

        const string badFilesJson = """
        {
          "baseUrl": "https://storage.googleapis.com/moz-fx-translations-data/",
          "models": {
            "en-ru": [
              {
                "architecture": "base",
                "releaseStatus": "Release Desktop",
                "files": {
                  "model": { "path": "models/en-ru/.gz", "uncompressedHash": "h" },
                  "lexicalShortlist": { "path": "models/en-ru/lex.bin.gz", "uncompressedHash": "h" },
                  "vocab": { "path": "models/en-ru/vocab.spm.gz", "uncompressedHash": "h" }
                }
              }
            ],
            "de-en": [
              {
                "architecture": "base",
                "releaseStatus": "Release Desktop",
                "files": {
                  "model": { "path": "models/de-en/config.yml.gz", "uncompressedHash": "h" },
                  "lexicalShortlist": { "path": "models/de-en/lex.bin.gz", "uncompressedHash": "h" },
                  "vocab": { "path": "models/de-en/vocab.spm.gz", "uncompressedHash": "h" }
                }
              }
            ],
            "fr-en": [
              {
                "architecture": "base",
                "releaseStatus": "Release Desktop",
                "files": {
                  "model": { "path": "models/fr-en/model[0].bin.gz", "uncompressedHash": "h" },
                  "lexicalShortlist": { "path": "models/fr-en/lex.bin.gz", "uncompressedHash": "h" },
                  "vocab": { "path": "models/fr-en/vocab.spm.gz", "uncompressedHash": "h" }
                }
              }
            ]
          }
        }
        """;

        var parsed = OfflineModelRegistry.ParseRegistryJson(badFilesJson);
        Assert.Empty(parsed.BestCandidates);

        // Kazakh OCR hint must be preserved on shared Cyrillic text
        Assert.Equal("kk", OfflineLanguageDetector.DetectSourceLanguage("Привет мир", "kk"));

        // VerifyDownloadedFileAsync must reject missing SHA-256 hash
        string tempFile = Path.Combine(Path.GetTempPath(), $"FokusShotHash_{Guid.NewGuid():N}.bin");
        try
        {
            await File.WriteAllBytesAsync(tempFile, new byte[] { 1, 2, 3, 4 });
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                OfflineModelManager.VerifyDownloadedFileAsync(tempFile, 4, "", CancellationToken.None));
        }
        finally
        {
            if (File.Exists(tempFile))
                File.Delete(tempFile);
        }
    }
}

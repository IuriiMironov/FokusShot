using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Http;
using FokusShot.Core;
using FokusShot.Translation;
using Xunit;

namespace FokusShot.Tests;

public class TranslationRegressionTests
{
    private sealed class Responses(params string[] bodies) : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(bodies[Calls++])
            });
        }
    }

    private sealed class Stub(Func<IReadOnlyList<string>, ProviderTranslationResult> translate) : ITranslatorProvider
    {
        public int Calls { get; private set; }

        public Task<ProviderTranslationResult> TranslateBatchAsync(IReadOnlyList<string> texts, string targetLanguage,
            CancellationToken cancellationToken = default, string? sourceLanguageHint = null)
        {
            Calls++;
            return Task.FromResult(translate(texts));
        }
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("bad json")]
    [InlineData("""[[["  "]],null,"en"]""")]
    public async Task InvalidGoogleResponse_UsesMyMemoryAndCachesOnlyItsTranslation(string body)
    {
        var google = new Responses(body);
        var memory = new Responses("""{"responseStatus":"200","responseData":{"translatedText":"Сохранить","detectedLanguage":"en"}}""");
        using var a = new HttpClient(google);
        using var b = new HttpClient(memory);
        var chain = new FallbackTranslatorProvider(new GoogleTranslateProvider(a), new MyMemoryTranslateProvider(b));
        var first = await chain.TranslateBatchAsync(["Save"], "ru");
        Assert.Equal("MyMemory", first.ProviderName);
        Assert.Equal("Сохранить", Assert.Single(first.TranslatedTexts));
        var cached = await chain.TranslateBatchAsync(["Save"], "ru");
        Assert.Equal("Cache", cached.ProviderName);
        Assert.Equal("en", cached.DetectedSourceLanguage);
        Assert.Equal(1, google.Calls);
        Assert.Equal(1, memory.Calls);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public async Task InvalidBatch_RejectsEntireResponseWithOrWithoutFallback(int variant)
    {
        var bad = new Stub(_ => variant switch
        {
            0 => new([], ""),
            1 => new(["a"], "en"),
            2 => new(["a", "  "], "en"),
            3 => new(["a", "b", "c"], "en"),
            4 => new(null!, "en"),
            _ => null!
        });
        var cache = new ConcurrentDictionary<(string, string, string), (string, string)>();
        var strict = new FallbackTranslatorProvider(bad, null, cache);
        await Assert.ThrowsAsync<InvalidOperationException>(() => strict.TranslateBatchAsync(["one", "two"], "ru"));
        Assert.Empty(cache);
        var good = new Stub(texts => new(texts.Select(t => "ok:" + t).ToArray(), "en", "backup"));
        var result = await new FallbackTranslatorProvider(bad, good, cache).TranslateBatchAsync(["one", "two"], "ru");
        Assert.Equal(new[] { "ok:one", "ok:two" }, result.TranslatedTexts);
        Assert.Equal("backup", result.ProviderName);
        Assert.Equal(2, cache.Count);
        Assert.Equal(1, good.Calls);
    }

    [Fact]
    public async Task MixedGoogleBatch_DoesNotLabelCachedTranslationWithFirstLanguage()
    {
        var responses = new Responses("""[[["Меню [[[7913]]] Открыть"]],null,"ru"]""");
        using var client = new HttpClient(responses);
        var provider = new FallbackTranslatorProvider(new GoogleTranslateProvider(client), null);
        var first = await provider.TranslateBatchAsync(["Меню", "Open"], "ru");
        Assert.Empty(first.DetectedSourceLanguage);
        var cached = await provider.TranslateBatchAsync(["Open"], "ru");
        Assert.Equal("Cache", cached.ProviderName);
        Assert.Empty(cached.DetectedSourceLanguage);
        Assert.Equal("Открыть", Assert.Single(cached.TranslatedTexts));
        var block = new TextBlockRegion { SourceText = "Open", SkipOverlay = true };
        block.ApplyTranslation(cached.TranslatedTexts[0]);
        Assert.False(block.SkipOverlay);
        Assert.Equal(1, responses.Calls);
    }

    [Fact]
    public async Task CachedAndFreshLanguages_MustAgreeBeforeReportingSingleLanguage()
    {
        var stub = new Stub(texts => new(["Меню"], texts[0] == "Menu" ? "en" : "de"));
        var provider = new FallbackTranslatorProvider(stub, null);
        await provider.TranslateBatchAsync(["Menu"], "ru");
        var mixed = await provider.TranslateBatchAsync(["Menu", "Menü"], "ru");
        Assert.Empty(mixed.DetectedSourceLanguage);
        Assert.Equal(new[] { "en", "de" }, mixed.ItemLanguages);
        var reversed = await provider.TranslateBatchAsync(["Menü", "Menu"], "ru");
        Assert.Empty(reversed.DetectedSourceLanguage);
        Assert.Equal(new[] { "de", "en" }, reversed.ItemLanguages);
        Assert.Equal("de", (await provider.TranslateBatchAsync(["Menü"], "ru")).DetectedSourceLanguage);
        Assert.Equal(2, stub.Calls);
    }

    [Fact]
    public async Task CancellationDuringPrimaryFailure_PreventsFallback()
    {
        using var cts = new CancellationTokenSource();
        var primary = new Stub(_ => { cts.Cancel(); throw new InvalidOperationException(); });
        var backup = new Stub(_ => new(["translation"], "en"));
        var chain = new FallbackTranslatorProvider(primary, backup);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            chain.TranslateBatchAsync(["Save"], "ru", cts.Token));
        Assert.Equal(0, backup.Calls);
    }

    [Theory]
    [InlineData("""{"responseStatus":500,"responseData":{"translatedText":"SERVER ERROR"}}""")]
    [InlineData("""{"responseStatus":"403","responseData":{"translatedText":"INVALID LANGUAGE PAIR"}}""")]
    [InlineData("""{"responseStatus":"oops","responseData":{"translatedText":"ERROR"}}""")]
    [InlineData("""{"responseData":{"translatedText":"ERROR"}}""")]
    [InlineData("""{"responseStatus":200,"responseData":{"translatedText":" "}}""")]
    [InlineData("""{"responseStatus":200,"responseData":{"translatedText":"QUERY LENGTH LIMIT EXCEEDED. MAX ALLOWED QUERY : 500 BYTES"}}""")]
    [InlineData("""{"responseStatus":500,"responseData":{"translatedText":"PLEASE SELECT TWO DISTINCT LANGUAGES"}}""")]
    public async Task MyMemory_RejectsErrorBodyEvenOnHttp200(string json)
    {
        using var client = new HttpClient(new Responses(json));
        var provider = new MyMemoryTranslateProvider(client);
        await Assert.ThrowsAsync<InvalidOperationException>(() => provider.TranslateBatchAsync(["Save"], "ru"));
    }

    [Fact]
    public async Task MyMemory_QuotaHasPriorityOverSameLanguage()
    {
        using var client = new HttpClient(new Responses(
            """{"responseStatus":200,"responseData":{"translatedText":"MYMEMORY WARNING: QUOTA EXHAUSTED"}}""",
            """{"responseStatus":429,"responseData":{"translatedText":"PLEASE SELECT TWO DISTINCT LANGUAGES"}}""",
            """{"responseStatus":403,"responseDetails":"PLEASE SELECT TWO DISTINCT LANGUAGES"}"""));
        var provider = new MyMemoryTranslateProvider(client);
        await Assert.ThrowsAsync<TranslatorRateLimitException>(() => provider.TranslateBatchAsync(["Menu"], "en"));
        await Assert.ThrowsAsync<TranslatorRateLimitException>(() => provider.TranslateBatchAsync(["Menu"], "en"));
        var result = await provider.TranslateBatchAsync(["Menu"], "en");
        Assert.Equal("Menu", Assert.Single(result.TranslatedTexts));
    }

    [Fact]
    public async Task PreviouslyOpenedWindow_UsesStrictOfflineAfterApply()
    {
        var settings = new AppSettings();
        var windowSettings = settings;
        var updated = settings.Clone();
        updated.PrimaryTranslator = TranslatorProviderKind.Offline;
        updated.FallbackTranslator = TranslatorProviderKind.None;
        settings.CopyFrom(updated);
        var manager = new OfflineModelManager(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
        var provider = FallbackTranslatorProvider.CreateFromSettings(windowSettings, manager);
        Assert.IsType<OfflineTranslatorProvider>(Assert.Single(provider.Providers));
        var same = await provider.TranslateBatchAsync(["hello"], "en");
        Assert.Equal("Offline", same.ProviderName);
        Assert.Equal("hello", Assert.Single(same.TranslatedTexts));
        await Assert.ThrowsAsync<OfflineModelMissingException>(() => provider.TranslateBatchAsync(["hello"], "ru"));
    }

    [Theory]
    [InlineData("你好世界", "ja", false)]
    [InlineData("日本語", "ja-JP", false)]
    [InlineData("東京", "zh-CN", false)]
    [InlineData("漢字です", "zh", false)]
    [InlineData("漢字です", "ja", true)]
    [InlineData("これは日本語です한", "ja", false)]
    [InlineData("한국어입니다か", "ko", false)]
    [InlineData("한국어입니다漢", "ko", false)]
    [InlineData("𠀀", "ko", false)]
    [InlineData("한국어", "ko", true)]
    [InlineData("𠀀", "ja", false)]
    [InlineData("𝐇𝐞𝐥𝐥𝐨", "ru", false)]
    public void Cjk_SkipRequiresDistinctScriptEvidence(string text, string target, bool skip) =>
        Assert.Equal(skip, TranslationFilter.ShouldSkipTranslationBeforeRequest(text, target));

    private sealed class TimeoutContent : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            Task.FromException(new TaskCanceledException("Simulated body read timeout"));

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    private sealed class TimeoutBodyHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new TimeoutContent() });
    }

    [Fact]
    public async Task OnlineProviders_BodyReadTimeoutTriggersFallbackInsteadOfCancelling()
    {
        using var googleClient = new HttpClient(new TimeoutBodyHandler());
        var backup = new Stub(texts => new(texts.Select(t => "ok:" + t).ToArray(), "en", "backup"));
        var chain = new FallbackTranslatorProvider(new GoogleTranslateProvider(googleClient), backup);

        var result = await chain.TranslateBatchAsync(["Save"], "ru");
        Assert.Equal("backup", result.ProviderName);
        Assert.Equal("ok:Save", Assert.Single(result.TranslatedTexts));
        Assert.Equal(1, backup.Calls);
    }

    [Fact]
    public async Task MyMemory_MixedBatchSameLanguage_RetriesIndividuallyInsteadOfPoisoningCache()
    {
        var responses = new Responses(
            """{"responseStatus":200,"responseDetails":"PLEASE SELECT TWO DISTINCT LANGUAGES","responseData":{"translatedText":"PLEASE SELECT TWO DISTINCT LANGUAGES"}}""",
            """{"responseStatus":200,"responseDetails":"PLEASE SELECT TWO DISTINCT LANGUAGES","responseData":{"translatedText":"PLEASE SELECT TWO DISTINCT LANGUAGES"}}""",
            """{"responseStatus":200,"responseData":{"translatedText":"Сохранить","detectedLanguage":"en"}}""");
        using var client = new HttpClient(responses);
        var provider = new MyMemoryTranslateProvider(client);

        var result = await provider.TranslateBatchAsync(["Меню", "Save"], "ru");
        Assert.Equal(new[] { "Меню", "Сохранить" }, result.TranslatedTexts);
        Assert.Equal(3, responses.Calls);
    }

    [Fact]
    public void LensOverlayRenderer_LeftColumnBlockIsNotVerticallyConstrainedByRightColumnBlock()
    {
        var blocks = new List<TextBlockRegion>
        {
            new()
            {
                SourceText = "Left header",
                TranslatedText = "Левый заголовок",
                BoundsPx = new System.Windows.Rect(20, 20, 140, 20),
                AverageLineHeightPx = 20
            },
            new()
            {
                SourceText = "Right column item below",
                TranslatedText = "Элемент правой колонки",
                BoundsPx = new System.Windows.Rect(300, 45, 160, 20),
                AverageLineHeightPx = 20
            }
        };

        var (allowed, isConstrained, hasBottomLimit) = LensOverlayRenderer.ComputeAllowedBounds(
            blocks,
            blockIndex: 0,
            bgraPixels: null,
            imageWidth: 600,
            imageHeight: 300);

        Assert.False(hasBottomLimit);
        Assert.False(isConstrained);
        Assert.Equal(300, allowed.Bottom);
    }

    [Fact]
    public void LensOverlayRenderer_BlockIsStillVerticallyConstrainedByBlockBelowInSameColumn()
    {
        var blocks = new List<TextBlockRegion>
        {
            new()
            {
                SourceText = "Left header",
                TranslatedText = "Left header translated",
                BoundsPx = new System.Windows.Rect(20, 20, 140, 20),
                AverageLineHeightPx = 20
            },
            new()
            {
                SourceText = "Partially overlapping item below",
                TranslatedText = "Partially overlapping item below translated",
                BoundsPx = new System.Windows.Rect(120, 45, 200, 20),
                AverageLineHeightPx = 20
            }
        };

        var (allowed, _, hasBottomLimit) = LensOverlayRenderer.ComputeAllowedBounds(
            blocks,
            blockIndex: 0,
            bgraPixels: null,
            imageWidth: 600,
            imageHeight: 300);

        // The column is now bounded by the block's own right edge (not by the whole free width),
        // but a block below that overlaps that column must still cap the bottom.
        Assert.True(hasBottomLimit);
        Assert.Equal(44, allowed.Bottom);
    }
}

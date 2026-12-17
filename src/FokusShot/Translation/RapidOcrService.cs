using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Windows;
using Microsoft.ML.OnnxRuntime;
using RapidOcrNet;
using SkiaSharp;
using FokusShot.Core;

namespace FokusShot.Translation;

public sealed record OcrScriptCandidate(
    string ScriptId,
    string Text,
    float AvgScore,
    int CharCount);

public static class RapidOcrService
{
    public const string AutoLanguageTag = "auto";
    public const string CyrillicTag = "cyrillic";
    public const string LatinTag = "latin";
    public const string CjkTag = "cjk";
    public const string KoreanTag = "korean";

    private const float BoxScoreThreshold = 0.5f;
    private const float BoxThreshold = 0.3f;
    private const float UnClipRatio = 1.6f;
    private const float MinFinalTextScore = 0.45f;
    private const float HighConfidenceSkipThreshold = 0.85f;
    private const float KoreanFallbackThreshold = 0.80f;
    private const float NoLettersRecheckThreshold = 0.92f;
    private const int BorderPaddingPx = 40;
    private const int MinAdaptiveSideLen = 736;
    private const int MaxDetectorSideLen = 1280;
    private static readonly TimeSpan IdleUnloadTimeout = TimeSpan.FromMinutes(5);

    private sealed class DetectorHolder : IDisposable
    {
        public required TextDetector Detector { get; init; }
        public SemaphoreSlim Gate { get; } = new(1, 1);

        public void Dispose()
        {
            Detector.Dispose();
            Gate.Dispose();
        }
    }

    private sealed class RecognizerHolder : IDisposable
    {
        public required TextRecognizer Recognizer { get; init; }
        public SemaphoreSlim Gate { get; } = new(1, 1);

        public void Dispose()
        {
            Recognizer.Dispose();
            Gate.Dispose();
        }
    }

    private static readonly object LifecycleLock = new();
    private static readonly SemaphoreSlim DetectorInitGate = new(1, 1);
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> RecognizerInitGates = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, RecognizerHolder> Recognizers = new(StringComparer.OrdinalIgnoreCase);
    private static volatile DetectorHolder? _detector;
    private static int _activeOperations;
    private static bool _disposeRequested;
    private static System.Threading.Timer? _idleTimer;

    internal static bool HasLoadedEngines
    {
        get
        {
            lock (LifecycleLock)
            {
                return _detector is not null || !Recognizers.IsEmpty;
            }
        }
    }

    internal static bool HasIdleTimer
    {
        get
        {
            lock (LifecycleLock)
            {
                return _idleTimer is not null;
            }
        }
    }

    public static IReadOnlyList<OcrLanguageOption> GetAvailableLanguages() =>
        new OcrLanguageOption[]
        {
            new(AutoLanguageTag, LocalizationService.Get("Ocr_AutoRecommended")),
            new(CyrillicTag, LocalizationService.Get("Ocr_ScriptCyrillic")),
            new(LatinTag, LocalizationService.Get("Ocr_ScriptLatin")),
            new(CjkTag, LocalizationService.Get("Ocr_ScriptCjk")),
            new(KoreanTag, LocalizationService.Get("Ocr_ScriptKorean"))
        };

    public static string GetDisplayName(string? tag) =>
        NormalizeOcrTag(tag) switch
        {
            CyrillicTag => LocalizationService.Get("Ocr_ScriptCyrillic"),
            LatinTag => LocalizationService.Get("Ocr_ScriptLatin"),
            CjkTag => LocalizationService.Get("Ocr_ScriptCjk"),
            KoreanTag => LocalizationService.Get("Ocr_ScriptKorean"),
            _ => LocalizationService.Get("Ocr_Auto")
        };

    public static string NormalizeOcrTag(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag))
            return AutoLanguageTag;

        string normalized = tag.Trim().ToLowerInvariant().Replace('_', '-');
        if (normalized is AutoLanguageTag or CyrillicTag or LatinTag or CjkTag or KoreanTag)
            return normalized;

        int dash = normalized.IndexOf('-');
        string baseLang = dash > 0 ? normalized[..dash] : normalized;

        return baseLang switch
        {
            "ru" or "uk" or "kk" or "be" or "bg" or "sr" or "mk" or "ky" or "tg" or "mn" => CyrillicTag,
            "zh" or "ja" or "jp" => CjkTag,
            "ko" => KoreanTag,
            "en" or "de" or "fr" or "es" or "it" or "pt" or "pl" or "tr" or "nl" or "sv"
                or "da" or "nb" or "no" or "fi" or "cs" or "sk" or "sl" or "hr" or "bs"
                or "ro" or "hu" or "et" or "lv" or "lt" or "ca" or "gl" or "eu" or "id"
                or "ms" or "vi" or "tl" or "af" or "sq" or "az" or "uz" => LatinTag,
            _ => AutoLanguageTag
        };
    }

    public static string? ToTranslatorSourceHint(string? ocrLanguageTag) =>
        NormalizeOcrTag(ocrLanguageTag) switch
        {
            KoreanTag => "ko",
            _ => null
        };

    public static Task<OcrOutput> RecognizeAsync(
        byte[] bgraPixels,
        int width,
        int height,
        string ocrLanguageTag,
        CancellationToken cancellationToken = default) =>
        RecognizeAsync(
            bgraPixels,
            width,
            height,
            ocrLanguageTag,
            OcrModelStore.Shared,
            cancellationToken);

    internal static async Task<OcrOutput> RecognizeAsync(
        byte[] bgraPixels,
        int width,
        int height,
        string ocrLanguageTag,
        OcrModelStore modelStore,
        CancellationToken cancellationToken = default)
    {
        if (width <= 0 || height <= 0 || bgraPixels.Length < width * height * 4)
            return new OcrOutput(Array.Empty<OcrLineBox>(), AutoLanguageTag, LocalizationService.Get("Ocr_Auto"));

        BeginActivity();
        try
        {
            return await Task.Run(async () =>
            {
                cancellationToken.ThrowIfCancellationRequested();

                string effectiveTag = NormalizeOcrTag(ocrLanguageTag);

                using var sourceBitmap = CreateBitmapFromBgra(bgraPixels, width, height);
                using var paddedBitmap = AddAdaptiveBorderPadding(sourceBitmap, BorderPaddingPx);
                var scale = ComputeDetectorScale(paddedBitmap.Width, paddedBitmap.Height);

                var detectorHolder = await GetOrCreateDetectorAsync(modelStore, cancellationToken).ConfigureAwait(false);
                IReadOnlyList<RapidOcrNet.TextBox> boxes;
                await detectorHolder.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    boxes = detectorHolder.Detector.GetTextBoxes(
                        paddedBitmap,
                        scale,
                        BoxScoreThreshold,
                        BoxThreshold,
                        UnClipRatio,
                        cancellationToken) ?? Array.Empty<RapidOcrNet.TextBox>();
                }
                finally
                {
                    detectorHolder.Gate.Release();
                }

                if (boxes.Count == 0)
                    return new OcrOutput(Array.Empty<OcrLineBox>(), effectiveTag, GetDisplayName(effectiveTag));

                cancellationToken.ThrowIfCancellationRequested();

                var crops = new List<SKBitmap>(boxes.Count);
                var originalRects = new List<Rect>(boxes.Count);
                try
                {
                    foreach (var box in boxes)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (box.BoxPoints is null || box.BoxPoints.Length < 4)
                            continue;

                        var mappedRect = MapBoxPointsToOriginalRect(box.BoxPoints, BorderPaddingPx, width, height);
                        if (mappedRect.IsEmpty || mappedRect.Width < 1 || mappedRect.Height < 1)
                            continue;

                        mappedRect = TightenVerticalInkBounds(mappedRect, bgraPixels, width, height);

                        var crop = CropTextBox(paddedBitmap, box.BoxPoints);
                        if (crop is null)
                            continue;

                        crops.Add(crop);
                        originalRects.Add(mappedRect);
                    }

                    if (crops.Count == 0)
                        return new OcrOutput(Array.Empty<OcrLineBox>(), effectiveTag, GetDisplayName(effectiveTag));

                    if (!string.Equals(effectiveTag, AutoLanguageTag, StringComparison.Ordinal))
                    {
                        var lines = await RecognizeWithSingleScriptAsync(
                            modelStore,
                            effectiveTag,
                            crops,
                            originalRects,
                            cancellationToken).ConfigureAwait(false);

                        return new OcrOutput(lines, effectiveTag, GetDisplayName(effectiveTag));
                    }

                    return await RecognizeAutoAsync(
                        modelStore,
                        crops,
                        originalRects,
                        cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    foreach (var crop in crops)
                    {
                        crop.Dispose();
                    }
                }
            }, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            EndActivity();
        }
    }

    public static void DisposeAll()
    {
        lock (LifecycleLock)
        {
            _idleTimer?.Dispose();
            _idleTimer = null;

            if (_activeOperations > 0)
            {
                _disposeRequested = true;
                return;
            }

            _disposeRequested = false;
            DisposeLoadedEnginesUnsafe();
        }
    }

    internal static void BeginActivity()
    {
        lock (LifecycleLock)
        {
            _activeOperations++;
            _disposeRequested = false;
            _idleTimer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }
    }

    internal static void EndActivity()
    {
        lock (LifecycleLock)
        {
            if (_activeOperations > 0)
                _activeOperations--;

            if (_activeOperations == 0)
            {
                if (_disposeRequested)
                {
                    _disposeRequested = false;
                    DisposeLoadedEnginesUnsafe();
                    return;
                }

                _idleTimer ??= new System.Threading.Timer(_ => OnIdleTimerElapsed(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
                _idleTimer.Change(IdleUnloadTimeout, Timeout.InfiniteTimeSpan);
            }
        }
    }

    private static void OnIdleTimerElapsed()
    {
        lock (LifecycleLock)
        {
            if (_activeOperations > 0)
                return;

            _disposeRequested = false;
            DisposeLoadedEnginesUnsafe();
        }
    }

    private static void DisposeLoadedEnginesUnsafe()
    {
        if (_detector is not null)
        {
            try
            {
                _detector.Dispose();
            }
            catch
            {
                // Ignore native dispose errors.
            }
            _detector = null;
        }

        foreach (string key in Recognizers.Keys.ToArray())
        {
            if (Recognizers.TryRemove(key, out var holder))
            {
                try
                {
                    holder.Dispose();
                }
                catch
                {
                    // Ignore native dispose errors.
                }
            }
        }
    }

    private static async Task<List<OcrLineBox>> RecognizeWithSingleScriptAsync(
        OcrModelStore modelStore,
        string scriptId,
        IReadOnlyList<SKBitmap> crops,
        IReadOnlyList<Rect> rects,
        CancellationToken cancellationToken)
    {
        var allIndices = Enumerable.Range(0, crops.Count).ToArray();
        var candidates = await RunRecognizerSubsetAsync(modelStore, scriptId, crops, allIndices, cancellationToken).ConfigureAwait(false);

        var lines = new List<OcrLineBox>(crops.Count);
        for (int i = 0; i < crops.Count; i++)
        {
            var c = candidates[i];
            if (!string.IsNullOrWhiteSpace(c.Text) && c.AvgScore >= MinFinalTextScore)
            {
                lines.Add(new OcrLineBox(c.Text.Trim(), rects[i]));
            }
        }

        return SortReadingOrder(lines);
    }

    private static async Task<OcrOutput> RecognizeAutoAsync(
        OcrModelStore modelStore,
        IReadOnlyList<SKBitmap> crops,
        IReadOnlyList<Rect> rects,
        CancellationToken cancellationToken)
    {
        int count = crops.Count;
        var allIndices = Enumerable.Range(0, count).ToArray();
        var perCropCandidates = new List<OcrScriptCandidate>[count];
        for (int i = 0; i < count; i++)
            perCropCandidates[i] = new List<OcrScriptCandidate>(4);

        // Pass 1: Fast Cyrillic + Latin pass covers RU/UK/KK + EN/European screenshots.
        var cyrillicResults = await RunRecognizerSubsetAsync(modelStore, CyrillicTag, crops, allIndices, cancellationToken).ConfigureAwait(false);
        var latinResults = await RunRecognizerSubsetAsync(modelStore, LatinTag, crops, allIndices, cancellationToken).ConfigureAwait(false);

        var cjkIndices = new List<int>();
        for (int i = 0; i < count; i++)
        {
            if (!string.IsNullOrWhiteSpace(cyrillicResults[i].Text))
                perCropCandidates[i].Add(cyrillicResults[i]);
            if (!string.IsNullOrWhiteSpace(latinResults[i].Text))
                perCropCandidates[i].Add(latinResults[i]);

            var bestSoFar = SelectBestCandidate(perCropCandidates[i]);
            float cropAspect = crops[i].Height > 0 ? crops[i].Width / (float)crops[i].Height : 1f;
            if (NeedsSecondaryPass(bestSoFar, HighConfidenceSkipThreshold, cropAspect))
            {
                cjkIndices.Add(i);
            }
        }

        // Pass 2: CJK (Chinese + Japanese + English/digits) for weak/under-covered crops.
        if (cjkIndices.Count > 0)
        {
            var cjkResults = await RunRecognizerSubsetAsync(modelStore, CjkTag, crops, cjkIndices, cancellationToken).ConfigureAwait(false);
            bool foundCjkScript = false;

            for (int k = 0; k < cjkIndices.Count; k++)
            {
                int idx = cjkIndices[k];
                var cand = cjkResults[k];
                if (!string.IsNullOrWhiteSpace(cand.Text))
                {
                    perCropCandidates[idx].Add(cand);
                    if (cand.AvgScore >= 0.70f && ContainsCjkOrKana(cand.Text))
                        foundCjkScript = true;
                }
            }

            // Once CJK is confirmed on the screenshot, run CJK on all remaining crops too:
            // Latin/Cyrillic CTC decoders silently drop CJK glyphs as blanks while keeping high
            // confidence on surrounding digits/parentheses (e.g. "净重(千克) 475" -> "() 475").
            if (foundCjkScript && cjkIndices.Count < count)
            {
                var cjkSet = new HashSet<int>(cjkIndices);
                var extraCjkIndices = new List<int>();
                for (int i = 0; i < count; i++)
                {
                    if (!cjkSet.Contains(i))
                        extraCjkIndices.Add(i);
                }

                if (extraCjkIndices.Count > 0)
                {
                    var extraResults = await RunRecognizerSubsetAsync(modelStore, CjkTag, crops, extraCjkIndices, cancellationToken).ConfigureAwait(false);
                    for (int k = 0; k < extraCjkIndices.Count; k++)
                    {
                        int idx = extraCjkIndices[k];
                        if (!string.IsNullOrWhiteSpace(extraResults[k].Text))
                            perCropCandidates[idx].Add(extraResults[k]);
                    }
                }
            }
        }

        // Pass 3: Korean only for crops that are STILL low-confidence or under-covered after Cyrillic + Latin + CJK.
        var koreanIndices = new List<int>();
        for (int i = 0; i < count; i++)
        {
            var bestSoFar = SelectBestCandidate(perCropCandidates[i]);
            float cropAspect = crops[i].Height > 0 ? crops[i].Width / (float)crops[i].Height : 1f;
            if (NeedsSecondaryPass(bestSoFar, KoreanFallbackThreshold, cropAspect))
            {
                koreanIndices.Add(i);
            }
        }

        if (koreanIndices.Count > 0)
        {
            var koResults = await RunRecognizerSubsetAsync(modelStore, KoreanTag, crops, koreanIndices, cancellationToken).ConfigureAwait(false);
            bool foundHangul = false;

            for (int k = 0; k < koreanIndices.Count; k++)
            {
                int idx = koreanIndices[k];
                var cand = koResults[k];
                if (!string.IsNullOrWhiteSpace(cand.Text))
                {
                    perCropCandidates[idx].Add(cand);
                    if (cand.AvgScore >= 0.70f && ContainsHangul(cand.Text))
                        foundHangul = true;
                }
            }

            if (foundHangul && koreanIndices.Count < count)
            {
                var koSet = new HashSet<int>(koreanIndices);
                var extraKoIndices = new List<int>();
                for (int i = 0; i < count; i++)
                {
                    if (!koSet.Contains(i))
                        extraKoIndices.Add(i);
                }

                if (extraKoIndices.Count > 0)
                {
                    var extraResults = await RunRecognizerSubsetAsync(modelStore, KoreanTag, crops, extraKoIndices, cancellationToken).ConfigureAwait(false);
                    for (int k = 0; k < extraKoIndices.Count; k++)
                    {
                        int idx = extraKoIndices[k];
                        if (!string.IsNullOrWhiteSpace(extraResults[k].Text))
                            perCropCandidates[idx].Add(extraResults[k]);
                    }
                }
            }
        }

        var finalLines = new List<OcrLineBox>(count);
        var winningScripts = new List<string>(count);

        for (int i = 0; i < count; i++)
        {
            var winner = SelectBestCandidate(perCropCandidates[i]);
            if (winner is null || string.IsNullOrWhiteSpace(winner.Text) || winner.AvgScore < MinFinalTextScore)
                continue;

            string text = winner.Text.Trim();
            finalLines.Add(new OcrLineBox(text, rects[i]));

            if (CountLetters(text) > 0)
            {
                string detectedScript = InferDominantScript(text, winner.ScriptId);
                winningScripts.Add(detectedScript);
            }
        }

        var (summaryTag, summaryLabel) = SummarizeAutoScripts(winningScripts);
        return new OcrOutput(SortReadingOrder(finalLines), summaryTag, summaryLabel);
    }

    internal static bool NeedsSecondaryPass(OcrScriptCandidate? currentBest, float scoreThreshold, float cropAspectRatio = 0f)
    {
        if (currentBest is null || string.IsNullOrWhiteSpace(currentBest.Text))
            return true;

        float adjusted = ScoreCandidate(currentBest);
        if (adjusted < scoreThreshold)
            return true;

        int letters = CountLetters(currentBest.Text);
        // Digits or punctuation alone can be misread CJK/Korean glyphs (or leftover digits after CTC blanks).
        if (letters == 0)
        {
            if (currentBest.AvgScore < NoLettersRecheckThreshold)
                return true;

            int nonSpaceChars = CountNonWhitespace(currentBest.Text);
            if (cropAspectRatio > 2.2f && nonSpaceChars < cropAspectRatio * 0.9f)
                return true;
        }
        else if (cropAspectRatio > 3.0f)
        {
            // Wide crop with very few emitted chars suggests unseen glyphs were skipped as CTC blanks.
            int nonSpaceChars = CountNonWhitespace(currentBest.Text);
            if (nonSpaceChars < cropAspectRatio * 0.65f)
                return true;
        }

        return false;
    }

    internal static OcrScriptCandidate? SelectBestCandidate(
        IReadOnlyList<OcrScriptCandidate> candidates)
    {
        OcrScriptCandidate? best = null;
        double bestScore = double.NegativeInfinity;

        int maxLetters = 0;
        int maxNonSpace = 0;
        foreach (var cand in candidates)
        {
            if (string.IsNullOrWhiteSpace(cand.Text) || cand.AvgScore < 0.65f)
                continue;

            int letters = CountLetters(cand.Text);
            if (letters > maxLetters)
                maxLetters = letters;

            int nonSpace = CountNonWhitespace(cand.Text);
            if (nonSpace > maxNonSpace)
                maxNonSpace = nonSpace;
        }

        foreach (var cand in candidates)
        {
            if (string.IsNullOrWhiteSpace(cand.Text))
                continue;

            double score = ScoreCandidate(cand);

            // Penalize CTC-blank truncation: e.g. Latin reading "() 475" (0 letters) when CJK reads "净重(千克) 475".
            int letters = CountLetters(cand.Text);
            int nonSpace = CountNonWhitespace(cand.Text);
            if (maxLetters >= 2 && letters == 0)
            {
                score -= 0.25;
            }
            else if (maxNonSpace >= 4 && nonSpace < maxNonSpace * 0.72 && cand.AvgScore >= 0.65f)
            {
                score -= 0.12;
            }

            if (score > bestScore)
            {
                bestScore = score;
                best = cand;
            }
        }

        return best;
    }

    internal static float ScoreCandidate(OcrScriptCandidate candidate)
    {
        string text = candidate.Text.Trim();
        if (string.IsNullOrEmpty(text))
            return -1f;

        float score = Math.Clamp(candidate.AvgScore, 0f, 1f);
        int totalLetters = CountLetters(text);
        int cyrillic = CountCyrillicLetters(text);
        int latin = CountLatinLetters(text);
        int cjkOrKana = CountCjkAndKana(text);
        int hangul = CountHangul(text);

        switch (candidate.ScriptId)
        {
            case CyrillicTag:
                if (cyrillic > 0)
                    score += 0.04f;
                else if (latin > 0)
                    score -= 0.03f; // Prefer dedicated Latin model for pure Latin text.
                break;

            case LatinTag:
                if (latin > 0 && cyrillic == 0 && cjkOrKana == 0 && hangul == 0)
                    score += 0.03f;
                break;

            case CjkTag:
                if (cjkOrKana > 0)
                    score += 0.08f;
                else if (totalLetters > 0)
                    score -= 0.04f; // Prefer dedicated Latin/Cyrillic when no CJK chars are present.
                break;

            case KoreanTag:
                if (hangul > 0)
                    score += 0.08f;
                else if (totalLetters > 0)
                    score -= 0.05f;
                break;
        }

        int mixedTokens = CountMixedCyrillicLatinTokens(text);
        if (mixedTokens > 0)
            score -= Math.Min(0.25f, mixedTokens * 0.12f);

        int artifacts = CountSuspiciousArtifacts(text);
        if (artifacts > 0)
            score -= Math.Min(0.20f, artifacts * 0.05f);

        return score;
    }

    internal static (string Tag, string DisplayName) SummarizeAutoScripts(IReadOnlyList<string> winningScripts)
    {
        if (winningScripts.Count == 0)
            return (AutoLanguageTag, LocalizationService.Get("Ocr_Auto"));

        var distinct = winningScripts.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (distinct.Count == 1)
        {
            string tag = distinct[0];
            return (tag, GetDisplayName(tag));
        }

        if (distinct.Count == 2 &&
            distinct.Contains(LatinTag, StringComparer.OrdinalIgnoreCase) &&
            distinct.Contains(CyrillicTag, StringComparer.OrdinalIgnoreCase))
        {
            return (AutoLanguageTag, LocalizationService.Get("Ocr_AutoEnRu"));
        }

        return (AutoLanguageTag, LocalizationService.Get("Ocr_AutoMixed"));
    }

    private static string InferDominantScript(string text, string fallbackScriptId)
    {
        int cjk = CountCjkAndKana(text);
        int hangul = CountHangul(text);
        int cyr = CountCyrillicLetters(text);
        int lat = CountLatinLetters(text);

        if (hangul > 0 && hangul >= cjk && hangul >= cyr && hangul >= lat)
            return KoreanTag;
        if (cjk > 0 && cjk >= cyr && cjk >= lat)
            return CjkTag;
        if (cyr > 0 && cyr >= lat)
            return CyrillicTag;
        if (lat > 0)
            return LatinTag;

        return fallbackScriptId;
    }

    private static async Task<OcrScriptCandidate[]> RunRecognizerSubsetAsync(
        OcrModelStore modelStore,
        string scriptId,
        IReadOnlyList<SKBitmap> allCrops,
        IReadOnlyList<int> indices,
        CancellationToken cancellationToken)
    {
        if (indices.Count == 0)
            return Array.Empty<OcrScriptCandidate>();

        var holder = await GetOrCreateRecognizerAsync(modelStore, scriptId, cancellationToken).ConfigureAwait(false);
        var subset = new SKBitmap[indices.Count];
        for (int i = 0; i < indices.Count; i++)
            subset[i] = allCrops[indices[i]];

        TextLine[] rawLines;
        await holder.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            rawLines = holder.Recognizer.GetTextLines(subset, cancellationToken: cancellationToken)
                ?? Array.Empty<TextLine>();
        }
        finally
        {
            holder.Gate.Release();
        }

        var output = new OcrScriptCandidate[indices.Count];
        for (int i = 0; i < indices.Count; i++)
        {
            var line = i < rawLines.Length ? rawLines[i] : null;
            string text = line?.Chars is { Length: > 0 } ? string.Concat(line.Chars).Trim() : string.Empty;
            float avgScore = 0f;
            if (line?.CharScores is { Length: > 0 } scores)
            {
                float sum = 0f;
                for (int s = 0; s < scores.Length; s++)
                    sum += scores[s];
                avgScore = sum / scores.Length;
            }

            output[i] = new OcrScriptCandidate(scriptId, text, avgScore, line?.Chars?.Length ?? 0);
        }

        return output;
    }

    private static async Task<DetectorHolder> GetOrCreateDetectorAsync(
        OcrModelStore modelStore,
        CancellationToken cancellationToken)
    {
        if (_detector is { } existing)
            return existing;

        await DetectorInitGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_detector is { } cached)
                return cached;

            for (int attempt = 0; attempt < 2; attempt++)
            {
                bool forceReextract = attempt > 0;
                var paths = await modelStore.EnsureModelReadyAsync(
                    "det",
                    requiresDictionary: false,
                    cancellationToken,
                    forceReextract).ConfigureAwait(false);

                using var sessionOptions = CreateSessionOptions();
                var detector = new TextDetector();
                try
                {
                    detector.InitModel(paths.ModelPath, sessionOptions);
                    var holder = new DetectorHolder { Detector = detector };
                    _detector = holder;
                    AppLogger.Info($"Loaded RapidOCR detector from '{paths.ModelPath}'.");
                    return holder;
                }
                catch (Exception ex) when (ex is not OperationCanceledException && attempt == 0)
                {
                    detector.Dispose();
                    AppLogger.Warn($"RapidOCR detector initialization failed ({ex.Message}); re-extracting embedded model and retrying.");
                }
                catch
                {
                    detector.Dispose();
                    throw;
                }
            }

            throw new InvalidOperationException(LocalizationService.Get("Ocr_InitFailed"));
        }
        finally
        {
            DetectorInitGate.Release();
        }
    }

    private static async Task<RecognizerHolder> GetOrCreateRecognizerAsync(
        OcrModelStore modelStore,
        string scriptId,
        CancellationToken cancellationToken)
    {
        if (Recognizers.TryGetValue(scriptId, out var existing))
            return existing;

        var gate = RecognizerInitGates.GetOrAdd(scriptId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (Recognizers.TryGetValue(scriptId, out existing))
                return existing;

            for (int attempt = 0; attempt < 2; attempt++)
            {
                bool forceReextract = attempt > 0;
                var paths = await modelStore.EnsureModelReadyAsync(
                    scriptId,
                    requiresDictionary: true,
                    cancellationToken,
                    forceReextract).ConfigureAwait(false);
                if (string.IsNullOrEmpty(paths.DictionaryPath))
                    throw new InvalidOperationException(LocalizationService.Format("Ocr_ModelMissing", scriptId));

                using var sessionOptions = CreateSessionOptions();
                var recognizer = new TextRecognizer();
                try
                {
                    recognizer.InitModel(paths.ModelPath, paths.DictionaryPath, sessionOptions);
                    var holder = new RecognizerHolder { Recognizer = recognizer };
                    Recognizers[scriptId] = holder;
                    AppLogger.Info($"Loaded RapidOCR recognizer '{scriptId}' from '{paths.ModelPath}'.");
                    return holder;
                }
                catch (Exception ex) when (ex is not OperationCanceledException && attempt == 0)
                {
                    recognizer.Dispose();
                    AppLogger.Warn($"RapidOCR recognizer '{scriptId}' initialization failed ({ex.Message}); re-extracting embedded model and dictionary and retrying.");
                }
                catch
                {
                    recognizer.Dispose();
                    throw;
                }
            }

            throw new InvalidOperationException(LocalizationService.Get("Ocr_InitFailed"));
        }
        finally
        {
            gate.Release();
        }
    }

    private static SessionOptions CreateSessionOptions()
    {
        int threads = Math.Clamp(Environment.ProcessorCount / 2, 1, 4);
        var options = RapidOcr.GetDefaultSessionOptions(threads);
        options.LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR;
        return options;
    }

    private static SKBitmap CreateBitmapFromBgra(byte[] bgraPixels, int width, int height)
    {
        var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Unpremul);
        var bitmap = new SKBitmap(info);
        try
        {
            IntPtr pixelsPtr = bitmap.GetPixels();
            if (pixelsPtr == IntPtr.Zero)
                throw new InvalidOperationException("Failed to allocate Skia bitmap pixel buffer.");
            Marshal.Copy(bgraPixels, 0, pixelsPtr, width * height * 4);
            return bitmap;
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }

    private static SKBitmap AddAdaptiveBorderPadding(SKBitmap source, int pad)
    {
        var borderColor = SampleAverageBorderColor(source);
        var padded = new SKBitmap(
            new SKImageInfo(source.Width + pad * 2, source.Height + pad * 2, SKColorType.Bgra8888, SKAlphaType.Opaque));

        try
        {
            using var canvas = new SKCanvas(padded);
            canvas.Clear(borderColor);
            canvas.DrawBitmap(source, pad, pad);
            return padded;
        }
        catch
        {
            padded.Dispose();
            throw;
        }
    }

    private static SKColor SampleAverageBorderColor(SKBitmap bmp)
    {
        int w = bmp.Width;
        int h = bmp.Height;
        if (w <= 0 || h <= 0)
            return SKColors.White;

        long sumR = 0, sumG = 0, sumB = 0;
        int samples = 0;
        int stepX = Math.Max(1, w / 24);
        int stepY = Math.Max(1, h / 24);

        for (int x = 0; x < w; x += stepX)
        {
            var top = bmp.GetPixel(x, 0);
            var bot = bmp.GetPixel(x, h - 1);
            sumR += top.Red + bot.Red;
            sumG += top.Green + bot.Green;
            sumB += top.Blue + bot.Blue;
            samples += 2;
        }

        for (int y = 0; y < h; y += stepY)
        {
            var left = bmp.GetPixel(0, y);
            var right = bmp.GetPixel(w - 1, y);
            sumR += left.Red + right.Red;
            sumG += left.Green + right.Green;
            sumB += left.Blue + right.Blue;
            samples += 2;
        }

        if (samples == 0)
            return SKColors.White;

        return new SKColor(
            (byte)(sumR / samples),
            (byte)(sumG / samples),
            (byte)(sumB / samples));
    }

    private static ScaleParam ComputeDetectorScale(int width, int height)
    {
        int minSide = Math.Min(width, height);
        int maxSide = Math.Max(width, height);

        float ratio = 1.0f;
        if (minSide < MinAdaptiveSideLen)
        {
            ratio = MinAdaptiveSideLen / (float)minSide;
        }

        if (maxSide * ratio > MaxDetectorSideLen)
        {
            ratio = MaxDetectorSideLen / (float)maxSide;
        }

        int dstW = Math.Max(32, (int)MathF.Round(width * ratio / 32f) * 32);
        int dstH = Math.Max(32, (int)MathF.Round(height * ratio / 32f) * 32);
        return new ScaleParam(width, height, dstW, dstH);
    }

    internal static Rect MapBoxPointsToOriginalRect(SKPointI[] points, int padding, int origWidth, int origHeight)
    {
        if (origWidth <= 0 || origHeight <= 0 || points.Length == 0)
            return Rect.Empty;

        int minX = int.MaxValue;
        int minY = int.MaxValue;
        int maxX = int.MinValue;
        int maxY = int.MinValue;

        foreach (var pt in points)
        {
            if (pt.X < minX) minX = pt.X;
            if (pt.Y < minY) minY = pt.Y;
            if (pt.X > maxX) maxX = pt.X;
            if (pt.Y > maxY) maxY = pt.Y;
        }

        double rawLeft = minX - padding;
        double rawTop = minY - padding;
        double rawRight = maxX - padding;
        double rawBottom = maxY - padding;

        if (rawRight <= 0 || rawBottom <= 0 || rawLeft >= origWidth || rawTop >= origHeight)
            return Rect.Empty;

        double x = Math.Clamp(rawLeft, 0, Math.Max(0, origWidth - 1));
        double y = Math.Clamp(rawTop, 0, Math.Max(0, origHeight - 1));
        double right = Math.Clamp(rawRight, x + 1, origWidth);
        double bottom = Math.Clamp(rawBottom, y + 1, origHeight);
        return new Rect(x, y, right - x, bottom - y);
    }

    internal static Rect TightenVerticalInkBounds(Rect rawRect, byte[] bgraPixels, int width, int height)
    {
        if (rawRect.Height < 10 || rawRect.Width < 6 || width <= 0 || height <= 0 || bgraPixels.Length < width * height * 4)
            return rawRect;

        int x0 = Math.Clamp((int)Math.Floor(rawRect.Left), 0, width - 1);
        int y0 = Math.Clamp((int)Math.Floor(rawRect.Top), 0, height - 1);
        int x1 = Math.Clamp((int)Math.Ceiling(rawRect.Right) - 1, x0, width - 1);
        int y1 = Math.Clamp((int)Math.Ceiling(rawRect.Bottom) - 1, y0, height - 1);

        int scanX0 = x1 - x0 >= 4 ? x0 + 1 : x0;
        int scanX1 = x1 - x0 >= 4 ? x1 - 1 : x1;
        int span = scanX1 - scanX0 + 1;
        if (span < 3 || y1 - y0 < 6)
            return rawRect;

        // Estimate dominant background luminance from a 16-bucket histogram on the interior of rawRect.
        int insetY = y1 - y0 >= 6 ? 1 : 0;
        const int bucketCount = 16;
        var bucketCounts = new int[bucketCount];
        var bucketLum = new double[bucketCount];
        int stepX = Math.Max(1, span / 16);
        int stepY = Math.Max(1, (y1 - y0 + 1) / 10);

        for (int y = y0 + insetY; y <= y1 - insetY; y += stepY)
        {
            for (int x = scanX0; x <= scanX1; x += stepX)
            {
                int idx = (y * width + x) * 4;
                double lum = 0.114 * bgraPixels[idx] + 0.587 * bgraPixels[idx + 1] + 0.299 * bgraPixels[idx + 2];
                int b = Math.Clamp((int)(lum / 16.0), 0, bucketCount - 1);
                bucketCounts[b]++;
                bucketLum[b] += lum;
            }
        }

        int bestBucket = 0;
        int bestCombined = -1;
        for (int b = 0; b < bucketCount; b++)
        {
            int combined = bucketCounts[b]
                + (b > 0 ? bucketCounts[b - 1] / 2 : 0)
                + (b + 1 < bucketCount ? bucketCounts[b + 1] / 2 : 0);
            if (combined > bestCombined)
            {
                bestCombined = combined;
                bestBucket = b;
            }
        }

        double sumLum = 0;
        int count = 0;
        for (int b = Math.Max(0, bestBucket - 1); b <= Math.Min(bucketCount - 1, bestBucket + 1); b++)
        {
            sumLum += bucketLum[b];
            count += bucketCounts[b];
        }

        if (count == 0)
            return rawRect;

        double bgLum = sumLum / count;
        int minInkPixels = Math.Max(2, (int)(span * 0.02));
        int firstInkY = int.MaxValue;
        int lastInkY = int.MinValue;

        for (int y = y0; y <= y1; y++)
        {
            int inkCount = 0;
            int maxRun = 0;
            int curRun = 0;
            int rowBase = y * width;

            for (int x = scanX0; x <= scanX1; x++)
            {
                int idx = (rowBase + x) * 4;
                double lum = 0.114 * bgraPixels[idx] + 0.587 * bgraPixels[idx + 1] + 0.299 * bgraPixels[idx + 2];
                if (Math.Abs(lum - bgLum) >= 30.0)
                {
                    inkCount++;
                    curRun++;
                    if (curRun > maxRun)
                        maxRun = curRun;
                }
                else
                {
                    curRun = 0;
                }
            }

            // Exclude horizontal table border lines grazing the outer edges of the unclipped detector box.
            bool nearOuterEdge = y <= y0 + 2 || y >= y1 - 2;
            if (nearOuterEdge && span >= 18 && (double)inkCount / span >= 0.78 && (double)maxRun / span >= 0.72)
                continue;

            if (inkCount >= minInkPixels)
            {
                if (y < firstInkY) firstInkY = y;
                if (y > lastInkY) lastInkY = y;
            }
        }

        if (firstInkY > lastInkY)
            return rawRect;

        int inkHeight = lastInkY - firstInkY + 1;
        if (inkHeight < Math.Max(6.0, rawRect.Height * 0.38))
            return rawRect;

        double tightTop = Math.Max(rawRect.Top, firstInkY - 1.0);
        double tightBottom = Math.Min(rawRect.Bottom, lastInkY + 2.0);
        return new Rect(rawRect.X, tightTop, rawRect.Width, Math.Max(6.0, tightBottom - tightTop));
    }

    private static SKBitmap? CropTextBox(SKBitmap src, SKPointI[] points)
    {
        int minX = int.MaxValue;
        int minY = int.MaxValue;
        int maxX = int.MinValue;
        int maxY = int.MinValue;

        foreach (var pt in points)
        {
            if (pt.X < minX) minX = pt.X;
            if (pt.Y < minY) minY = pt.Y;
            if (pt.X > maxX) maxX = pt.X;
            if (pt.Y > maxY) maxY = pt.Y;
        }

        int left = Math.Clamp(minX, 0, Math.Max(0, src.Width - 1));
        int top = Math.Clamp(minY, 0, Math.Max(0, src.Height - 1));
        int right = Math.Clamp(maxX, left + 1, src.Width);
        int bottom = Math.Clamp(maxY, top + 1, src.Height);
        int w = right - left;
        int h = bottom - top;
        if (w <= 1 || h <= 1)
            return null;

        var crop = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Opaque));
        try
        {
            using (var canvas = new SKCanvas(crop))
            {
                canvas.DrawBitmap(src, new SKRect(left, top, right, bottom), new SKRect(0, 0, w, h));
            }

            // Rotate clearly vertical text strips 90° CW so horizontal CRNN can read them.
            if (crop.Height >= crop.Width * 1.8)
            {
                var rotated = new SKBitmap(new SKImageInfo(crop.Height, crop.Width, SKColorType.Bgra8888, SKAlphaType.Opaque));
                try
                {
                    using (var canvas = new SKCanvas(rotated))
                    {
                        canvas.Translate(rotated.Width, 0);
                        canvas.RotateDegrees(90);
                        canvas.DrawBitmap(crop, 0, 0);
                    }
                    crop.Dispose();
                    return rotated;
                }
                catch
                {
                    rotated.Dispose();
                    throw;
                }
            }

            return crop;
        }
        catch
        {
            crop.Dispose();
            throw;
        }
    }

    private static List<OcrLineBox> SortReadingOrder(List<OcrLineBox> lines) =>
        lines
            .OrderBy(l => Math.Round(l.BoundsPx.Top / 6.0))
            .ThenBy(l => l.BoundsPx.Left)
            .ToList();

    private static int CountNonWhitespace(string text)
    {
        int count = 0;
        foreach (char ch in text)
        {
            if (!char.IsWhiteSpace(ch))
                count++;
        }
        return count;
    }

    private static int CountLetters(string text)
    {
        int count = 0;
        foreach (char ch in text)
        {
            if (char.IsLetter(ch))
                count++;
        }
        return count;
    }

    private static int CountCyrillicLetters(string text)
    {
        int count = 0;
        foreach (char ch in text)
        {
            if (ch is >= '\u0400' and <= '\u04FF')
                count++;
        }
        return count;
    }

    private static int CountLatinLetters(string text)
    {
        int count = 0;
        foreach (char ch in text)
        {
            if ((ch >= 'A' && ch <= 'Z') || (ch >= 'a' && ch <= 'z') || (ch >= '\u00C0' && ch <= '\u024F'))
                count++;
        }
        return count;
    }

    private static bool ContainsCjkOrKana(string text) => CountCjkAndKana(text) > 0;

    private static int CountCjkAndKana(string text)
    {
        int count = 0;
        foreach (char ch in text)
        {
            if (ch is (>= '\u4E00' and <= '\u9FFF')
                or (>= '\u3400' and <= '\u4DBF')
                or (>= '\u3040' and <= '\u309F')
                or (>= '\u30A0' and <= '\u30FF'))
            {
                count++;
            }
        }
        return count;
    }

    private static bool ContainsHangul(string text) => CountHangul(text) > 0;

    private static int CountHangul(string text)
    {
        int count = 0;
        foreach (char ch in text)
        {
            if (ch is (>= '\uAC00' and <= '\uD7AF')
                or (>= '\u1100' and <= '\u11FF')
                or (>= '\u3130' and <= '\u318F'))
            {
                count++;
            }
        }
        return count;
    }

    private static int CountMixedCyrillicLatinTokens(string text)
    {
        int mixed = 0;
        bool hasCyr = false;
        bool hasLat = false;
        for (int i = 0; i <= text.Length; i++)
        {
            char ch = i < text.Length ? text[i] : '\0';
            if (char.IsLetter(ch))
            {
                if (ch is >= '\u0400' and <= '\u04FF') hasCyr = true;
                else if ((ch >= 'A' && ch <= 'Z') || (ch >= 'a' && ch <= 'z')) hasLat = true;
            }
            else
            {
                if (hasCyr && hasLat)
                    mixed++;
                hasCyr = false;
                hasLat = false;
            }
        }
        return mixed;
    }

    private static int CountSuspiciousArtifacts(string text)
    {
        int artifacts = 0;
        for (int i = 0; i < text.Length; i++)
        {
            char ch = text[i];
            if (ch == '\uFFFD')
                artifacts += 2;
        }
        return artifacts;
    }
}

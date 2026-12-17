using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using FokusShot.Translation;
using SkiaSharp;
using Xunit;

namespace FokusShot.Tests;

public class RapidOcrTests
{
    [Theory]
    [InlineData(null, RapidOcrService.AutoLanguageTag)]
    [InlineData("", RapidOcrService.AutoLanguageTag)]
    [InlineData("auto", RapidOcrService.AutoLanguageTag)]
    [InlineData("cyrillic", RapidOcrService.CyrillicTag)]
    [InlineData("ru-RU", RapidOcrService.CyrillicTag)]
    [InlineData("uk-UA", RapidOcrService.CyrillicTag)]
    [InlineData("kk-KZ", RapidOcrService.CyrillicTag)]
    [InlineData("latin", RapidOcrService.LatinTag)]
    [InlineData("en-US", RapidOcrService.LatinTag)]
    [InlineData("de-DE", RapidOcrService.LatinTag)]
    [InlineData("fr-FR", RapidOcrService.LatinTag)]
    [InlineData("cjk", RapidOcrService.CjkTag)]
    [InlineData("zh-Hans-CN", RapidOcrService.CjkTag)]
    [InlineData("zh-Hant-TW", RapidOcrService.CjkTag)]
    [InlineData("ja-JP", RapidOcrService.CjkTag)]
    [InlineData("korean", RapidOcrService.KoreanTag)]
    [InlineData("ko-KR", RapidOcrService.KoreanTag)]
    [InlineData("unknown-tag", RapidOcrService.AutoLanguageTag)]
    public void NormalizeOcrTag_MapsLegacyAndNewTags(string? input, string expected)
    {
        Assert.Equal(expected, RapidOcrService.NormalizeOcrTag(input));
    }

    [Fact]
    public void TranslatorHintsAndOfflineDetector_HandleScriptTagsProperly()
    {
        Assert.Null(RapidOcrService.ToTranslatorSourceHint(RapidOcrService.AutoLanguageTag));
        Assert.Null(RapidOcrService.ToTranslatorSourceHint(RapidOcrService.CyrillicTag));
        Assert.Null(RapidOcrService.ToTranslatorSourceHint(RapidOcrService.LatinTag));
        Assert.Null(RapidOcrService.ToTranslatorSourceHint(RapidOcrService.CjkTag));
        Assert.Equal("ko", RapidOcrService.ToTranslatorSourceHint(RapidOcrService.KoreanTag));

        // Even if a script tag is passed directly to OfflineLanguageDetector, it must fall back to text detection.
        Assert.Equal("zh", OfflineLanguageDetector.DetectSourceLanguage("毛重(千克)", "cjk", "ru"));
        Assert.Equal("ja", OfflineLanguageDetector.DetectSourceLanguage("これはテストです", "cjk", "ru"));
        Assert.Equal("ru", OfflineLanguageDetector.DetectSourceLanguage("Настройки", "cyrillic", "en"));
        Assert.Equal("ko", OfflineLanguageDetector.DetectSourceLanguage("안녕하세요", "korean", "ru"));

        var installed = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "zh-en", "en-ru" };
        var route = OfflineLanguageDetector.ResolveRoute("zh", "ru", installed);
        var pivot = Assert.IsType<OfflineTranslationRoute.Pivot>(route);
        Assert.Equal("zh-en", pivot.FirstPairKey);
        Assert.Equal("en-ru", pivot.SecondPairKey);
    }

    [Theory]
    [InlineData("50", "ru", TranslationSkipReason.NoLetters)]
    [InlineData("490", "ru", TranslationSkipReason.NoLetters)]
    [InlineData("475 ( )", "ru", TranslationSkipReason.NoLetters)]
    [InlineData("   ", "ru", TranslationSkipReason.NoLetters)]
    [InlineData("Настройки программы", "ru", TranslationSkipReason.AlreadyTargetLanguage)]
    [InlineData("毛重(千克)", "ru", TranslationSkipReason.None)]
    [InlineData("Hello world", "ru", TranslationSkipReason.None)]
    [InlineData("한국어", "ko", TranslationSkipReason.AlreadyTargetLanguage)]
    [InlineData("한국어", "ru", TranslationSkipReason.None)]
    public void TranslationFilter_DistinguishesNoLettersFromTargetLanguage(
        string text,
        string target,
        TranslationSkipReason expected)
    {
        Assert.Equal(expected, TranslationFilter.GetSkipReason(text, target));
        Assert.Equal(expected != TranslationSkipReason.None, TranslationFilter.ShouldSkipTranslationBeforeRequest(text, target));
    }

    [Fact]
    public void NeedsSecondaryPass_TriggersForLowConfidenceOrUnconfidentDigitsOnly()
    {
        Assert.True(RapidOcrService.NeedsSecondaryPass(null, 0.85f));
        Assert.True(RapidOcrService.NeedsSecondaryPass(new OcrScriptCandidate(RapidOcrService.LatinTag, "4#", 0.72f, 2), 0.85f));
        Assert.True(RapidOcrService.NeedsSecondaryPass(new OcrScriptCandidate(RapidOcrService.LatinTag, "50", 0.88f, 2), 0.85f));
        Assert.False(RapidOcrService.NeedsSecondaryPass(new OcrScriptCandidate(RapidOcrService.LatinTag, "490", 0.97f, 3), 0.85f, cropAspectRatio: 2.0f));
        Assert.True(RapidOcrService.NeedsSecondaryPass(new OcrScriptCandidate(RapidOcrService.LatinTag, "50", 0.98f, 2), 0.85f, cropAspectRatio: 4.5f));
        Assert.False(RapidOcrService.NeedsSecondaryPass(new OcrScriptCandidate(RapidOcrService.LatinTag, "Save changes", 0.95f, 12), 0.85f, cropAspectRatio: 6.0f));

        // CJK full recognition must beat Latin CTC-blank truncation ("() 475" vs "净重(千克) 475")
        var chosen = RapidOcrService.SelectBestCandidate(
            new[]
            {
                new OcrScriptCandidate(RapidOcrService.LatinTag, "() 475", 0.97f, 6),
                new OcrScriptCandidate(RapidOcrService.CjkTag, "净重(千克) 475", 0.93f, 10)
            });
        Assert.NotNull(chosen);
        Assert.Equal("净重(千克) 475", chosen.Text);
        Assert.Equal(RapidOcrService.CjkTag, chosen.ScriptId);
    }

    [Fact]
    public async Task RapidOcrService_AutoMode_RecognizesChineseTableEnglishRussianAndKorean()
    {
        string tempOcrDir = Path.Combine(Path.GetTempPath(), $"FokusShot-ocr-test-{Guid.NewGuid():N}");
        try
        {
            var store = new OcrModelStore(tempOcrDir);

            // 1. Chinese document table snippet matching the user's screenshot scenario (件数 / 毛重(千克) / 净重(千克) + numbers)
            var (zhPixels, zhW, zhH) = RenderLinesBitmap(
                new[] { "件数  50", "毛重(千克)  490", "净重(千克)  475" },
                sampleChar: '净',
                fontSize: 34f);

            var zhOut = await RapidOcrService.RecognizeAsync(
                zhPixels, zhW, zhH, RapidOcrService.AutoLanguageTag, store);

            string zhAll = string.Join(" ", zhOut.Lines.Select(l => l.Text));
            Assert.NotEmpty(zhOut.Lines);
            Assert.Contains("件数", zhAll);
            Assert.Contains("毛重", zhAll);
            Assert.Contains("净重", zhAll);
            Assert.Contains("50", zhAll);
            Assert.Contains("490", zhAll);
            Assert.Contains("475", zhAll);
            Assert.All(zhOut.Lines, line =>
            {
                Assert.True(line.BoundsPx.Width > 0 && line.BoundsPx.Height > 0);
                Assert.True(line.BoundsPx.Right <= zhW && line.BoundsPx.Bottom <= zhH);
            });

            // 2. English text in auto mode
            var (enPixels, enW, enH) = RenderLinesBitmap(
                new[] { "Save changes", "Settings" },
                sampleChar: 'S',
                fontSize: 32f);

            var enOut = await RapidOcrService.RecognizeAsync(
                enPixels, enW, enH, RapidOcrService.AutoLanguageTag, store);

            string enAll = string.Join(" ", enOut.Lines.Select(l => l.Text));
            Assert.Contains("Save", enAll, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("Settings", enAll, StringComparison.OrdinalIgnoreCase);

            // 3. Russian text in auto mode
            var (ruPixels, ruW, ruH) = RenderLinesBitmap(
                new[] { "Настройки программы", "Перевод области" },
                sampleChar: 'Н',
                fontSize: 32f);

            var ruOut = await RapidOcrService.RecognizeAsync(
                ruPixels, ruW, ruH, RapidOcrService.AutoLanguageTag, store);

            string ruAll = string.Join(" ", ruOut.Lines.Select(l => l.Text));
            Assert.Contains("Настройки", ruAll, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("Перевод", ruAll, StringComparison.OrdinalIgnoreCase);

            // 4. Korean text in auto mode
            var (koPixels, koW, koH) = RenderLinesBitmap(
                new[] { "안녕하세요", "번역 테스트" },
                sampleChar: '안',
                fontSize: 34f);

            var koOut = await RapidOcrService.RecognizeAsync(
                koPixels, koW, koH, RapidOcrService.AutoLanguageTag, store);

            string koAll = string.Join(" ", koOut.Lines.Select(l => l.Text));
            Assert.Contains("안녕", koAll);
        }
        finally
        {
            RapidOcrService.DisposeAll();
            if (Directory.Exists(tempOcrDir))
            {
                try { Directory.Delete(tempOcrDir, recursive: true); } catch { }
            }
        }
    }

    [Fact]
    public void TextLayoutGrouper_RespectsHorizontalAndVerticalTableBorders()
    {
        int width = 320;
        int height = 140;
        var pixels = CreateWhiteBgra(width, height);

        // Draw a horizontal table border at y = 50 and a vertical table border at x = 160
        DrawHorizontalLine(pixels, width, y: 50, x0: 10, x1: 310);
        DrawVerticalLine(pixels, width, x: 160, y0: 10, y1: 120);

        var lines = new List<OcrLineBox>
        {
            // Cell (0, 0): two wrapped lines with NO border between them -> should merge
            new("境内发货人", new Rect(16, 14, 90, 14)),
            new("深圳市公司", new Rect(16, 32, 95, 14)),
            // Cell (1, 0): below the y=50 horizontal border -> must stay separate
            new("境外收货人", new Rect(16, 56, 90, 14)),
            // Cell (0, 1): right of the x=160 vertical border -> must stay separate
            new("出境关别", new Rect(166, 14, 70, 14))
        };

        var blocks = TextLayoutGrouper.GroupLines(lines, pixels, width, height);

        Assert.Equal(3, blocks.Count);
        Assert.Equal("境内发货人深圳市公司", blocks[0].SourceText);
        Assert.Equal("出境关别", blocks[1].SourceText);
        Assert.Equal("境外收货人", blocks[2].SourceText);
    }

    [Fact]
    public void LensOverlayRenderer_DenseTableCells_StayInsideBordersAndAvoidNeighborOverlap()
    {
        int width = 360;
        int height = 120;
        var pixels = CreateWhiteBgra(width, height);

        // Table grid: vertical divider at x = 150, horizontal divider at y = 48
        DrawVerticalLine(pixels, width, x: 150, y0: 4, y1: 110);
        DrawHorizontalLine(pixels, width, y: 48, x0: 4, x1: 350);

        var blocks = new List<TextBlockRegion>
        {
            new()
            {
                SourceText = "征免性质 (101)",
                TranslatedText = "Характер налогообложения и освобождения (101)",
                BoundsPx = new Rect(10, 10, 68, 16),
                AverageLineHeightPx = 16
            },
            new()
            {
                SourceText = "许可证号",
                TranslatedText = "Номер лицензии",
                BoundsPx = new Rect(158, 10, 56, 16),
                AverageLineHeightPx = 16
            },
            new()
            {
                SourceText = "运抵国",
                TranslatedText = "Страна назначения",
                BoundsPx = new Rect(10, 54, 60, 16),
                AverageLineHeightPx = 16
            }
        };

        var typeface = new Typeface(
            new System.Windows.Media.FontFamily("Segoe UI"),
            FontStyles.Normal,
            FontWeights.Normal,
            FontStretches.Normal);

        var (fs0, rect0) = LensOverlayRenderer.ComputeBlockLayout(blocks, 0, typeface, System.Windows.Media.Brushes.Black, width, height, pixels);
        var (_, rect1) = LensOverlayRenderer.ComputeBlockLayout(blocks, 1, typeface, System.Windows.Media.Brushes.Black, width, height, pixels);
        var (_, rect2) = LensOverlayRenderer.ComputeBlockLayout(blocks, 2, typeface, System.Windows.Media.Brushes.Black, width, height, pixels);

        // Cell 0 expands into its own cell space (> 68px) but stops BEFORE the x=150 vertical border and y=48 horizontal border
        Assert.True(rect0.Width > 80, $"Expected cell 0 to use empty space inside its cell, got width {rect0.Width}");
        Assert.True(rect0.Right <= 150, $"Cell 0 crossed vertical table border at x=150 (Right={rect0.Right})");
        Assert.True(rect0.Bottom <= 48, $"Cell 0 crossed horizontal table border at y=48 (Bottom={rect0.Bottom})");
        Assert.False(rect0.IntersectsWith(rect1), "Cell 0 overlapped right neighbor cell 1");
        Assert.False(rect0.IntersectsWith(rect2), "Cell 0 overlapped lower neighbor cell 2");
        Assert.InRange(fs0, 5.0, 13.5);
    }

    [Fact]
    public void TextLayoutGrouper_PreMergesSplitRowEvenWhenRightFragmentHasSlightlySmallerTop()
    {
        // Regression for MIT License screenshot where a single line split into left/right boxes
        // with sub-pixel Y jitter (94.1 vs 93.9) caused an orphan overlapping block inside the paragraph.
        var lines = new List<OcrLineBox>
        {
            new("THE SOFTWARE IS PROVIDED AS IS, WITHOUT WARRANTY", new Rect(20, 10, 420, 16)),
            new("IMPLIED, INCLUDING BUT NOT LIMITED TO WARRANTIES.", new Rect(20, 32, 420, 16)),
            new("TORT OR OTHERWISE, ARISING FROM,", new Rect(268, 53.9, 172, 16)),
            new("LIABILITY, WHETHER IN AN ACTION OF CONTRACT,", new Rect(20, 54.1, 240, 16)),
            new("OUT OF OR IN CONNECTION WITH THE SOFTWARE.", new Rect(20, 76, 380, 16))
        };

        var blocks = TextLayoutGrouper.GroupLines(lines);

        var single = Assert.Single(blocks);
        Assert.Contains("LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,", single.SourceText);
    }

    [Fact]
    public void LensOverlayRenderer_WhiteCellWithBlackBordersStaysWhiteAndAdjacentRowDoesNotStealWidth()
    {
        int width = 300;
        int height = 100;
        var pixels = CreateWhiteBgra(width, height);

        // Draw a tight 2px black box directly around [10..120, 10..40]
        DrawHorizontalLine(pixels, width, y: 10, x0: 10, x1: 120);
        DrawHorizontalLine(pixels, width, y: 11, x0: 10, x1: 120);
        DrawHorizontalLine(pixels, width, y: 39, x0: 10, x1: 120);
        DrawHorizontalLine(pixels, width, y: 40, x0: 10, x1: 120);
        DrawVerticalLine(pixels, width, x: 10, y0: 10, y1: 40);
        DrawVerticalLine(pixels, width, x: 11, y0: 10, y1: 40);
        DrawVerticalLine(pixels, width, x: 119, y0: 10, y1: 40);
        DrawVerticalLine(pixels, width, x: 120, y0: 10, y1: 40);

        var (bg, _) = LensOverlayRenderer.SampleBlockBackground(pixels, width, height, new Rect(10, 10, 110, 30));
        Assert.True(bg.R > 240 && bg.G > 240 && bg.B > 240, $"Expected white paper background, got RGB({bg.R},{bg.G},{bg.B})");

        // Adjacent table row above (y=12..38, x=150..240) must NOT steal horizontal width from cell below (y=42..60, x=120..145)
        var blocks = new List<TextBlockRegion>
        {
            new()
            {
                SourceText = "满洲里十八里",
                TranslatedText = "Маньчжурия",
                BoundsPx = new Rect(150, 12, 90, 26),
                AverageLineHeightPx = 14
            },
            new()
            {
                SourceText = "保费",
                TranslatedText = "Премиум",
                BoundsPx = new Rect(120, 40, 26, 16),
                AverageLineHeightPx = 16
            }
        };

        var (allowed, _, _) = LensOverlayRenderer.ComputeAllowedBounds(blocks, 1, bgraPixels: null, width, height);
        Assert.True(allowed.Right > 200, $"Upper row stole width from lower cell (allowed.Right={allowed.Right})");
    }

    [Fact]
    public void LensOverlayRenderer_TightNarrowCell_FitsCountWithoutOverflow()
    {
        // Simulates narrow Chinese table cell "件数 / 50" (48x30px) with Russian "Количество позиций 50"
        int width = 200;
        int height = 100;
        var pixels = CreateWhiteBgra(width, height);
        DrawVerticalLine(pixels, width, x: 60, y0: 5, y1: 90);
        DrawHorizontalLine(pixels, width, y: 42, x0: 5, x1: 190);

        var blocks = new List<TextBlockRegion>
        {
            new()
            {
                SourceText = "件数 50",
                TranslatedText = "Количество позиций 50",
                BoundsPx = new Rect(10, 10, 46, 28),
                AverageLineHeightPx = 14
            },
            new()
            {
                SourceText = "毛重(千克) 490",
                TranslatedText = "Вес брутто (кг) 490",
                BoundsPx = new Rect(64, 10, 70, 28),
                AverageLineHeightPx = 14
            }
        };

        var typeface = new Typeface(
            new System.Windows.Media.FontFamily("Segoe UI"),
            FontStyles.Normal,
            FontWeights.Normal,
            FontStretches.Normal);

        var (fs, rect) = LensOverlayRenderer.ComputeBlockLayout(blocks, 0, typeface, System.Windows.Media.Brushes.Black, width, height, pixels);
        Assert.True(rect.Right <= 60, $"Tight cell spilled over vertical border x=60 (Right={rect.Right})");
        Assert.True(rect.Bottom <= 42, $"Tight cell spilled over horizontal border y=42 (Bottom={rect.Bottom})");
        Assert.InRange(fs, 4.5, 10.0);
    }

    [Fact]
    public void TextLayoutGrouper_DetectsFaintGrayScanLinesAndKeepsCellsSeparate()
    {
        int width = 400;
        int height = 120;
        var pixels = CreateWhiteBgra(width, height);

        // Faint gray anti-aliased table borders (RGB ~218 on 255 white, contrast = 37)
        DrawHorizontalLine(pixels, width, y: 44, x0: 8, x1: 390, gray: 218);
        DrawVerticalLine(pixels, width, x: 180, y0: 10, y1: 44, gray: 218);
        DrawVerticalLine(pixels, width, x: 240, y0: 44, y1: 80, gray: 218);

        var lines = new List<OcrLineBox>
        {
            new("监管方式 (0110)", new Rect(14, 12, 110, 14)),
            new("一般贸易", new Rect(14, 28, 70, 14)),
            new("贸易国(地区)(RUS)", new Rect(14, 48, 120, 14)),
            new("成交方式 (7)", new Rect(186, 48, 50, 14)),
            new("运费", new Rect(244, 48, 30, 14))
        };

        var blocks = TextLayoutGrouper.GroupLines(lines, pixels, width, height);
        Assert.Equal(4, blocks.Count);
        Assert.Equal("监管方式 (0110) 一般贸易", blocks[0].SourceText);
        Assert.Equal("贸易国(地区)(RUS)", blocks[1].SourceText);
        Assert.Equal("成交方式 (7)", blocks[2].SourceText);
        Assert.Equal("运费", blocks[3].SourceText);
    }

    [Fact]
    public void TextLayoutGrouper_DoesNotMergeTextLabelsWithNumericOnlyLinesBelow()
    {
        var lines = new List<OcrLineBox>
        {
            new("件数", new Rect(10, 10, 32, 14)),
            new("50", new Rect(10, 26, 22, 14)),
            new("毛重(千克)", new Rect(70, 10, 68, 14)),
            new("490", new Rect(70, 26, 28, 14)),
            new("出口日期", new Rect(170, 10, 60, 14)),
            new("20261201", new Rect(170, 26, 62, 14))
        };

        var blocks = TextLayoutGrouper.GroupLines(lines);

        Assert.Equal(6, blocks.Count);
        Assert.Equal(new[] { "件数", "毛重(千克)", "出口日期", "50", "490", "20261201" }, blocks.Select(b => b.SourceText).ToArray());
        foreach (var numBlock in blocks.Where(b => b.SourceText is "50" or "490" or "20261201"))
        {
            Assert.Equal(TranslationSkipReason.NoLetters, TranslationFilter.GetSkipReason(numBlock.SourceText, "ru"));
        }
    }

    [Fact]
    public void TextLayoutGrouper_TableMode_KeepsAllRowsSeparateWithoutBorders()
    {
        var lines = new List<OcrLineBox>
        {
            new("First line of paragraph", new Rect(10, 10, 180, 16)),
            new("Second line of paragraph", new Rect(10, 30, 180, 16)),
            new("Third line of paragraph", new Rect(10, 50, 180, 16))
        };

        var autoBlocks = TextLayoutGrouper.GroupLines(lines, bgraPixels: null, imageWidth: 0, imageHeight: 0, tableMode: false);
        Assert.Single(autoBlocks);

        var tableBlocks = TextLayoutGrouper.GroupLines(lines, bgraPixels: null, imageWidth: 0, imageHeight: 0, tableMode: true);
        Assert.Equal(3, tableBlocks.Count);
        Assert.Equal("First line of paragraph", tableBlocks[0].SourceText);
        Assert.Equal("Second line of paragraph", tableBlocks[1].SourceText);
        Assert.Equal("Third line of paragraph", tableBlocks[2].SourceText);
    }

    [Fact]
    public void LensOverlayRenderer_DarkMonospaceParagraph_DoesNotTriggerFalseGridlines()
    {
        var mitLines = new[]
        {
            "THE SOFTWARE IS PROVIDED \"AS IS\", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR",
            "IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,",
            "FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE",
            "AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER",
            "LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,",
            "OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE"
        };

        int width = 760;
        float fontSize = 14f;
        int lineStep = 21;
        int height = 40 + mitLines.Length * lineStep;

        using var typeface = SKTypeface.FromFamilyName("Consolas") ?? SKTypeface.Default;
        using var font = new SKFont(typeface, fontSize) { Subpixel = true };
        using var paint = new SKPaint
        {
            Color = new SKColor(210, 215, 224),
            IsAntialias = true
        };

        var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using var bitmap = new SKBitmap(info);
        var ocrBoxes = new List<OcrLineBox>(mitLines.Length);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(new SKColor(18, 20, 26));
            float y = 26f;
            foreach (string line in mitLines)
            {
                canvas.DrawText(line, 20f, y + fontSize, font, paint);
                float textWidth = font.MeasureText(line);
                ocrBoxes.Add(new OcrLineBox(line, new Rect(18, y, textWidth + 4, fontSize + 3)));
                y += lineStep;
            }
        }

        var pixels = new byte[width * height * 4];
        System.Runtime.InteropServices.Marshal.Copy(bitmap.GetPixels(), pixels, 0, pixels.Length);

        var blocks = TextLayoutGrouper.GroupLines(ocrBoxes, pixels, width, height, tableMode: false);
        var single = Assert.Single(blocks);

        var (allowed, isConstrained, _) = LensOverlayRenderer.ComputeAllowedBounds(blocks, 0, pixels, width, height);
        Assert.False(isConstrained, $"False gridline detected on dark monospace paragraph (allowed={allowed})");
    }

    [Fact]
    public void LensOverlayRenderer_RendersAt2xResolutionForCrispZoom()
    {
        int width = 320;
        int height = 120;
        var pixels = CreateWhiteBgra(width, height);
        var source = System.Windows.Media.Imaging.BitmapSource.Create(
            width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        source.Freeze();

        var blocks = new List<TextBlockRegion>
        {
            new()
            {
                SourceText = "件数 50",
                TranslatedText = "Количество позиций 50",
                BoundsPx = new Rect(10, 10, 50, 28),
                AverageLineHeightPx = 14
            }
        };

        var rendered = LensOverlayRenderer.Render(source, pixels, width, height, blocks);
        Assert.Equal(width * 2, rendered.PixelWidth);
        Assert.Equal(height * 2, rendered.PixelHeight);
        Assert.Equal(192.0, rendered.DpiX);
    }

    [Fact]
    public void RapidOcrService_TightenVerticalInkBounds_TrimsDetectorPaddingAndIgnoresTableBorder()
    {
        int width = 160;
        int height = 36;
        var pixels = CreateWhiteBgra(width, height);

        // Draw a horizontal black table border at y = 2 grazing the top edge of an inflated 18px box [2..20]
        DrawHorizontalLine(pixels, width, y: 2, x0: 4, x1: 155, gray: 20);

        // Draw 10px tall dark glyph strokes at y = 7..16 inside the 18px box
        for (int y = 7; y <= 16; y++)
        {
            for (int x = 20; x <= 75; x += 7)
            {
                int idx = (y * width + x) * 4;
                pixels[idx] = 15;
                pixels[idx + 1] = 15;
                pixels[idx + 2] = 15;
                pixels[idx + 3] = 255;
                if (x + 1 <= 75)
                {
                    int idx2 = (y * width + x + 1) * 4;
                    pixels[idx2] = 15;
                    pixels[idx2 + 1] = 15;
                    pixels[idx2 + 2] = 15;
                    pixels[idx2 + 3] = 255;
                }
            }
        }

        var rawRect = new Rect(10, 2, 100, 18);
        var tightened = RapidOcrService.TightenVerticalInkBounds(rawRect, pixels, width, height);

        Assert.True(tightened.Top >= 5.0, $"Table border at y=2 was not excluded (Top={tightened.Top})");
        Assert.InRange(tightened.Height, 11.0, 14.0);
        Assert.True(tightened.Bottom <= 19.0, $"Bottom padding was not trimmed (Bottom={tightened.Bottom})");
    }

    [Fact]
    public void MapBoxPointsToOriginalRect_DiscardsBoxesEntirelyInsideBorderPadding()
    {
        const int padding = 40;
        const int origWidth = 200;
        const int origHeight = 100;

        static SKPointI[] MakeBox(int x0, int y0, int x1, int y1) =>
            new[] { new SKPointI(x0, y0), new SKPointI(x1, y0), new SKPointI(x1, y1), new SKPointI(x0, y1) };

        // Entirely in left, top, right, and bottom border padding regions -> must be discarded
        Assert.True(RapidOcrService.MapBoxPointsToOriginalRect(MakeBox(4, 50, 40, 70), padding, origWidth, origHeight).IsEmpty);
        Assert.True(RapidOcrService.MapBoxPointsToOriginalRect(MakeBox(50, 5, 120, 40), padding, origWidth, origHeight).IsEmpty);
        Assert.True(RapidOcrService.MapBoxPointsToOriginalRect(MakeBox(240, 50, 275, 70), padding, origWidth, origHeight).IsEmpty);
        Assert.True(RapidOcrService.MapBoxPointsToOriginalRect(MakeBox(50, 140, 120, 175), padding, origWidth, origHeight).IsEmpty);

        // Box crossing left edge into original image -> clamped cleanly to [0..x]
        var edgeBox = RapidOcrService.MapBoxPointsToOriginalRect(MakeBox(30, 50, 70, 70), padding, origWidth, origHeight);
        Assert.False(edgeBox.IsEmpty);
        Assert.Equal(new Rect(0, 10, 30, 20), edgeBox);

        // Box fully inside original image
        var insideBox = RapidOcrService.MapBoxPointsToOriginalRect(MakeBox(50, 60, 150, 90), padding, origWidth, origHeight);
        Assert.False(insideBox.IsEmpty);
        Assert.Equal(new Rect(10, 20, 100, 30), insideBox);
    }

    [Fact]
    public void TextLayoutGrouper_DoesNotFalseSplitOnCapitalLetterStemAndSeparatesCopyrightLine()
    {
        // 1. Capital letter stem ('D' at end of PROVIDED) must NOT trigger a vertical table separator
        int width = 620;
        int height = 44;
        using var typeface = SKTypeface.FromFamilyName("Consolas") ?? SKTypeface.Default;
        using var font = new SKFont(typeface, 13f) { Subpixel = true };
        using var paint = new SKPaint { Color = new SKColor(220, 224, 232), IsAntialias = true };

        var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using var bitmap = new SKBitmap(info);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(new SKColor(18, 20, 26));
            canvas.DrawText("THE SOFTWARE IS PROVIDED \"AS IS\", WITHOUT WARRANTY", 12f, 26f, font, paint);
        }

        var pixels = new byte[width * height * 4];
        Marshal.Copy(bitmap.GetPixels(), pixels, 0, pixels.Length);

        float leftW = font.MeasureText("THE SOFTWARE IS PROVIDED");
        float rightStart = 12f + font.MeasureText("THE SOFTWARE IS PROVIDED ");
        float rightW = font.MeasureText("\"AS IS\", WITHOUT WARRANTY");

        var splitLines = new List<OcrLineBox>
        {
            new("THE SOFTWARE IS PROVIDED", new Rect(12, 14, leftW, 14)),
            new("\"AS IS\", WITHOUT WARRANTY", new Rect(rightStart, 14, rightW, 14))
        };

        var merged = TextLayoutGrouper.GroupLines(splitLines, pixels, width, height, tableMode: false);
        var single = Assert.Single(merged);
        Assert.Equal("THE SOFTWARE IS PROVIDED \"AS IS\", WITHOUT WARRANTY", single.SourceText);

        // 2. Standalone short Copyright line above a blank line must NOT merge into the wider paragraph below
        var licenseLines = new List<OcrLineBox>
        {
            new("Copyright (c) 2026 patlf", new Rect(12, 10, 140, 11)),
            new("Permission is hereby granted, free of charge, to any person obtaining a copy", new Rect(12, 28, 420, 11)),
            new("of this software and associated documentation files.", new Rect(12, 42, 310, 11))
        };

        var licenseBlocks = TextLayoutGrouper.GroupLines(licenseLines, bgraPixels: null, imageWidth: 0, imageHeight: 0, tableMode: false);
        Assert.Equal(2, licenseBlocks.Count);
        Assert.Equal("Copyright (c) 2026 patlf", licenseBlocks[0].SourceText);
        Assert.StartsWith("Permission is hereby granted", licenseBlocks[1].SourceText);
    }

    [Fact]
    public void LensOverlayRenderer_HarmonizesTableFontSizesAcrossPeerCells()
    {
        var blocks = new List<TextBlockRegion>
        {
            // Large document title (height 26 -> should stay large and NOT be shrunk to body table size)
            new()
            {
                SourceText = "中华人民共和国海关出口货物报关单",
                TranslatedText = "Таможенная декларация на экспорт",
                BoundsPx = new Rect(100, 6, 480, 26),
                AverageLineHeightPx = 26
            },
            // 4 dense table cells with long Russian translations (shrink to ~7.5-9px)
            new()
            {
                SourceText = "贸易国(地区)(RUS)",
                TranslatedText = "Торговая страна (регион) (RUS)",
                BoundsPx = new Rect(10, 44, 120, 12),
                AverageLineHeightPx = 12
            },
            new()
            {
                SourceText = "运抵国(地区)(RUS)",
                TranslatedText = "Страна назначения (регион) (RUS)",
                BoundsPx = new Rect(140, 44, 120, 12),
                AverageLineHeightPx = 12
            },
            new()
            {
                SourceText = "监管方式(0110)",
                TranslatedText = "Метод таможенного надзора (0110)",
                BoundsPx = new Rect(270, 44, 120, 12),
                AverageLineHeightPx = 12
            },
            new()
            {
                SourceText = "征免性质(101)",
                TranslatedText = "Характер налогообложения и освобождения (101)",
                BoundsPx = new Rect(400, 44, 120, 12),
                AverageLineHeightPx = 12
            },
            // 2 short-value cells right below (height 13 -> without harmonization would jump to 11.5px, far larger than 7.5-8.5px peers)
            new()
            {
                SourceText = "俄罗斯",
                TranslatedText = "Россия",
                BoundsPx = new Rect(10, 62, 120, 13),
                AverageLineHeightPx = 13
            },
            new()
            {
                SourceText = "Topway_003T",
                TranslatedText = "Топвей 003Т",
                BoundsPx = new Rect(140, 62, 120, 13),
                AverageLineHeightPx = 13
            }
        };

        var layouts = LensOverlayRenderer.ComputeHarmonizedBlockLayouts(blocks, new Typeface("Segoe UI"), 620, 120);

        double titleFs = layouts.First(l => l.BlockIndex == 0).FontSize;
        var peerLongFs = layouts.Where(l => l.BlockIndex is >= 1 and <= 4).Select(l => l.FontSize).OrderBy(x => x).ToList();
        double peerMedian = peerLongFs[peerLongFs.Count / 2];
        double shortRuFs = layouts.First(l => l.BlockIndex == 5).FontSize;
        double shortTopwayFs = layouts.First(l => l.BlockIndex == 6).FontSize;

        Assert.True(titleFs >= 18.0, $"Document title was unexpectedly shrunk (titleFs={titleFs})");
        Assert.True(shortRuFs <= peerMedian * 1.25 + 0.5, $"Short cell 'Россия' jumped too large ({shortRuFs} vs median {peerMedian})");
        Assert.True(shortTopwayFs <= peerMedian * 1.25 + 0.5, $"Short cell 'Топвей 003Т' jumped too large ({shortTopwayFs} vs median {peerMedian})");
    }

    [Fact]
    public void TextLayoutGrouper_FullMitLicense_MergesAllCapsParagraphAndKeepsProseFontSize()
    {
        var lines = new List<OcrLineBox>
        {
            new("MIT License", new Rect(20, 16, 84, 11)),
            new("Copyright (c) 2026 patlf", new Rect(20, 48, 164, 12)),

            // 7-line lowercase paragraph (inkHeight = 13, lineStep = 21 -> gapY = 8)
            new("Permission is hereby granted, free of charge, to any person obtaining a copy", new Rect(20, 82, 488, 13)),
            new("of this software and associated documentation files (the \"Software\"), to deal", new Rect(20, 103, 494, 13)),
            new("in the Software without restriction, including without limitation the rights", new Rect(20, 124, 486, 13)),
            new("to use, copy, modify, merge, publish, distribute, sublicense, and/or sell", new Rect(20, 145, 470, 13)),
            new("copies of the Software, and to permit persons to whom the Software is", new Rect(20, 166, 444, 13)),
            new("furnished to do so, subject to the following conditions:", new Rect(20, 187, 362, 13)),

            // Blank line (gapY = 23) -> 2-line notice
            new("The above copyright notice and this permission notice shall be included in all", new Rect(20, 223, 500, 13)),
            new("copies or substantial portions of the Software.", new Rect(20, 244, 304, 13)),

            // Blank line (gapY = 23) -> 7-line ALL-CAPS paragraph (tightened inkHeight = 10, lineStep = 21 -> gapY = 11)
            new("THE SOFTWARE IS PROVIDED \"AS IS\", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR", new Rect(20, 280, 476, 10)),
            new("IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,", new Rect(20, 301, 464, 10)),
            new("FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE", new Rect(20, 322, 482, 10)),
            new("AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER", new Rect(20, 343, 450, 10)),
            new("LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,", new Rect(20, 364, 496, 10)),
            new("OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE", new Rect(20, 385, 496, 10)),
            new("SOFTWARE.", new Rect(20, 406, 62, 10))
        };

        var blocks = TextLayoutGrouper.GroupLines(lines, bgraPixels: null, imageWidth: 0, imageHeight: 0, tableMode: false);

        Assert.Equal(5, blocks.Count);
        Assert.Equal("MIT License", blocks[0].SourceText);
        Assert.Equal("Copyright (c) 2026 patlf", blocks[1].SourceText);
        Assert.StartsWith("Permission is hereby granted", blocks[2].SourceText);
        Assert.StartsWith("The above copyright notice", blocks[3].SourceText);
        Assert.StartsWith("THE SOFTWARE IS PROVIDED", blocks[4].SourceText);
        Assert.EndsWith("DEALINGS IN THE SOFTWARE.", blocks[4].SourceText);

        // Verify prose sizing stays natural (~12.5-15px) and paragraphs never overlap vertically
        blocks[0].TranslatedText = "Лицензия MIT";
        blocks[1].TranslatedText = "Авторское право (c) 2026 patlf";
        blocks[2].TranslatedText = "Настоящим бесплатно любому лицу, получившему копию данного программного обеспечения и связанных с ним файлов документации, разрешается работать с Программным обеспечением без ограничений, включая права на использование, копирование, изменение, слияние, публикацию, распространение и продажу копий.";
        blocks[3].TranslatedText = "Вышеупомянутое уведомление об авторских правах и данное уведомление о разрешении должны быть включены во все копии или существенные части Программного обеспечения.";
        blocks[4].TranslatedText = "ПРОГРАММНОЕ ОБЕСПЕЧЕНИЕ ПРЕДОСТАВЛЯЕТСЯ «КАК ЕСТЬ», БЕЗ КАКИХ-ЛИБО ГАРАНТИЙ, ЯВНЫХ ИЛИ ПОДРАЗУМЕВАЕМЫХ, ВКЛЮЧАЯ, НО НЕ ОГРАНИЧИВАЯСЬ, ГАРАНТИЯМИ ТОВАРНОЙ ПРИГОДНОСТИ, ПРИГОДНОСТИ ДЛЯ ОПРЕДЕЛЁННОЙ ЦЕЛИ И НЕНАРУШЕНИЯ ПРАВ. НИ В КОЕМ СЛУЧАЕ АВТОРЫ НЕ НЕСУТ ОТВЕТСТВЕННОСТИ ЗА ЛЮБЫЕ ПРЕТЕНЗИИ ИЛИ УБЫТКИ.";

        var layouts = LensOverlayRenderer.ComputeHarmonizedBlockLayouts(blocks, new Typeface("Segoe UI"), 560, 460);
        Assert.Equal(5, layouts.Count);
        Assert.InRange(layouts[2].FontSize, 12.0, 16.0);
        Assert.InRange(layouts[4].FontSize, 12.0, 16.0);
        for (int i = 0; i < layouts.Count - 1; i++)
        {
            Assert.True(layouts[i].DrawRect.Bottom <= layouts[i + 1].DrawRect.Top + 0.5,
                $"Prose block {i} ({layouts[i].DrawRect}) overlapped block {i + 1} ({layouts[i + 1].DrawRect})");
        }
    }

    [Fact]
    public void LensOverlayRenderer_TwoLayerRender_LowerRowNeverSlicesUpperRowText()
    {
        int width = 320;
        int height = 70;
        var pixels = CreateWhiteBgra(width, height);
        // Vertical table border at x = 210 so upperBlock uses the exact same constrained cell font size both alone and stacked
        DrawVerticalLine(pixels, width, x: 210, y0: 4, y1: 64);
        var source = System.Windows.Media.Imaging.BitmapSource.Create(
            width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        source.Freeze();

        var upperBlock = new TextBlockRegion
        {
            SourceText = "运输方式 (4)",
            TranslatedText = "Способы транспортировки (4)",
            BoundsPx = new Rect(10, 10, 185, 10),
            AverageLineHeightPx = 10
        };
        var lowerBlock = new TextBlockRegion
        {
            SourceText = "公路运输",
            TranslatedText = "автомобильный транспорт",
            BoundsPx = new Rect(10, 24, 185, 10),
            AverageLineHeightPx = 10
        };

        var singleRendered = LensOverlayRenderer.Render(source, pixels, width, height, new[] { upperBlock });
        var stackedRendered = LensOverlayRenderer.Render(source, pixels, width, height, new[] { upperBlock, lowerBlock });

        // Count dark ink pixels in the upper row's band (scaled 2x: y in [18..45], x < 410 excluding the x=210 border):
        // when stacked, the lower row's opaque white background must preserve ~100% of the upper row's glyph & descender ink.
        int darkAlone = CountDarkPixelsInBand(singleRendered, yStartPx: 18, yEndPx: 45, xMaxPx: 410);
        int darkStacked = CountDarkPixelsInBand(stackedRendered, yStartPx: 18, yEndPx: 45, xMaxPx: 410);

        Assert.True(darkAlone > 200, $"Expected visible upper-row text, got {darkAlone} dark pixels");
        Assert.True(darkStacked >= (int)(darkAlone * 0.98),
            $"Lower row background sliced upper row text (darkStacked={darkStacked} vs darkAlone={darkAlone})");
    }

    [Fact]
    public void LensOverlayRenderer_HarmonizesTableFontSizes_EvenWhenShortValuesOutnumberLongHeaders()
    {
        // Simulates Таблица mode where >50% of cells are short 1-word values ("Россия", "Топвей_003Т", "Премиум", "Дата")
        var blocks = new List<TextBlockRegion>
        {
            new()
            {
                SourceText = "中华人民共和国海关出口货物报关单",
                TranslatedText = "Таможенная декларация на экспорт",
                BoundsPx = new Rect(80, 6, 480, 26),
                AverageLineHeightPx = 26
            },
            new()
            {
                SourceText = "运输方式 (4)",
                TranslatedText = "Способы транспортировки (4)",
                BoundsPx = new Rect(10, 44, 105, 11),
                AverageLineHeightPx = 11
            },
            new()
            {
                SourceText = "监管方式 (0110)",
                TranslatedText = "Метод таможенного надзора (0110)",
                BoundsPx = new Rect(125, 44, 105, 11),
                AverageLineHeightPx = 11
            },
            new()
            {
                SourceText = "征免性质 (101)",
                TranslatedText = "Характер освобождения от налога (101)",
                BoundsPx = new Rect(240, 44, 105, 11),
                AverageLineHeightPx = 11
            },
            // 4 short cells (>50% of the 7 peer table blocks!)
            new()
            {
                SourceText = "俄罗斯",
                TranslatedText = "Россия",
                BoundsPx = new Rect(10, 62, 105, 13),
                AverageLineHeightPx = 13
            },
            new()
            {
                SourceText = "Topway_003T",
                TranslatedText = "Топвей_003Т",
                BoundsPx = new Rect(125, 62, 105, 13),
                AverageLineHeightPx = 13
            },
            new()
            {
                SourceText = "保费",
                TranslatedText = "Премиум",
                BoundsPx = new Rect(240, 62, 105, 13),
                AverageLineHeightPx = 13
            },
            new()
            {
                SourceText = "备注",
                TranslatedText = "Примечания",
                BoundsPx = new Rect(355, 62, 140, 13),
                AverageLineHeightPx = 13
            }
        };

        var layouts = LensOverlayRenderer.ComputeHarmonizedBlockLayouts(blocks, new Typeface("Segoe UI"), 560, 120);
        double titleFs = layouts.First(l => l.BlockIndex == 0).FontSize;
        var shortFonts = layouts.Where(l => l.BlockIndex >= 4).Select(l => l.FontSize).ToList();

        Assert.True(titleFs >= 18.0, $"Title shrunk unexpectedly ({titleFs})");
        Assert.All(shortFonts, fs => Assert.InRange(fs, 8.0, 9.5));
    }

    [Fact]
    public void TextLayoutGrouper_MitLicenseWithTabsCommaSplitsAndShortXHeightWords_MergesWholeParagraphs()
    {
        var lines = new List<OcrLineBox>
        {
            // Top GitHub-style header tabs (2-item row at the top of the image)
            new("README", new Rect(22, 12, 48, 11)),
            new("MIT license", new Rect(96, 12, 72, 11)),

            // License title & copyright
            new("MIT License", new Rect(20, 56, 78, 10)),
            new("Copyright (c) 2026 patlf", new Rect(20, 86, 148, 11)),

            // 6-line paragraph 1 with comma-induced horizontal splits (gapX ~18px > 1.5*h)
            new("Permission is hereby granted, free of charge, to any person obtaining a copy", new Rect(20, 118, 460, 11)),
            new("of this software and associated documentation files (the \"Software\"), to deal", new Rect(20, 137, 468, 11)),
            new("in the Software without restriction,", new Rect(20, 156, 206, 11)),
            new("including without limitation the rights", new Rect(244, 156, 226, 11)),
            new("to use, copy, modify, merge, publish, distribute, sublicense, and/or sell", new Rect(20, 175, 444, 11)),
            new("copies of the Software, and to permit persons to whom the Software is", new Rect(20, 194, 420, 11)),
            new("furnished to do so,", new Rect(20, 213, 116, 11)),
            new("subject to the following conditions:", new Rect(154, 213, 206, 11)),

            // Blank line -> 2-line paragraph 2 with short x-height "or" fragment (h=6.5 between h=11 and h=12)
            new("The above copyright notice and this permission notice shall be included in all", new Rect(20, 248, 470, 11)),
            new("copies", new Rect(20, 267, 38, 11)),
            new("or", new Rect(68, 270.5, 14, 6.5)),
            new("substantial portions of the Software.", new Rect(92, 266.5, 216, 12)),

            // Blank line -> 7-line 96-DPI ALL-CAPS paragraph 3 (tightened h=8, lineStep=19, gapY=11) with mid-line split
            new("THE SOFTWARE IS PROVIDED \"AS IS\",", new Rect(20, 302, 208, 8)),
            new("WITHOUT WARRANTY OF ANY KIND, EXPRESS OR", new Rect(244, 302, 246, 8)),
            new("IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,", new Rect(20, 321, 446, 8)),
            new("FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE", new Rect(20, 340, 468, 8)),
            new("AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER", new Rect(20, 359, 434, 8)),
            new("LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,", new Rect(20, 378, 474, 8)),
            new("OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE", new Rect(20, 397, 474, 8)),
            new("SOFTWARE.", new Rect(20, 416, 56, 8))
        };

        var blocks = TextLayoutGrouper.GroupLines(lines, bgraPixels: null, imageWidth: 0, imageHeight: 0, tableMode: false);

        Assert.Equal(7, blocks.Count);
        Assert.Equal("README", blocks[0].SourceText);
        Assert.Equal("MIT license", blocks[1].SourceText);
        Assert.Equal("MIT License", blocks[2].SourceText);
        Assert.Equal("Copyright (c) 2026 patlf", blocks[3].SourceText);
        Assert.StartsWith("Permission is hereby granted", blocks[4].SourceText);
        Assert.Contains("in the Software without restriction, including without limitation the rights", blocks[4].SourceText);
        Assert.EndsWith("furnished to do so, subject to the following conditions:", blocks[4].SourceText);
        Assert.StartsWith("The above copyright notice", blocks[5].SourceText);
        Assert.Contains("copies or substantial portions of the Software.", blocks[5].SourceText);
        Assert.StartsWith("THE SOFTWARE IS PROVIDED \"AS IS\", WITHOUT WARRANTY", blocks[6].SourceText);
        Assert.EndsWith("DEALINGS IN THE SOFTWARE.", blocks[6].SourceText);
    }

    [Fact]
    public async Task RapidOcrService_RealDarkMonospaceMitLicense_GroupsWholeParagraphsWithUniformBackground()
    {
        string tempOcrDir = Path.Combine(Path.GetTempPath(), $"FokusShot-ocr-mit-{Guid.NewGuid():N}");
        try
        {
            var store = new OcrModelStore(tempOcrDir);
            int width = 760;
            int height = 520;
            float fontSize = 13f;
            float lineStep = 20f;

            using var typeface = SKTypeface.FromFamilyName("Consolas") ?? SKTypeface.Default;
            using var font = new SKFont(typeface, fontSize) { Subpixel = true };
            using var paint = new SKPaint { Color = new SKColor(230, 237, 243), IsAntialias = true };
            using var tabPaint = new SKPaint { Color = new SKColor(180, 188, 198), IsAntialias = true };

            var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque);
            using var bitmap = new SKBitmap(info);
            using (var canvas = new SKCanvas(bitmap))
            {
                canvas.Clear(new SKColor(13, 17, 23));

                canvas.DrawText("README", 28f, 28f, font, tabPaint);
                canvas.DrawText("MIT license", 118f, 28f, font, paint);

                float y = 70f;
                canvas.DrawText("MIT License", 24f, y, font, paint);
                y += lineStep * 2f;
                canvas.DrawText("Copyright (c) 2026 patlf", 24f, y, font, paint);
                y += lineStep * 2f;

                string[] p1 =
                {
                    "Permission is hereby granted, free of charge, to any person obtaining a copy",
                    "of this software and associated documentation files (the \"Software\"), to deal",
                    "in the Software without restriction, including without limitation the rights",
                    "to use, copy, modify, merge, publish, distribute, sublicense, and/or sell",
                    "copies of the Software, and to permit persons to whom the Software is",
                    "furnished to do so, subject to the following conditions:"
                };
                foreach (string l in p1)
                {
                    canvas.DrawText(l, 24f, y, font, paint);
                    y += lineStep;
                }

                y += lineStep;
                string[] p2 =
                {
                    "The above copyright notice and this permission notice shall be included in all",
                    "copies or substantial portions of the Software."
                };
                foreach (string l in p2)
                {
                    canvas.DrawText(l, 24f, y, font, paint);
                    y += lineStep;
                }

                y += lineStep;
                string[] p3 =
                {
                    "THE SOFTWARE IS PROVIDED \"AS IS\", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR",
                    "IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,",
                    "FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE",
                    "AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER",
                    "LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,",
                    "OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE",
                    "SOFTWARE."
                };
                foreach (string l in p3)
                {
                    canvas.DrawText(l, 24f, y, font, paint);
                    y += lineStep;
                }
            }

            var pixels = new byte[width * height * 4];
            Marshal.Copy(bitmap.GetPixels(), pixels, 0, pixels.Length);

            var ocrOutput = await RapidOcrService.RecognizeAsync(
                pixels, width, height, RapidOcrService.LatinTag, store);
            var blocks = TextLayoutGrouper.GroupLines(ocrOutput.Lines, pixels, width, height, tableMode: false);

            Assert.Contains(blocks, b =>
                b.SourceText.Contains("to deal in the Software", StringComparison.OrdinalIgnoreCase) &&
                b.SourceText.Contains("subject to the following conditions", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(blocks, b =>
                b.SourceText.Contains("in all copies or substantial portions", StringComparison.OrdinalIgnoreCase));
            var allCapsBlock = Assert.Single(blocks, b =>
                b.SourceText.Contains("IN NO EVENT SHALL THE", StringComparison.OrdinalIgnoreCase));
            Assert.Contains("AUTHORS OR COPYRIGHT HOLDERS", allCapsBlock.SourceText, StringComparison.OrdinalIgnoreCase);

            foreach (var b in blocks)
            {
                var (_, stdDev) = LensOverlayRenderer.SampleBlockBackground(pixels, width, height, b.BoundsPx);
                Assert.True(stdDev < 34.0, $"Expected uniform dark background for '{b.SourceText}', got stdDev={stdDev:F2}");
            }

            foreach (var b in blocks)
                b.TranslatedText = b.SourceText;

            var source = System.Windows.Media.Imaging.BitmapSource.Create(
                width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
            source.Freeze();
            var rendered = LensOverlayRenderer.Render(source, pixels, width, height, blocks);
            Assert.True(rendered.PixelWidth > 0 && rendered.PixelHeight > 0);
        }
        finally
        {
            RapidOcrService.DisposeAll();
            if (Directory.Exists(tempOcrDir))
            {
                try { Directory.Delete(tempOcrDir, recursive: true); } catch { }
            }
        }
    }

    [Fact]
    public void TextLayoutGrouper_MixedHeaderAndCjkParagraph_AndTwoColumnProse_AndBorderlessTable()
    {
        // 1. Top 2-item header + CJK multi-line paragraph with fullwidth comma '，'
        var cjkLines = new List<OcrLineBox>
        {
            new("概述", new Rect(20, 10, 32, 14)),
            new("许可证", new Rect(76, 10, 48, 14)),
            new("特此免费授予任何获得本软件副本，", new Rect(20, 46, 260, 14)),
            new("及相关文档文件的人员不受限制地处理本软件的权利，", new Rect(20, 68, 340, 14)),
            new("包括使用、复制和修改的权利。", new Rect(20, 90, 220, 14))
        };
        var cjkBlocks = TextLayoutGrouper.GroupLines(cjkLines);
        Assert.Equal(3, cjkBlocks.Count);
        Assert.Equal("概述", cjkBlocks[0].SourceText);
        Assert.Equal("许可证", cjkBlocks[1].SourceText);
        Assert.Equal("特此免费授予任何获得本软件副本，及相关文档文件的人员不受限制地处理本软件的权利，包括使用、复制和修改的权利。", cjkBlocks[2].SourceText);

        // 2. Side-by-side 2-column prose (w=260 each) -> 2 merged paragraph blocks (one per column)
        var twoColLines = new List<OcrLineBox>
        {
            new("First column line one continues cleanly", new Rect(20, 20, 260, 12)),
            new("Second column line one continues cleanly", new Rect(320, 20, 260, 12)),
            new("to the second line of column one.", new Rect(20, 40, 240, 12)),
            new("to the second line of column two.", new Rect(320, 40, 240, 12))
        };
        var twoColBlocks = TextLayoutGrouper.GroupLines(twoColLines);
        Assert.Equal(2, twoColBlocks.Count);
        Assert.Equal("First column line one continues cleanly to the second line of column one.", twoColBlocks[0].SourceText);
        Assert.Equal("Second column line one continues cleanly to the second line of column two.", twoColBlocks[1].SourceText);

        // 3. Borderless 3-column text table (gapY=8, h=12 -> 0.67*h > 0.48*h) -> stays 6 separate cells
        var tableLines = new List<OcrLineBox>
        {
            new("Name", new Rect(20, 20, 50, 12)),
            new("City", new Rect(140, 20, 40, 12)),
            new("Role", new Rect(260, 20, 40, 12)),
            new("Alice", new Rect(20, 40, 46, 12)),
            new("Berlin", new Rect(140, 40, 48, 12)),
            new("Lead", new Rect(260, 40, 42, 12))
        };
        var tableBlocks = TextLayoutGrouper.GroupLines(tableLines);
        Assert.Equal(6, tableBlocks.Count);
    }

    [Fact]
    public void LensOverlayRenderer_BottomEdgeConstrainedCell_DoesNotThrowArgumentException()
    {
        int width = 200;
        int height = 100;
        var pixels = CreateWhiteBgra(width, height);
        var source = System.Windows.Media.Imaging.BitmapSource.Create(
            width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        source.Freeze();

        var blocks = new List<TextBlockRegion>
        {
            new()
            {
                SourceText = "件",
                TranslatedText = "Очень длинный перевод ячейки у нижнего края изображения",
                BoundsPx = new Rect(10, 92, 40, 8),
                AverageLineHeightPx = 8
            },
            new()
            {
                SourceText = "数量",
                TranslatedText = "Кол-во",
                BoundsPx = new Rect(60, 92, 50, 8),
                AverageLineHeightPx = 8
            }
        };

        var (_, drawRect) = LensOverlayRenderer.ComputeBlockLayout(
            blocks,
            0,
            new Typeface("Segoe UI"),
            System.Windows.Media.Brushes.Black,
            width,
            height,
            pixels);

        Assert.True(drawRect.Bottom <= height + 0.5, $"DrawRect exceeded image bottom ({drawRect.Bottom} > {height})");

        var rendered = LensOverlayRenderer.Render(source, pixels, width, height, blocks);
        Assert.True(rendered.PixelWidth > 0 && rendered.PixelHeight > 0);
    }

    [Fact]
    public async Task OcrModelStore_ReextractsDictionaryWhenModelStampChanges()
    {
        string tempOcrDir = Path.Combine(Path.GetTempPath(), $"FokusShot-ocr-dict-{Guid.NewGuid():N}");
        try
        {
            var store = new OcrModelStore(tempOcrDir);
            var first = await store.EnsureModelReadyAsync(RapidOcrService.LatinTag, requiresDictionary: true);
            Assert.False(string.IsNullOrEmpty(first.DictionaryPath));

            await File.WriteAllTextAsync(first.DictionaryPath!, "stale");
            await File.WriteAllTextAsync(first.ModelPath + ".sha256", "00000000");

            var second = await store.EnsureModelReadyAsync(RapidOcrService.LatinTag, requiresDictionary: true);
            Assert.Equal(first.DictionaryPath, second.DictionaryPath);
            string refreshedDict = await File.ReadAllTextAsync(second.DictionaryPath!);
            Assert.NotEqual("stale", refreshedDict);
            Assert.True(File.ReadAllLines(second.DictionaryPath!).Length > 50);
        }
        finally
        {
            if (Directory.Exists(tempOcrDir))
            {
                try { Directory.Delete(tempOcrDir, recursive: true); } catch { }
            }
        }
    }

    [Fact]
    public async Task RapidOcrService_RecoversFromCorruptedCachedOnnxAndDictionary()
    {
        string tempOcrDir = Path.Combine(Path.GetTempPath(), $"FokusShot-ocr-heal-{Guid.NewGuid():N}");
        try
        {
            RapidOcrService.DisposeAll();
            var store = new OcrModelStore(tempOcrDir);
            var det = await store.EnsureModelReadyAsync("det", requiresDictionary: false);
            var latin = await store.EnsureModelReadyAsync(RapidOcrService.LatinTag, requiresDictionary: true);

            // Corrupt cached files on disk while keeping valid .sha256 stamps to simulate disk corruption.
            await File.WriteAllBytesAsync(det.ModelPath, new byte[] { 1, 2, 3, 4 });
            await File.WriteAllBytesAsync(latin.ModelPath, new byte[] { 5, 6, 7, 8 });
            await File.WriteAllTextAsync(latin.DictionaryPath!, "broken");

            var (pixels, w, h) = RenderLinesBitmap(new[] { "Save changes" }, sampleChar: 'S', fontSize: 32f);
            var output = await RapidOcrService.RecognizeAsync(pixels, w, h, RapidOcrService.LatinTag, store);

            string recognized = string.Join(" ", output.Lines.Select(l => l.Text));
            Assert.Contains("Save", recognized, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            RapidOcrService.DisposeAll();
            if (Directory.Exists(tempOcrDir))
            {
                try { Directory.Delete(tempOcrDir, recursive: true); } catch { }
            }
        }
    }

    [Fact]
    public async Task RapidOcrService_DisposeAllDuringActiveOperation_DefersDisposalUntilEndActivity()
    {
        string tempOcrDir = Path.Combine(Path.GetTempPath(), $"FokusShot-ocr-dispose-{Guid.NewGuid():N}");
        try
        {
            RapidOcrService.DisposeAll();
            var store = new OcrModelStore(tempOcrDir);
            var (pixels, w, h) = RenderLinesBitmap(new[] { "Save" }, sampleChar: 'S', fontSize: 32f);
            await RapidOcrService.RecognizeAsync(pixels, w, h, RapidOcrService.LatinTag, store);

            Assert.True(RapidOcrService.HasLoadedEngines);

            RapidOcrService.BeginActivity();
            RapidOcrService.DisposeAll();
            Assert.True(RapidOcrService.HasLoadedEngines);

            RapidOcrService.EndActivity();
            Assert.False(RapidOcrService.HasLoadedEngines);
            Assert.False(RapidOcrService.HasIdleTimer);
        }
        finally
        {
            RapidOcrService.DisposeAll();
            if (Directory.Exists(tempOcrDir))
            {
                try { Directory.Delete(tempOcrDir, recursive: true); } catch { }
            }
        }
    }

    private static int CountDarkPixelsInBand(System.Windows.Media.Imaging.BitmapSource bmp, int yStartPx, int yEndPx, int? xMaxPx = null)
    {
        int w = bmp.PixelWidth;
        int h = bmp.PixelHeight;
        int stride = w * 4;
        var buf = new byte[stride * h];
        bmp.CopyPixels(buf, stride, 0);

        int y0 = Math.Clamp(yStartPx, 0, h - 1);
        int y1 = Math.Clamp(yEndPx, y0, h - 1);
        int x1 = Math.Clamp(xMaxPx ?? (w - 1), 0, w - 1);
        int dark = 0;
        for (int y = y0; y <= y1; y++)
        {
            for (int x = 0; x <= x1; x++)
            {
                int idx = y * stride + x * 4;
                if (buf[idx] < 140 && buf[idx + 1] < 140 && buf[idx + 2] < 140)
                    dark++;
            }
        }
        return dark;
    }

    private static byte[] CreateWhiteBgra(int width, int height)
    {
        var pixels = new byte[width * height * 4];
        Array.Fill(pixels, (byte)255);
        return pixels;
    }

    private static void DrawHorizontalLine(byte[] pixels, int width, int y, int x0, int x1, byte gray = 20)
    {
        for (int x = x0; x <= x1; x++)
        {
            int idx = (y * width + x) * 4;
            pixels[idx] = gray;
            pixels[idx + 1] = gray;
            pixels[idx + 2] = gray;
            pixels[idx + 3] = 255;
        }
    }

    private static void DrawVerticalLine(byte[] pixels, int width, int x, int y0, int y1, byte gray = 20)
    {
        for (int y = y0; y <= y1; y++)
        {
            int idx = (y * width + x) * 4;
            pixels[idx] = gray;
            pixels[idx + 1] = gray;
            pixels[idx + 2] = gray;
            pixels[idx + 3] = 255;
        }
    }

    private static (byte[] BgraPixels, int Width, int Height) RenderLinesBitmap(
        IReadOnlyList<string> lines,
        char sampleChar,
        float fontSize)
    {
        int width = 560;
        int lineHeight = (int)Math.Ceiling(fontSize * 1.9f);
        int height = Math.Max(140, 48 + lines.Count * lineHeight);

        using var typeface = SKFontManager.Default.MatchCharacter(sampleChar) ?? SKTypeface.Default;
        using var font = new SKFont(typeface, fontSize) { Subpixel = true };
        using var paint = new SKPaint
        {
            Color = SKColors.Black,
            IsAntialias = true
        };

        var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using var bitmap = new SKBitmap(info);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.White);
            float y = 24f + fontSize;
            foreach (string line in lines)
            {
                canvas.DrawText(line, 28f, y, font, paint);
                y += lineHeight;
            }
        }

        var pixels = new byte[width * height * 4];
        Marshal.Copy(bitmap.GetPixels(), pixels, 0, pixels.Length);
        return (pixels, width, height);
    }
}

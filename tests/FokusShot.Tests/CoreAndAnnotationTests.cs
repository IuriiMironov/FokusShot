using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using FokusShot.Annotations;
using FokusShot.Annotations.Stamps;
using FokusShot.Core;
using FokusShot.Translation;
using Xunit;

namespace FokusShot.Tests;

public class CoordinateMapperTests
{
    [Fact]
    public void PhysicalDesktopToDipRect_HandlesNegativeVirtualOriginAndDpi()
    {
        var virtualBounds = new Int32Rect(-1920, 0, 3840, 1080);
        var windowPhys = new Int32Rect(-1000, 150, 600, 300);

        var dip = CoordinateMapper.PhysicalDesktopToDipRect(windowPhys, virtualBounds, 1.5, 1.5);

        Assert.Equal(920 / 1.5, dip.X, 4);
        Assert.Equal(100.0, dip.Y, 4);
        Assert.Equal(400.0, dip.Width, 4);
        Assert.Equal(200.0, dip.Height, 4);
    }

    [Fact]
    public void DipSelectionToImageRect_ScalesAndClampsWithinImage()
    {
        var dipSelection = new Rect(100, 50, 200, 100);
        var imgRect = CoordinateMapper.DipSelectionToImageRect(dipSelection, 1920, 1080, 1.25, 1.25);

        Assert.Equal(125, imgRect.X);
        Assert.Equal(62, imgRect.Y);
        Assert.Equal(250, imgRect.Width);
        Assert.Equal(126, imgRect.Height);

        var oversized = new Rect(1800, 1000, 500, 500);
        var clamped = CoordinateMapper.DipSelectionToImageRect(oversized, 1920, 1080, 1.0, 1.0);
        Assert.Equal(1800, clamped.X);
        Assert.Equal(1000, clamped.Y);
        Assert.Equal(120, clamped.Width);
        Assert.Equal(80, clamped.Height);
    }
}

public class CommandHistoryTests
{
    [Fact]
    public void NumberBadge_AutoIncrementsAndRollsBackOnUndo()
    {
        var items = new List<AnnotationBase>();
        var history = new CommandHistory(items);

        var b1 = new NumberBadgeAnnotation { Center = new System.Windows.Point(10, 10), Number = history.NextBadgeNumber };
        history.Execute(new AddAnnotationCommand(history, b1));
        Assert.Equal(2, history.NextBadgeNumber);

        var b2 = new NumberBadgeAnnotation { Center = new System.Windows.Point(30, 30), Number = history.NextBadgeNumber };
        history.Execute(new AddAnnotationCommand(history, b2));
        Assert.Equal(3, history.NextBadgeNumber);
        Assert.Equal(2, items.Count);

        history.Undo();
        Assert.Single(items);
        Assert.Equal(2, history.NextBadgeNumber);

        history.Redo();
        Assert.Equal(2, items.Count);
        Assert.Equal(3, history.NextBadgeNumber);
    }

    [Fact]
    public void ClearAll_CanBeUndoneWithBadgeCounterRestored()
    {
        var items = new List<AnnotationBase>();
        var history = new CommandHistory(items);

        history.Execute(new AddAnnotationCommand(history, new NumberBadgeAnnotation { Number = 1 }));
        history.Execute(new AddAnnotationCommand(history, new LineAnnotation { Start = new System.Windows.Point(0, 0), End = new System.Windows.Point(20, 20) }));

        history.Execute(new ClearAllCommand(history));
        Assert.Empty(items);
        Assert.Equal(1, history.NextBadgeNumber);

        history.Undo();
        Assert.Equal(2, items.Count);
        Assert.Equal(2, history.NextBadgeNumber);
    }

    [Fact]
    public void MoveCommand_TranslatesBackAndForth()
    {
        var line = new LineAnnotation
        {
            Start = new System.Windows.Point(10, 20),
            End = new System.Windows.Point(50, 60)
        };
        var items = new List<AnnotationBase> { line };
        var history = new CommandHistory(items);

        history.Execute(new MoveAnnotationCommand(line, new Vector(15, -5)));
        Assert.Equal(new System.Windows.Point(25, 15), line.Start);
        Assert.Equal(new System.Windows.Point(65, 55), line.End);

        history.Undo();
        Assert.Equal(new System.Windows.Point(10, 20), line.Start);
        Assert.Equal(new System.Windows.Point(50, 60), line.End);
    }
}

public class BlurRendererTests
{
    [Fact]
    public void ApplyPixelate_AveragesBlockAndForcesOpaqueAlpha()
    {
        // 2x2 image: (0,0,0) and (200,100,40) pixels
        int w = 2, h = 2;
        var pixels = new byte[w * h * 4];
        // pixel (0,0) = BGR(0,0,0)
        pixels[3] = 0;
        // pixel (1,0) = BGR(200,100,40)
        pixels[4] = 200; pixels[5] = 100; pixels[6] = 40; pixels[7] = 255;
        // pixel (0,1) = BGR(0,0,0)
        // pixel (1,1) = BGR(200,100,40)
        pixels[12] = 200; pixels[13] = 100; pixels[14] = 40; pixels[15] = 255;

        var result = BlurRenderer.ApplyPixelate(pixels, w, h, blockSize: 2);

        Assert.Equal(pixels.Length, result.Length);
        for (int i = 0; i < result.Length; i += 4)
        {
            Assert.Equal(100, result[i]);     // B
            Assert.Equal(50, result[i + 1]);  // G
            Assert.Equal(20, result[i + 2]);  // R
            Assert.Equal(255, result[i + 3]); // A
        }
    }

    [Fact]
    public void ApplySoftBlur_SmoothsSharpEdge()
    {
        int w = 16, h = 4;
        var pixels = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int idx = (y * w + x) * 4;
                byte val = x < 8 ? (byte)0 : (byte)240;
                pixels[idx] = val;
                pixels[idx + 1] = val;
                pixels[idx + 2] = val;
                pixels[idx + 3] = 255;
            }
        }

        var result = BlurRenderer.ApplySoftBlur(pixels, w, h, radius: 3);

        // Near the boundary x=7, blurred value should be strictly between 0 and 240.
        int boundaryIdx = (1 * w + 7) * 4;
        Assert.InRange(result[boundaryIdx], 20, 200);
        Assert.Equal(255, result[boundaryIdx + 3]);
    }
}

public class SettingsServiceTests
{
    [Fact]
    public void DefaultSettings_HaveLaserPointerForLiveDrawAndPrtScHotkeys()
    {
        var defaults = new AppSettings();
        Assert.Equal("PrtSc", defaults.CaptureHotkey.FormatDisplay());
        Assert.Equal("Ctrl+PrtSc", defaults.LiveDrawHotkey.FormatDisplay());
        Assert.Equal("Alt+PrtSc", defaults.TranslateHotkey.FormatDisplay());
        Assert.Equal("F2", defaults.ClickThroughHotkey.FormatDisplay());
        Assert.Equal("Space", defaults.RotateHotkey.FormatDisplay());
        Assert.Equal(AnnotationTool.LaserPointer, defaults.LiveDrawDefaultTool);
        Assert.Equal(TranslationDisplayMode.LensOverlay, defaults.TranslationDisplayMode);
        Assert.Equal("ru", defaults.TranslateTargetLanguage);
        Assert.Equal("auto", defaults.OcrLanguageTag);
        Assert.Equal(AppLanguage.System, defaults.UiLanguage);
        Assert.Equal(TranslatorProviderKind.Google, defaults.PrimaryTranslator);
        Assert.Equal(TranslatorProviderKind.MyMemory, defaults.FallbackTranslator);
        Assert.Equal(
            new[] { StampCategory.Statuses, StampCategory.Shapes, StampCategory.Arrows, StampCategory.ZraKip },
            defaults.StampCategoryOrder);
    }

    [Fact]
    public void RotateHotkey_MatchesDirectAndShiftReverse()
    {
        var binding = new HotkeyBinding(0, 0x20); // Space
        Assert.True(binding.MatchesKeyEvent(Key.Space, ModifierKeys.None, out bool rev1));
        Assert.False(rev1);

        Assert.True(binding.MatchesKeyEvent(Key.Space, ModifierKeys.Shift, out bool rev2));
        Assert.True(rev2);

        Assert.False(binding.MatchesKeyEvent(Key.Space, ModifierKeys.Control, out _));
    }

    [Fact]
    public void SaveAndLoad_RoundtripsAndNormalizes()
    {
        string tempFile = Path.Combine(Path.GetTempPath(), $"fokusshot_test_{Guid.NewGuid():N}.json");
        try
        {
            var svc = new SettingsService(tempFile);
            var s = new AppSettings
            {
                LiveDrawDefaultTool = AnnotationTool.Arrow,
                LiveDrawRememberLastTool = true,
                BlurStyle = BlurStyle.SoftBlur,
                BlurStrength = 999,
                LastThickness = 0.1,
                AutostartInitialized = true,
                SuppressSnippingToolPrompt = true,
                UiLanguage = AppLanguage.English
            };

            svc.Save(s);
            var loaded = svc.Load();

            Assert.Equal(AnnotationTool.Arrow, loaded.LiveDrawDefaultTool);
            Assert.True(loaded.LiveDrawRememberLastTool);
            Assert.Equal(BlurStyle.SoftBlur, loaded.BlurStyle);
            Assert.Equal(40, loaded.BlurStrength);
            Assert.Equal(1.0, loaded.LastThickness);
            Assert.True(loaded.AutostartInitialized);
            Assert.True(loaded.SuppressSnippingToolPrompt);
            Assert.Equal(AppLanguage.English, loaded.UiLanguage);

            var cloned = loaded.Clone();
            Assert.True(cloned.AutostartInitialized);
            Assert.True(cloned.SuppressSnippingToolPrompt);
            Assert.Equal(AppLanguage.English, cloned.UiLanguage);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }
}

public class SnippingToolServiceTests
{
    [Fact]
    public void UsesPrintScreenKey_DetectsPrtScInEitherBinding()
    {
        var defaults = new AppSettings();
        Assert.True(SnippingToolService.UsesPrintScreenKey(defaults));

        var onlyLiveDraw = new AppSettings
        {
            CaptureHotkey = new HotkeyBinding(0, 0x70),
            LiveDrawHotkey = new HotkeyBinding(2, 0x2C),
            TranslateHotkey = new HotkeyBinding(1, 0x72)
        };
        Assert.True(SnippingToolService.UsesPrintScreenKey(onlyLiveDraw));

        var onlyTranslate = new AppSettings
        {
            CaptureHotkey = new HotkeyBinding(0, 0x70),
            LiveDrawHotkey = new HotkeyBinding(2, 0x71),
            TranslateHotkey = new HotkeyBinding(1, 0x2C)
        };
        Assert.True(SnippingToolService.UsesPrintScreenKey(onlyTranslate));

        var neither = new AppSettings
        {
            CaptureHotkey = new HotkeyBinding(0, 0x70),
            LiveDrawHotkey = new HotkeyBinding(2, 0x71),
            TranslateHotkey = new HotkeyBinding(1, 0x72)
        };
        Assert.False(SnippingToolService.UsesPrintScreenKey(neither));
    }
}

public class TextAndBadgeEnhancementsTests
{
    [Fact]
    public void NumberBadge_UsesDarkTextOnWhiteAndYellow_WhiteOnDarkColors()
    {
        Assert.True(NumberBadgeAnnotation.ShouldUseDarkForeground(System.Windows.Media.Colors.White));
        Assert.True(NumberBadgeAnnotation.ShouldUseDarkForeground(System.Windows.Media.Color.FromRgb(0xFF, 0xCC, 0x00)));
        Assert.False(NumberBadgeAnnotation.ShouldUseDarkForeground(System.Windows.Media.Color.FromRgb(0xFF, 0x3B, 0x30)));
        Assert.False(NumberBadgeAnnotation.ShouldUseDarkForeground(System.Windows.Media.Color.FromRgb(0x00, 0x7A, 0xFF)));
        Assert.False(NumberBadgeAnnotation.ShouldUseDarkForeground(System.Windows.Media.Color.FromRgb(0x34, 0xC7, 0x59)));
    }

    [Fact]
    public void ThicknessToFontSize_ScalesMonotonicallyAndClamps()
    {
        double small = AnnotationCanvas.ThicknessToFontSize(2.0);
        double medium = AnnotationCanvas.ThicknessToFontSize(3.5);
        double large = AnnotationCanvas.ThicknessToFontSize(6.0);
        double xlarge = AnnotationCanvas.ThicknessToFontSize(9.0);

        Assert.True(small < medium && medium < large && large < xlarge);
        Assert.Equal(11.0, AnnotationCanvas.ThicknessToFontSize(0.5));
        Assert.Equal(72.0, AnnotationCanvas.ThicknessToFontSize(40.0));
    }

    [Fact]
    public void TextCalloutAnnotation_AnchorHitTestAndTranslateWork()
    {
        var box = new Rect(100, 100, 100, 40);
        var anchorLeft = TextCalloutAnnotation.ComputeEdgeAnchor(box, new System.Windows.Point(20, 120));
        Assert.Equal(100, anchorLeft.X, 3);
        Assert.Equal(120, anchorLeft.Y, 3);

        var callout = new TextCalloutAnnotation
        {
            TextPosition = new System.Windows.Point(100, 100),
            TargetPoint = new System.Windows.Point(20, 120),
            Text = "Кнопка",
            FontSize = 18
        };

        Assert.True(callout.HitTest(new System.Windows.Point(120, 115)));
        Assert.True(callout.HitTest(new System.Windows.Point(60, 120)));

        callout.Translate(new Vector(10, -20));
        Assert.Equal(new System.Windows.Point(110, 80), callout.TextPosition);
        Assert.Equal(new System.Windows.Point(30, 100), callout.TargetPoint);
    }

    [Fact]
    public void EditTextCommand_UndoRestoresTextColorFontSizeAndPosition()
    {
        var callout = new TextCalloutAnnotation
        {
            Text = "Старый",
            Color = System.Windows.Media.Colors.Red,
            FontSize = 14,
            TextPosition = new System.Windows.Point(10, 20),
            TargetPoint = new System.Windows.Point(0, 0)
        };

        var oldState = new TextEditState("Старый", System.Windows.Media.Colors.Red, 14, new System.Windows.Point(10, 20));
        var newState = new TextEditState("Новый", System.Windows.Media.Colors.Yellow, 26, new System.Windows.Point(50, 80));

        var history = new CommandHistory(new List<AnnotationBase> { callout });
        history.Execute(new EditTextCommand(callout, oldState, newState));

        Assert.Equal("Новый", callout.Text);
        Assert.Equal(System.Windows.Media.Colors.Yellow, callout.Color);
        Assert.Equal(26, callout.FontSize);
        Assert.Equal(new System.Windows.Point(50, 80), callout.TextPosition);

        history.Undo();
        Assert.Equal("Старый", callout.Text);
        Assert.Equal(System.Windows.Media.Colors.Red, callout.Color);
        Assert.Equal(14, callout.FontSize);
        Assert.Equal(new System.Windows.Point(10, 20), callout.TextPosition);
    }
}

public class StampLibraryTests
{
    [Fact]
    public void StampCatalog_ContainsAllBuiltInCategoriesAndKeyZraSymbols()
    {
        var zra = StampCatalog.GetByCategory(StampCategory.ZraKip);
        var arrows = StampCatalog.GetByCategory(StampCategory.Arrows);
        var statuses = StampCatalog.GetByCategory(StampCategory.Statuses);
        var shapes = StampCatalog.GetByCategory(StampCategory.Shapes);

        Assert.True(zra.Count >= 23);
        Assert.True(arrows.Count >= 6);
        Assert.True(statuses.Count >= 8);
        Assert.True(shapes.Count >= 6);

        var ids = StampCatalog.All.Select(d => d.Id).ToList();
        Assert.Equal(ids.Count, ids.Distinct(StringComparer.OrdinalIgnoreCase).Count());

        Assert.NotNull(StampCatalog.FindById("zra_gate_valve"));
        Assert.NotNull(StampCatalog.FindById("zra_check_valve"));
        Assert.NotNull(StampCatalog.FindById("zra_spectacle_blind"));

        var flow = StampCatalog.FindById("kip_flowmeter");
        Assert.NotNull(flow);
        Assert.True(flow!.SupportsEditableLabel);
        Assert.Equal("FE", flow.DefaultLabel);
    }

    [Fact]
    public void ParseCustomStampsJson_SkipsNullAndMalformedEntriesWithoutAbortingValidStamps()
    {
        string json = """
            [
              null,
              { "Id": "broken_stamp", "Name": "Broken", "PathData": "NOT_VALID_GEOMETRY" },
              { "Id": "empty_bounds", "Name": "Empty", "PathData": "M 0,0" },
              { "Id": "valid_custom", "Name": "Valid", "PathData": "M 0,0 L 10,10" }
            ]
            """;

        var parsed = StampCatalog.ParseCustomStampsJson(json, "test-custom.json");

        var stamp = Assert.Single(parsed);
        Assert.Equal("valid_custom", stamp.Id);
        Assert.Equal("Valid", stamp.Name);
        Assert.Equal(StampCategory.Custom, stamp.Category);
    }

    [Fact]
    public void StampAnnotation_RotateResizeAndEditLabelCommands_UndoRedoWork()
    {
        var stamp = new StampAnnotation
        {
            StampId = "kip_flowmeter",
            Bounds = new Rect(100, 100, 80, 40),
            Label = "FE",
            Color = System.Windows.Media.Colors.Red
        };
        var history = new CommandHistory(new List<AnnotationBase> { stamp });

        // Rotate 90 degrees -> Bounds & HitTest account for rotation
        history.Execute(new RotateStampCommand(stamp, 0, 90));
        Assert.Equal(90, stamp.RotationDegrees);
        // Point (140, 155) is outside unrotated (100..180, 100..140) with tol=0, inside rotated around (140,120)
        Assert.True(stamp.HitTest(new System.Windows.Point(140, 155), tolerance: 1.0));
        var rotatedBounds = stamp.GetBounds();
        Assert.True(rotatedBounds.Height > rotatedBounds.Width);

        history.Undo();
        Assert.Equal(0, stamp.RotationDegrees);

        // Resize
        var newRect = new Rect(100, 100, 120, 70);
        history.Execute(new ResizeStampCommand(stamp, stamp.Bounds, newRect));
        Assert.Equal(newRect, stamp.Bounds);
        history.Undo();
        Assert.Equal(new Rect(100, 100, 80, 40), stamp.Bounds);

        // Edit label
        history.Execute(new EditStampLabelCommand(stamp, "FE", "FT-101", System.Windows.Media.Colors.Red, System.Windows.Media.Colors.Blue));
        Assert.Equal("FT-101", stamp.Label);
        Assert.Equal(System.Windows.Media.Colors.Blue, stamp.Color);
        history.Undo();
        Assert.Equal("FE", stamp.Label);
        Assert.Equal(System.Windows.Media.Colors.Red, stamp.Color);
    }

    [Fact]
    public void AppSettings_RecordRecentStamp_KeepsUniqueOrderedMaxSix()
    {
        var s = new AppSettings();
        foreach (var id in new[] { "a", "b", "c", "d", "e", "f", "g", "b" })
            s.RecordRecentStamp(id);

        Assert.Equal("b", s.LastStampId);
        Assert.Equal(6, s.RecentStampIds.Count);
        Assert.Equal(new[] { "b", "g", "f", "e", "d", "c" }, s.RecentStampIds);

        var clone = s.Clone();
        Assert.Equal(s.RecentStampIds, clone.RecentStampIds);
    }

    [Fact]
    public void StampAnnotation_RotateBy45_CyclesThroughAllEightSteps()
    {
        var stamp = new StampAnnotation { StampId = "zra_gate_valve", Bounds = new Rect(0, 0, 60, 50) };
        var expected = new[] { 45.0, 90.0, 135.0, 180.0, 225.0, 270.0, 315.0, 0.0 };
        foreach (var angle in expected)
        {
            stamp.RotateBy(45.0);
            Assert.Equal(angle, stamp.RotationDegrees);
        }
    }
}

public class SelectionTransformAndStyleTests
{
    [Fact]
    public void ChangeAnnotationStyleCommand_UpdatesColorAndThicknessWithUndo()
    {
        var text = new TextAnnotation
        {
            Text = "Привет",
            Position = new System.Windows.Point(20, 30),
            Color = System.Windows.Media.Colors.Red,
            Thickness = 3.5,
            FontSize = 19.0
        };
        var history = new CommandHistory(new List<AnnotationBase> { text });

        var oldStyle = AnnotationStyleState.Capture(text);
        var newStyle = oldStyle with { Color = System.Windows.Media.Colors.Lime, Thickness = 6.0, FontSize = 26.0 };
        history.Execute(new ChangeAnnotationStyleCommand(text, oldStyle, newStyle));

        Assert.Equal(System.Windows.Media.Colors.Lime, text.Color);
        Assert.Equal(6.0, text.Thickness);
        Assert.Equal(26.0, text.FontSize);

        history.Undo();
        Assert.Equal(System.Windows.Media.Colors.Red, text.Color);
        Assert.Equal(3.5, text.Thickness);
        Assert.Equal(19.0, text.FontSize);
    }

    [Fact]
    public void RotateAndScaleCommands_WorkForAnyAnnotationWithUndo()
    {
        var rect = new RectangleAnnotation { Bounds = new Rect(100, 100, 80, 40), Start = new System.Windows.Point(100, 100) };
        var history = new CommandHistory(new List<AnnotationBase> { rect });

        history.Execute(new RotateAnnotationCommand(rect, 0, 45));
        Assert.Equal(45, rect.RotationDegrees);
        var transformed = rect.GetTransformedBounds();
        Assert.True(transformed.Width > 80 && transformed.Height > 40);
        Assert.True(rect.HitTestWithTransform(new System.Windows.Point(140, 120 - 38), tolerance: 12.0));

        history.Undo();
        Assert.Equal(0, rect.RotationDegrees);

        var oldSnap = rect.CaptureGeometrySnapshot();
        rect.ScaleFromSnapshot(oldSnap, rect.Bounds.TopLeft, 1.5, 2.0);
        var newSnap = rect.CaptureGeometrySnapshot();
        history.RecordExecuted(new TransformAnnotationCommand(rect, oldSnap, newSnap));

        Assert.Equal(120, rect.Bounds.Width, 3);
        Assert.Equal(80, rect.Bounds.Height, 3);

        history.Undo();
        Assert.Equal(80, rect.Bounds.Width, 3);
        Assert.Equal(40, rect.Bounds.Height, 3);
    }

    [Fact]
    public void ZraKipStamp_AlwaysPreservesAspectRatioOnScale_WhileBasicShapeScalesFreely()
    {
        var valve = new StampAnnotation
        {
            StampId = "zra_gate_valve",
            Bounds = new Rect(100, 100, 72, 64)
        };
        double originalRatio = valve.Bounds.Width / valve.Bounds.Height;
        var valveSnap = valve.CaptureGeometrySnapshot();
        valve.ScaleFromSnapshot(valveSnap, valve.Bounds.TopLeft, 2.0, 1.2);
        Assert.Equal(originalRatio, valve.Bounds.Width / valve.Bounds.Height, 4);
        Assert.Equal(144, valve.Bounds.Width, 3);
        Assert.Equal(128, valve.Bounds.Height, 3);

        var shape = new StampAnnotation
        {
            StampId = "shape_roundrect",
            Bounds = new Rect(100, 100, 80, 50)
        };
        var shapeSnap = shape.CaptureGeometrySnapshot();
        shape.ScaleFromSnapshot(shapeSnap, shape.Bounds.TopLeft, 2.0, 1.2);
        Assert.Equal(160, shape.Bounds.Width, 3);
        Assert.Equal(60, shape.Bounds.Height, 3);
    }

    [Fact]
    public void RotatedStamp_UsesUnrotatedBoundsForAnchor_PreventingPositionDrift()
    {
        var stamp = new StampAnnotation
        {
            StampId = "zra_gate_valve",
            Bounds = new Rect(100, 100, 80, 40),
            RotationDegrees = 90
        };

        var unrotated = stamp.GetUnrotatedBounds();
        Assert.Equal(new Rect(100, 100, 80, 40), unrotated);

        var snap = stamp.CaptureGeometrySnapshot();
        stamp.ScaleFromSnapshot(snap, unrotated.TopLeft, 1.5, 1.5);

        Assert.Equal(100, stamp.Bounds.Left, 3);
        Assert.Equal(100, stamp.Bounds.Top, 3);
        Assert.Equal(120, stamp.Bounds.Width, 3);
        Assert.Equal(60, stamp.Bounds.Height, 3);
    }
}

public class StampCategoryOrderAndTranslationTests
{
    [Fact]
    public void StampCategoryOrder_NormalizesDuplicatesMissingAndCustom()
    {
        var normalized = SettingsService.NormalizeStampCategoryOrder(new[]
        {
            StampCategory.Arrows,
            StampCategory.Custom,
            StampCategory.Arrows,
            StampCategory.ZraKip
        });

        Assert.Equal(
            new[] { StampCategory.Arrows, StampCategory.ZraKip, StampCategory.Statuses, StampCategory.Shapes },
            normalized);
    }

    [Fact]
    public void TranslationSettingsAndCategoryOrder_SaveLoadAndCloneRoundtrip()
    {
        string tempFile = Path.Combine(Path.GetTempPath(), $"fokusshot_trans_{Guid.NewGuid():N}.json");
        try
        {
            var svc = new SettingsService(tempFile);
            var s = new AppSettings
            {
                TranslateHotkey = new HotkeyBinding(2 | 4, 0x54),
                TranslationDisplayMode = TranslationDisplayMode.SimpleCard,
                TranslateTargetLanguage = "en",
                OcrLanguageTag = "ru-RU",
                PrimaryTranslator = TranslatorProviderKind.Offline,
                FallbackTranslator = TranslatorProviderKind.None,
                StampCategoryOrder = new List<StampCategory>
                {
                    StampCategory.ZraKip,
                    StampCategory.Statuses,
                    StampCategory.Arrows,
                    StampCategory.Shapes
                }
            };

            svc.Save(s);
            var loaded = svc.Load();

            Assert.Equal("Ctrl+Shift+T", loaded.TranslateHotkey.FormatDisplay());
            Assert.Equal(TranslationDisplayMode.SimpleCard, loaded.TranslationDisplayMode);
            Assert.Equal("en", loaded.TranslateTargetLanguage);
            Assert.Equal("ru-RU", loaded.OcrLanguageTag);
            Assert.Equal(TranslatorProviderKind.Offline, loaded.PrimaryTranslator);
            Assert.Equal(TranslatorProviderKind.None, loaded.FallbackTranslator);
            Assert.Equal(
                new[] { StampCategory.ZraKip, StampCategory.Statuses, StampCategory.Arrows, StampCategory.Shapes },
                loaded.StampCategoryOrder);

            var cloned = loaded.Clone();
            Assert.Equal(loaded.TranslateTargetLanguage, cloned.TranslateTargetLanguage);
            Assert.Equal(loaded.TranslationDisplayMode, cloned.TranslationDisplayMode);
            Assert.Equal(loaded.PrimaryTranslator, cloned.PrimaryTranslator);
            Assert.Equal(loaded.FallbackTranslator, cloned.FallbackTranslator);
            Assert.Equal(loaded.StampCategoryOrder, cloned.StampCategoryOrder);
            Assert.NotSame(loaded.StampCategoryOrder, cloned.StampCategoryOrder);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [Fact]
    public void TextLayoutGrouper_MergesParagraphLinesAndSeparatesColumns()
    {
        Assert.Empty(TextLayoutGrouper.GroupLines(Array.Empty<OcrLineBox>()));

        var lines = new List<OcrLineBox>
        {
            // Left column paragraph (2 lines)
            new("First line of", new Rect(10, 10, 140, 18)),
            new("left paragraph.", new Rect(10, 32, 150, 18)),
            // Right column separate block
            new("Right column text", new Rect(260, 10, 160, 18)),
            // Far lower paragraph
            new("Bottom footer", new Rect(10, 110, 130, 18))
        };

        var blocks = TextLayoutGrouper.GroupLines(lines);

        Assert.Equal(3, blocks.Count);
        Assert.Equal("First line of left paragraph.", blocks[0].SourceText);
        Assert.Equal("Right column text", blocks[1].SourceText);
        Assert.Equal("Bottom footer", blocks[2].SourceText);
    }

    [Fact]
    public void GoogleTranslateProvider_ParsesJsonAndSplitsBatch()
    {
        const string sampleJson =
            "[[[\"Привет, \",\"Hello, \",null,null,10],[\"мир!\",\"world!\",null,null,10]],null,\"en\",null,null,null,null,[]]";

        var (translated, detected) = GoogleTranslateProvider.ParseGoogleResponse(sampleJson);
        Assert.Equal("Привет, мир!", translated);
        Assert.Equal("en", detected);

        var split = GoogleTranslateProvider.TrySplitBatch("Первый блок\n[[[ 7913 ]]]\nВторой блок\n[[[7913]]]\nТретий", 3);
        Assert.NotNull(split);
        Assert.Equal(new[] { "Первый блок", "Второй блок", "Третий" }, split);

        Assert.Null(GoogleTranslateProvider.TrySplitBatch("Только один блок", 2));
    }

    [Fact]
    public void LensOverlayRenderer_KeepsFontSizeCloseToOriginalLineHeight()
    {
        var typeface = new Typeface(
            new System.Windows.Media.FontFamily("Segoe UI"),
            FontStyles.Normal,
            FontWeights.Medium,
            FontStretches.Normal);
        var brush = System.Windows.Media.Brushes.White;

        var singleLine = new TextBlockRegion
        {
            SourceText = "Save changes",
            TranslatedText = "Сохранить изменения",
            BoundsPx = new Rect(20, 20, 120, 16),
            AverageLineHeightPx = 16
        };

        var (fs1, rect1) = LensOverlayRenderer.ComputeBlockLayout(singleLine, typeface, brush, 800, 400);
        Assert.True(fs1 >= 14.5, $"Expected font size >= 14.5, got {fs1}");
        Assert.True(rect1.Right <= 800 && rect1.Bottom <= 400);

        var multiLine = new TextBlockRegion
        {
            SourceText = "This setting controls how the application displays translated text over captured images.",
            TranslatedText = "Этот параметр определяет, каким образом приложение отображает переведённый текст поверх захваченных изображений на экране.",
            BoundsPx = new Rect(20, 40, 220, 48),
            AverageLineHeightPx = 16
        };

        var (fs2, rect2) = LensOverlayRenderer.ComputeBlockLayout(multiLine, typeface, brush, 800, 400);
        Assert.True(fs2 >= 13.0, $"Expected font size >= 13.0, got {fs2}");
        Assert.True(rect2.Right <= 800 && rect2.Bottom <= 400);
    }

    [Fact]
    public void LensOverlayRenderer_DoesNotTruncateLongWordsInNarrowBox()
    {
        var typeface = new Typeface(
            new System.Windows.Media.FontFamily("Segoe UI"),
            FontStyles.Normal,
            FontWeights.Medium,
            FontStretches.Normal);
        var brush = System.Windows.Media.Brushes.White;

        var narrowBlock = new TextBlockRegion
        {
            SourceText = "Setup",
            TranslatedText = "Конфигурирование",
            BoundsPx = new Rect(20, 20, 48, 16),
            AverageLineHeightPx = 16
        };

        var (fsWide, rectWide) = LensOverlayRenderer.ComputeBlockLayout(narrowBlock, typeface, brush, 400, 200);
        var measureWide = new FormattedText(
            narrowBlock.TranslatedText,
            System.Globalization.CultureInfo.CurrentUICulture,
            System.Windows.FlowDirection.LeftToRight,
            typeface,
            fsWide,
            brush,
            1.0);

        Assert.True(rectWide.Width - 6.0 >= measureWide.WidthIncludingTrailingWhitespace - 0.5,
            $"Expected expanded box width ({rectWide.Width}) to fit word ({measureWide.WidthIncludingTrailingWhitespace})");
        Assert.True(rectWide.Right <= 400 && rectWide.Bottom <= 200);

        // Very narrow image where the box cannot expand beyond 90px -> font must shrink to fit whole word
        var narrowImageBlock = new TextBlockRegion
        {
            SourceText = "Setup",
            TranslatedText = "Конфигурирование",
            BoundsPx = new Rect(4, 10, 50, 16),
            AverageLineHeightPx = 16
        };

        var (fsTight, rectTight) = LensOverlayRenderer.ComputeBlockLayout(narrowImageBlock, typeface, brush, 90, 100);
        var measureTight = new FormattedText(
            narrowImageBlock.TranslatedText,
            System.Globalization.CultureInfo.CurrentUICulture,
            System.Windows.FlowDirection.LeftToRight,
            typeface,
            fsTight,
            brush,
            1.0);

        Assert.True(rectTight.Width - 6.0 >= measureTight.WidthIncludingTrailingWhitespace - 0.5,
            $"Expected tight box width ({rectTight.Width}) at font {fsTight} to fit word ({measureTight.WidthIncludingTrailingWhitespace})");
        Assert.True(rectTight.Right <= 90 && rectTight.Bottom <= 100);
    }

    [Fact]
    public void TranslationFilter_SkipsTargetLanguageAndNumbers_KeepsMixedAndForeign()
    {
        // Numbers / symbols without letters are always skipped
        Assert.True(TranslationFilter.ShouldSkipTranslationBeforeRequest("100%", "ru"));
        Assert.True(TranslationFilter.ShouldSkipTranslationBeforeRequest("12:45", "en"));
        Assert.True(TranslationFilter.ShouldSkipTranslationBeforeRequest("192.168.0.1", "ru"));

        // Pure Russian text & Russian sentences with technical terms when target is Russian -> skipped
        Assert.True(TranslationFilter.ShouldSkipTranslationBeforeRequest("Настройки", "ru"));
        Assert.True(TranslationFilter.ShouldSkipTranslationBeforeRequest("Сохранить изменения (100%)?", "ru"));
        Assert.True(TranslationFilter.ShouldSkipTranslationBeforeRequest("Из-за частых проверок Google Переводчик временно заблокировал ваш IP-адрес (HTTP 429).", "ru"));
        Assert.True(TranslationFilter.ShouldSkipTranslationBeforeRequest("Обновлённый файл: FokusShot.exe.", "ru"));

        // Mixed text with regular foreign words or Ukrainian/Kazakh Cyrillic -> NOT skipped
        Assert.False(TranslationFilter.ShouldSkipTranslationBeforeRequest("Ошибка: Connection refused", "ru"));
        Assert.False(TranslationFilter.ShouldSkipTranslationBeforeRequest("Нажмите кнопку Save", "ru"));
        Assert.False(TranslationFilter.ShouldSkipTranslationBeforeRequest("Налаштування інтерфейсу", "ru"));

        // Foreign text -> NOT skipped
        Assert.False(TranslationFilter.ShouldSkipTranslationBeforeRequest("Save changes", "ru"));
        Assert.False(TranslationFilter.ShouldSkipTranslationBeforeRequest("Сохранить изменения", "en"));

        // Post-translation unchanged & same-language checks
        Assert.True(TranslationFilter.IsEffectivelyUnchanged("  Windows  11 ", "windows 11"));
        Assert.False(TranslationFilter.IsEffectivelyUnchanged("Save", "Сохранить"));
        Assert.True(TranslationFilter.IsSameLanguage("en-US", "en"));
        Assert.True(TranslationFilter.IsSameLanguage("zh-CN", "zh-TW"));
        Assert.False(TranslationFilter.IsSameLanguage("de", "ru"));
    }

    [Fact]
    public void RapidOcrService_SelectBestCandidate_AvoidsHomoglyphFalsePositives()
    {
        var shortEn = RapidOcrService.SelectBestCandidate(
            new[]
            {
                new OcrScriptCandidate(RapidOcrService.LatinTag, "7m ago", 0.94f, 6),
                new OcrScriptCandidate(RapidOcrService.CyrillicTag, "7т адо", 0.89f, 6)
            });
        Assert.NotNull(shortEn);
        Assert.Equal("7m ago", shortEn.Text);
        Assert.Equal(RapidOcrService.LatinTag, shortEn.ScriptId);

        var ruWord = RapidOcrService.SelectBestCandidate(
            new[]
            {
                new OcrScriptCandidate(RapidOcrService.LatinTag, "HacTpoiku", 0.62f, 9),
                new OcrScriptCandidate(RapidOcrService.CyrillicTag, "Настройки", 0.97f, 9)
            });
        Assert.NotNull(ruWord);
        Assert.Equal("Настройки", ruWord.Text);
        Assert.Equal(RapidOcrService.CyrillicTag, ruWord.ScriptId);

        var cjkLine = RapidOcrService.SelectBestCandidate(
            new[]
            {
                new OcrScriptCandidate(RapidOcrService.LatinTag, "4#(7)", 0.58f, 5),
                new OcrScriptCandidate(RapidOcrService.CjkTag, "毛重(千克)", 0.96f, 6)
            });
        Assert.NotNull(cjkLine);
        Assert.Equal("毛重(千克)", cjkLine.Text);
        Assert.Equal(RapidOcrService.CjkTag, cjkLine.ScriptId);
    }

    private sealed class StubTranslatorProvider : ITranslatorProvider
    {
        private readonly Func<IReadOnlyList<string>, string, ProviderTranslationResult> _handler;
        public int CallCount { get; private set; }

        public StubTranslatorProvider(Func<IReadOnlyList<string>, string, ProviderTranslationResult> handler)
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
            return Task.FromResult(_handler(texts, targetLanguage));
        }
    }

    [Fact]
    public void MyMemoryTranslateProvider_ParsesResponseAndSplitsLongText()
    {
        const string sampleJson =
            "{\"responseData\":{\"translatedText\":\"7\\u00a0\\u043c\\u0438\\u043d. \\u043d\\u0430\\u0437\\u0430\\u0434 &amp; ready\",\"detectedLanguage\":\"en\"},\"quotaFinished\":false,\"responseStatus\":200,\"responseDetails\":\"\"}";

        var parsed = MyMemoryTranslateProvider.ParseMyMemoryResponse(sampleJson);
        Assert.Equal("7 мин. назад & ready", parsed.TranslatedText);
        Assert.Equal("en", parsed.DetectedLanguage);
        Assert.False(parsed.QuotaFinished);
        Assert.Equal(200, parsed.ResponseStatus);

        const string quotaJson = "{\"responseData\":{\"translatedText\":\"\"},\"quotaFinished\":true,\"responseStatus\":429,\"responseDetails\":\"Quota\"}";
        var quotaParsed = MyMemoryTranslateProvider.ParseMyMemoryResponse(quotaJson);
        Assert.True(quotaParsed.QuotaFinished);
        Assert.Equal(429, quotaParsed.ResponseStatus);

        const string sameLangJson = "{\"responseData\":{\"translatedText\":\"PLEASE SELECT TWO DISTINCT LANGUAGES\"},\"quotaFinished\":null,\"responseStatus\":\"403\",\"responseDetails\":\"PLEASE SELECT TWO DISTINCT LANGUAGES\"}";
        var sameLangParsed = MyMemoryTranslateProvider.ParseMyMemoryResponse(sameLangJson);
        Assert.Equal(403, sameLangParsed.ResponseStatus);
        Assert.True(MyMemoryTranslateProvider.IsSameLanguageResponse(sameLangParsed));

        string longText = string.Join(" ", Enumerable.Repeat("Sentence number one is reasonably long.", 20));
        var parts = MyMemoryTranslateProvider.SplitLongText(longText, 400);
        Assert.True(parts.Count >= 2);
        Assert.All(parts, p => Assert.True(p.Length <= 400));
    }

    [Fact]
    public async Task FallbackTranslatorProvider_FallsBackOnRateLimitAndCachesTranslations()
    {
        var primary = new StubTranslatorProvider((_, _) =>
            throw new TranslatorRateLimitException("429"));
        var fallback = new StubTranslatorProvider((texts, _) =>
            new ProviderTranslationResult(texts.Select(t => $"TR:{t}").ToList(), "en", "MyMemory"));

        var provider = new FallbackTranslatorProvider(primary, fallback);

        var first = await provider.TranslateBatchAsync(new[] { "7m ago", "Save" }, "ru");
        Assert.Equal("MyMemory", first.ProviderName);
        Assert.Equal("en", first.DetectedSourceLanguage);
        Assert.Equal(new[] { "TR:7m ago", "TR:Save" }, first.TranslatedTexts);
        Assert.Equal(1, primary.CallCount);
        Assert.Equal(1, fallback.CallCount);

        // Second call with same texts should be served from cache without hitting either provider
        var second = await provider.TranslateBatchAsync(new[] { "7m ago", "Save" }, "ru");
        Assert.Equal(FallbackTranslatorProvider.CacheProviderKey, second.ProviderName);
        Assert.Equal(new[] { "TR:7m ago", "TR:Save" }, second.TranslatedTexts);
        Assert.Equal(1, primary.CallCount);
        Assert.Equal(1, fallback.CallCount);
    }

    [Fact]
    public void RapidOcrService_SummarizeAutoScripts_DistinguishesSingleMixedAndEnRu()
    {
        var previous = LocalizationService.CurrentSetting;
        try
        {
            LocalizationService.ApplyLanguage(AppLanguage.Russian);

            var onlyCjk = RapidOcrService.SummarizeAutoScripts(new[] { RapidOcrService.CjkTag, RapidOcrService.CjkTag });
            Assert.Equal(RapidOcrService.CjkTag, onlyCjk.Tag);
            Assert.Equal(LocalizationService.Get("Ocr_ScriptCjk"), onlyCjk.DisplayName);

            var enRu = RapidOcrService.SummarizeAutoScripts(new[] { RapidOcrService.LatinTag, RapidOcrService.CyrillicTag });
            Assert.Equal(RapidOcrService.AutoLanguageTag, enRu.Tag);
            Assert.Equal(LocalizationService.Get("Ocr_AutoEnRu"), enRu.DisplayName);

            var mixed = RapidOcrService.SummarizeAutoScripts(new[] { RapidOcrService.CjkTag, RapidOcrService.LatinTag });
            Assert.Equal(RapidOcrService.AutoLanguageTag, mixed.Tag);
            Assert.Equal(LocalizationService.Get("Ocr_AutoMixed"), mixed.DisplayName);

            var empty = RapidOcrService.SummarizeAutoScripts(Array.Empty<string>());
            Assert.Equal(RapidOcrService.AutoLanguageTag, empty.Tag);
            Assert.Equal(LocalizationService.Get("Ocr_Auto"), empty.DisplayName);
        }
        finally
        {
            LocalizationService.ApplyLanguage(previous);
        }
    }
}

public class LocalizationServiceTests
{
    [Fact]
    public void ResolveLanguageCode_HandlesSystemAndExplicitLanguages()
    {
        Assert.Equal("ru", LocalizationService.ResolveLanguageCode(AppLanguage.System, new CultureInfo("ru-RU")));
        Assert.Equal("en", LocalizationService.ResolveLanguageCode(AppLanguage.System, new CultureInfo("en-US")));
        Assert.Equal("en", LocalizationService.ResolveLanguageCode(AppLanguage.System, new CultureInfo("de-DE")));
        Assert.Equal("ru", LocalizationService.ResolveLanguageCode(AppLanguage.Russian, new CultureInfo("en-US")));
        Assert.Equal("en", LocalizationService.ResolveLanguageCode(AppLanguage.English, new CultureInfo("ru-RU")));
    }

    [Fact]
    public void Dictionaries_HaveExactKeyParityAndNonEmptyValues()
    {
        var ruKeys = LocalizationService.RussianKeys.OrderBy(k => k, StringComparer.Ordinal).ToList();
        var enKeys = LocalizationService.EnglishKeys.OrderBy(k => k, StringComparer.Ordinal).ToList();

        Assert.Equal(ruKeys, enKeys);

        foreach (string key in ruKeys)
        {
            Assert.True(LocalizationService.TryGetRussian(key, out var ruVal));
            Assert.False(string.IsNullOrWhiteSpace(ruVal), $"Russian string for '{key}' is empty.");

            Assert.True(LocalizationService.TryGetEnglish(key, out var enVal));
            Assert.False(string.IsNullOrWhiteSpace(enVal), $"English string for '{key}' is empty.");
        }
    }

    [Fact]
    public void ApplyLanguage_SwitchesStampsCategoriesAndTranslationNames()
    {
        var previous = LocalizationService.CurrentSetting;
        try
        {
            LocalizationService.ApplyLanguage(AppLanguage.English);
            Assert.Equal("Valves & Instruments", StampCategoryHelper.GetDisplayName(StampCategory.ZraKip));
            Assert.Equal("Gate valve", StampCatalog.FindById("zra_gate_valve")!.Name);
            Assert.Equal("German", TranslationLanguages.GetDisplayName("de"));
            Assert.Equal("English → Russian (EN → RU)", OfflineModelCatalog.GetDisplayName("en-ru"));

            LocalizationService.ApplyLanguage(AppLanguage.Russian);
            Assert.Equal("ЗРА и КИПиА", StampCategoryHelper.GetDisplayName(StampCategory.ZraKip));
            Assert.Equal("Задвижка", StampCatalog.FindById("zra_gate_valve")!.Name);
            Assert.Equal("Немецкий", TranslationLanguages.GetDisplayName("de"));
            Assert.Equal("Английский → Русский (EN → RU)", OfflineModelCatalog.GetDisplayName("en-ru"));
        }
        finally
        {
            LocalizationService.ApplyLanguage(previous);
        }
    }
}

public class ColorSpaceHelperTests
{
    [Fact]
    public void RgbToHsvAndBack_RoundtripsAcrossColorsAndPreservesAlpha()
    {
        var samples = new[]
        {
            System.Windows.Media.Color.FromArgb(255, 255, 0, 0),
            System.Windows.Media.Color.FromArgb(200, 0, 255, 0),
            System.Windows.Media.Color.FromArgb(128, 0, 0, 255),
            System.Windows.Media.Color.FromArgb(64, 255, 255, 0),
            System.Windows.Media.Color.FromArgb(255, 0, 255, 255),
            System.Windows.Media.Color.FromArgb(255, 255, 0, 255),
            System.Windows.Media.Color.FromArgb(255, 0, 0, 0),
            System.Windows.Media.Color.FromArgb(255, 255, 255, 255),
            System.Windows.Media.Color.FromArgb(180, 128, 128, 128),
            System.Windows.Media.Color.FromArgb(210, 45, 132, 219)
        };

        foreach (var expected in samples)
        {
            var (h, s, v) = ColorSpaceHelper.RgbToHsv(expected);
            Assert.InRange(h, 0.0, 360.0);
            Assert.InRange(s, 0.0, 1.0);
            Assert.InRange(v, 0.0, 1.0);

            var actual = ColorSpaceHelper.HsvToRgb(h, s, v, expected.A);
            Assert.Equal(expected.A, actual.A);
            Assert.InRange(Math.Abs(expected.R - actual.R), 0, 1);
            Assert.InRange(Math.Abs(expected.G - actual.G), 0, 1);
            Assert.InRange(Math.Abs(expected.B - actual.B), 0, 1);
        }

        // Edge hue values wrap cleanly
        Assert.Equal(System.Windows.Media.Color.FromArgb(255, 255, 0, 0), ColorSpaceHelper.HsvToRgb(360.0, 1.0, 1.0));
        Assert.Equal(System.Windows.Media.Color.FromArgb(120, 255, 0, 0), ColorSpaceHelper.HsvToRgb(-360.0, 1.0, 1.0, 120));
    }

    [Fact]
    public void TryParseHex_SupportsRgbRrggbbAarrggbbAndRejectsInvalid()
    {
        Assert.True(ColorSpaceHelper.TryParseHex("#F0A", out var shortHex));
        Assert.Equal(System.Windows.Media.Color.FromArgb(255, 0xFF, 0x00, 0xAA), shortHex);

        Assert.True(ColorSpaceHelper.TryParseHex("1a2b3c", out var noHash));
        Assert.Equal(System.Windows.Media.Color.FromArgb(255, 0x1A, 0x2B, 0x3C), noHash);

        Assert.True(ColorSpaceHelper.TryParseHex("  #80FF3B30  ", out var argb));
        Assert.Equal(System.Windows.Media.Color.FromArgb(0x80, 0xFF, 0x3B, 0x30), argb);

        Assert.False(ColorSpaceHelper.TryParseHex(null, out _));
        Assert.False(ColorSpaceHelper.TryParseHex("", out _));
        Assert.False(ColorSpaceHelper.TryParseHex("#12345", out _));
        Assert.False(ColorSpaceHelper.TryParseHex("#GGGGGG", out _));
    }

    [Fact]
    public void AlphaAndFormattingHelpers_WorkAsExpected()
    {
        var opaque = System.Windows.Media.Color.FromArgb(255, 0x00, 0x99, 0xFF);
        var translucent = System.Windows.Media.Color.FromArgb(128, 0x00, 0x99, 0xFF);

        Assert.Equal("#0099FF", ColorSpaceHelper.FormatDisplayHex(opaque));
        Assert.Equal("#800099FF", ColorSpaceHelper.FormatDisplayHex(translucent));
        Assert.Equal("#FF0099FF", ColorSpaceHelper.FormatArgbHex(opaque));

        Assert.Equal(100, ColorSpaceHelper.AlphaToPercent(255));
        Assert.Equal(0, ColorSpaceHelper.AlphaToPercent(0));
        Assert.Equal(50, ColorSpaceHelper.AlphaToPercent(128));
        Assert.Equal(255, ColorSpaceHelper.PercentToAlpha(100));
        Assert.Equal(0, ColorSpaceHelper.PercentToAlpha(0));
    }

    [Fact]
    public void RecentCustomColors_DeduplicatesCapsAndRoundtrips()
    {
        string tempFile = Path.Combine(Path.GetTempPath(), $"fokusshot_colors_{Guid.NewGuid():N}.json");
        try
        {
            var svc = new SettingsService(tempFile);
            var settings = new AppSettings();

            for (int i = 0; i < 10; i++)
            {
                settings.RecordRecentCustomColor($"#FF{i:X2}1020");
            }
            // Invalid color ignored
            settings.RecordRecentCustomColor("not-a-color");
            // Existing color moves to front without duplicating
            settings.RecordRecentCustomColor("#80051020");
            settings.RecordRecentCustomColor("#ff041020");

            Assert.Equal(8, settings.RecentCustomColors.Count);
            Assert.Equal("#FF041020", settings.RecentCustomColors[0]);
            Assert.Equal("#80051020", settings.RecentCustomColors[1]);

            svc.Save(settings);
            var loaded = svc.Load();
            Assert.Equal(settings.RecentCustomColors, loaded.RecentCustomColors);

            var cloned = loaded.Clone();
            Assert.Equal(loaded.RecentCustomColors, cloned.RecentCustomColors);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }
}

public class AppLinksAndVersionTests
{
    [Fact]
    public void IsAllowedExternalUrl_AcceptsHttpHttpsMailtoAndRejectsUnsafeSchemes()
    {
        Assert.True(AppLinks.IsAllowedExternalUrl("https://boosty.to/iuriimironov/donate"));
        Assert.True(AppLinks.IsAllowedExternalUrl("http://example.com/path"));
        Assert.True(AppLinks.IsAllowedExternalUrl("mailto:IuriiMironov@proton.me"));

        Assert.False(AppLinks.IsAllowedExternalUrl(null));
        Assert.False(AppLinks.IsAllowedExternalUrl(""));
        Assert.False(AppLinks.IsAllowedExternalUrl("   "));
        Assert.False(AppLinks.IsAllowedExternalUrl("/relative/path"));
        Assert.False(AppLinks.IsAllowedExternalUrl("file:///C:/Windows/System32/calc.exe"));
        Assert.False(AppLinks.IsAllowedExternalUrl("javascript:alert(1)"));
        Assert.False(AppLinks.IsAllowedExternalUrl("ms-msdt:/id"));
    }

    [Fact]
    public void AppVersionDisplay_FormatsAssemblyVersion()
    {
        Assert.StartsWith("FokusShot v", AppLinks.AppVersionDisplay, StringComparison.Ordinal);
        Assert.DoesNotContain("+", AppLinks.AppVersionDisplay, StringComparison.Ordinal);
    }
}

public class ArrowAndHitTestRegressionTests
{
    [Theory]
    [InlineData(1.2, 3.5)]
    [InlineData(4.0, 3.5)]
    [InlineData(10.0, 9.0)]
    [InlineData(18.0, 6.0)]
    [InlineData(40.0, 3.5)]
    public void ArrowAnnotation_AndCallout_RenderShortLengthsWithoutClampException(double length, double thickness)
    {
        var arrow = new ArrowAnnotation
        {
            Start = new System.Windows.Point(20, 20),
            End = new System.Windows.Point(20 + length, 20),
            Color = Colors.Red,
            Thickness = thickness
        };

        var callout = new TextCalloutAnnotation
        {
            TextPosition = new System.Windows.Point(20, 20),
            TargetPoint = new System.Windows.Point(100, 100),
            Text = "Test",
            Color = Colors.Red,
            Thickness = thickness
        };
        var box = callout.GetBoxRect();
        var anchor = TextCalloutAnnotation.ComputeEdgeAnchor(box, callout.TargetPoint);
        callout.TargetPoint = new System.Windows.Point(anchor.X + length, anchor.Y);

        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            arrow.Render(dc);
            callout.Render(dc);
        }

        var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(160, 160, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(visual);
        Assert.Equal(160, rtb.PixelWidth);
    }

    [Theory]
    [InlineData("#F  F F")]
    [InlineData("#FF F  F")]
    [InlineData("#12 34 56")]
    public void ColorSpaceHelper_TryParseHex_RejectsInternalWhitespace(string malformed)
    {
        Assert.False(ColorSpaceHelper.TryParseHex(malformed, out _));
    }
}

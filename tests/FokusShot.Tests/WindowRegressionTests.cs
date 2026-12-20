using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using FokusShot.Annotations;
using FokusShot.Controls;
using FokusShot.Core;
using FokusShot.Overlays;
using FokusShot.Settings;
using FokusShot.Translation;
using Xunit;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using Button = System.Windows.Controls.Button;
using Application = System.Windows.Application;

namespace FokusShot.Tests;

// WPF allows only one Application in a process. Keep its resources on one STA and
// isolate it from tests that change LocalizationService's global language.
[CollectionDefinition("WPF windows", DisableParallelization = true)]
public class WindowCollection : ICollectionFixture<WindowFixture> { }

public sealed class WindowFixture : IDisposable
{
    private readonly Thread _thread;
    public Dispatcher Dispatcher { get; }

    public WindowFixture()
    {
        var ready = new TaskCompletionSource<Dispatcher>();
        _thread = new Thread(() =>
        {
            try
            {
                var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                app.Resources.MergedDictionaries.Add(new ResourceDictionary
                {
                    Source = new Uri("/FokusShot;component/Themes/DarkTheme.xaml", UriKind.Relative)
                });
                LocalizationService.ApplyLanguage(LocalizationService.CurrentSetting);
                ready.SetResult(app.Dispatcher);
                Dispatcher.Run();
            }
            catch (Exception ex) { ready.TrySetException(ex); }
        }) { IsBackground = true };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        Dispatcher = ready.Task.GetAwaiter().GetResult();
    }

    public void Dispose()
    {
        Dispatcher.Invoke(() => Application.Current.Shutdown());
        _thread.Join(TimeSpan.FromSeconds(5));
    }
}

[Collection("WPF windows")]
public class WindowRegressionTests(WindowFixture ui)
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static T Field<T>(object obj, string name) =>
        (T)obj.GetType().GetField(name, Private)!.GetValue(obj)!;

    private static CapturedScreen Screen()
    {
        var pixels = new byte[120 * 80 * 4];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = (byte)(i / 4 % 120);
            pixels[i + 3] = 255;
        }
        var bmp = BitmapSource.Create(120, 80, 96, 96, PixelFormats.Bgra32, null, pixels, 480);
        bmp.Freeze();
        return new CapturedScreen(bmp, pixels, 120, 80, new Int32Rect(-120, 0, 120, 80));
    }

    [Theory]
    [InlineData(true, BlurStyle.Pixelate)]
    [InlineData(false, BlurStyle.SoftBlur)]
    public void TranslationCommands_UseCompositeAndOpaqueOcrMask(bool keyboard, BlurStyle style) =>
        ui.Dispatcher.Invoke(() =>
        {
            var screen = Screen();
            var settings = new AppSettings { PrimaryTranslator = TranslatorProviderKind.Offline, FallbackTranslator = TranslatorProviderKind.None };
            var capture = new CaptureOverlay(screen, [], settings, _ => { });
            // Use a synthetic desktop and leave the actual capture overlay off screen.
            typeof(CaptureOverlay).GetField("_canvasW", Private)!.SetValue(capture, 120d);
            typeof(CaptureOverlay).GetField("_canvasH", Private)!.SetValue(capture, 80d);
            using var source = new HwndSource(new HwndSourceParameters("test") { WindowStyle = 0 });
            KeyEventArgs KeyArgs(Key key) => new(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = Keyboard.KeyDownEvent };
            capture.HandleKeyDown(KeyArgs(Key.A), ModifierKeys.Control);
            capture.AnnotationLayer.History.Items.Add(new BlurAnnotation(screen, 1, 1, style, 8)
            {
                Bounds = new Rect(10, 10, 30, 20)
            });
            capture.AnnotationLayer.History.Items.Add(new RectangleAnnotation
            {
                Bounds = new Rect(60, 10, 30, 30), Color = Colors.Red, Thickness = 6
            });
            TranslationWindow? result = null;
            capture.TranslationCreated += window =>
            {
                result = window;
                window.Opacity = 0;
                window.ShowActivated = false;
                window.ShowInTaskbar = false;
            };
            try
            {
                if (keyboard)
                {
                    var key = KeyArgs(Key.T);
                    capture.HandleKeyDown(key, ModifierKeys.Control);
                    Assert.True(key.Handled);
                }
                else
                    capture.EditorToolbar.BtnTranslate.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

                Assert.NotNull(result);
                var pixels = Field<byte[]>(result, "_sourcePixels");
                for (int y = 10; y < 30; y++)
                    Assert.All(pixels.Skip(y * 480 + 40).Take(120), b => Assert.Equal(255, b));
                Assert.Equal(255, pixels[20 * 480 + 60 * 4 + 2]); // drawn red border
                Assert.Equal(0, screen.PixelsBgra32[20 * 480 + 60 * 4 + 2]);
                var displayed = new byte[pixels.Length];
                Field<BitmapSource>(result, "_sourceImage").CopyPixels(displayed, 480, 0);
                Assert.NotEqual(255, displayed[20 * 480 + 20 * 4]);
                Assert.Equal(255, displayed[20 * 480 + 60 * 4 + 2]);
            }
            finally { result?.Close(); }
        });

    [Fact]
    public void OcrMask_ClipsRotatedBlurAtFractionalDpiAndFollowsRemoval() =>
        ui.Dispatcher.Invoke(() =>
        {
            var screen = Screen();
            var canvas = new AnnotationCanvas();
            var blur = new BlurAnnotation(screen, 1.5, 1.5, BlurStyle.Pixelate, 4)
            {
                Bounds = new Rect(6, 12, 24, 8), RotationDegrees = 90
            };
            canvas.History.Items.Add(blur);
            var selection = new Rect(15, 10, 30, 20);
            var (image, pixels) = canvas.RenderForTranslation(screen, selection, 1.5, 1.5);
            Assert.Equal(46, image.PixelWidth); // rounded edges at 22.5 and 67.5
            int stride = image.PixelWidth * 4;
            Assert.Equal(255, pixels[25 * stride]);
            Assert.NotEqual(255, pixels[25 * stride + 16 * 4]);
            canvas.History.Items.Clear();
            Assert.NotEqual(255, canvas.RenderForTranslation(screen, selection, 1.5, 1.5).OcrPixels[25 * stride]);
        });

    [Fact]
    public void CaptureStyle_DisabledUsesEditorDefaults() =>
        ui.Dispatcher.Invoke(() =>
        {
            var settings = new AppSettings
            {
                RememberLastStyle = false, LastColorHex = "#FF123456", LastThickness = 9, LastCaptureTool = AnnotationTool.Pencil
            };
            var capture = new CaptureOverlay(Screen(), [], settings, _ => { });
            var defaults = new AnnotationCanvas();
            Assert.Equal(defaults.ActiveTool, capture.AnnotationLayer.ActiveTool);
            Assert.Equal(defaults.ActiveThickness, capture.AnnotationLayer.ActiveThickness);
            Assert.Equal(defaults.ActiveColor, capture.AnnotationLayer.ActiveColor);
            capture.Close();
        });

    [Fact]
    public void ClickThrough_WithoutRegistrationWarnsAndToolbarCanExit() =>
        ui.Dispatcher.Invoke(() =>
        {
            var live = new LiveDrawOverlay(new AppSettings(), _ => { });
            live.RefreshSettings(clickThroughRegistered: false);
            var toolbar = Field<LiveDrawToolbarWindow>(live, "_toolbarWindow");
            var button = toolbar.FloatingToolbar.BtnClickThrough;
            Assert.Contains("F2", toolbar.StatusText.Text);
            Assert.DoesNotContain("F2", button.Content.ToString());
            live.SetClickThrough(true);
            Assert.True(live.IsClickThrough);
            Assert.Equal(Visibility.Visible, toolbar.StatusPill.Visibility);
            button.IsChecked = false;
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.False(live.IsClickThrough);
            live.RefreshSettings(clickThroughRegistered: true);
            Assert.Contains("F2", button.Content.ToString());
            live.Close();
            toolbar.Close();
        });

    [Fact]
    public void StrictOffline_CancelsBothOpenWindowsAndUpdatesTheirNextProvider() =>
        ui.Dispatcher.Invoke(() =>
        {
            var current = new AppSettings();
            var screen = Screen();
            TranslationWindow Open() => new(screen.Image, screen.PixelsBgra32, 120, 80, 120, 80, 0, 0, current, _ => { });
            var windows = new[] { Open(), Open() };
            var pending = windows.Select(window =>
                (CancellationToken)typeof(TranslationWindow).GetMethod("ResetCancellation", Private)!.Invoke(window, null)!).ToArray();

            var strict = current.Clone();
            strict.PrimaryTranslator = TranslatorProviderKind.Offline;
            strict.FallbackTranslator = TranslatorProviderKind.None;
            App.PublishSettings(current, strict, windows);
            Assert.All(pending, token => Assert.True(token.IsCancellationRequested));
            foreach (var window in windows)
            {
                var settings = Field<AppSettings>(window, "_settings");
                Assert.Same(current, settings);
                var chain = FallbackTranslatorProvider.CreateFromSettings(settings);
                Assert.IsType<OfflineTranslatorProvider>(Assert.Single(chain.Providers));
            }

            current.TranslateTargetLanguage = "ja";
            windows[1].SyncLanguageSelection();
            Assert.Equal("ja", ((System.Windows.Controls.ComboBoxItem)windows[1].ComboTargetLanguage.SelectedItem).Tag);
            Assert.Equal(TranslatorProviderKind.None, current.FallbackTranslator);
            foreach (var window in windows) window.Close();
        });

    [Fact]
    public void SettingsDialog_PreservesChangesMadeByOtherWindowsWhileEditing() =>
        ui.Dispatcher.Invoke(() =>
        {
            var current = new AppSettings();
            AppSettings? saved = null;
            var dialog = new SettingsWindow(current, false, (candidate, _) =>
            {
                saved = candidate;
                return (true, null);
            });
            current.TranslateTargetLanguage = "fr";
            current.LastThickness = 10;
            current.LastLaserColorHex = "#FF122334";
            current.RecordRecentStamp("new");
            current.RecordRecentCustomColor("#FF112233");
            dialog.SliderBlurStrength.Value = 17;
            typeof(SettingsWindow).GetMethod("Save_Click", Private)!.Invoke(dialog, [dialog, new RoutedEventArgs()]);
            Assert.NotNull(saved);
            Assert.Equal("fr", saved.TranslateTargetLanguage);
            Assert.Equal(10, saved.LastThickness);
            Assert.Equal("#FF122334", saved.LastLaserColorHex);
            Assert.Equal("new", Assert.Single(saved.RecentStampIds));
            Assert.Equal("#FF112233", Assert.Single(saved.RecentCustomColors));
            Assert.Equal(17, saved.BlurStrength);
        });

    [Fact]
    public void CaptureOverlay_ReusesGraphicsResourcesAndUnhooksRenderLoopOnClose() =>
        ui.Dispatcher.Invoke(() =>
        {
            var screen = Screen();
            var capture = new CaptureOverlay(screen, [], new AppSettings(), _ => { });
            typeof(CaptureOverlay).GetField("_canvasW", Private)!.SetValue(capture, 1920d);
            typeof(CaptureOverlay).GetField("_canvasH", Private)!.SetValue(capture, 1080d);

            Assert.False(capture.AllowsTransparency);

            var dimGroup = Assert.IsType<GeometryGroup>(capture.DimPath.Data);
            Assert.Equal(FillRule.EvenOdd, dimGroup.FillRule);

            var initialBitmap = Assert.IsType<WriteableBitmap>(capture.MagnifierImage.Source);
            var initialBrush = Assert.IsType<SolidColorBrush>(capture.MagnifierColorSwatch.Background);

            var updateMagnifier = typeof(CaptureOverlay).GetMethod("UpdateMagnifier", Private)!;
            var updateVisuals = typeof(CaptureOverlay).GetMethod("UpdateVisuals", Private)!;
            var hookRenderLoop = typeof(CaptureOverlay).GetMethod("HookRenderLoop", Private)!;

            updateVisuals.Invoke(capture, null);
            updateMagnifier.Invoke(capture, [new System.Windows.Point(25, 15)]);
            Assert.Same(dimGroup, capture.DimPath.Data);
            Assert.Same(initialBitmap, capture.MagnifierImage.Source);
            Assert.Same(initialBrush, capture.MagnifierColorSwatch.Background);
            Assert.Equal("#000019", Field<string>(capture, "_currentHex"));
            Assert.Equal("#000019 (25,15)", capture.MagnifierHexText.Text);

            double firstX = capture.MagnifierTransform.X;
            double firstY = capture.MagnifierTransform.Y;

            updateMagnifier.Invoke(capture, [new System.Windows.Point(50, 20)]);
            Assert.Same(initialBitmap, capture.MagnifierImage.Source);
            Assert.Same(initialBrush, capture.MagnifierColorSwatch.Background);
            Assert.Equal("#000032", Field<string>(capture, "_currentHex"));
            Assert.Equal("#000032 (50,20)", capture.MagnifierHexText.Text);
            Assert.True(capture.MagnifierTransform.X != firstX || capture.MagnifierTransform.Y != firstY);

            using var source = new HwndSource(new HwndSourceParameters("test") { WindowStyle = 0 });
            var selectAll = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.A) { RoutedEvent = Keyboard.KeyDownEvent };
            capture.HandleKeyDown(selectAll, ModifierKeys.Control);
            Assert.Same(dimGroup, capture.DimPath.Data);

            hookRenderLoop.Invoke(capture, null);
            Assert.True(Field<bool>(capture, "_renderLoopHooked"));

            capture.Close();
            Assert.False(Field<bool>(capture, "_renderLoopHooked"));
        });

    [Fact]
    public void CaptureOverlay_EditorToolbarAdaptsOnNarrowAndMultiMonitorLayouts() =>
        ui.Dispatcher.Invoke(() =>
        {
            var screen = Screen();
            var capture = new CaptureOverlay(screen, [], new AppSettings(), _ => { });
            try
            {
                var updateVisuals = typeof(CaptureOverlay).GetMethod("UpdateVisuals", Private)!;
                var enterEditing = typeof(CaptureOverlay).GetMethod("EnterEditingState", Private)!;

                // Measure real unscaled 2-row toolbar width to ensure it fits portrait 720 DIP width at scale 1.0.
                var unscaledSize = capture.EditorToolbar.MeasureUnscaledSize();
                Assert.True(unscaledSize.Width <= 704, $"2-row unscaled width {unscaledSize.Width} exceeded 704 DIPs");

                // 1. Exact 3-monitor layout @ 150% primary DPI:
                //    Mon1: [1310..2590] x [0..720], Mon2: [720..3280] x [720..2160], Mon3 (portrait): [0..720] x [720..2000].
                var mon1 = new Rect(1310, 0, 1280, 720);
                var mon2 = new Rect(720, 720, 2560, 1440);
                var mon3 = new Rect(0, 720, 720, 1280);
                typeof(CaptureOverlay).GetField("_canvasW", Private)!.SetValue(capture, 3280d);
                typeof(CaptureOverlay).GetField("_canvasH", Private)!.SetValue(capture, 2160d);
                capture._monitorRectsDip = [mon1, mon2, mon3];

                // Portrait Monitor 3 (left and right edges): stays strictly inside [8..712] at scale 1.0.
                typeof(CaptureOverlay).GetField("_selectionDip", Private)!.SetValue(capture, new Rect(10, 1800, 180, 120));
                enterEditing.Invoke(capture, null);
                capture.EditorToolbar.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));

                Assert.Equal(1.0, capture.EditorToolbar.ToolbarScale, 3);
                double leftMon3 = System.Windows.Controls.Canvas.GetLeft(capture.EditorToolbar);
                double topMon3 = System.Windows.Controls.Canvas.GetTop(capture.EditorToolbar);
                double wMon3 = capture.EditorToolbar.DesiredSize.Width;
                double hMon3 = capture.EditorToolbar.DesiredSize.Height;
                Assert.True(leftMon3 >= 8, $"Mon3 left {leftMon3} < 8");
                Assert.True(leftMon3 + wMon3 <= 712 + 1.0, $"Mon3 right edge {leftMon3 + wMon3} exceeded 712");
                Assert.True(topMon3 >= 728 && topMon3 + hMon3 <= 1992 + 1.0);

                // Monitor 1 horizontal tracking: moving selection left -> center -> right shifts toolbar monotonically
                // and never clips past Mon1 right edge (2582).
                typeof(CaptureOverlay).GetField("_selectionDip", Private)!.SetValue(capture, new Rect(1330, 120, 200, 120));
                updateVisuals.Invoke(capture, null);
                double mon1XLeft = System.Windows.Controls.Canvas.GetLeft(capture.EditorToolbar);

                typeof(CaptureOverlay).GetField("_selectionDip", Private)!.SetValue(capture, new Rect(1850, 120, 200, 120));
                updateVisuals.Invoke(capture, null);
                double mon1XMid = System.Windows.Controls.Canvas.GetLeft(capture.EditorToolbar);

                typeof(CaptureOverlay).GetField("_selectionDip", Private)!.SetValue(capture, new Rect(2370, 120, 200, 120));
                updateVisuals.Invoke(capture, null);
                capture.EditorToolbar.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
                double mon1XRight = System.Windows.Controls.Canvas.GetLeft(capture.EditorToolbar);
                double wMon1 = capture.EditorToolbar.DesiredSize.Width;

                Assert.True(mon1XLeft >= 1318, $"Mon1 left {mon1XLeft} < 1318");
                Assert.True(mon1XLeft < mon1XMid && mon1XMid < mon1XRight, $"Expected monotonic X: {mon1XLeft} < {mon1XMid} < {mon1XRight}");
                Assert.True(mon1XRight + wMon1 <= 2582 + 1.0, $"Mon1 right edge {mon1XRight + wMon1} exceeded 2582");

                // 2. Multi-monitor L-shape (1920x1080 + 2560x1440):
                //    Selection at bottom of shorter left monitor must flip above on left monitor (no dead zone).
                typeof(CaptureOverlay).GetField("_canvasW", Private)!.SetValue(capture, 4480d);
                typeof(CaptureOverlay).GetField("_canvasH", Private)!.SetValue(capture, 1440d);
                capture._monitorRectsDip = [new Rect(0, 0, 1920, 1080), new Rect(1920, 0, 2560, 1440)];
                typeof(CaptureOverlay).GetField("_selectionDip", Private)!.SetValue(capture, new Rect(100, 960, 260, 100));

                updateVisuals.Invoke(capture, null);
                capture.EditorToolbar.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));

                double leftShorter = System.Windows.Controls.Canvas.GetLeft(capture.EditorToolbar);
                double topShorter = System.Windows.Controls.Canvas.GetTop(capture.EditorToolbar);
                double hShorter = capture.EditorToolbar.DesiredSize.Height;
                Assert.True(leftShorter >= 8 && leftShorter + capture.EditorToolbar.DesiredSize.Width <= 1912 + 1.0);
                Assert.True(topShorter + hShorter <= 960, $"Expected toolbar above selection (top+h={topShorter + hShorter} <= 960)");
            }
            finally
            {
                capture.Close();
            }
        });

    [Fact]
    public void PublishSettings_PreservesLanguagePreviewWhenUiLanguageIsUnchanged() =>
        ui.Dispatcher.Invoke(() =>
        {
            var previousSetting = LocalizationService.CurrentSetting;
            try
            {
                var current = new AppSettings { UiLanguage = AppLanguage.Russian };
                LocalizationService.ApplyLanguage(AppLanguage.English);

                var updatedSameLanguage = current.Clone();
                updatedSameLanguage.FallbackTranslator = TranslatorProviderKind.Offline;
                App.PublishSettings(current, updatedSameLanguage, []);
                Assert.Equal(AppLanguage.English, LocalizationService.CurrentSetting);

                LocalizationService.ApplyLanguage(AppLanguage.Russian);
                var updatedChangedLanguage = current.Clone();
                updatedChangedLanguage.UiLanguage = AppLanguage.English;
                App.PublishSettings(current, updatedChangedLanguage, []);
                Assert.Equal(AppLanguage.English, LocalizationService.CurrentSetting);
            }
            finally
            {
                LocalizationService.ApplyLanguage(previousSetting);
            }
        });

    [Fact]
    public void MultiMonitorMixedDpi_PinAndTranslationWindows_PositionAndScaleOnTargetMonitor() =>
        ui.Dispatcher.Invoke(() =>
        {
            var pixels = new byte[600 * 400 * 4];
            var bmp = BitmapSource.Create(600, 400, 96, 96, PixelFormats.Bgra32, null, pixels, 600 * 4);
            bmp.Freeze();

            // CaptureOverlay at 1.5 DPI over a virtual desktop spanning [-1920..3840].
            var screen = new CapturedScreen(bmp, pixels, 600, 400, new Int32Rect(-1920, -200, 3840, 1400));
            var capture = new CaptureOverlay(screen, [], new AppSettings(), _ => { });
            try
            {
                typeof(CaptureOverlay).GetField("_dpiX", Private)!.SetValue(capture, 1.5);
                typeof(CaptureOverlay).GetField("_dpiY", Private)!.SetValue(capture, 1.5);
                typeof(CaptureOverlay).GetField("_canvasW", Private)!.SetValue(capture, 3840 / 1.5);
                typeof(CaptureOverlay).GetField("_canvasH", Private)!.SetValue(capture, 1400 / 1.5);
                typeof(CaptureOverlay).GetField("_selectionDip", Private)!.SetValue(capture, new Rect(100, 80, 200, 100));

                var physBounds = capture.GetSelectionPhysicalBounds();
                Assert.Equal(new Int32Rect(-1920 + 150, -200 + 120, 300, 150), physBounds);
            }
            finally
            {
                capture.Close();
            }

            var cropPixels = new byte[400 * 300 * 4];
            var cropBmp = BitmapSource.Create(400, 300, 96, 96, PixelFormats.Bgra32, null, cropPixels, 400 * 4);
            cropBmp.Freeze();

            // Secondary monitor at 1.0 DPI on the left: [-1920, -200, 1920, 1040]
            var leftMonitor100 = new MonitorDisplayInfo(
                new Int32Rect(-1920, -200, 1920, 1080),
                new Int32Rect(-1920, -200, 1920, 1040),
                1.0,
                1.0);

            var pin = new PinWindow(cropBmp, -1700, -100, leftMonitor100);
            try
            {
                Assert.Equal(400.0, pin.PinnedImage.Width, 2);
                Assert.Equal(300.0, pin.PinnedImage.Height, 2);
                Assert.Equal(-1700 - PinWindow.FrameInsetDip, pin.Left, 2);
                Assert.Equal(-100 - PinWindow.FrameInsetDip, pin.Top, 2);

                // Moving to 150% and 200% DPI monitors keeps 1:1 physical pixels.
                pin.ApplyDpi(new DpiScale(1.5, 1.5));
                Assert.Equal(400.0 / 1.5, pin.PinnedImage.Width, 2);
                Assert.Equal(300.0 / 1.5, pin.PinnedImage.Height, 2);

                pin.ApplyDpi(new DpiScale(2.0, 2.0));
                Assert.Equal(200.0, pin.PinnedImage.Width, 2);
                Assert.Equal(150.0, pin.PinnedImage.Height, 2);
            }
            finally
            {
                pin.Close();
            }

            // High-DPI secondary monitor at 2.0 DPI on the right: [3840, 0, 3840, 2080] -> DIP [1920, 0, 1920, 1040]
            var rightMonitor200 = new MonitorDisplayInfo(
                new Int32Rect(3840, 0, 3840, 2160),
                new Int32Rect(3840, 0, 3840, 2080),
                2.0,
                2.0);

            var trans = new TranslationWindow(
                cropBmp,
                cropPixels,
                400,
                300,
                new Int32Rect(4200, 200, 400, 300),
                new AppSettings(),
                _ => { },
                rightMonitor200);
            try
            {
                // 1:1 at 200% DPI => 200x150 DIPs
                Assert.Equal(200.0, trans.BaseDipWidth, 2);
                Assert.Equal(150.0, trans.BaseDipHeight, 2);
                Assert.Equal(200.0, trans.LensImage.Width, 2);
                Assert.Equal(150.0, trans.LensImage.Height, 2);

                // Positioned inside rightMonitor200 WorkAreaDip [1920..3840] x [0..1040], not clamped to primary WorkArea
                var waDip = rightMonitor200.WorkAreaDip;
                Assert.True(trans.Left >= waDip.Left + 8 - 0.1 && trans.Left + trans.Width <= waDip.Right - 8 + 0.1);
                Assert.True(trans.Top >= waDip.Top + 8 - 0.1 && trans.Top + trans.Height <= waDip.Bottom - 8 + 0.1);

                trans.ApplyLensZoom(2.0, resizeWindow: true, showToast: false);
                Assert.Equal(400.0, trans.LensImage.Width, 2);
                Assert.Equal(300.0, trans.LensImage.Height, 2);
                Assert.True(trans.Left >= waDip.Left + 8 - 0.1 && trans.Left + trans.Width <= waDip.Right - 8 + 0.1);

                trans.ApplyDpi(new DpiScale(1.0, 1.0));
                Assert.Equal(400.0, trans.BaseDipWidth, 2);
                Assert.Equal(300.0, trans.BaseDipHeight, 2);
            }
            finally
            {
                trans.Close();
            }
        });

    [Fact]
    public void ColorPickerWindow_ClampsToTargetSecondaryMonitorWorkArea() =>
        ui.Dispatcher.Invoke(() =>
        {
            // Secondary monitor with negative X coordinates and 125% DPI
            var secondaryMonitor = new MonitorDisplayInfo(
                new Int32Rect(-1920, 0, 1920, 1080),
                new Int32Rect(-1920, 0, 1920, 1030),
                1.25,
                1.25);
            var waDip = secondaryMonitor.WorkAreaDip; // Left = -1536, Right = 0, Top = 0, Bottom = 824

            var picker = new ColorPickerWindow(
                Colors.Red,
                null,
                monitorOverride: secondaryMonitor,
                targetCenterPx: (-1900, 1015));
            try
            {
                picker.ClampToWorkArea(secondaryMonitor);
                double w = picker.ActualWidth > 0 ? picker.ActualWidth : picker.Width;
                double h = picker.ActualHeight > 0 ? picker.ActualHeight : 440;
                Assert.True(picker.Left >= waDip.Left + 4 - 0.5, $"Left {picker.Left} < {waDip.Left + 4}");
                Assert.True(picker.Left + w <= waDip.Right - 4 + 0.5, $"Right {picker.Left + w} > {waDip.Right - 4}");
                Assert.True(picker.Top >= waDip.Top + 4 - 0.5, $"Top {picker.Top} < {waDip.Top + 4}");
                Assert.True(picker.Top + h <= waDip.Bottom - 4 + 0.5, $"Bottom {picker.Top + h} > {waDip.Bottom - 4}");
            }
            finally
            {
                picker.Close();
            }
        });

    [Fact]
    public void LiveDrawToolbarWindow_NoActivateAndForwardsHotkeysAfterToolbarClicks() =>
        ui.Dispatcher.Invoke(() =>
        {
            var settings = new AppSettings();
            var live = new LiveDrawOverlay(settings, _ => { });
            var toolbarWindow = Field<LiveDrawToolbarWindow>(live, "_toolbarWindow");

            try
            {
                Assert.False(toolbarWindow.ShowActivated);

                using var toolbarSource = new HwndSource(new HwndSourceParameters("toolbar-test") { WindowStyle = 0 });
                long exStyle = LiveDrawToolbarWindow.ApplyNoActivateStyle(toolbarSource.Handle);
                Assert.NotEqual(0, exStyle & NativeMethods.WS_EX_NOACTIVATE);
                Assert.NotEqual(0, exStyle & NativeMethods.WS_EX_TOOLWINDOW);

                // Click toolbar buttons (Select tool + Thickness)
                toolbarWindow.FloatingToolbar.BtnSelect.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(AnnotationTool.Select, live.AnnotationLayer.ActiveTool);
                toolbarWindow.FloatingToolbar.ThicknessButtons[2].Button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(6.0, live.AnnotationLayer.ActiveThickness);

                // Add an annotation, then forward hotkeys through toolbarWindow PreviewKeyDown
                var rect = new RectangleAnnotation { Bounds = new Rect(10, 10, 40, 40) };
                live.AnnotationLayer.History.Execute(new AddAnnotationCommand(live.AnnotationLayer.History, rect));
                live.AnnotationLayer.SetSelection(rect);

                KeyEventArgs MakeToolbarKey(Key key) => new(Keyboard.PrimaryDevice, toolbarSource, 0, key)
                {
                    RoutedEvent = UIElement.PreviewKeyDownEvent
                };

                // Space rotates selected annotation via forwarded toolbar key event
                var spaceArgs = MakeToolbarKey(Key.Space);
                toolbarWindow.RaiseEvent(spaceArgs);
                Assert.True(spaceArgs.Handled);
                Assert.Equal(45.0, rect.RotationDegrees);

                // Tool shortcut via toolbar key event
                var pArgs = MakeToolbarKey(Key.P);
                toolbarWindow.RaiseEvent(pArgs);
                Assert.True(pArgs.Handled);
                Assert.Equal(AnnotationTool.Pencil, live.AnnotationLayer.ActiveTool);

                // Ctrl+Z via direct HandleKeyDown
                using var liveSource = new HwndSource(new HwndSourceParameters("live-test") { WindowStyle = 0 });
                var undoArgs = new KeyEventArgs(Keyboard.PrimaryDevice, liveSource, 0, Key.Z) { RoutedEvent = Keyboard.KeyDownEvent };
                live.HandleKeyDown(undoArgs, ModifierKeys.Control);
                Assert.True(undoArgs.Handled);
                Assert.Equal(0.0, rect.RotationDegrees);

                var redoArgs = new KeyEventArgs(Keyboard.PrimaryDevice, liveSource, 0, Key.Y) { RoutedEvent = Keyboard.KeyDownEvent };
                live.HandleKeyDown(redoArgs, ModifierKeys.Control);
                Assert.True(redoArgs.Handled);
                Assert.Equal(45.0, rect.RotationDegrees);

                // Escape closes LiveDrawOverlay when forwarded from toolbarWindow
                bool closed = false;
                live.Closed += (_, _) => closed = true;
                var escArgs = MakeToolbarKey(Key.Escape);
                toolbarWindow.RaiseEvent(escArgs);
                Assert.True(escArgs.Handled);
                Assert.True(closed);
            }
            finally
            {
                if (live.IsLoaded) live.Close();
                if (toolbarWindow.IsLoaded) toolbarWindow.Close();
            }
        });

    [Fact]
    public void LiveDrawAndEyedropperOverlays_PreserveVirtualDesktopCoverageOnDpiChanged() =>
        ui.Dispatcher.Invoke(() =>
        {
            var virtualBounds = new Int32Rect(-1080, -1080, 4920, 3240);
            var live = new LiveDrawOverlay(new AppSettings(), _ => { }, virtualBounds);
            var toolbarWindow = Field<LiveDrawToolbarWindow>(live, "_toolbarWindow");

            var pixels = new byte[120 * 80 * 4];
            var bmp = BitmapSource.Create(120, 80, 96, 96, PixelFormats.Bgra32, null, pixels, 480);
            bmp.Freeze();
            var screen = new CapturedScreen(bmp, pixels, 120, 80, virtualBounds);
            var eyedropper = new EyedropperOverlay(screen);

            try
            {
                var onDpiChanged = typeof(Window).GetMethod("OnDpiChanged", Private)!;

                onDpiChanged.Invoke(live, [new DpiScale(1.0, 1.0), new DpiScale(1.5, 1.5)]);
                Assert.Equal(4920.0 / 1.5, live.RootGrid.Width, 2);
                Assert.Equal(3240.0 / 1.5, live.RootGrid.Height, 2);
                Assert.Equal(4920.0 / 1.5, live.AnnotationLayer.Width, 2);
                Assert.Equal(3240.0 / 1.5, live.AnnotationLayer.Height, 2);
                Assert.Equal(4920.0 / 1.5, live.LaserLayer.Width, 2);
                Assert.Equal(1.5, live.AnnotationLayer.DpiScaleX, 3);

                onDpiChanged.Invoke(live, [new DpiScale(1.5, 1.5), new DpiScale(2.0, 2.0)]);
                Assert.Equal(2460.0, live.RootGrid.Width, 2);
                Assert.Equal(1620.0, live.RootGrid.Height, 2);
                Assert.Equal(2.0, live.AnnotationLayer.DpiScaleY, 3);

                onDpiChanged.Invoke(eyedropper, [new DpiScale(1.0, 1.0), new DpiScale(1.5, 1.5)]);
                Assert.Equal(4920.0 / 1.5, eyedropper.RootCanvas.Width, 2);
                Assert.Equal(3240.0 / 1.5, eyedropper.RootCanvas.Height, 2);
                Assert.Equal(1.5, Field<double>(eyedropper, "_dpiX"), 3);

                onDpiChanged.Invoke(eyedropper, [new DpiScale(1.5, 1.5), new DpiScale(2.0, 2.0)]);
                Assert.Equal(2460.0, eyedropper.RootCanvas.Width, 2);
                Assert.Equal(1620.0, eyedropper.RootCanvas.Height, 2);
                Assert.Equal(2.0, Field<double>(eyedropper, "_dpiY"), 3);
            }
            finally
            {
                if (live.IsLoaded) live.Close();
                if (toolbarWindow.IsLoaded) toolbarWindow.Close();
                eyedropper.Close();
            }
        });

    [Fact]
    public void TranslationWindowAndFloatingToolbar_RefreshAllTextsAndThicknessTooltipsOnUiLanguageChange() =>
        ui.Dispatcher.Invoke(() =>
        {
            var previousLang = LocalizationService.CurrentSetting;
            var screen = Screen();
            var settings = new AppSettings { UiLanguage = AppLanguage.Russian };
            LocalizationService.ApplyLanguage(AppLanguage.Russian);

            var toolbar = new FloatingToolbar();
            var trans = new TranslationWindow(screen.Image, screen.PixelsBgra32, 120, 80, new Int32Rect(0, 0, 120, 80), settings, _ => { });
            try
            {
                Assert.All(toolbar.ThicknessButtons, item =>
                    Assert.Contains("Толщина:", item.Button.ToolTip?.ToString() ?? string.Empty));
                Assert.Contains("Колесо", trans.TxtFooterHint.Text);
                Assert.Equal("Перевод", trans.TxtTranslatedHeader.Text);

                // Simulate error state with localized key and active OCR blocks
                typeof(TranslationWindow).GetMethod("SetErrorKey", Private)!.Invoke(trans, ["TransWin_SettingsChanged"]);
                Assert.Contains("Повторить", trans.TxtErrorBanner.Text);

                // Switch UI language to English
                var updated = settings.Clone();
                updated.UiLanguage = AppLanguage.English;
                App.PublishSettings(settings, updated, [trans]);

                Assert.All(toolbar.ThicknessButtons, item =>
                    Assert.Contains("Thickness:", item.Button.ToolTip?.ToString() ?? string.Empty));
                Assert.Contains("Scroll", trans.TxtFooterHint.Text);
                Assert.Equal("Translation", trans.TxtTranslatedHeader.Text);
                Assert.Contains("Retry", trans.TxtErrorBanner.Text);
                Assert.Equal("Error", trans.TxtStatusBar.Text);

                var blockTooltip = Field<System.Windows.Controls.ToolTip>(trans, "_blockTooltip");
                Assert.Contains("Click", blockTooltip.Content?.ToString() ?? string.Empty);

                var autoOcrItem = (System.Windows.Controls.ComboBoxItem)trans.ComboOcrLanguage.Items[0];
                Assert.Equal("Auto (recommended)", autoOcrItem.Content);
            }
            finally
            {
                trans.Close();
                LocalizationService.ApplyLanguage(previousLang);
            }
        });

    [Fact]
    public void CaptureOverlay_InitializesHoveredWindowAndMagnifierFromCursorOnStartup() =>
        ui.Dispatcher.Invoke(() =>
        {
            var screen = Screen();
            var windowRects = new[] { new Int32Rect(-100, 10, 60, 40) };
            var capture = new CaptureOverlay(screen, windowRects, new AppSettings(), _ => { });
            try
            {
                typeof(CaptureOverlay).GetField("_canvasW", Private)!.SetValue(capture, 120d);
                typeof(CaptureOverlay).GetField("_canvasH", Private)!.SetValue(capture, 80d);

                // Cursor inside windowRect (-100.. -40, 10..50) at physical (-70, 25) -> image pixel (50, 25)
                capture.InitializeFromPhysicalCursor(-70, 25);

                Assert.Equal(Visibility.Visible, capture.MagnifierHud.Visibility);
                Assert.Equal(Visibility.Visible, capture.SelectionBorder.Visibility);
                Assert.Equal("#000032", Field<string>(capture, "_currentHex"));
                Assert.Equal(new Rect(20, 10, 60, 40), Field<Rect?>(capture, "_hoveredWindowDip"));
            }
            finally
            {
                capture.Close();
            }
        });

    [Fact]
    public void LiveDrawOverlay_PrepareForLiveSnapshot_CommitsTextAndClearsSelection() =>
        ui.Dispatcher.Invoke(() =>
        {
            var live = new LiveDrawOverlay(new AppSettings(), _ => { });
            var toolbarWindow = Field<LiveDrawToolbarWindow>(live, "_toolbarWindow");
            try
            {
                // Start an inline text edit on LiveDrawOverlay's AnnotationCanvas
                var beginNewTextBox = typeof(AnnotationCanvas).GetMethod("BeginNewTextBox", Private)!;
                beginNewTextBox.Invoke(live.AnnotationLayer, [new System.Windows.Point(40, 40), null]);
                Assert.True(live.AnnotationLayer.IsEditingText);

                var activeBox = Field<System.Windows.Controls.TextBox>(live.AnnotationLayer, "_activeTextBox");
                activeBox.Text = "Live note";

                live.PrepareForLiveSnapshot();

                Assert.False(live.AnnotationLayer.IsEditingText);
                Assert.Null(live.AnnotationLayer.SelectedAnnotation);
                var committed = Assert.IsType<TextAnnotation>(Assert.Single(live.AnnotationLayer.History.Items));
                Assert.Equal("Live note", committed.Text);
            }
            finally
            {
                if (live.IsLoaded) live.Close();
                if (toolbarWindow.IsLoaded) toolbarWindow.Close();
            }
        });

    [DllImport("user32.dll")]
    private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr dpiContext);

    [Fact]
    public void PinWindow_WmDpiChangedAndLiveCrossMonitorDrag_Preserves1To1SizeWithoutOscillation() =>
        ui.Dispatcher.Invoke(() =>
        {
            var pixels = new byte[600 * 400 * 4];
            var bmp = BitmapSource.Create(600, 400, 96, 96, PixelFormats.Bgra32, null, pixels, 600 * 4);
            bmp.Freeze();

            IntPtr prevDpiCtx = SetThreadDpiAwarenessContext(new IntPtr(-4)); // DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2
            PinWindow? pin = null;
            IntPtr bogusRectMem = Marshal.AllocHGlobal(Marshal.SizeOf<NativeMethods.RECT>());
            try
            {
                var primary = CoordinateMapper.GetPrimaryMonitorInfo();
                int startX = primary.WorkAreaPx.X + 120;
                int startY = primary.WorkAreaPx.Y + 120;

                pin = new PinWindow(bmp, startX, startY)
                {
                    Opacity = 0,
                    ShowActivated = false,
                    ShowInTaskbar = false
                };
                pin.Show();
                ui.Dispatcher.Invoke(() => { }, DispatcherPriority.Render);

                var hwnd = new WindowInteropHelper(pin).Handle;
                Assert.NotEqual(IntPtr.Zero, hwnd);

                int dpiChangedCount = 0;
                var observedSizes = new List<(int W, int H)>();
                var source = HwndSource.FromHwnd(hwnd)!;
                IntPtr MonitorHook(IntPtr h, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
                {
                    if (msg == NativeMethods.WM_DPICHANGED)
                        dpiChangedCount++;
                    return IntPtr.Zero;
                }
                source.AddHook(MonitorHook);

                try
                {
                    // 1. Non-dragging WM_DPICHANGED to 200% then 150% with bogus inflated SuggestedRects:
                    //    must NOT flash to SuggestedRect sizes; must keep exact 1:1 physical pixels.
                    var bogus200 = new NativeMethods.RECT
                    {
                        Left = startX,
                        Top = startY,
                        Right = startX + 1246,
                        Bottom = startY + 846
                    };
                    Marshal.StructureToPtr(bogus200, bogusRectMem, fDeleteOld: false);
                    NativeMethods.SendMessage(hwnd, NativeMethods.WM_DPICHANGED, new IntPtr((192 << 16) | 192), bogusRectMem);
                    ui.Dispatcher.Invoke(() => { }, DispatcherPriority.Render);

                    Assert.True(NativeMethods.GetWindowRect(hwnd, out var after200));
                    var expected200 = PinWindow.ComputeWindowPhysicalSize(600, 400, 2.0, 2.0, 1.0);
                    Assert.Equal(expected200.WidthPx, after200.Width);
                    Assert.Equal(expected200.HeightPx, after200.Height);
                    Assert.Equal(300.0, pin.PinnedImage.Width, 2);
                    Assert.Equal(200.0, pin.PinnedImage.Height, 2);

                    var bogus150 = new NativeMethods.RECT
                    {
                        Left = startX,
                        Top = startY,
                        Right = startX + 935,
                        Bottom = startY + 635
                    };
                    Marshal.StructureToPtr(bogus150, bogusRectMem, fDeleteOld: false);
                    NativeMethods.SendMessage(hwnd, NativeMethods.WM_DPICHANGED, new IntPtr((144 << 16) | 144), bogusRectMem);
                    ui.Dispatcher.Invoke(() => { }, DispatcherPriority.Render);

                    Assert.True(NativeMethods.GetWindowRect(hwnd, out var after150));
                    var expected150 = PinWindow.ComputeWindowPhysicalSize(600, 400, 1.5, 1.5, 1.0);
                    Assert.Equal(expected150.WidthPx, after150.Width);
                    Assert.Equal(expected150.HeightPx, after150.Height);
                    Assert.Equal(400.0, pin.PinnedImage.Width, 2);
                    Assert.Equal(400.0 / 1.5, pin.PinnedImage.Height, 2);

                    // 2. Active drag at extreme trailing edge (97% grab point) receiving WM_DPICHANGED to 100%
                    //    with bogus shrunk SuggestedRect (423x290): must preserve physical center and 1:1 size (623x423).
                    int grabX = after150.Left + (int)Math.Round(after150.Width * 0.97);
                    int grabY = after150.Top + (int)Math.Round(after150.Height * 0.97);
                    Assert.True(pin.BeginDragAtPhysicalCursor(grabX, grabY, after150));
                    double expectedCenterX = (after150.Left + after150.Right) / 2.0;
                    double expectedCenterY = (after150.Top + after150.Bottom) / 2.0;

                    var bogus100 = new NativeMethods.RECT
                    {
                        Left = after150.Left + 200,
                        Top = after150.Top + 140,
                        Right = after150.Left + 200 + 423,
                        Bottom = after150.Top + 140 + 290
                    };
                    Marshal.StructureToPtr(bogus100, bogusRectMem, fDeleteOld: false);
                    NativeMethods.SendMessage(hwnd, NativeMethods.WM_DPICHANGED, new IntPtr((96 << 16) | 96), bogusRectMem);
                    ui.Dispatcher.Invoke(() => { }, DispatcherPriority.Render);

                    Assert.True(NativeMethods.GetWindowRect(hwnd, out var after100));
                    var expected100 = PinWindow.ComputeWindowPhysicalSize(600, 400, 1.0, 1.0, 1.0);
                    Assert.Equal(expected100.WidthPx, after100.Width);
                    Assert.Equal(expected100.HeightPx, after100.Height);
                    Assert.InRange(Math.Abs((after100.Left + after100.Right) / 2.0 - expectedCenterX), 0, 1.5);
                    Assert.InRange(Math.Abs((after100.Top + after100.Bottom) / 2.0 - expectedCenterY), 0, 1.5);
                    pin.EndDrag();

                    // 3. Live cross-monitor sweep across all real mixed-DPI monitor pairs on the host machine.
                    var realMonitors = new List<(IntPtr Handle, Int32Rect Bounds, uint DpiX, uint DpiY)>();
                    NativeMethods.EnumDisplayMonitors(
                        IntPtr.Zero,
                        IntPtr.Zero,
                        (IntPtr hMon, IntPtr _, ref NativeMethods.RECT rc, IntPtr _) =>
                        {
                            var mi = new NativeMethods.MONITORINFO { cbSize = (uint)Marshal.SizeOf<NativeMethods.MONITORINFO>() };
                            if (NativeMethods.GetMonitorInfo(hMon, ref mi) &&
                                NativeMethods.GetDpiForMonitor(hMon, NativeMethods.MDT_EFFECTIVE_DPI, out uint dx, out uint dy) == 0)
                            {
                                realMonitors.Add((
                                    hMon,
                                    new Int32Rect(mi.rcMonitor.Left, mi.rcMonitor.Top, mi.rcMonitor.Width, mi.rcMonitor.Height),
                                    dx,
                                    dy));
                            }
                            return true;
                        },
                        IntPtr.Zero);

                    var validSizes = realMonitors
                        .Select(m => PinWindow.ComputeWindowPhysicalSize(600, 400, m.DpiX / 96.0, m.DpiY / 96.0, 1.0))
                        .ToHashSet();

                    foreach (var monA in realMonitors)
                    {
                        foreach (var monB in realMonitors)
                        {
                            if (monA.Handle == monB.Handle || (monA.DpiX == monB.DpiX && monA.DpiY == monB.DpiY))
                                continue;

                            foreach (double grabRatio in new[] { 0.03, 0.97 })
                            {
                                var sizeA = PinWindow.ComputeWindowPhysicalSize(600, 400, monA.DpiX / 96.0, monA.DpiY / 96.0, 1.0);
                                int centerAX = monA.Bounds.X + monA.Bounds.Width / 2;
                                int centerAY = monA.Bounds.Y + monA.Bounds.Height / 2;
                                int centerBX = monB.Bounds.X + monB.Bounds.Width / 2;
                                int centerBY = monB.Bounds.Y + monB.Bounds.Height / 2;

                                var placeA = PinWindow.ComputeCenteredPhysicalRect(centerAX, centerAY, sizeA.WidthPx, sizeA.HeightPx);
                                NativeMethods.SetWindowPos(
                                    hwnd,
                                    IntPtr.Zero,
                                    placeA.X,
                                    placeA.Y,
                                    placeA.Width,
                                    placeA.Height,
                                    NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
                                ui.Dispatcher.Invoke(() => { }, DispatcherPriority.Render);

                                Assert.True(NativeMethods.GetWindowRect(hwnd, out var startRect));
                                Assert.Equal(monA.Handle, NativeMethods.MonitorFromWindow(hwnd, NativeMethods.MONITOR_DEFAULTTONEAREST));

                                int startCursorX = startRect.Left + (int)Math.Round(startRect.Width * grabRatio);
                                int startCursorY = startRect.Top + (int)Math.Round(startRect.Height * grabRatio);
                                int endCursorX = startCursorX + (centerBX - centerAX);
                                int endCursorY = startCursorY + (centerBY - centerAY);

                                dpiChangedCount = 0;
                                observedSizes.Clear();
                                Assert.True(pin.BeginDragAtPhysicalCursor(startCursorX, startCursorY, startRect));

                                int steps = Math.Max(120, Math.Max(Math.Abs(endCursorX - startCursorX), Math.Abs(endCursorY - startCursorY)) / 4);
                                for (int s = 1; s <= steps; s++)
                                {
                                    double t = s / (double)steps;
                                    int cx = (int)Math.Round(startCursorX + (endCursorX - startCursorX) * t);
                                    int cy = (int)Math.Round(startCursorY + (endCursorY - startCursorY) * t);
                                    pin.DragToPhysicalCursor(cx, cy);
                                    ui.Dispatcher.Invoke(() => { }, DispatcherPriority.Send);

                                    Assert.True(NativeMethods.GetWindowRect(hwnd, out var stepRect));
                                    observedSizes.Add((stepRect.Width, stepRect.Height));
                                }

                                pin.EndDrag();
                                ui.Dispatcher.Invoke(() => { }, DispatcherPriority.Render);

                                // Must transition DPI cleanly once without oscillating, never flash bogus SuggestedRect sizes,
                                // and land solidly on the destination monitor instead of sticking to the border.
                                Assert.Equal(1, dpiChangedCount);
                                Assert.Equal(monB.Handle, NativeMethods.MonitorFromWindow(hwnd, NativeMethods.MONITOR_DEFAULTTONEAREST));
                                Assert.All(observedSizes, sz => Assert.Contains(sz, validSizes));
                            }
                        }
                    }
                }
                finally
                {
                    source.RemoveHook(MonitorHook);
                }
            }
            finally
            {
                pin?.Close();
                Marshal.FreeHGlobal(bogusRectMem);
                if (prevDpiCtx != IntPtr.Zero)
                    SetThreadDpiAwarenessContext(prevDpiCtx);
            }
        });

    [Fact]
    public void PinWindow_Synthetic3MonitorMixedDpiTopology_ZeroChatterAcrossBordersParityTiesAndDeadSpaceCorners()
    {
        // Exact 3-monitor mixed-DPI layout:
        // 0: Primary [0, 0 .. 3840, 2160] @ 150%
        // 1: Left portrait [-1080, 0 .. 0, 1920] @ 100%
        // 2: Top [885, -1080 .. 2805, 0] @ 100%
        (Int32Rect Bounds, double Dpi)[] monitors =
        [
            (new Int32Rect(0, 0, 3840, 2160), 1.5),
            (new Int32Rect(-1080, 0, 1080, 1920), 1.0),
            (new Int32Rect(885, -1080, 1920, 1080), 1.0)
        ];

        static int GetOwnerMonitor(Int32Rect rc, (Int32Rect Bounds, double Dpi)[] mons)
        {
            long bestArea = 0;
            int bestIdx = 0;
            for (int i = 0; i < mons.Length; i++)
            {
                var m = mons[i].Bounds;
                int ix = Math.Max(0, Math.Min(rc.X + rc.Width, m.X + m.Width) - Math.Max(rc.X, m.X));
                int iy = Math.Max(0, Math.Min(rc.Y + rc.Height, m.Y + m.Height) - Math.Max(rc.Y, m.Y));
                long area = (long)ix * iy;
                if (area > bestArea)
                {
                    bestArea = area;
                    bestIdx = i;
                }
            }
            return bestIdx;
        }

        void SimulateDragSweep(
            int imgW,
            int imgH,
            (int X, int Y) startCenter,
            (int X, int Y) endCenter,
            double grabRatioX,
            double grabRatioY,
            int expectedStartMon,
            int expectedEndMon,
            int maxDpiChanges)
        {
            int curMon = expectedStartMon;
            double curDpi = monitors[curMon].Dpi;
            var curSize = PinWindow.ComputeWindowPhysicalSize(imgW, imgH, curDpi, curDpi, 1.0);
            var curRect = PinWindow.ComputeCenteredPhysicalRect(startCenter.X, startCenter.Y, curSize.WidthPx, curSize.HeightPx);
            Assert.Equal(expectedStartMon, GetOwnerMonitor(curRect, monitors));

            int cursorStartX = curRect.X + (int)Math.Round(curRect.Width * grabRatioX);
            int cursorStartY = curRect.Y + (int)Math.Round(curRect.Height * grabRatioY);
            double dragCursorToCenterX = cursorStartX - (curRect.X + curRect.Width / 2.0);
            double dragCursorToCenterY = cursorStartY - (curRect.Y + curRect.Height / 2.0);

            int totalDx = endCenter.X - startCenter.X;
            int totalDy = endCenter.Y - startCenter.Y;
            int steps = Math.Max(1, Math.Max(Math.Abs(totalDx), Math.Abs(totalDy)));
            int dpiTransitions = 0;

            for (int s = 1; s <= steps; s++)
            {
                int cursorX = cursorStartX + (int)Math.Round(totalDx * (s / (double)steps));
                int cursorY = cursorStartY + (int)Math.Round(totalDy * (s / (double)steps));

                curRect = PinWindow.ComputeCenteredPhysicalRect(
                    cursorX - dragCursorToCenterX,
                    cursorY - dragCursorToCenterY,
                    curRect.Width,
                    curRect.Height);

                int newOwner = GetOwnerMonitor(curRect, monitors);
                if (newOwner != curMon)
                {
                    double newDpi = monitors[newOwner].Dpi;
                    bool dpiChanged = Math.Abs(newDpi - curDpi) > 1e-6;
                    curMon = newOwner;
                    if (dpiChanged)
                    {
                        dpiTransitions++;
                        curDpi = newDpi;
                        var newSize = PinWindow.ComputeWindowPhysicalSize(imgW, imgH, curDpi, curDpi, 1.0);
                        var unNudged = PinWindow.ComputeCenteredPhysicalRect(
                            cursorX - dragCursorToCenterX,
                            cursorY - dragCursorToCenterY,
                            newSize.WidthPx,
                            newSize.HeightPx);
                        int targetOwner = curMon;
                        var resolved = PinWindow.ComputeNudgedRectTowardsMonitor(
                            unNudged,
                            monitors[targetOwner].Bounds,
                            r => GetOwnerMonitor(r, monitors) == targetOwner);

                        dragCursorToCenterX -= resolved.X - unNudged.X;
                        dragCursorToCenterY -= resolved.Y - unNudged.Y;
                        curRect = resolved;

                        // After resolving WM_DPICHANGED, the window MUST stay owned by targetOwner (no immediate bounce-back!).
                        Assert.Equal(targetOwner, GetOwnerMonitor(curRect, monitors));
                    }
                }
            }

            Assert.Equal(expectedEndMon, curMon);
            Assert.True(dpiTransitions <= maxDpiChanges, $"Expected <= {maxDpiChanges} DPI transitions, got {dpiTransitions}");
        }

        foreach (var (w, h) in new[] { (600, 400), (601, 401), (12, 12), (2400, 1200) })
        {
            foreach (double grab in new[] { 0.02, 0.5, 0.98 })
            {
                // Primary (150%) <-> Left (100%) across X = 0 at 1-px resolution
                SimulateDragSweep(w, h, (500, 600), (-500, 600), grab, grab, 0, 1, maxDpiChanges: 1);
                SimulateDragSweep(w, h, (-500, 600), (500, 600), grab, grab, 1, 0, maxDpiChanges: 1);

                // Primary (150%) <-> Top (100%) across Y = 0 at 1-px resolution
                SimulateDragSweep(w, h, (1500, 500), (1500, -500), grab, grab, 0, 2, maxDpiChanges: 1);
                SimulateDragSweep(w, h, (1500, -500), (1500, 500), grab, grab, 2, 0, maxDpiChanges: 1);
            }
        }

        // L-shaped dead-space corner [0..885, Y < 0] crossing diagonally between Top (100%) and Primary (150%)
        SimulateDragSweep(800, 600, (1100, -450), (850, 350), 0.05, 0.95, 2, 0, maxDpiChanges: 1);
        SimulateDragSweep(800, 600, (850, 350), (1100, -450), 0.95, 0.05, 0, 2, maxDpiChanges: 1);
    }

    [Fact]
    public void PinWindow_DoubleClickClosesWhileSingleClickDragKeepsOpen() =>
        ui.Dispatcher.Invoke(() =>
        {
            var pixels = new byte[120 * 80 * 4];
            var bmp = BitmapSource.Create(120, 80, 96, 96, PixelFormats.Bgra32, null, pixels, 480);
            bmp.Freeze();

            var pin = new PinWindow(bmp, 100, 100)
            {
                Opacity = 0,
                ShowActivated = false,
                ShowInTaskbar = false
            };
            bool closed = false;
            pin.Closed += (_, _) => closed = true;
            pin.Show();

            try
            {
                var hwnd = new WindowInteropHelper(pin).Handle;
                Assert.True(NativeMethods.GetWindowRect(hwnd, out var initialRect));

                Assert.True(pin.BeginDragAtPhysicalCursor(initialRect.Left + 20, initialRect.Top + 20, initialRect));
                pin.DragToPhysicalCursor(initialRect.Left + 65, initialRect.Top + 50);
                pin.EndDrag();

                Assert.False(closed);
                Assert.True(NativeMethods.GetWindowRect(hwnd, out var movedRect));
                Assert.Equal(initialRect.Left + 45, movedRect.Left);
                Assert.Equal(initialRect.Top + 30, movedRect.Top);

                var doubleClick = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                {
                    RoutedEvent = System.Windows.Controls.Control.MouseDoubleClickEvent
                };
                pin.RaiseEvent(doubleClick);
                Assert.True(closed);
            }
            finally
            {
                if (!closed)
                    pin.Close();
            }
        });

    [Fact]
    public void PublishSettings_LegacyOcrTagNormalizedToSameScript_DoesNotCancelPendingTranslation() =>
        ui.Dispatcher.Invoke(() =>
        {
            var current = new AppSettings { OcrLanguageTag = "ru-RU" };
            var screen = Screen();
            var win = new TranslationWindow(screen.Image, screen.PixelsBgra32, 120, 80, 120, 80, 0, 0, current, _ => { });
            try
            {
                var pending = (CancellationToken)typeof(TranslationWindow).GetMethod("ResetCancellation", Private)!.Invoke(win, null)!;

                var updated = current.Clone();
                updated.OcrLanguageTag = "cyrillic";
                updated.BlurStrength = 20;

                App.PublishSettings(current, updated, [win]);

                Assert.False(pending.IsCancellationRequested);
                Assert.NotEqual(Visibility.Visible, win.ErrorBanner.Visibility);
                Assert.Equal(20, current.BlurStrength);
            }
            finally
            {
                win.Close();
            }
        });

    [Fact]
    public void TranslationWindow_ExternalOcrLanguageChange_MarksOcrStaleAndClearsCachedLines() =>
        ui.Dispatcher.Invoke(() =>
        {
            var current = new AppSettings { OcrLanguageTag = "latin" };
            var screen = Screen();
            var win1 = new TranslationWindow(screen.Image, screen.PixelsBgra32, 120, 80, 120, 80, 0, 0, current, _ => { });
            var win2 = new TranslationWindow(screen.Image, screen.PixelsBgra32, 120, 80, 120, 80, 0, 0, current, _ => { });
            try
            {
                static void SeedCachedOcr(TranslationWindow w)
                {
                    typeof(TranslationWindow).GetField("_lastOcrLines", Private)!.SetValue(w, new OcrLineBox[]
                    {
                        new("Hello", new Rect(10, 10, 50, 14))
                    });
                    var blocks = Field<List<TextBlockRegion>>(w, "_blocks");
                    blocks.Add(new TextBlockRegion { SourceText = "Hello", TranslatedText = "Привет" });
                    typeof(TranslationWindow).GetField("_ocrResultsStale", Private)!.SetValue(w, false);
                }

                SeedCachedOcr(win1);
                SeedCachedOcr(win2);

                // 1. Change via PublishSettings (Settings dialog)
                var updated = current.Clone();
                updated.OcrLanguageTag = "cjk";
                App.PublishSettings(current, updated, [win1]);

                Assert.True(Field<bool>(win1, "_ocrResultsStale"));
                Assert.Empty(Field<IReadOnlyList<OcrLineBox>>(win1, "_lastOcrLines"));
                Assert.Empty(Field<List<TextBlockRegion>>(win1, "_blocks"));
                Assert.Equal("cjk", ((System.Windows.Controls.ComboBoxItem)win1.ComboOcrLanguage.SelectedItem).Tag);

                // 2. SyncLanguageSelection on another open window sharing _settings
                win2.SyncLanguageSelection();

                Assert.True(Field<bool>(win2, "_ocrResultsStale"));
                Assert.Empty(Field<IReadOnlyList<OcrLineBox>>(win2, "_lastOcrLines"));
                Assert.Empty(Field<List<TextBlockRegion>>(win2, "_blocks"));
                Assert.Equal("cjk", ((System.Windows.Controls.ComboBoxItem)win2.ComboOcrLanguage.SelectedItem).Tag);
            }
            finally
            {
                win1.Close();
                win2.Close();
            }
        });

    [Fact]
    public void CaptureOverlay_ApplySelectionDrag_NearCanvasEdges_DoesNotThrowClampException() =>
        ui.Dispatcher.Invoke(() =>
        {
            var screen = Screen();
            var capture = new CaptureOverlay(screen, [], new AppSettings(), _ => { });
            try
            {
                const double canvasW = 120;
                const double canvasH = 80;
                typeof(CaptureOverlay).GetField("_canvasW", Private)!.SetValue(capture, canvasW);
                typeof(CaptureOverlay).GetField("_canvasH", Private)!.SetValue(capture, canvasH);

                var dragModeEnum = typeof(CaptureOverlay).GetNestedType("DragMode", Private)!;
                var dragModeField = typeof(CaptureOverlay).GetField("_dragMode", Private)!;
                var dragStartField = typeof(CaptureOverlay).GetField("_dragStartDip", Private)!;
                var dragStartSelField = typeof(CaptureOverlay).GetField("_dragStartSelectionDip", Private)!;
                var selectionField = typeof(CaptureOverlay).GetField("_selectionDip", Private)!;

                var edgeSelections = new[]
                {
                    new Rect(0, 0, 6, 6),
                    new Rect(canvasW - 6, canvasH - 6, 6, 6),
                    new Rect(0, canvasH - 6, 8, 6),
                    new Rect(canvasW - 6, 0, 6, 8)
                };

                foreach (var startSel in edgeSelections)
                {
                    foreach (var mode in Enum.GetValues(dragModeEnum))
                    {
                        if (mode.ToString() is "None" or "MoveSelection")
                            continue;

                        dragModeField.SetValue(capture, mode);
                        dragStartSelField.SetValue(capture, startSel);
                        dragStartField.SetValue(capture, new System.Windows.Point(startSel.X, startSel.Y));

                        foreach (var delta in new[] { new Vector(-50, -50), new Vector(50, 50), new Vector(-50, 50), new Vector(50, -50) })
                        {
                            capture.ApplySelectionDrag(new System.Windows.Point(startSel.X, startSel.Y) + delta);
                            var res = (Rect)selectionField.GetValue(capture)!;
                            Assert.True(res.Width >= 0 && res.Height >= 0);
                            Assert.True(res.Left >= 0 && res.Top >= 0);
                            Assert.True(res.Right <= canvasW && res.Bottom <= canvasH);
                        }
                    }
                }
            }
            finally
            {
                capture.Close();
            }
        });

    [Fact]
    public void TranslationWindow_HitTestBlocks_PrefersRenderedBoundsAndAvoidsDenseRowOverlap()
    {
        int width = 320;
        int height = 80;
        var pixels = new byte[width * height * 4];
        Array.Fill(pixels, (byte)255);
        var source = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        source.Freeze();

        var blocks = new List<TextBlockRegion>
        {
            new()
            {
                SourceText = "件数",
                TranslatedText = "Количество позиций",
                BoundsPx = new Rect(10, 10, 30, 10),
                AverageLineHeightPx = 10
            },
            new()
            {
                SourceText = "毛重",
                TranslatedText = "Вес брутто",
                BoundsPx = new Rect(10, 24, 30, 10),
                AverageLineHeightPx = 10
            }
        };

        LensOverlayRenderer.Render(source, pixels, width, height, blocks);

        Assert.False(blocks[0].RenderedBoundsPx.IsEmpty);
        Assert.True(blocks[0].RenderedBoundsPx.Width > 70, $"Expected expanded RenderedBoundsPx, got {blocks[0].RenderedBoundsPx}");

        // Click on the right expanded portion of row 0 (outside narrow BoundsPx[10..40], inside RenderedBoundsPx)
        var hitExpanded = TranslationWindow.HitTestBlocks(blocks, 68, blocks[0].RenderedBoundsPx.Top + 4);
        Assert.Same(blocks[0], hitExpanded);

        // Click inside row 1 even though it is within 8px of row 0's BoundsPx: must hit row 1, never row 0
        var hitRow1 = TranslationWindow.HitTestBlocks(blocks, 20, blocks[1].RenderedBoundsPx.Top + 4);
        Assert.Same(blocks[1], hitRow1);

        // Click far away from all blocks -> null
        Assert.Null(TranslationWindow.HitTestBlocks(blocks, 250, 60));
    }

    [Fact]
    public void TranslationWindow_ExternalOcrClearKeepsCopyFallback_AndProviderChangeShowsBanner() =>
        ui.Dispatcher.Invoke(() =>
        {
            var current = new AppSettings
            {
                OcrLanguageTag = "latin",
                PrimaryTranslator = TranslatorProviderKind.Google,
                FallbackTranslator = TranslatorProviderKind.MyMemory
            };
            var screen = Screen();
            var win = new TranslationWindow(screen.Image, screen.PixelsBgra32, 120, 80, 120, 80, 0, 0, current, _ => { });
            win.Opacity = 0;
            win.ShowInTaskbar = false;
            win.ShowActivated = false;
            try
            {
                // 1. After external OCR language change clears _blocks, GetAllTranslatedText still returns displayed text
                var blocks = Field<List<TextBlockRegion>>(win, "_blocks");
                blocks.Add(new TextBlockRegion { SourceText = "Hello", TranslatedText = "Привет" });
                win.TxtTranslatedOutput.Text = "Привет";

                var updatedOcr = current.Clone();
                updatedOcr.OcrLanguageTag = "cjk";
                App.PublishSettings(current, updatedOcr, [win]);

                Assert.Empty(Field<List<TextBlockRegion>>(win, "_blocks"));
                Assert.Equal("Привет", win.GetAllTranslatedText());

                // 2. When loaded window already finished translating, changing only translator provider shows SettingsChanged banner
                var loadedOk = new TaskCompletionSource<bool>();
                win.Loaded += (_, _) => loadedOk.TrySetResult(true);
                win.Show();
                win.CancelPendingTranslation();
                typeof(TranslationWindow).GetMethod("SetError", Private)!.Invoke(win, [null]);
                Assert.NotEqual(Visibility.Visible, win.ErrorBanner.Visibility);

                var updatedProvider = current.Clone();
                updatedProvider.PrimaryTranslator = TranslatorProviderKind.Offline;
                updatedProvider.FallbackTranslator = TranslatorProviderKind.None;
                App.PublishSettings(current, updatedProvider, [win]);

                Assert.Equal(Visibility.Visible, win.ErrorBanner.Visibility);
                Assert.Equal("TransWin_SettingsChanged", Field<string?>(win, "_activeErrorKey"));
            }
            finally
            {
                win.Close();
            }
        });

    [Fact]
    public void SettingsWindow_TranslationSectionFitsTwoModelsWithoutScrollbarAndScrollsForThree() =>
        ui.Dispatcher.Invoke(() =>
        {
            var dialog = new SettingsWindow(new AppSettings(), false, (_, _) => (true, null), initialSection: "Translation")
            {
                Opacity = 0,
                ShowActivated = false,
                ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -10000,
                Top = -10000,
                Height = 620
            };

            try
            {
                dialog.Show();

                var buildRow = typeof(SettingsWindow).GetMethod("BuildOfflineModelRow", Private)!;
                dialog.BasePackBanner.Visibility = Visibility.Collapsed;
                dialog.PanelOfflineModels.Children.Clear();
                dialog.PanelOfflineModels.Children.Add((UIElement)buildRow.Invoke(dialog, ["en-ru", null, null])!);
                dialog.PanelOfflineModels.Children.Add((UIElement)buildRow.Invoke(dialog, ["ru-en", null, null])!);
                dialog.UpdateLayout();

                Assert.True(
                    dialog.RightContentScroll.ExtentHeight <= dialog.RightContentScroll.ViewportHeight,
                    $"Expected 2 models to fit without scroll, got Extent={dialog.RightContentScroll.ExtentHeight:F1}, Viewport={dialog.RightContentScroll.ViewportHeight:F1}");
                Assert.NotEqual(Visibility.Visible, dialog.RightContentScroll.ComputedVerticalScrollBarVisibility);

                dialog.PanelOfflineModels.Children.Add((UIElement)buildRow.Invoke(dialog, ["en-de", null, null])!);
                dialog.UpdateLayout();

                Assert.True(
                    dialog.RightContentScroll.ExtentHeight > dialog.RightContentScroll.ViewportHeight,
                    $"Expected 3 models to trigger scroll, got Extent={dialog.RightContentScroll.ExtentHeight:F1}, Viewport={dialog.RightContentScroll.ViewportHeight:F1}");
                Assert.Equal(Visibility.Visible, dialog.RightContentScroll.ComputedVerticalScrollBarVisibility);
            }
            finally
            {
                dialog.Close();
            }
        });

    [Fact]
    public void TranslationWindow_FooterHelpTooltip_OpensOnHoverAndClickWithoutTimerReset() =>
        ui.Dispatcher.Invoke(() =>
        {
            var screen = Screen();
            var win = new TranslationWindow(screen.Image, screen.PixelsBgra32, 120, 80, 120, 80, 0, 0, new AppSettings(), _ => { })
            {
                Opacity = 0,
                ShowInTaskbar = false,
                ShowActivated = false
            };
            try
            {
                win.Show();
                win.CancelPendingTranslation();

                var tooltip = Field<System.Windows.Controls.ToolTip>(win, "_footerHelpTooltip");
                var hoverTimer = Field<System.Windows.Threading.DispatcherTimer>(win, "_footerHelpHoverTimer");
                var openMethod = typeof(TranslationWindow).GetMethod("OpenFooterHelpTooltip", Private)!;
                var clickMethod = typeof(TranslationWindow).GetMethod("FooterHelp_MouseLeftButtonDown", Private)!;
                var leaveMethod = typeof(TranslationWindow).GetMethod("FooterHelp_MouseLeave", Private)!;

                Assert.False(tooltip.IsOpen);

                // 1. Clicking '?' opens tooltip immediately even before hover timer fires.
                var mouseArgs = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                {
                    RoutedEvent = UIElement.MouseLeftButtonDownEvent
                };
                hoverTimer.Start();
                clickMethod.Invoke(win, [win.BtnFooterHelp, mouseArgs]);
                Assert.True(tooltip.IsOpen);
                Assert.False(hoverTimer.IsEnabled);
                Assert.True(Field<bool>(win, "_footerHelpPinned"));

                // Leaving cursor while pinned keeps it open; second click closes it.
                var leaveArgs = new System.Windows.Input.MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount)
                {
                    RoutedEvent = UIElement.MouseLeaveEvent
                };
                leaveMethod.Invoke(win, [win.BtnFooterHelp, leaveArgs]);
                Assert.True(tooltip.IsOpen);

                clickMethod.Invoke(win, [win.BtnFooterHelp, mouseArgs]);
                Assert.False(tooltip.IsOpen);

                // 2. If already open by hover, first click pins it instead of hiding it; MouseLeave closes only unpinned hover tooltips.
                openMethod.Invoke(win, [false]);
                Assert.True(tooltip.IsOpen);
                Assert.False(Field<bool>(win, "_footerHelpPinned"));

                clickMethod.Invoke(win, [win.BtnFooterHelp, mouseArgs]);
                Assert.True(tooltip.IsOpen);
                Assert.True(Field<bool>(win, "_footerHelpPinned"));

                // Unpinned hover tooltip closes on MouseLeave.
                clickMethod.Invoke(win, [win.BtnFooterHelp, mouseArgs]);
                openMethod.Invoke(win, [false]);
                leaveMethod.Invoke(win, [win.BtnFooterHelp, leaveArgs]);
                Assert.False(tooltip.IsOpen);
            }
            finally
            {
                win.Close();
            }
        });

    [Fact]
    public void AboutAndSettingsWindows_ShowIdleOrCachedUpdateStatusInsteadOfUpToDateBeforeCheck() =>
        ui.Dispatcher.Invoke(() =>
        {
            var idleAbout = new AboutWindow();
            var cachedUpdate = new UpdateCheckResult(
                IsUpdateAvailable: true,
                CurrentVersion: "1.0.0",
                LatestVersion: "1.2.0",
                ReleaseUrl: AppLinks.GitHubReleasesUrl,
                ReleaseNotes: null,
                AssetName: null,
                AssetDownloadUrl: null,
                AssetSizeBytes: null,
                ChecksumsDownloadUrl: null,
                InstallKind: AppInstallKind.Installed);
            var availableAbout = new AboutWindow(getAvailableUpdate: () => cachedUpdate);
            var idleSettings = new SettingsWindow(
                new AppSettings(),
                autostartEnabled: false,
                (_, _) => (true, null));
            var availableSettings = new SettingsWindow(
                new AppSettings(),
                autostartEnabled: false,
                (_, _) => (true, null),
                getAvailableUpdate: () => cachedUpdate);

            try
            {
                string expectedIdle = LocalizationService.Format("Update_Status_Idle", AppLinks.AppVersionNumber);
                string expectedAvailable = LocalizationService.Format("Update_Status_Available", "1.2.0");

                Assert.Equal(expectedIdle, idleAbout.TxtUpdateStatus.Text);
                Assert.Equal(expectedAvailable, availableAbout.TxtUpdateStatus.Text);
                Assert.Equal(expectedIdle, idleSettings.TxtAboutUpdateStatus.Text);
                Assert.Equal(expectedAvailable, availableSettings.TxtAboutUpdateStatus.Text);
            }
            finally
            {
                idleAbout.Close();
                availableAbout.Close();
                idleSettings.Close();
                availableSettings.Close();
            }
        });

    [Fact]
    public void TranslationWindow_WmDpiChangedAndLiveCrossMonitorDrag_PreservesSizeWithoutOscillation() =>
        ui.Dispatcher.Invoke(() =>
        {
            var pixels = new byte[600 * 400 * 4];
            var bmp = BitmapSource.Create(600, 400, 96, 96, PixelFormats.Bgra32, null, pixels, 600 * 4);
            bmp.Freeze();

            IntPtr prevDpiCtx = SetThreadDpiAwarenessContext(new IntPtr(-4)); // DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2
            TranslationWindow? win = null;
            IntPtr bogusRectMem = Marshal.AllocHGlobal(Marshal.SizeOf<NativeMethods.RECT>());
            try
            {
                var primary = CoordinateMapper.GetPrimaryMonitorInfo();
                int startX = primary.WorkAreaPx.X + 120;
                int startY = primary.WorkAreaPx.Y + 120;
                var settings = new AppSettings
                {
                    TranslationDisplayMode = TranslationDisplayMode.LensOverlay,
                    PrimaryTranslator = TranslatorProviderKind.Offline,
                    FallbackTranslator = TranslatorProviderKind.None
                };

                win = new TranslationWindow(
                    bmp,
                    pixels,
                    600,
                    400,
                    new Int32Rect(startX, startY, 600, 400),
                    settings,
                    _ => { })
                {
                    Opacity = 0,
                    ShowActivated = false,
                    ShowInTaskbar = false
                };
                win.Show();
                win.CancelPendingTranslation();
                ui.Dispatcher.Invoke(() => { }, DispatcherPriority.Render);

                var hwnd = new WindowInteropHelper(win).Handle;
                Assert.NotEqual(IntPtr.Zero, hwnd);

                int dpiChangedCount = 0;
                var observedSizes = new List<(int W, int H)>();
                var source = HwndSource.FromHwnd(hwnd)!;
                IntPtr MonitorHook(IntPtr h, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
                {
                    if (msg == NativeMethods.WM_DPICHANGED)
                        dpiChangedCount++;
                    return IntPtr.Zero;
                }
                source.AddHook(MonitorHook);

                try
                {
                    // 1. Non-dragging WM_DPICHANGED to 200% then 150% with bogus inflated SuggestedRects:
                    //    must NOT flash to SuggestedRect sizes; must match deterministic layout size.
                    var bogus200 = new NativeMethods.RECT
                    {
                        Left = startX,
                        Top = startY,
                        Right = startX + 1850,
                        Bottom = startY + 1250
                    };
                    var expectedLayout200 = win.ComputeCurrentWindowDipLayout(
                        CoordinateMapper.GetMonitorInfoFromHandle(
                            NativeMethods.MonitorFromRect(ref bogus200, NativeMethods.MONITOR_DEFAULTTONEAREST),
                            new DpiScale(2.0, 2.0)),
                        2.0,
                        2.0);
                    var expected200 = TranslationWindow.ComputeWindowPhysicalSize(expectedLayout200, 2.0, 2.0);
                    Marshal.StructureToPtr(bogus200, bogusRectMem, fDeleteOld: false);
                    NativeMethods.SendMessage(hwnd, NativeMethods.WM_DPICHANGED, new IntPtr((192 << 16) | 192), bogusRectMem);
                    ui.Dispatcher.Invoke(() => { }, DispatcherPriority.Render);

                    Assert.True(NativeMethods.GetWindowRect(hwnd, out var after200));
                    Assert.Equal(expected200.WidthPx, after200.Width);
                    Assert.Equal(expected200.HeightPx, after200.Height);
                    Assert.Equal(300.0, win.LensImage.Width, 2);
                    Assert.Equal(200.0, win.LensImage.Height, 2);

                    var bogus150 = new NativeMethods.RECT
                    {
                        Left = startX,
                        Top = startY,
                        Right = startX + 1450,
                        Bottom = startY + 950
                    };
                    var expectedLayout150 = win.ComputeCurrentWindowDipLayout(
                        CoordinateMapper.GetMonitorInfoFromHandle(
                            NativeMethods.MonitorFromRect(ref bogus150, NativeMethods.MONITOR_DEFAULTTONEAREST),
                            new DpiScale(1.5, 1.5)),
                        1.5,
                        1.5);
                    var expected150 = TranslationWindow.ComputeWindowPhysicalSize(expectedLayout150, 1.5, 1.5);
                    Marshal.StructureToPtr(bogus150, bogusRectMem, fDeleteOld: false);
                    NativeMethods.SendMessage(hwnd, NativeMethods.WM_DPICHANGED, new IntPtr((144 << 16) | 144), bogusRectMem);
                    ui.Dispatcher.Invoke(() => { }, DispatcherPriority.Render);

                    Assert.True(NativeMethods.GetWindowRect(hwnd, out var after150));
                    Assert.Equal(expected150.WidthPx, after150.Width);
                    Assert.Equal(expected150.HeightPx, after150.Height);
                    Assert.Equal(400.0, win.LensImage.Width, 2);
                    Assert.Equal(400.0 / 1.5, win.LensImage.Height, 2);

                    // 2. Active drag grabbed near top-right header (97% X, 4% Y) receiving WM_DPICHANGED to 100%
                    //    with bogus shifted/shrunk SuggestedRect: must preserve physical center and target size.
                    int grabX = after150.Left + (int)Math.Round(after150.Width * 0.97);
                    int grabY = after150.Top + (int)Math.Round(after150.Height * 0.04);
                    Assert.True(win.BeginDragAtPhysicalCursor(grabX, grabY, after150));
                    double expectedCenterX = (after150.Left + after150.Right) / 2.0;
                    double expectedCenterY = (after150.Top + after150.Bottom) / 2.0;

                    var targetMon100 = CoordinateMapper.GetMonitorInfoFromHandle(
                        NativeMethods.MonitorFromWindow(hwnd, NativeMethods.MONITOR_DEFAULTTONEAREST),
                        new DpiScale(1.0, 1.0));
                    var expectedLayout100 = win.ComputeCurrentWindowDipLayout(targetMon100, 1.0, 1.0);
                    var expected100 = TranslationWindow.ComputeWindowPhysicalSize(expectedLayout100, 1.0, 1.0);

                    var bogus100 = new NativeMethods.RECT
                    {
                        Left = after150.Left + 260,
                        Top = after150.Top + 180,
                        Right = after150.Left + 260 + 420,
                        Bottom = after150.Top + 180 + 290
                    };
                    Marshal.StructureToPtr(bogus100, bogusRectMem, fDeleteOld: false);
                    NativeMethods.SendMessage(hwnd, NativeMethods.WM_DPICHANGED, new IntPtr((96 << 16) | 96), bogusRectMem);
                    ui.Dispatcher.Invoke(() => { }, DispatcherPriority.Render);

                    Assert.True(NativeMethods.GetWindowRect(hwnd, out var after100));
                    Assert.Equal(expected100.WidthPx, after100.Width);
                    Assert.Equal(expected100.HeightPx, after100.Height);
                    Assert.InRange(Math.Abs((after100.Left + after100.Right) / 2.0 - expectedCenterX), 0, 1.5);
                    Assert.InRange(Math.Abs((after100.Top + after100.Bottom) / 2.0 - expectedCenterY), 0, 1.5);
                    win.EndDrag();

                    // 3. Text mode active drag receiving WM_DPICHANGED to 150% with bogus SuggestedRect:
                    //    must keep DIP size cleanly scaled to 150% around physical center.
                    win.RbTextMode.IsChecked = true;
                    win.Width = 760;
                    win.Height = 460;
                    ui.Dispatcher.Invoke(() => { }, DispatcherPriority.Render);

                    Assert.True(NativeMethods.GetWindowRect(hwnd, out var textBefore));
                    double textCenterX = (textBefore.Left + textBefore.Right) / 2.0;
                    double textCenterY = (textBefore.Top + textBefore.Bottom) / 2.0;
                    Assert.True(win.BeginDragAtPhysicalCursor(
                        textBefore.Left + (int)Math.Round(textBefore.Width * 0.5),
                        textBefore.Top + 16,
                        textBefore));

                    var textTargetMon150 = CoordinateMapper.GetMonitorInfoFromHandle(
                        NativeMethods.MonitorFromWindow(hwnd, NativeMethods.MONITOR_DEFAULTTONEAREST),
                        new DpiScale(1.5, 1.5));
                    var expectedTextLayout150 = win.ComputeCurrentWindowDipLayout(textTargetMon150, 1.5, 1.5);
                    var expectedText150 = TranslationWindow.ComputeWindowPhysicalSize(expectedTextLayout150, 1.5, 1.5);

                    var bogusText = new NativeMethods.RECT
                    {
                        Left = textBefore.Left - 240,
                        Top = textBefore.Top - 120,
                        Right = textBefore.Left - 240 + 500,
                        Bottom = textBefore.Top - 120 + 300
                    };
                    Marshal.StructureToPtr(bogusText, bogusRectMem, fDeleteOld: false);
                    NativeMethods.SendMessage(hwnd, NativeMethods.WM_DPICHANGED, new IntPtr((144 << 16) | 144), bogusRectMem);
                    ui.Dispatcher.Invoke(() => { }, DispatcherPriority.Render);

                    Assert.True(NativeMethods.GetWindowRect(hwnd, out var textAfter150));
                    Assert.Equal(expectedText150.WidthPx, textAfter150.Width);
                    Assert.Equal(expectedText150.HeightPx, textAfter150.Height);
                    Assert.InRange(Math.Abs((textAfter150.Left + textAfter150.Right) / 2.0 - textCenterX), 0, 1.5);
                    Assert.InRange(Math.Abs((textAfter150.Top + textAfter150.Bottom) / 2.0 - textCenterY), 0, 1.5);
                    win.EndDrag();

                    // Restore Lens mode for live sweep.
                    win.RbLensMode.IsChecked = true;
                    ui.Dispatcher.Invoke(() => { }, DispatcherPriority.Render);

                    // 4. Live cross-monitor sweep across all real mixed-DPI monitor pairs on the host machine.
                    var realMonitors = new List<(IntPtr Handle, MonitorDisplayInfo Info, uint DpiX, uint DpiY)>();
                    NativeMethods.EnumDisplayMonitors(
                        IntPtr.Zero,
                        IntPtr.Zero,
                        (IntPtr hMon, IntPtr _, ref NativeMethods.RECT rc, IntPtr _) =>
                        {
                            if (NativeMethods.GetDpiForMonitor(hMon, NativeMethods.MDT_EFFECTIVE_DPI, out uint dx, out uint dy) == 0)
                            {
                                var info = CoordinateMapper.GetMonitorInfoFromHandle(hMon, new DpiScale(dx / 96.0, dy / 96.0));
                                realMonitors.Add((hMon, info, dx, dy));
                            }
                            return true;
                        },
                        IntPtr.Zero);

                    foreach (bool textMode in new[] { false, true })
                    {
                        win.RbTextMode.IsChecked = textMode;
                        win.RbLensMode.IsChecked = !textMode;
                        if (textMode)
                        {
                            win.Width = 720;
                            win.Height = 420;
                        }
                        ui.Dispatcher.Invoke(() => { }, DispatcherPriority.Render);

                        foreach (var monA in realMonitors)
                        {
                            foreach (var monB in realMonitors)
                            {
                                if (monA.Handle == monB.Handle || (monA.DpiX == monB.DpiX && monA.DpiY == monB.DpiY))
                                    continue;

                                foreach (double grabXRatio in new[] { 0.03, 0.50, 0.97 })
                                {
                                    var layoutA = win.ComputeCurrentWindowDipLayout(monA.Info, monA.DpiX / 96.0, monA.DpiY / 96.0);
                                    var sizeA = TranslationWindow.ComputeWindowPhysicalSize(layoutA, monA.DpiX / 96.0, monA.DpiY / 96.0);
                                    int centerAX = monA.Info.MonitorBoundsPx.X + monA.Info.MonitorBoundsPx.Width / 2;
                                    int centerAY = monA.Info.MonitorBoundsPx.Y + monA.Info.MonitorBoundsPx.Height / 2;
                                    int centerBX = monB.Info.MonitorBoundsPx.X + monB.Info.MonitorBoundsPx.Width / 2;
                                    int centerBY = monB.Info.MonitorBoundsPx.Y + monB.Info.MonitorBoundsPx.Height / 2;

                                    var placeA = DpiDragHelper.ComputeCenteredPhysicalRect(centerAX, centerAY, sizeA.WidthPx, sizeA.HeightPx);
                                    NativeMethods.SetWindowPos(
                                        hwnd,
                                        IntPtr.Zero,
                                        placeA.X,
                                        placeA.Y,
                                        placeA.Width,
                                        placeA.Height,
                                        NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
                                    ui.Dispatcher.Invoke(() => { }, DispatcherPriority.Render);

                                    Assert.True(NativeMethods.GetWindowRect(hwnd, out var startRect));
                                    Assert.Equal(monA.Handle, NativeMethods.MonitorFromWindow(hwnd, NativeMethods.MONITOR_DEFAULTTONEAREST));

                                    var validSizes = new HashSet<(int W, int H)>
                                    {
                                        (startRect.Width, startRect.Height),
                                        TranslationWindow.ComputeWindowPhysicalSize(
                                            win.ComputeCurrentWindowDipLayout(monB.Info, monB.DpiX / 96.0, monB.DpiY / 96.0),
                                            monB.DpiX / 96.0,
                                            monB.DpiY / 96.0)
                                    };

                                    int startCursorX = startRect.Left + (int)Math.Round(startRect.Width * grabXRatio);
                                    int startCursorY = startRect.Top + Math.Max(4, (int)Math.Round(startRect.Height * 0.04));
                                    int endCursorX = startCursorX + (centerBX - centerAX);
                                    int endCursorY = startCursorY + (centerBY - centerAY);

                                    dpiChangedCount = 0;
                                    observedSizes.Clear();
                                    Assert.True(win.BeginDragAtPhysicalCursor(startCursorX, startCursorY, startRect));

                                    int steps = Math.Max(120, Math.Max(Math.Abs(endCursorX - startCursorX), Math.Abs(endCursorY - startCursorY)) / 4);
                                    for (int s = 1; s <= steps; s++)
                                    {
                                        double t = s / (double)steps;
                                        int cx = (int)Math.Round(startCursorX + (endCursorX - startCursorX) * t);
                                        int cy = (int)Math.Round(startCursorY + (endCursorY - startCursorY) * t);
                                        win.DragToPhysicalCursor(cx, cy);
                                        ui.Dispatcher.Invoke(() => { }, DispatcherPriority.Send);

                                        Assert.True(NativeMethods.GetWindowRect(hwnd, out var stepRect));
                                        observedSizes.Add((stepRect.Width, stepRect.Height));
                                    }

                                    win.EndDrag();
                                    ui.Dispatcher.Invoke(() => { }, DispatcherPriority.Render);

                                    Assert.Equal(1, dpiChangedCount);
                                    Assert.Equal(monB.Handle, NativeMethods.MonitorFromWindow(hwnd, NativeMethods.MONITOR_DEFAULTTONEAREST));
                                    Assert.All(observedSizes, sz => Assert.Contains(sz, validSizes));
                                }
                            }
                        }
                    }
                }
                finally
                {
                    source.RemoveHook(MonitorHook);
                }
            }
            finally
            {
                win?.Close();
                Marshal.FreeHGlobal(bogusRectMem);
                if (prevDpiCtx != IntPtr.Zero)
                    SetThreadDpiAwarenessContext(prevDpiCtx);
            }
        });

    [Fact]
    public void TranslationWindow_Synthetic3MonitorMixedDpiTopology_ZeroChatterAcrossBordersAndDeadSpaceCorners()
    {
        // Exact 3-monitor mixed-DPI layout:
        // 0: Primary [0, 0 .. 3840, 2160] @ 150%
        // 1: Left portrait [-1080, 0 .. 0, 1920] @ 100%
        // 2: Top [885, -1080 .. 2805, 0] @ 100%
        MonitorDisplayInfo[] monitors =
        [
            new(new Int32Rect(0, 0, 3840, 2160), new Int32Rect(0, 0, 3840, 2100), 1.5, 1.5),
            new(new Int32Rect(-1080, 0, 1080, 1920), new Int32Rect(-1080, 0, 1080, 1880), 1.0, 1.0),
            new(new Int32Rect(885, -1080, 1920, 1080), new Int32Rect(885, -1080, 1920, 1040), 1.0, 1.0)
        ];

        static int GetOwnerMonitor(Int32Rect rc, MonitorDisplayInfo[] mons)
        {
            long bestArea = 0;
            int bestIdx = -1;
            for (int i = 0; i < mons.Length; i++)
            {
                var m = mons[i].MonitorBoundsPx;
                int ix = Math.Max(0, Math.Min(rc.X + rc.Width, m.X + m.Width) - Math.Max(rc.X, m.X));
                int iy = Math.Max(0, Math.Min(rc.Y + rc.Height, m.Y + m.Height) - Math.Max(rc.Y, m.Y));
                long area = (long)ix * iy;
                if (area > bestArea)
                {
                    bestArea = area;
                    bestIdx = i;
                }
            }

            if (bestIdx >= 0)
                return bestIdx;

            // Mirror MONITOR_DEFAULTTONEAREST when rect sits completely in dead space.
            double cx = rc.X + rc.Width / 2.0;
            double cy = rc.Y + rc.Height / 2.0;
            double bestDistSq = double.PositiveInfinity;
            bestIdx = 0;
            for (int i = 0; i < mons.Length; i++)
            {
                var m = mons[i].MonitorBoundsPx;
                double dx = cx < m.X ? m.X - cx : (cx > m.X + m.Width ? cx - (m.X + m.Width) : 0.0);
                double dy = cy < m.Y ? m.Y - cy : (cy > m.Y + m.Height ? cy - (m.Y + m.Height) : 0.0);
                double distSq = dx * dx + dy * dy;
                if (distSq < bestDistSq)
                {
                    bestDistSq = distSq;
                    bestIdx = i;
                }
            }

            return bestIdx;
        }

        void SimulateDragSweep(
            int imgW,
            int imgH,
            bool isLensMode,
            double initialDipW,
            double initialDipH,
            (int X, int Y) startCenter,
            (int X, int Y) endCenter,
            double grabRatioX,
            double grabRatioY,
            int expectedStartMon,
            int expectedEndMon,
            int maxDpiChanges)
        {
            const double chromeW = 50.0;
            const double chromeH = 126.0;
            const double requiredChromeW = 660.0;
            const double minHeight = 280.0;

            int curMon = expectedStartMon;
            double curDpi = monitors[curMon].SafeDpiX;
            var curLayout = TranslationWindow.ComputeWindowDipLayout(
                imgW, imgH, curDpi, curDpi, 1.0, monitors[curMon], isLensMode, initialDipW, initialDipH, chromeW, chromeH, requiredChromeW, minHeight);
            var curSize = TranslationWindow.ComputeWindowPhysicalSize(curLayout, curDpi, curDpi);
            var curRect = DpiDragHelper.ComputeCenteredPhysicalRect(startCenter.X, startCenter.Y, curSize.WidthPx, curSize.HeightPx);
            Assert.Equal(expectedStartMon, GetOwnerMonitor(curRect, monitors));

            int cursorStartX = curRect.X + (int)Math.Round(curRect.Width * grabRatioX);
            int cursorStartY = curRect.Y + (int)Math.Round(curRect.Height * grabRatioY);
            double dragCursorToCenterX = cursorStartX - (curRect.X + curRect.Width / 2.0);
            double dragCursorToCenterY = cursorStartY - (curRect.Y + curRect.Height / 2.0);

            int totalDx = endCenter.X - startCenter.X;
            int totalDy = endCenter.Y - startCenter.Y;
            int steps = Math.Max(1, Math.Max(Math.Abs(totalDx), Math.Abs(totalDy)));
            int dpiTransitions = 0;

            for (int s = 1; s <= steps; s++)
            {
                int cursorX = cursorStartX + (int)Math.Round(totalDx * (s / (double)steps));
                int cursorY = cursorStartY + (int)Math.Round(totalDy * (s / (double)steps));

                curRect = DpiDragHelper.ComputeCenteredPhysicalRect(
                    cursorX - dragCursorToCenterX,
                    cursorY - dragCursorToCenterY,
                    curRect.Width,
                    curRect.Height);

                int newOwner = GetOwnerMonitor(curRect, monitors);
                if (newOwner != curMon)
                {
                    double newDpi = monitors[newOwner].SafeDpiX;
                    bool dpiChanged = Math.Abs(newDpi - curDpi) > 1e-6;
                    curMon = newOwner;
                    if (dpiChanged)
                    {
                        dpiTransitions++;
                        curDpi = newDpi;
                        curLayout = TranslationWindow.ComputeWindowDipLayout(
                            imgW, imgH, curDpi, curDpi, 1.0, monitors[curMon], isLensMode,
                            curLayout.WindowWidth, curLayout.WindowHeight, chromeW, chromeH, requiredChromeW, minHeight);
                        var newSize = TranslationWindow.ComputeWindowPhysicalSize(curLayout, curDpi, curDpi);
                        var unNudged = DpiDragHelper.ComputeCenteredPhysicalRect(
                            cursorX - dragCursorToCenterX,
                            cursorY - dragCursorToCenterY,
                            newSize.WidthPx,
                            newSize.HeightPx);
                        int targetOwner = curMon;
                        var resolved = DpiDragHelper.ComputeNudgedRectTowardsMonitor(
                            unNudged,
                            monitors[targetOwner].MonitorBoundsPx,
                            r => GetOwnerMonitor(r, monitors) == targetOwner);

                        dragCursorToCenterX -= resolved.X - unNudged.X;
                        dragCursorToCenterY -= resolved.Y - unNudged.Y;
                        curRect = resolved;

                        // After resolving WM_DPICHANGED, the window MUST stay owned by targetOwner (no immediate bounce-back!).
                        Assert.Equal(targetOwner, GetOwnerMonitor(curRect, monitors));
                    }
                }
            }

            Assert.Equal(expectedEndMon, curMon);
            Assert.True(dpiTransitions <= maxDpiChanges, $"Expected <= {maxDpiChanges} DPI transitions, got {dpiTransitions}");
        }

        // Lens mode: small capture (MinWidth=660 DIP => 990px <-> 660px jump), medium, odd parity, and wide (clamped to portrait 1060px).
        foreach (var (w, h) in new[] { (400, 300), (800, 500), (601, 401), (1600, 900) })
        {
            foreach (double grabX in new[] { 0.02, 0.5, 0.98 })
            {
                // Primary (150%) <-> Left portrait (100%) grabbing top header (grabY = 0.03)
                SimulateDragSweep(w, h, true, 0, 0, (600, 600), (-540, 600), grabX, 0.03, 0, 1, maxDpiChanges: 1);
                SimulateDragSweep(w, h, true, 0, 0, (-540, 600), (600, 600), grabX, 0.03, 1, 0, maxDpiChanges: 1);

                // Primary (150%) <-> Top (100%) grabbing top header (grabY = 0.03)
                SimulateDragSweep(w, h, true, 0, 0, (1600, 500), (1600, -500), grabX, 0.03, 0, 2, maxDpiChanges: 1);
                SimulateDragSweep(w, h, true, 0, 0, (1600, -500), (1600, 500), grabX, 0.03, 2, 0, maxDpiChanges: 1);
            }
        }

        // Text mode: preserves user DIP size (760x460 DIP => 1140x690px <-> 760x460px).
        foreach (double grabX in new[] { 0.03, 0.5, 0.97 })
        {
            SimulateDragSweep(400, 300, false, 760, 460, (600, 600), (-540, 600), grabX, 0.03, 0, 1, maxDpiChanges: 1);
            SimulateDragSweep(400, 300, false, 760, 460, (-540, 600), (600, 600), grabX, 0.03, 1, 0, maxDpiChanges: 1);
            SimulateDragSweep(400, 300, false, 760, 460, (1600, 500), (1600, -500), grabX, 0.03, 0, 2, maxDpiChanges: 1);
            SimulateDragSweep(400, 300, false, 760, 460, (1600, -500), (1600, 500), grabX, 0.03, 2, 0, maxDpiChanges: 1);
        }

        // L-shaped dead-space corner [0..885, Y < 0] crossing diagonally between Top (100%) and Primary (150%).
        SimulateDragSweep(400, 300, true, 0, 0, (1100, -450), (750, 350), 0.05, 0.04, 2, 0, maxDpiChanges: 1);
        SimulateDragSweep(400, 300, true, 0, 0, (750, 350), (1100, -450), 0.95, 0.04, 0, 2, maxDpiChanges: 1);
        SimulateDragSweep(400, 300, false, 760, 460, (1100, -450), (750, 350), 0.05, 0.04, 2, 0, maxDpiChanges: 1);
        SimulateDragSweep(400, 300, false, 760, 460, (750, 350), (1100, -450), 0.95, 0.04, 0, 2, maxDpiChanges: 1);
    }

    [Fact]
    public void TranslationWindow_PhysicalDrag_MovesWindowAndIgnoresInteractiveControls() =>
        ui.Dispatcher.Invoke(() =>
        {
            var screen = Screen();
            var win = new TranslationWindow(
                screen.Image,
                screen.PixelsBgra32,
                120,
                80,
                new Int32Rect(100, 100, 120, 80),
                new AppSettings
                {
                    PrimaryTranslator = TranslatorProviderKind.Offline,
                    FallbackTranslator = TranslatorProviderKind.None
                },
                _ => { })
            {
                Opacity = 0,
                ShowActivated = false,
                ShowInTaskbar = false
            };

            try
            {
                win.Show();
                win.CancelPendingTranslation();
                ui.Dispatcher.Invoke(() => { }, DispatcherPriority.Render);

                var hwnd = new WindowInteropHelper(win).Handle;
                Assert.True(NativeMethods.GetWindowRect(hwnd, out var initialRect));

                // Interactive controls must still be recognized as non-draggable.
                var isInteractive = typeof(TranslationWindow).GetMethod("IsInteractiveElement", BindingFlags.Static | BindingFlags.NonPublic)!;
                Assert.True((bool)isInteractive.Invoke(null, [win.ComboOcrLanguage])!);
                Assert.True((bool)isInteractive.Invoke(null, [win.ComboTargetLanguage])!);
                Assert.True((bool)isInteractive.Invoke(null, [win.BtnPin])!);
                Assert.True((bool)isInteractive.Invoke(null, [win.TxtTranslatedOutput])!);
                Assert.False((bool)isInteractive.Invoke(null, [win.HeaderGrid])!);

                Assert.True(win.BeginDragAtPhysicalCursor(initialRect.Left + 40, initialRect.Top + 18, initialRect));
                win.DragToPhysicalCursor(initialRect.Left + 105, initialRect.Top + 63);
                win.EndDrag();

                Assert.True(NativeMethods.GetWindowRect(hwnd, out var movedRect));
                Assert.Equal(initialRect.Left + 65, movedRect.Left);
                Assert.Equal(initialRect.Top + 45, movedRect.Top);
                Assert.Equal(initialRect.Width, movedRect.Width);
                Assert.Equal(initialRect.Height, movedRect.Height);
            }
            finally
            {
                win.Close();
            }
        });
}

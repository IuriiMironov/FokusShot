using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows;
using FokusShot.Core;
using FokusShot.Overlays;
using FokusShot.Settings;
using FokusShot.Translation;

namespace FokusShot;

public partial class App : System.Windows.Application
{
    private Mutex? _singleInstanceMutex;
    private bool _ownsSingleInstanceMutex;
    private bool _cleanedUp;
    private SettingsService _settingsService = null!;
    private AppSettings _settings = null!;
    private HotkeyManager _hotkeyManager = null!;
    private System.Windows.Forms.NotifyIcon _trayIcon = null!;
    private System.Windows.Forms.ToolStripMenuItem _captureMenuItem = null!;
    private System.Windows.Forms.ToolStripMenuItem _translateMenuItem = null!;
    private System.Windows.Forms.ToolStripMenuItem _liveDrawMenuItem = null!;
    private System.Windows.Forms.ToolStripMenuItem _settingsMenuItem = null!;
    private System.Windows.Forms.ToolStripMenuItem _autostartMenuItem = null!;
    private System.Windows.Forms.ToolStripMenuItem _checkUpdatesMenuItem = null!;
    private System.Windows.Forms.ToolStripMenuItem _aboutMenuItem = null!;
    private System.Windows.Forms.ToolStripMenuItem _exitMenuItem = null!;

    private CaptureOverlay? _captureOverlay;
    private LiveDrawOverlay? _liveDrawOverlay;
    private SettingsWindow? _settingsWindow;
    private AboutWindow? _aboutWindow;
    private UpdateWindow? _updateWindow;
    private UpdateCheckResult? _availableUpdate;
    private CancellationTokenSource? _updateCheckCts;
    private bool _isManualUpdateCheckRunning;
    private bool _isStartingCapture;
    private Font? _trayDefaultFont;
    private Font? _trayBoldFont;
    private readonly List<PinWindow> _pinWindows = new();
    private readonly List<TranslationWindow> _translationWindows = new();

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _singleInstanceMutex = new Mutex(true, @"Local\FokusShot_SingleInstance", out bool createdNew);
        _ownsSingleInstanceMutex = createdNew;
        if (!createdNew)
        {
            AppLogger.Info("Another instance is already running. Exiting.");
            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
            Shutdown();
            return;
        }

        DispatcherUnhandledException += (_, args) =>
        {
            AppLogger.Error("Unhandled UI exception.", args.Exception);
            args.Handled = true;
        };

        _settingsService = new SettingsService();
        _settings = LoadAndInitializeStartupSettings(_settingsService);
        AutostartService.MigrateStalePathIfMissing();

        bool userTriedDisablingSnipping = CheckAndPromptSnippingTool();

        InitializeTrayIcon();
        InitializeHotkeys(userTriedDisablingSnipping);
        ScheduleBackgroundUpdateCheck();

        AppLogger.Info("FokusShot started successfully.");
    }

    internal static AppSettings LoadAndInitializeStartupSettings(
        SettingsService settingsService,
        Func<bool, bool>? setAutostartEnabled = null)
    {
        bool isFirstRun = !settingsService.Exists;
        var settings = settingsService.Load();
        LocalizationService.ApplyLanguage(settings.UiLanguage);

        if (isFirstRun)
        {
            settings.TranslateTargetLanguage = LocalizationService.IsEnglish ? "en" : "ru";
            setAutostartEnabled ??= AutostartService.SetEnabled;
            settings.AutostartInitialized = setAutostartEnabled(true);
            settingsService.Save(settings);
        }

        return settings;
    }

    private bool CheckAndPromptSnippingTool()
    {
        if (_settings.SuppressSnippingToolPrompt ||
            !SnippingToolService.UsesPrintScreenKey(_settings) ||
            !SnippingToolService.IsPrintScreenSnippingEnabled())
        {
            return false;
        }

        var prompt = new SnippingPromptWindow();
        prompt.ShowDialog();

        if (prompt.DontAskAgain)
        {
            _settings.SuppressSnippingToolPrompt = true;
            SaveSettings(_settings);
        }

        if (!prompt.ShouldDisable)
            return false;

        SnippingToolService.DisablePrintScreenSnipping();
        return true;
    }

    private void InitializeTrayIcon()
    {
        _trayIcon = new System.Windows.Forms.NotifyIcon
        {
            Icon = CreateAppIcon(),
            Visible = true
        };

        _captureMenuItem = new System.Windows.Forms.ToolStripMenuItem(string.Empty, null, (_, _) => StartCapture());
        _trayDefaultFont = _captureMenuItem.Font;
        _trayBoldFont = new Font(_captureMenuItem.Font, System.Drawing.FontStyle.Bold);
        _captureMenuItem.Font = _trayBoldFont;

        _translateMenuItem = new System.Windows.Forms.ToolStripMenuItem(string.Empty, null, (_, _) => StartTranslateCapture());
        _liveDrawMenuItem = new System.Windows.Forms.ToolStripMenuItem(string.Empty, null, (_, _) => StartOrFocusLiveDraw());
        _settingsMenuItem = new System.Windows.Forms.ToolStripMenuItem(string.Empty, null, (_, _) => OpenSettings());

        _autostartMenuItem = new System.Windows.Forms.ToolStripMenuItem(string.Empty)
        {
            CheckOnClick = true,
            Checked = AutostartService.IsEnabled()
        };
        _autostartMenuItem.Click += (_, _) =>
        {
            bool desired = _autostartMenuItem.Checked;
            if (!AutostartService.SetEnabled(desired))
            {
                _autostartMenuItem.Checked = !desired;
                ShowSettingsError(LocalizationService.Get("Settings_Err_Autostart"));
            }
            else
                _settingsWindow?.RefreshAutostart(desired);
        };

        _checkUpdatesMenuItem = new System.Windows.Forms.ToolStripMenuItem(string.Empty, null, (_, _) => OnTrayCheckUpdatesClick());
        _aboutMenuItem = new System.Windows.Forms.ToolStripMenuItem(string.Empty, null, (_, _) => ShowAbout());
        _exitMenuItem = new System.Windows.Forms.ToolStripMenuItem(string.Empty, null, (_, _) => ShutdownApp());

        var menu = new System.Windows.Forms.ContextMenuStrip();
        menu.Opening += (_, _) => _autostartMenuItem.Checked = AutostartService.IsEnabled();
        menu.Items.Add(_captureMenuItem);
        menu.Items.Add(_translateMenuItem);
        menu.Items.Add(_liveDrawMenuItem);
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add(_settingsMenuItem);
        menu.Items.Add(_autostartMenuItem);
        menu.Items.Add(_checkUpdatesMenuItem);
        menu.Items.Add(_aboutMenuItem);
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add(_exitMenuItem);

        _trayIcon.ContextMenuStrip = menu;
        _trayIcon.DoubleClick += (_, _) => StartCapture();
        _trayIcon.BalloonTipClicked += (_, _) =>
        {
            if (_availableUpdate is { IsUpdateAvailable: true } update)
                ShowUpdateWindow(update);
        };
        LocalizationService.LanguageChanged += RefreshTrayTexts;
        RefreshTrayTexts();
    }

    private void RefreshTrayTexts()
    {
        if (_trayIcon is null) return;
        _trayIcon.Text = LocalizationService.Get("App_TrayTooltip");
        _captureMenuItem.Text = LocalizationService.Format("App_Tray_Capture", _settings.CaptureHotkey.FormatDisplay());
        _translateMenuItem.Text = LocalizationService.Format("App_Tray_Translate", _settings.TranslateHotkey.FormatDisplay());
        _liveDrawMenuItem.Text = LocalizationService.Format("App_Tray_LiveDraw", _settings.LiveDrawHotkey.FormatDisplay());
        _settingsMenuItem.Text = LocalizationService.Get("App_Tray_Settings");
        _autostartMenuItem.Text = LocalizationService.Get("App_Tray_Autostart");
        if (_availableUpdate is { IsUpdateAvailable: true } update)
        {
            _checkUpdatesMenuItem.Text = LocalizationService.Format("App_Tray_UpdateAvailable", update.LatestVersion);
            if (_trayBoldFont is not null)
                _checkUpdatesMenuItem.Font = _trayBoldFont;
        }
        else
        {
            _checkUpdatesMenuItem.Text = LocalizationService.Get("App_Tray_CheckUpdates");
            if (_trayDefaultFont is not null)
                _checkUpdatesMenuItem.Font = _trayDefaultFont;
        }
        _aboutMenuItem.Text = LocalizationService.Get("App_Tray_About");
        _exitMenuItem.Text = LocalizationService.Get("App_Tray_Exit");
    }

    private void InitializeHotkeys(bool userTriedDisablingSnipping)
    {
        _hotkeyManager = new HotkeyManager();
        _hotkeyManager.HotkeyPressed += OnHotkeyPressed;

        var errors = new List<string>();
        var capRes = _hotkeyManager.Register(HotkeyManager.IdCapture, _settings.CaptureHotkey);
        if (!capRes.Success && capRes.ErrorMessage is not null)
            errors.Add(capRes.ErrorMessage);

        var liveRes = _hotkeyManager.Register(HotkeyManager.IdLiveDraw, _settings.LiveDrawHotkey);
        if (!liveRes.Success && liveRes.ErrorMessage is not null)
            errors.Add(liveRes.ErrorMessage);

        var transRes = _hotkeyManager.Register(HotkeyManager.IdTranslate, _settings.TranslateHotkey);
        if (!transRes.Success && transRes.ErrorMessage is not null)
            errors.Add(transRes.ErrorMessage);

        if (userTriedDisablingSnipping &&
            (!capRes.Success && capRes.IsConflict ||
             !liveRes.Success && liveRes.IsConflict ||
             !transRes.Success && transRes.IsConflict))
        {
            var answer = System.Windows.MessageBox.Show(
                LocalizationService.Get("App_SnippingRestartMessage"),
                LocalizationService.Get("App_SnippingRestartTitle"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Information);
            if (answer == MessageBoxResult.Yes)
            {
                SnippingToolService.OpenKeyboardAccessibilitySettings();
            }
            return;
        }

        if (errors.Count > 0)
        {
            _trayIcon.ShowBalloonTip(
                5000,
                LocalizationService.Get("App_HotkeyConflictTitle"),
                string.Join("\n", errors),
                System.Windows.Forms.ToolTipIcon.Warning);
        }
    }

    private void OnHotkeyPressed(int id)
    {
        switch (id)
        {
            case HotkeyManager.IdCapture:
                StartCapture();
                break;
            case HotkeyManager.IdTranslate:
                StartTranslateCapture();
                break;
            case HotkeyManager.IdLiveDraw:
                StartOrFocusLiveDraw();
                break;
            case HotkeyManager.IdClickThrough:
                _liveDrawOverlay?.ToggleClickThrough();
                break;
        }
    }

    private void StartTranslateCapture() => StartCapture(translateOnSelect: true);

    private void StartCapture(bool translateOnSelect = false)
    {
        if (_isStartingCapture)
            return;

        _isStartingCapture = true;
        try
        {
            bool closedOverlay = false;
            if (_captureOverlay is not null)
            {
                _captureOverlay.Close();
                closedOverlay = true;
            }

            if (_liveDrawOverlay is not null)
            {
                _liveDrawOverlay.Close();
                closedOverlay = true;
            }

            if (closedOverlay)
            {
                Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Render);
                Thread.Sleep(50);
            }

            if (_cleanedUp)
                return;

            var virtualBounds = CoordinateMapper.GetVirtualScreenBounds();
            var windowRects = WindowEnumerator.GetVisibleWindowBounds(virtualBounds);
            var screen = ScreenCaptureService.CaptureVirtualDesktop();

            var overlay = new CaptureOverlay(screen, windowRects, _settings, SaveSettings, translateOnSelect);
            _captureOverlay = overlay;
            overlay.PinCreated += TrackPinWindow;
            overlay.TranslationCreated += win =>
            {
                _translationWindows.Add(win);
                win.PinCreated += TrackPinWindow;
                win.Closed += (_, _) => _translationWindows.Remove(win);
            };
            overlay.Closed += (_, _) =>
            {
                if (ReferenceEquals(_captureOverlay, overlay))
                    _captureOverlay = null;
            };
            overlay.Show();
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed to start screen capture.", ex);
            _captureOverlay = null;
        }
        finally
        {
            _isStartingCapture = false;
        }
    }

    private void TrackPinWindow(PinWindow pin)
    {
        _pinWindows.Add(pin);
        pin.Closed += (_, _) => _pinWindows.Remove(pin);
    }

    private void StartOrFocusLiveDraw()
    {
        if (_captureOverlay is not null)
        {
            _captureOverlay.Close();
        }

        if (_liveDrawOverlay is not null)
        {
            if (_liveDrawOverlay.IsClickThrough)
                _liveDrawOverlay.SetClickThrough(false);
            _liveDrawOverlay.Activate();
            return;
        }

        LiveDrawOverlay? overlay = null;
        try
        {
            overlay = new LiveDrawOverlay(_settings, SaveSettings);
            _liveDrawOverlay = overlay;
            var registration = _hotkeyManager.Register(HotkeyManager.IdClickThrough, _settings.ClickThroughHotkey);
            overlay.Closed += (_, _) =>
            {
                _hotkeyManager.Unregister(HotkeyManager.IdClickThrough);
                if (ReferenceEquals(_liveDrawOverlay, overlay))
                    _liveDrawOverlay = null;
            };
            overlay.Show();
            overlay.RefreshSettings(registration.Success);
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed to open LiveDrawOverlay.", ex);
            _hotkeyManager.Unregister(HotkeyManager.IdClickThrough);
            if (overlay is not null)
            {
                try { overlay.Close(); }
                catch { /* Ignore cleanup failure on broken overlay. */ }
            }
            if (ReferenceEquals(_liveDrawOverlay, overlay))
                _liveDrawOverlay = null;
        }
    }

    private void OpenSettings(string? initialSection = null)
    {
        if (_settingsWindow is not null)
        {
            if (!string.IsNullOrWhiteSpace(initialSection))
                _settingsWindow.SelectSection(initialSection);
            _settingsWindow.Activate();
            return;
        }

        _settingsWindow = new SettingsWindow(
            _settings,
            AutostartService.IsEnabled(),
            ApplyUpdatedSettings,
            OnOfflineAutoEnabled,
            initialSection,
            CheckForUpdatesInteractiveAsync,
            ShowUpdateWindow,
            () => _availableUpdate);
        _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        _settingsWindow.Show();
    }

    private bool OnOfflineAutoEnabled()
    {
        if (_settings.PrimaryTranslator != TranslatorProviderKind.Google)
            return false;
        if (_settings.FallbackTranslator == TranslatorProviderKind.Offline)
            return true;

        var updated = _settings.Clone();
        updated.FallbackTranslator = TranslatorProviderKind.Offline;
        if (!_settingsService.Save(updated))
        {
            ShowSettingsError(LocalizationService.Get("Settings_Err_Write"));
            return false;
        }
        PublishSettings(_settings, updated, _translationWindows);
        _captureOverlay?.RefreshSettings();
        return true;
    }

    private void ShowAbout()
    {
        if (_aboutWindow is not null)
        {
            _aboutWindow.Activate();
            return;
        }

        _aboutWindow = new AboutWindow(
            () => OpenSettings("Support"),
            CheckForUpdatesInteractiveAsync,
            ShowUpdateWindow,
            () => _availableUpdate);
        _aboutWindow.Closed += (_, _) => _aboutWindow = null;
        _aboutWindow.Show();
    }

    private void ScheduleBackgroundUpdateCheck()
    {
        if (!UpdateService.ShouldRunAutoCheck(_settings, DateTime.UtcNow))
            return;

        _updateCheckCts?.Cancel();
        _updateCheckCts?.Dispose();
        _updateCheckCts = new CancellationTokenSource();
        var ct = _updateCheckCts.Token;

        _ = RunBackgroundUpdateCheckAsync(ct);
    }

    private async Task RunBackgroundUpdateCheckAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(20), ct);
            if (_cleanedUp || !UpdateService.ShouldRunAutoCheck(_settings, DateTime.UtcNow))
                return;

            var result = await UpdateService.CheckForUpdatesAsync(ct);
            if (_cleanedUp)
                return;

            _settings.LastUpdateCheckUtc = DateTime.UtcNow;
            _settingsService.Save(_settings);

            if (result.IsUpdateAvailable && !UpdateService.IsVersionSkipped(_settings, result.LatestVersion))
            {
                _availableUpdate = result;
                RefreshTrayTexts();

                _trayIcon?.ShowBalloonTip(
                    6000,
                    LocalizationService.Get("Update_TrayBalloonTitle"),
                    LocalizationService.Format("Update_TrayBalloonBody", result.LatestVersion),
                    System.Windows.Forms.ToolTipIcon.Info);
            }
            else if (!result.IsUpdateAvailable)
            {
                _availableUpdate = null;
                RefreshTrayTexts();
            }
        }
        catch (OperationCanceledException)
        {
            // Normal during app shutdown.
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Background update check failed: {ex.Message}");
        }
    }

    private async Task<(UpdateCheckResult? Result, string? Error)> CheckForUpdatesInteractiveAsync()
    {
        try
        {
            var result = await UpdateService.CheckForUpdatesAsync();
            if (!_cleanedUp)
            {
                _settings.LastUpdateCheckUtc = DateTime.UtcNow;
                _settingsService.Save(_settings);

                _availableUpdate = result.IsUpdateAvailable ? result : null;
                RefreshTrayTexts();
            }
            return (result, null);
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Manual update check failed: {ex.Message}");
            return (null, ex.Message);
        }
    }

    private async void OnTrayCheckUpdatesClick()
    {
        if (_availableUpdate is { IsUpdateAvailable: true } cached)
        {
            ShowUpdateWindow(cached);
            return;
        }

        if (_isManualUpdateCheckRunning)
            return;

        _isManualUpdateCheckRunning = true;
        try
        {
            var (result, error) = await CheckForUpdatesInteractiveAsync();
            if (_cleanedUp)
                return;

            if (!string.IsNullOrWhiteSpace(error) || result is null)
            {
                System.Windows.MessageBox.Show(
                    LocalizationService.Format("Update_Status_CheckFailed", error ?? "Unknown error"),
                    LocalizationService.Get("Update_WindowTitle"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            if (result.IsUpdateAvailable)
            {
                ShowUpdateWindow(result);
            }
            else
            {
                _trayIcon?.ShowBalloonTip(
                    4000,
                    LocalizationService.Get("Update_TrayUpToDateTitle"),
                    LocalizationService.Format("Update_Status_UpToDate", result.CurrentVersion),
                    System.Windows.Forms.ToolTipIcon.Info);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("Unexpected error during tray update check.", ex);
        }
        finally
        {
            _isManualUpdateCheckRunning = false;
        }
    }

    private void ShowUpdateWindow(UpdateCheckResult update)
    {
        if (_updateWindow is not null)
        {
            _updateWindow.Activate();
            return;
        }

        _updateWindow = new UpdateWindow(
            update,
            skippedVersion =>
            {
                _settings.SkippedUpdateVersion = skippedVersion;
                _settingsService.Save(_settings);
                _availableUpdate = null;
                RefreshTrayTexts();
            },
            ShutdownApp);

        _updateWindow.Closed += (_, _) => _updateWindow = null;
        _updateWindow.Show();
    }

    private (bool Success, string? Error) ApplyUpdatedSettings(AppSettings updated, bool autostartEnabled)
    {
        if (!AutostartService.TryGetEnabled(out bool previousAutostart))
            return (false, LocalizationService.Get("Settings_Err_Autostart"));

        bool registerClickThrough = _liveDrawOverlay is not null;

        void RestorePreviousHotkeys()
        {
            _hotkeyManager.UnregisterAll();
            _hotkeyManager.Register(HotkeyManager.IdCapture, _settings.CaptureHotkey);
            _hotkeyManager.Register(HotkeyManager.IdLiveDraw, _settings.LiveDrawHotkey);
            _hotkeyManager.Register(HotkeyManager.IdTranslate, _settings.TranslateHotkey);
            if (registerClickThrough)
            {
                var restored = _hotkeyManager.Register(HotkeyManager.IdClickThrough, _settings.ClickThroughHotkey);
                _liveDrawOverlay?.RefreshSettings(restored.Success);
            }
        }

        _hotkeyManager.UnregisterAll();

        var capRes = _hotkeyManager.Register(HotkeyManager.IdCapture, updated.CaptureHotkey);
        if (!capRes.Success)
        {
            RestorePreviousHotkeys();
            return (false, capRes.ErrorMessage);
        }

        var liveRes = _hotkeyManager.Register(HotkeyManager.IdLiveDraw, updated.LiveDrawHotkey);
        if (!liveRes.Success)
        {
            RestorePreviousHotkeys();
            return (false, liveRes.ErrorMessage);
        }

        var transRes = _hotkeyManager.Register(HotkeyManager.IdTranslate, updated.TranslateHotkey);
        if (!transRes.Success)
        {
            RestorePreviousHotkeys();
            return (false, transRes.ErrorMessage);
        }

        if (registerClickThrough)
        {
            var ctRes = _hotkeyManager.Register(HotkeyManager.IdClickThrough, updated.ClickThroughHotkey);
            if (!ctRes.Success)
            {
                RestorePreviousHotkeys();
                return (false, ctRes.ErrorMessage);
            }
        }

        var error = _settingsService.SaveWithAutostart(updated, previousAutostart, autostartEnabled, AutostartService.SetEnabled);
        if (error is not null)
        {
            RestorePreviousHotkeys();
            _autostartMenuItem.Checked = AutostartService.IsEnabled();
            return (false, error);
        }

        PublishSettings(_settings, updated, _translationWindows);
        _captureOverlay?.RefreshSettings();
        _liveDrawOverlay?.RefreshSettings(clickThroughRegistered: true);
        _autostartMenuItem.Checked = autostartEnabled;
        RefreshTrayTexts();
        return (true, null);
    }

    internal static void PublishSettings(AppSettings current, AppSettings updated, IReadOnlyList<TranslationWindow> windows)
    {
        bool providersChanged = current.PrimaryTranslator != updated.PrimaryTranslator ||
                                current.FallbackTranslator != updated.FallbackTranslator;
        bool ocrLanguageChanged = !string.Equals(
            RapidOcrService.NormalizeOcrTag(current.OcrLanguageTag),
            RapidOcrService.NormalizeOcrTag(updated.OcrLanguageTag),
            StringComparison.OrdinalIgnoreCase);
        bool targetLanguageChanged = !string.Equals(
            current.TranslateTargetLanguage,
            updated.TranslateTargetLanguage,
            StringComparison.OrdinalIgnoreCase);
        bool languagesChanged = ocrLanguageChanged || targetLanguageChanged;
        bool modeChanged = current.TranslationDisplayMode != updated.TranslationDisplayMode;
        bool uiLanguageChanged = current.UiLanguage != updated.UiLanguage;
        if (providersChanged || languagesChanged)
            foreach (var window in windows)
                window.CancelPendingTranslation();

        current.CopyFrom(updated);
        FallbackTranslatorProvider.ClearSharedCache();
        if (uiLanguageChanged)
            LocalizationService.ApplyLanguage(current.UiLanguage);
        foreach (var window in windows)
            window.RefreshSettings(languagesChanged, modeChanged, ocrLanguageChanged, providersChanged);
    }

    private void SaveSettings(AppSettings settings)
    {
        if (!ReferenceEquals(settings, _settings))
            throw new InvalidOperationException("Cannot save a detached settings instance.");

        if (!_settingsService.Save(_settings))
            ShowSettingsError(LocalizationService.Get("Settings_Err_Write"));

        _settingsWindow?.RefreshSharedValues();
        foreach (var window in _translationWindows)
            window.SyncLanguageSelection();
    }

    private static void ShowSettingsError(string message) =>
        System.Windows.MessageBox.Show(message, LocalizationService.Get("Settings_WindowTitle"),
            MessageBoxButton.OK, MessageBoxImage.Warning);

    protected override void OnExit(ExitEventArgs e)
    {
        CleanupResources();
        base.OnExit(e);
    }

    private void ShutdownApp()
    {
        foreach (var pin in _pinWindows.ToArray())
            pin.Close();
        foreach (var tr in _translationWindows.ToArray())
            tr.Close();
        _captureOverlay?.Close();
        _liveDrawOverlay?.Close();
        _settingsWindow?.Close();
        _aboutWindow?.Close();
        _updateWindow?.Close();

        CleanupResources();
        Shutdown();
    }

    private void CleanupResources()
    {
        if (_cleanedUp)
            return;
        _cleanedUp = true;

        _updateCheckCts?.Cancel();
        _updateCheckCts?.Dispose();
        _updateCheckCts = null;

        _hotkeyManager?.Dispose();
        LocalizationService.LanguageChanged -= RefreshTrayTexts;
        OfflineTranslatorProvider.DisposeAllEngines();
        RapidOcrService.DisposeAll();

        if (_trayIcon is not null)
        {
            _trayIcon.Visible = false;
            var icon = _trayIcon.Icon;
            var menu = _trayIcon.ContextMenuStrip;
            _trayIcon.Icon = null;
            _trayIcon.ContextMenuStrip = null;
            _trayIcon.Dispose();
            icon?.Dispose();
            menu?.Dispose();
            _trayIcon = null!;
        }

        _trayBoldFont?.Dispose();
        _trayBoldFont = null;
        _trayDefaultFont = null;

        if (_singleInstanceMutex is not null)
        {
            if (_ownsSingleInstanceMutex)
            {
                try
                {
                    _singleInstanceMutex.ReleaseMutex();
                }
                catch (ApplicationException)
                {
                    // Ignore if mutex ownership was already lost during shutdown.
                }
            }
            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
        }
    }

    private static Icon CreateAppIcon()
    {
        using var bmp = new Bitmap(32, 32);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.Transparent);

        using var bgBrush = new SolidBrush(Color.FromArgb(255, 28, 30, 38));
        using var bgPath = CreateRoundedRect(new Rectangle(1, 1, 30, 30), 7);
        g.FillPath(bgBrush, bgPath);

        using var borderPen = new Pen(Color.FromArgb(255, 0, 153, 255), 2.2f);
        // Viewfinder corner brackets
        g.DrawLines(borderPen, new[] { new System.Drawing.Point(7, 12), new System.Drawing.Point(7, 7), new System.Drawing.Point(12, 7) });
        g.DrawLines(borderPen, new[] { new System.Drawing.Point(20, 7), new System.Drawing.Point(25, 7), new System.Drawing.Point(25, 12) });
        g.DrawLines(borderPen, new[] { new System.Drawing.Point(7, 20), new System.Drawing.Point(7, 25), new System.Drawing.Point(12, 25) });
        g.DrawLines(borderPen, new[] { new System.Drawing.Point(20, 25), new System.Drawing.Point(25, 25), new System.Drawing.Point(25, 20) });

        // Accent laser dot in center
        using var dotBrush = new SolidBrush(Color.FromArgb(255, 255, 59, 48));
        g.FillEllipse(dotBrush, 12.5f, 12.5f, 7f, 7f);

        IntPtr hIcon = bmp.GetHicon();
        try
        {
            using var tempIcon = Icon.FromHandle(hIcon);
            return (Icon)tempIcon.Clone();
        }
        finally
        {
            NativeMethods.DestroyIcon(hIcon);
        }
    }

    private static GraphicsPath CreateRoundedRect(Rectangle bounds, int radius)
    {
        int d = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}

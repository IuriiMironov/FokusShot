using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Navigation;
using FokusShot.Annotations;
using FokusShot.Annotations.Stamps;
using FokusShot.Core;
using FokusShot.Translation;

namespace FokusShot.Settings;

public partial class SettingsWindow : Window
{
    private enum HotkeyTarget
    {
        None,
        Capture,
        Translate,
        LiveDraw,
        ClickThrough,
        Rotate
    }

    private sealed record ToolChoice(string LabelKey, AnnotationTool? Tool, bool RememberLast);

    private static readonly ToolChoice[] LiveDrawToolChoices =
    {
        new("Tool_LaserDefault", AnnotationTool.LaserPointer, false),
        new("Tool_Pencil", AnnotationTool.Pencil, false),
        new("Tool_Highlighter", AnnotationTool.Highlighter, false),
        new("Tool_Arrow", AnnotationTool.Arrow, false),
        new("Tool_Line", AnnotationTool.Line, false),
        new("Tool_Rectangle", AnnotationTool.Rectangle, false),
        new("Tool_Ellipse", AnnotationTool.Ellipse, false),
        new("Tool_Text", AnnotationTool.Text, false),
        new("Tool_TextCallout", AnnotationTool.TextCallout, false),
        new("Tool_NumberBadge", AnnotationTool.NumberBadge, false),
        new("Tool_Select", AnnotationTool.Select, false),
        new("Tool_RememberLast", null, true)
    };

    private sealed class ActiveModelDownload
    {
        public CancellationTokenSource Cts { get; } = new();
        public double Fraction { get; set; }
        public string StatusText { get; set; } = LocalizationService.Get("Settings_Trans_Preparing");
    }

    private sealed class OfflineModelRowVisuals
    {
        public required TextBlock StatusText { get; init; }
        public required System.Windows.Controls.ProgressBar ProgressBar { get; init; }
    }

    private readonly AppSettings _current;
    private AppSettings _working;
    private bool _reset;
    private readonly List<string> _pickedColors = new();
    private readonly AppLanguage _originalLanguage;
    private readonly Func<AppSettings, bool, (bool Success, string? Error)> _applyCallback;
    private readonly Func<bool>? _onOfflineAutoEnabled;
    private readonly Func<Task<(UpdateCheckResult? Result, string? Error)>>? _checkForUpdates;
    private readonly Action<UpdateCheckResult>? _openUpdateWindow;
    private readonly Func<UpdateCheckResult?>? _getAvailableUpdate;
    private (UpdateCheckResult? Result, string? Error)? _lastUpdateCheckOutcome;
    private bool _isCheckingUpdates;
    private readonly Dictionary<string, ActiveModelDownload> _activeDownloads = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, OfflineModelRowVisuals> _modelRowVisuals = new(StringComparer.OrdinalIgnoreCase);
    private HotkeyTarget _capturingTarget = HotkeyTarget.None;
    private bool _suppressLanguageEvents;
    private bool _suppressOfflineEvents;
    private bool _isBasePackDownloading;
    private bool _saved;
    private bool _isClosed;

    public SettingsWindow(
        AppSettings currentSettings,
        bool autostartEnabled,
        Func<AppSettings, bool, (bool Success, string? Error)> applyCallback,
        Func<bool>? onOfflineAutoEnabled = null,
        string? initialSection = null,
        Func<Task<(UpdateCheckResult? Result, string? Error)>>? checkForUpdates = null,
        Action<UpdateCheckResult>? openUpdateWindow = null,
        Func<UpdateCheckResult?>? getAvailableUpdate = null)
    {
        InitializeComponent();
        TxtAboutAppVersion.Text = AppLinks.AppVersionDisplay;
        Height = Math.Min(620, Math.Max(460, SystemParameters.WorkArea.Height - 40));
        _current = currentSettings;
        _working = currentSettings.Clone();
        _originalLanguage = currentSettings.UiLanguage;
        _applyCallback = applyCallback;
        _onOfflineAutoEnabled = onOfflineAutoEnabled;
        _checkForUpdates = checkForUpdates;
        _openUpdateWindow = openUpdateWindow;
        _getAvailableUpdate = getAvailableUpdate;
        UpdateWindow.ApplyUpdateStatus(TxtAboutUpdateStatus, _getAvailableUpdate?.Invoke(), _lastUpdateCheckOutcome);

        PopulateLocalizedCombos();

        ChkAutostart.IsChecked = autostartEnabled;
        LoadValuesToUi();

        if (!string.IsNullOrWhiteSpace(initialSection))
        {
            SelectSection(initialSection);
        }
    }

    public void SelectSection(string sectionTag)
    {
        var target = sectionTag switch
        {
            "General" => NavGeneral,
            "LiveDraw" => NavLiveDraw,
            "Editor" => NavEditor,
            "Stamps" => NavStamps,
            "Translation" => NavTranslation,
            "About" => NavAbout,
            "Support" => NavSupport,
            _ => NavGeneral
        };
        target.IsChecked = true;
    }

    private void PopulateLocalizedCombos(int? liveDrawIdx = null, string? targetLangCode = null, string? ocrLangTag = null)
    {
        ComboLiveDrawTool.Items.Clear();
        foreach (var choice in LiveDrawToolChoices)
        {
            ComboLiveDrawTool.Items.Add(new ComboBoxItem { Content = LocalizationService.Get(choice.LabelKey), Tag = choice });
        }
        if (liveDrawIdx is { } idx && idx >= 0 && idx < ComboLiveDrawTool.Items.Count)
        {
            ComboLiveDrawTool.SelectedIndex = idx;
        }

        ComboTranslateTargetLang.Items.Clear();
        foreach (var lang in TranslationLanguages.TargetLanguages)
        {
            ComboTranslateTargetLang.Items.Add(new ComboBoxItem { Content = lang.DisplayName, Tag = lang.Code });
        }
        if (!string.IsNullOrEmpty(targetLangCode))
        {
            SelectComboByTag(ComboTranslateTargetLang, targetLangCode);
        }

        ComboTranslateOcrLang.Items.Clear();
        foreach (var ocrLang in RapidOcrService.GetAvailableLanguages())
        {
            ComboTranslateOcrLang.Items.Add(new ComboBoxItem { Content = ocrLang.DisplayName, Tag = ocrLang.Tag });
        }
        if (!string.IsNullOrEmpty(ocrLangTag))
        {
            SelectComboByTag(ComboTranslateOcrLang, RapidOcrService.NormalizeOcrTag(ocrLangTag));
        }
    }

    private void RefreshLocalizedDynamicControls()
    {
        int liveDrawIdx = ComboLiveDrawTool.SelectedIndex;
        string? targetCode = (ComboTranslateTargetLang.SelectedItem as ComboBoxItem)?.Tag as string;
        string? ocrTag = (ComboTranslateOcrLang.SelectedItem as ComboBoxItem)?.Tag as string;
        var primary = ParseSelectedPrimaryTranslator();
        var fallback = ParseSelectedFallbackTranslator(primary);
        StampCategory? selectedStampCat = (ListStampCategoryOrder.SelectedItem as ListBoxItem)?.Tag as StampCategory?;

        PopulateLocalizedCombos(liveDrawIdx, targetCode, ocrTag);

        _suppressOfflineEvents = true;
        PopulateFallbackTranslatorCombo(primary, fallback);
        _suppressOfflineEvents = false;

        PopulateStampCategoryList(selectedStampCat);
        RefreshOfflineModelsUi();
        if (!_isCheckingUpdates)
            UpdateWindow.ApplyUpdateStatus(TxtAboutUpdateStatus, _getAvailableUpdate?.Invoke(), _lastUpdateCheckOutcome);

        if (_capturingTarget != HotkeyTarget.None)
        {
            var activeBtn = _capturingTarget switch
            {
                HotkeyTarget.Capture => BtnCaptureHotkey,
                HotkeyTarget.Translate => BtnTranslateHotkey,
                HotkeyTarget.LiveDraw => BtnLiveDrawHotkey,
                HotkeyTarget.ClickThrough => BtnClickThroughHotkey,
                HotkeyTarget.Rotate => BtnRotateHotkey,
                _ => null
            };
            if (activeBtn is not null)
                activeBtn.Content = LocalizationService.Get("Settings_Hotkey_PressKey");
        }
    }

    private void UiLanguage_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressLanguageEvents || !IsLoaded)
            return;

        if (ComboUiLanguage.SelectedItem is ComboBoxItem langItem &&
            langItem.Tag is string langTag &&
            Enum.TryParse<AppLanguage>(langTag, out var parsedLang))
        {
            _working.UiLanguage = parsedLang;
            LocalizationService.ApplyLanguage(parsedLang);
            RefreshLocalizedDynamicControls();
        }
    }

    private void LoadValuesToUi()
    {
        _suppressLanguageEvents = true;
        SelectComboByTag(ComboUiLanguage, _working.UiLanguage.ToString());
        _suppressLanguageEvents = false;
        ChkAutoCheckUpdates.IsChecked = _working.AutoCheckUpdates;
        RefreshHotkeyButtonTexts();

        for (int i = 0; i < ComboLiveDrawTool.Items.Count; i++)
        {
            if (ComboLiveDrawTool.Items[i] is ComboBoxItem item && item.Tag is ToolChoice choice)
            {
                bool match = _working.LiveDrawRememberLastTool
                    ? choice.RememberLast
                    : !choice.RememberLast && choice.Tool == _working.LiveDrawDefaultTool;
                if (match)
                {
                    ComboLiveDrawTool.SelectedIndex = i;
                    break;
                }
            }
        }
        if (ComboLiveDrawTool.SelectedIndex < 0)
            ComboLiveDrawTool.SelectedIndex = 0;

        UpdateLaserSwatch();

        ComboBlurStyle.SelectedIndex = _working.BlurStyle == BlurStyle.SoftBlur ? 1 : 0;
        SliderBlurStrength.Value = _working.BlurStrength;
        TxtBlurStrength.Text = _working.BlurStrength.ToString();
        ChkRememberStyle.IsChecked = _working.RememberLastStyle;

        ComboTranslateMode.SelectedIndex = _working.TranslationDisplayMode == TranslationDisplayMode.SimpleCard ? 1 : 0;
        SelectComboByTag(ComboTranslateTargetLang, _working.TranslateTargetLanguage);
        SelectComboByTag(ComboTranslateOcrLang, RapidOcrService.NormalizeOcrTag(_working.OcrLanguageTag));

        _suppressOfflineEvents = true;
        var primary = _working.PrimaryTranslator is TranslatorProviderKind.Google or TranslatorProviderKind.Offline
            ? _working.PrimaryTranslator
            : TranslatorProviderKind.Google;
        SelectComboByTag(ComboPrimaryTranslator, primary.ToString());
        PopulateFallbackTranslatorCombo(primary, _working.FallbackTranslator);
        _suppressOfflineEvents = false;
        RefreshOfflineModelsUi();

        _working.StampCategoryOrder = SettingsService.NormalizeStampCategoryOrder(_working.StampCategoryOrder);
        PopulateStampCategoryList(_working.StampCategoryOrder.FirstOrDefault());
    }

    private static void SelectComboByTag(System.Windows.Controls.ComboBox combo, string? tag)
    {
        for (int i = 0; i < combo.Items.Count; i++)
        {
            if (combo.Items[i] is ComboBoxItem item &&
                item.Tag is string itemTag &&
                string.Equals(itemTag, tag, StringComparison.OrdinalIgnoreCase))
            {
                combo.SelectedIndex = i;
                return;
            }
        }
        if (combo.Items.Count > 0)
            combo.SelectedIndex = 0;
    }

    private void PopulateStampCategoryList(StampCategory? selectCategory = null)
    {
        ListStampCategoryOrder.Items.Clear();
        int selectedIdx = 0;
        for (int i = 0; i < _working.StampCategoryOrder.Count; i++)
        {
            var cat = _working.StampCategoryOrder[i];
            ListStampCategoryOrder.Items.Add(new ListBoxItem
            {
                Content = StampCategoryHelper.GetDisplayName(cat),
                Tag = cat
            });
            if (selectCategory is { } target && target == cat)
                selectedIdx = i;
        }
        if (ListStampCategoryOrder.Items.Count > 0)
            ListStampCategoryOrder.SelectedIndex = selectedIdx;
        UpdateStampOrderButtons();
    }

    private void UpdateStampOrderButtons()
    {
        int idx = ListStampCategoryOrder.SelectedIndex;
        int count = ListStampCategoryOrder.Items.Count;
        BtnStampOrderUp.IsEnabled = idx > 0;
        BtnStampOrderDown.IsEnabled = idx >= 0 && idx < count - 1;
    }

    private void StampOrder_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateStampOrderButtons();

    private void StampOrderUp_Click(object sender, RoutedEventArgs e)
    {
        int idx = ListStampCategoryOrder.SelectedIndex;
        if (idx <= 0 || idx >= _working.StampCategoryOrder.Count) return;

        var cat = _working.StampCategoryOrder[idx];
        _working.StampCategoryOrder.RemoveAt(idx);
        _working.StampCategoryOrder.Insert(idx - 1, cat);
        PopulateStampCategoryList(cat);
    }

    private void StampOrderDown_Click(object sender, RoutedEventArgs e)
    {
        int idx = ListStampCategoryOrder.SelectedIndex;
        if (idx < 0 || idx >= _working.StampCategoryOrder.Count - 1) return;

        var cat = _working.StampCategoryOrder[idx];
        _working.StampCategoryOrder.RemoveAt(idx);
        _working.StampCategoryOrder.Insert(idx + 1, cat);
        PopulateStampCategoryList(cat);
    }

    private void UpdateLaserSwatch()
    {
        if (ColorSpaceHelper.TryParseHex(_working.LastLaserColorHex, out var c))
        {
            LaserColorSwatch.Background = new SolidColorBrush(c);
            return;
        }
        LaserColorSwatch.Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xFF, 0x20, 0x20));
    }

    private void CaptureHotkey_Click(object sender, RoutedEventArgs e) => BeginCapture(HotkeyTarget.Capture, BtnCaptureHotkey);
    private void TranslateHotkey_Click(object sender, RoutedEventArgs e) => BeginCapture(HotkeyTarget.Translate, BtnTranslateHotkey);
    private void LiveDrawHotkey_Click(object sender, RoutedEventArgs e) => BeginCapture(HotkeyTarget.LiveDraw, BtnLiveDrawHotkey);
    private void ClickThroughHotkey_Click(object sender, RoutedEventArgs e) => BeginCapture(HotkeyTarget.ClickThrough, BtnClickThroughHotkey);
    private void RotateHotkey_Click(object sender, RoutedEventArgs e) => BeginCapture(HotkeyTarget.Rotate, BtnRotateHotkey);

    private void BeginCapture(HotkeyTarget target, System.Windows.Controls.Button btn)
    {
        RefreshHotkeyButtonTexts();
        _capturingTarget = target;
        btn.Content = LocalizationService.Get("Settings_Hotkey_PressKey");
        btn.Focus();
    }

    private void RefreshHotkeyButtonTexts()
    {
        BtnCaptureHotkey.Content = _working.CaptureHotkey.FormatDisplay();
        BtnTranslateHotkey.Content = _working.TranslateHotkey.FormatDisplay();
        BtnLiveDrawHotkey.Content = _working.LiveDrawHotkey.FormatDisplay();
        BtnClickThroughHotkey.Content = _working.ClickThroughHotkey.FormatDisplay();
        BtnRotateHotkey.Content = _working.RotateHotkey.FormatDisplay();
    }

    private void HotkeyButton_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (_capturingTarget == HotkeyTarget.None) return;

        e.Handled = true;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;

        if (key == Key.Escape)
        {
            _capturingTarget = HotkeyTarget.None;
            RefreshHotkeyButtonTexts();
            return;
        }

        // Ignore standalone modifier keys until an actual non-modifier key is pressed.
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
            or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)
        {
            return;
        }

        uint mods = 0;
        if ((Keyboard.Modifiers & ModifierKeys.Control) != 0) mods |= NativeMethods.MOD_CONTROL;
        if ((Keyboard.Modifiers & ModifierKeys.Alt) != 0) mods |= NativeMethods.MOD_ALT;
        if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0) mods |= NativeMethods.MOD_SHIFT;

        uint vk = (uint)KeyInterop.VirtualKeyFromKey(key);
        if (vk == 0) return;

        var binding = new HotkeyBinding(mods, vk);
        switch (_capturingTarget)
        {
            case HotkeyTarget.Capture:
                _working.CaptureHotkey = binding;
                break;
            case HotkeyTarget.Translate:
                _working.TranslateHotkey = binding;
                break;
            case HotkeyTarget.LiveDraw:
                _working.LiveDrawHotkey = binding;
                break;
            case HotkeyTarget.ClickThrough:
                _working.ClickThroughHotkey = binding;
                break;
            case HotkeyTarget.Rotate:
                _working.RotateHotkey = binding;
                break;
        }

        _capturingTarget = HotkeyTarget.None;
        RefreshHotkeyButtonTexts();
    }

    private void HotkeyButton_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (_capturingTarget == HotkeyTarget.None)
            return;

        _capturingTarget = HotkeyTarget.None;
        RefreshHotkeyButtonTexts();
    }

    private void LaserColor_Click(object sender, RoutedEventArgs e)
    {
        var current = ColorSpaceHelper.TryParseHex(_working.LastLaserColorHex, out var parsed)
            ? parsed
            : System.Windows.Media.Color.FromRgb(0xFF, 0x20, 0x20);

        var picked = Controls.ColorPickerWindow.Show(
            this,
            current,
            recentHexColors: _working.RecentCustomColors);

        if (picked is { } c)
        {
            _working.LastLaserColorHex = ColorSpaceHelper.FormatArgbHex(c);
            _working.RecordRecentCustomColor(_working.LastLaserColorHex);
            _pickedColors.Add(_working.LastLaserColorHex);
            UpdateLaserSwatch();
        }
    }

    private void SliderBlurStrength_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (TxtBlurStrength is not null)
            TxtBlurStrength.Text = ((int)e.NewValue).ToString();
    }

    private void Reset_Click(object sender, RoutedEventArgs e)
    {
        _reset = true;
        _pickedColors.Clear();
        _working = new AppSettings { AutostartInitialized = true };
        ChkAutostart.IsChecked = true;
        _capturingTarget = HotkeyTarget.None;
        if (LocalizationService.CurrentSetting != _working.UiLanguage)
        {
            LocalizationService.ApplyLanguage(_working.UiLanguage);
            RefreshLocalizedDynamicControls();
        }
        LoadValuesToUi();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => Close();

    internal void RefreshAutostart(bool enabled) => ChkAutostart.IsChecked = enabled;

    internal void RefreshSharedValues()
    {
        if (_reset) return;

        // Keep explicit edits in this dialog, otherwise follow changes from open windows.
        if (_working.TranslateTargetLanguage != _current.TranslateTargetLanguage &&
            (ComboTranslateTargetLang.SelectedItem as ComboBoxItem)?.Tag as string == _working.TranslateTargetLanguage)
        {
            _working.TranslateTargetLanguage = _current.TranslateTargetLanguage;
            SelectComboByTag(ComboTranslateTargetLang, _working.TranslateTargetLanguage);
        }
        if (_working.OcrLanguageTag != _current.OcrLanguageTag &&
            (ComboTranslateOcrLang.SelectedItem as ComboBoxItem)?.Tag as string == RapidOcrService.NormalizeOcrTag(_working.OcrLanguageTag))
        {
            _working.OcrLanguageTag = _current.OcrLanguageTag;
            SelectComboByTag(ComboTranslateOcrLang, RapidOcrService.NormalizeOcrTag(_working.OcrLanguageTag));
        }
        if (_pickedColors.Count == 0 && _working.LastLaserColorHex != _current.LastLaserColorHex)
        {
            _working.LastLaserColorHex = _current.LastLaserColorHex;
            UpdateLaserSwatch();
        }
    }

    internal static bool HasRotateConflict(AppSettings settings)
    {
        var rotate = settings.RotateHotkey;
        var globals = new[] { settings.CaptureHotkey, settings.TranslateHotkey, settings.LiveDrawHotkey, settings.ClickThroughHotkey };
        if (globals.Any(binding => binding.VirtualKey == rotate.VirtualKey &&
            (binding.Modifiers == rotate.Modifiers || binding.Modifiers == (rotate.Modifiers | NativeMethods.MOD_SHIFT))))
            return true;

        var key = KeyInterop.KeyFromVirtualKey((int)rotate.VirtualKey);
        if (key is Key.Escape or Key.Enter or Key.Delete or Key.Back) return true;
        if ((rotate.Modifiers & NativeMethods.MOD_ALT) != 0) return false;
        return (rotate.Modifiers & NativeMethods.MOD_CONTROL) != 0
            ? key is Key.A or Key.C or Key.S or Key.P or Key.T or Key.Z or Key.Y
            : key is Key.V or Key.P or Key.H or Key.L or Key.A or Key.R or Key.E or Key.T
                or Key.K or Key.N or Key.B or Key.S or Key.C;
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        TxtError.Visibility = Visibility.Collapsed;

        if (HasRotateConflict(_working))
        {
            ShowError(LocalizationService.Get("Settings_Err_RotateConflict"));
            return;
        }

        if (_working.CaptureHotkey.EqualsBinding(_working.LiveDrawHotkey) ||
            _working.CaptureHotkey.EqualsBinding(_working.TranslateHotkey) ||
            _working.LiveDrawHotkey.EqualsBinding(_working.TranslateHotkey) ||
            _working.ClickThroughHotkey.EqualsBinding(_working.CaptureHotkey) ||
            _working.ClickThroughHotkey.EqualsBinding(_working.TranslateHotkey) ||
            _working.ClickThroughHotkey.EqualsBinding(_working.LiveDrawHotkey))
        {
            ShowError(LocalizationService.Get("Settings_Err_HotkeyConflict"));
            return;
        }

        RefreshSharedValues();
        var updated = _reset ? _working.Clone() : _current.Clone();
        updated.CaptureHotkey = _working.CaptureHotkey;
        updated.TranslateHotkey = _working.TranslateHotkey;
        updated.LiveDrawHotkey = _working.LiveDrawHotkey;
        updated.ClickThroughHotkey = _working.ClickThroughHotkey;
        updated.RotateHotkey = _working.RotateHotkey;
        updated.StampCategoryOrder = new(_working.StampCategoryOrder);
        updated.LastLaserColorHex = _working.LastLaserColorHex;
        foreach (string color in _pickedColors)
            updated.RecordRecentCustomColor(color);

        if (ComboUiLanguage.SelectedItem is ComboBoxItem langItem &&
            langItem.Tag is string langTag &&
            Enum.TryParse<AppLanguage>(langTag, out var parsedLang))
        {
            updated.UiLanguage = parsedLang;
        }

        if (ComboLiveDrawTool.SelectedItem is ComboBoxItem toolItem && toolItem.Tag is ToolChoice choice)
        {
            updated.LiveDrawRememberLastTool = choice.RememberLast;
            if (!choice.RememberLast && choice.Tool is { } selectedTool)
            {
                updated.LiveDrawDefaultTool = selectedTool;
            }
        }

        updated.TranslationDisplayMode = ComboTranslateMode.SelectedIndex == 1
            ? TranslationDisplayMode.SimpleCard
            : TranslationDisplayMode.LensOverlay;

        if (ComboTranslateTargetLang.SelectedItem is ComboBoxItem targetItem && targetItem.Tag is string targetCode)
            updated.TranslateTargetLanguage = targetCode;

        if (ComboTranslateOcrLang.SelectedItem is ComboBoxItem ocrItem && ocrItem.Tag is string ocrTag)
            updated.OcrLanguageTag = ocrTag;

        updated.PrimaryTranslator = ParseSelectedPrimaryTranslator();
        updated.FallbackTranslator = ParseSelectedFallbackTranslator(updated.PrimaryTranslator);

        updated.BlurStyle = ComboBlurStyle.SelectedIndex == 1 ? BlurStyle.SoftBlur : BlurStyle.Pixelate;
        updated.BlurStrength = (int)SliderBlurStrength.Value;
        updated.RememberLastStyle = ChkRememberStyle.IsChecked == true;
        updated.AutoCheckUpdates = ChkAutoCheckUpdates.IsChecked == true;

        bool autostart = ChkAutostart.IsChecked == true;
        var (ok, error) = _applyCallback(updated, autostart);
        if (!ok)
        {
            ShowError(error ?? LocalizationService.Get("Settings_Err_ApplyFailed"));
            return;
        }

        _saved = true;
        Close();
    }

    private void ShowError(string message)
    {
        TxtError.Text = message;
        TxtError.Visibility = Visibility.Visible;
    }

    private void NavSection_Checked(object sender, RoutedEventArgs e)
    {
        if (SectionGeneral is null ||
            SectionTranslation is null ||
            SectionStamps is null ||
            SectionLiveDraw is null ||
            SectionEditor is null ||
            SectionAbout is null ||
            SectionSupport is null)
        {
            return;
        }

        if (_capturingTarget != HotkeyTarget.None)
        {
            _capturingTarget = HotkeyTarget.None;
            RefreshHotkeyButtonTexts();
        }

        string tag = (sender as System.Windows.Controls.RadioButton)?.Tag as string ?? "General";
        SectionGeneral.Visibility = tag == "General" ? Visibility.Visible : Visibility.Collapsed;
        SectionTranslation.Visibility = tag == "Translation" ? Visibility.Visible : Visibility.Collapsed;
        SectionStamps.Visibility = tag == "Stamps" ? Visibility.Visible : Visibility.Collapsed;
        SectionLiveDraw.Visibility = tag == "LiveDraw" ? Visibility.Visible : Visibility.Collapsed;
        SectionEditor.Visibility = tag == "Editor" ? Visibility.Visible : Visibility.Collapsed;
        SectionAbout.Visibility = tag == "About" ? Visibility.Visible : Visibility.Collapsed;
        SectionSupport.Visibility = tag == "Support" ? Visibility.Visible : Visibility.Collapsed;

        if (tag == "About" && BtnAboutCopyEmail is not null)
        {
            BtnAboutCopyEmail.SetResourceReference(ContentProperty, "About_Copy");
        }

        RightContentScroll?.ScrollToVerticalOffset(0);
    }

    private void AboutMailLink_RequestNavigate(object sender, RequestNavigateEventArgs e)
    {
        AppLinks.OpenExternalUrl(e.Uri.AbsoluteUri);
        e.Handled = true;
    }

    private void AboutCopyEmail_Click(object sender, RoutedEventArgs e)
    {
        if (ClipboardHelper.TrySetText(AppLinks.AuthorEmail))
            BtnAboutCopyEmail.SetResourceReference(ContentProperty, "About_Copied");
    }

    private async void AboutCheckUpdates_Click(object sender, RoutedEventArgs e)
    {
        if (_isCheckingUpdates)
            return;

        _isCheckingUpdates = true;
        BtnAboutCheckUpdates.IsEnabled = false;
        BtnAboutCheckUpdates.Content = LocalizationService.Get("Update_Btn_Checking");
        TxtAboutUpdateStatus.Text = LocalizationService.Get("Update_Status_Checking");
        TxtAboutUpdateStatus.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromArgb(0xB0, 0xFF, 0xFF, 0xFF));

        try
        {
            var outcome = await UpdateWindow.ExecuteCheckAsync(_checkForUpdates);

            if (_isClosed)
                return;

            _lastUpdateCheckOutcome = outcome;
            UpdateWindow.ApplyUpdateStatus(TxtAboutUpdateStatus, _getAvailableUpdate?.Invoke(), outcome);

            if (string.IsNullOrWhiteSpace(outcome.Error) &&
                outcome.Result is { IsUpdateAvailable: true } available)
            {
                _openUpdateWindow?.Invoke(available);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("Unexpected error while checking for updates in SettingsWindow.", ex);
            if (!_isClosed)
            {
                _lastUpdateCheckOutcome = (null, ex.Message);
                UpdateWindow.ApplyUpdateStatus(TxtAboutUpdateStatus, _getAvailableUpdate?.Invoke(), _lastUpdateCheckOutcome);
            }
        }
        finally
        {
            _isCheckingUpdates = false;
            if (!_isClosed)
            {
                BtnAboutCheckUpdates.IsEnabled = true;
                BtnAboutCheckUpdates.SetResourceReference(ContentProperty, "Update_Btn_Check");
            }
        }
    }

    private void SupportBoosty_Click(object sender, RoutedEventArgs e) =>
        AppLinks.OpenExternalUrl(AppLinks.BoostyDonateUrl);

    private TranslatorProviderKind ParseSelectedPrimaryTranslator()
    {
        if (ComboPrimaryTranslator.SelectedItem is ComboBoxItem item &&
            item.Tag is string tag &&
            Enum.TryParse<TranslatorProviderKind>(tag, out var parsed) &&
            parsed is TranslatorProviderKind.Google or TranslatorProviderKind.Offline)
        {
            return parsed;
        }
        return TranslatorProviderKind.Google;
    }

    private TranslatorProviderKind ParseSelectedFallbackTranslator(TranslatorProviderKind primary)
    {
        if (ComboFallbackTranslator.SelectedItem is ComboBoxItem item &&
            item.Tag is string tag &&
            Enum.TryParse<TranslatorProviderKind>(tag, out var parsed) &&
            parsed != primary)
        {
            return parsed;
        }
        return TranslatorProviderKind.None;
    }

    private void PopulateFallbackTranslatorCombo(TranslatorProviderKind primary, TranslatorProviderKind desiredFallback)
    {
        ComboFallbackTranslator.Items.Clear();

        if (primary == TranslatorProviderKind.Google)
        {
            ComboFallbackTranslator.Items.Add(new ComboBoxItem { Content = LocalizationService.Get("Settings_Trans_ProviderOffline"), Tag = nameof(TranslatorProviderKind.Offline) });
            ComboFallbackTranslator.Items.Add(new ComboBoxItem { Content = LocalizationService.Get("Settings_Trans_ProviderMyMemory"), Tag = nameof(TranslatorProviderKind.MyMemory) });
            ComboFallbackTranslator.Items.Add(new ComboBoxItem { Content = LocalizationService.Get("Settings_Trans_FallbackNone"), Tag = nameof(TranslatorProviderKind.None) });
        }
        else
        {
            ComboFallbackTranslator.Items.Add(new ComboBoxItem { Content = LocalizationService.Get("Settings_Trans_ProviderGoogle"), Tag = nameof(TranslatorProviderKind.Google) });
            ComboFallbackTranslator.Items.Add(new ComboBoxItem { Content = LocalizationService.Get("Settings_Trans_ProviderMyMemory"), Tag = nameof(TranslatorProviderKind.MyMemory) });
            ComboFallbackTranslator.Items.Add(new ComboBoxItem { Content = LocalizationService.Get("Settings_Trans_FallbackStrictOffline"), Tag = nameof(TranslatorProviderKind.None) });
        }

        var effective = desiredFallback;
        if (effective == primary)
        {
            effective = primary == TranslatorProviderKind.Offline
                ? TranslatorProviderKind.Google
                : (OfflineModelManager.Shared.GetInstalledModels().Count > 0
                    ? TranslatorProviderKind.Offline
                    : TranslatorProviderKind.MyMemory);
        }

        _working.FallbackTranslator = effective;
        SelectComboByTag(ComboFallbackTranslator, effective.ToString());
    }

    private void PrimaryTranslator_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressOfflineEvents || !IsLoaded)
            return;

        var primary = ParseSelectedPrimaryTranslator();
        _working.PrimaryTranslator = primary;

        _suppressOfflineEvents = true;
        PopulateFallbackTranslatorCombo(primary, _working.FallbackTranslator);
        _suppressOfflineEvents = false;
    }

    private void FallbackTranslator_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressOfflineEvents || !IsLoaded)
            return;

        _working.FallbackTranslator = ParseSelectedFallbackTranslator(_working.PrimaryTranslator);
    }

    private void RefreshOfflineModelsUi()
    {
        var installed = OfflineModelManager.Shared
            .GetInstalledModels()
            .ToDictionary(m => m.PairKey, StringComparer.OrdinalIgnoreCase);

        bool enRuReady = installed.ContainsKey("en-ru");
        bool ruEnReady = installed.ContainsKey("ru-en");
        bool basePackMissing = !enRuReady || !ruEnReady;
        bool baseDownloading = _isBasePackDownloading ||
                               _activeDownloads.ContainsKey("en-ru") ||
                               _activeDownloads.ContainsKey("ru-en");

        BasePackBanner.Visibility = basePackMissing ? Visibility.Visible : Visibility.Collapsed;
        BtnDownloadBasePack.IsEnabled = !baseDownloading;
        BtnDownloadBasePack.Content = baseDownloading
            ? LocalizationService.Get("Settings_Trans_Downloading")
            : LocalizationService.Get("Settings_Trans_DownloadBasePack");

        var displayPairs = new List<string> { "en-ru", "ru-en" };
        foreach (string key in installed.Keys.Concat(_activeDownloads.Keys))
        {
            if (!displayPairs.Contains(key, StringComparer.OrdinalIgnoreCase))
                displayPairs.Add(key);
        }

        PanelOfflineModels.Children.Clear();
        _modelRowVisuals.Clear();

        foreach (string pairKey in displayPairs)
        {
            installed.TryGetValue(pairKey, out var installedInfo);
            _activeDownloads.TryGetValue(pairKey, out var activeDownload);
            PanelOfflineModels.Children.Add(BuildOfflineModelRow(pairKey, installedInfo, activeDownload));
        }

        PopulateExtraOfflinePairsCombo(installed, displayPairs);
    }

    private UIElement BuildOfflineModelRow(
        string pairKey,
        InstalledOfflineModel? installedInfo,
        ActiveModelDownload? activeDownload)
    {
        var card = new Border
        {
            Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x1B, 0x1B, 0x22)),
            BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(9, 7, 9, 7),
            Margin = new Thickness(0, 0, 0, 5)
        };

        var root = new StackPanel();
        var topGrid = new Grid();
        topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var infoStack = new StackPanel
        {
            VerticalAlignment = System.Windows.VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0)
        };

        string title = OfflineModelCatalog.GetDisplayName(pairKey);
        infoStack.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 12,
            FontWeight = FontWeights.Medium,
            Foreground = System.Windows.Media.Brushes.White
        });

        string statusText;
        System.Windows.Media.Brush statusBrush;
        if (activeDownload is not null)
        {
            statusText = activeDownload.StatusText;
            statusBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x4F, 0xB6, 0xFF));
        }
        else if (installedInfo is not null)
        {
            double sizeMb = installedInfo.TotalBytesOnDisk / (1024.0 * 1024.0);
            statusText = LocalizationService.Format("Settings_Trans_InstalledSize", sizeMb);
            statusBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x52, 0xD6, 0x7A));
        }
        else
        {
            var meta = OfflineModelCatalog.FindInfo(pairKey);
            statusText = meta is not null
                ? LocalizationService.Format("Settings_Trans_NotInstalledSize", meta.EstimatedSizeMb)
                : LocalizationService.Get("Settings_Trans_NotInstalled");
            statusBrush = new SolidColorBrush(System.Windows.Media.Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF));
        }

        var statusTb = new TextBlock
        {
            Text = statusText,
            FontSize = 11,
            Foreground = statusBrush,
            Margin = new Thickness(0, 1, 0, 0)
        };
        infoStack.Children.Add(statusTb);
        Grid.SetColumn(infoStack, 0);
        topGrid.Children.Add(infoStack);

        var actionBtn = new System.Windows.Controls.Button
        {
            Style = (Style)FindResource("HotkeyBtn"),
            MinWidth = 86,
            Height = 26,
            FontSize = 11.5
        };

        if (activeDownload is not null)
        {
            actionBtn.Content = LocalizationService.Get("Settings_Trans_BtnCancel");
            actionBtn.Click += (_, _) => CancelOfflineDownload(pairKey);
        }
        else if (installedInfo is not null)
        {
            actionBtn.Content = LocalizationService.Get("Settings_Trans_BtnDelete");
            actionBtn.Click += (_, _) => DeleteOfflineModel(pairKey);
        }
        else
        {
            actionBtn.Content = LocalizationService.Get("Settings_Trans_BtnDownload");
            actionBtn.Click += (_, _) => _ = DownloadOfflinePairAsync(pairKey);
        }

        Grid.SetColumn(actionBtn, 1);
        topGrid.Children.Add(actionBtn);
        root.Children.Add(topGrid);

        var progressBar = new System.Windows.Controls.ProgressBar
        {
            Minimum = 0,
            Maximum = 1,
            Height = 4,
            Margin = new Thickness(0, 6, 0, 0),
            Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF)),
            Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x00, 0x99, 0xFF)),
            BorderThickness = new Thickness(0),
            Visibility = activeDownload is not null ? Visibility.Visible : Visibility.Collapsed,
            Value = activeDownload?.Fraction ?? 0
        };
        root.Children.Add(progressBar);

        _modelRowVisuals[pairKey] = new OfflineModelRowVisuals
        {
            StatusText = statusTb,
            ProgressBar = progressBar
        };

        card.Child = root;
        return card;
    }

    private void PopulateExtraOfflinePairsCombo(
        Dictionary<string, InstalledOfflineModel> installed,
        List<string> alreadyShown)
    {
        string? prevTag = (ComboExtraOfflinePair.SelectedItem as ComboBoxItem)?.Tag as string;
        ComboExtraOfflinePair.Items.Clear();

        foreach (var pair in OfflineModelCatalog.ExtraPairs)
        {
            if (installed.ContainsKey(pair.PairKey) ||
                alreadyShown.Contains(pair.PairKey, StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }

            ComboExtraOfflinePair.Items.Add(new ComboBoxItem
            {
                Content = LocalizationService.Format(
                    "Settings_Trans_ExtraPairOption",
                    OfflineModelCatalog.GetDisplayName(pair.PairKey),
                    pair.EstimatedSizeMb),
                Tag = pair.PairKey
            });
        }

        if (ComboExtraOfflinePair.Items.Count > 0)
        {
            ComboExtraOfflinePair.IsEnabled = true;
            BtnDownloadExtraPair.IsEnabled = true;
            SelectComboByTag(ComboExtraOfflinePair, prevTag);
        }
        else
        {
            ComboExtraOfflinePair.Items.Add(new ComboBoxItem { Content = LocalizationService.Get("Settings_Trans_AllExtraAdded"), Tag = "" });
            ComboExtraOfflinePair.SelectedIndex = 0;
            ComboExtraOfflinePair.IsEnabled = false;
            BtnDownloadExtraPair.IsEnabled = false;
        }
    }

    private async void DownloadBasePack_Click(object sender, RoutedEventArgs e)
    {
        if (_isBasePackDownloading)
            return;

        _isBasePackDownloading = true;
        RefreshOfflineModelsUi();
        SetOfflineStatus(LocalizationService.Get("Settings_Trans_StatusDownloadingBase"), isError: false);

        try
        {
            if (!OfflineModelManager.Shared.IsModelInstalled("en-ru") && !_activeDownloads.ContainsKey("en-ru"))
            {
                bool ok = await DownloadOfflinePairAsync("en-ru", suppressAutoRefreshStatus: true);
                if (!ok || _isClosed) return;
            }

            if (!OfflineModelManager.Shared.IsModelInstalled("ru-en") && !_activeDownloads.ContainsKey("ru-en"))
            {
                await DownloadOfflinePairAsync("ru-en", suppressAutoRefreshStatus: false);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("Unexpected error while downloading offline base pack.", ex);
            if (!_isClosed)
                SetOfflineStatus(ex.Message, isError: true);
        }
        finally
        {
            _isBasePackDownloading = false;
            if (!_isClosed)
                RefreshOfflineModelsUi();
        }
    }

    private void DownloadExtraPair_Click(object sender, RoutedEventArgs e)
    {
        if (ComboExtraOfflinePair.SelectedItem is ComboBoxItem item &&
            item.Tag is string pairKey &&
            !string.IsNullOrWhiteSpace(pairKey))
        {
            _ = DownloadOfflinePairAsync(pairKey);
        }
    }

    private async Task<bool> DownloadOfflinePairAsync(string pairKey, bool suppressAutoRefreshStatus = false)
    {
        if (_activeDownloads.ContainsKey(pairKey))
            return false;

        var active = new ActiveModelDownload();
        _activeDownloads[pairKey] = active;
        RefreshOfflineModelsUi();

        var progress = new Progress<OfflineDownloadProgress>(p =>
        {
            if (_isClosed) return;

            string text = p.TotalBytes is { } total && total > 0
                ? LocalizationService.Format("Settings_Trans_ProgressWithTotal", p.StageText, p.Fraction * 100, p.DownloadedBytes / (1024.0 * 1024.0), total / (1024.0 * 1024.0))
                : LocalizationService.Format("Settings_Trans_ProgressNoTotal", p.StageText, p.DownloadedBytes / (1024.0 * 1024.0));

            active.Fraction = p.Fraction;
            active.StatusText = text;

            if (_modelRowVisuals.TryGetValue(pairKey, out var visuals))
            {
                visuals.StatusText.Text = text;
                visuals.ProgressBar.Value = Math.Clamp(p.Fraction, 0, 1);
            }
        });

        try
        {
            await OfflineModelManager.Shared.DownloadModelAsync(pairKey, progress, active.Cts.Token);
            FallbackTranslatorProvider.ClearSharedCache();

            if (_isClosed)
                return true;

            bool autoEnabled = false;
            if (_working.PrimaryTranslator == TranslatorProviderKind.Google &&
                _working.FallbackTranslator != TranslatorProviderKind.Offline)
            {
                _working.FallbackTranslator = TranslatorProviderKind.Offline;
                _suppressOfflineEvents = true;
                PopulateFallbackTranslatorCombo(TranslatorProviderKind.Google, TranslatorProviderKind.Offline);
                _suppressOfflineEvents = false;
                autoEnabled = _onOfflineAutoEnabled?.Invoke() == true;
            }

            if (!suppressAutoRefreshStatus || autoEnabled)
            {
                string pairLabel = OfflineModelCatalog.FormatPairShort(pairKey);
                string msg = autoEnabled
                    ? LocalizationService.Format("Settings_Trans_StatusInstalledAutoFallback", pairLabel)
                    : LocalizationService.Format("Settings_Trans_StatusInstalled", pairLabel);
                SetOfflineStatus(msg, isError: false);
            }

            return true;
        }
        catch (OperationCanceledException)
        {
            if (!_isClosed)
                SetOfflineStatus(LocalizationService.Format("Settings_Trans_StatusCancelled", OfflineModelCatalog.FormatPairShort(pairKey)), isError: false);
            return false;
        }
        catch (Exception ex)
        {
            AppLogger.Error($"Failed to download offline model '{pairKey}'.", ex);
            if (!_isClosed)
                SetOfflineStatus(LocalizationService.Format("Settings_Trans_StatusDownloadFailed", OfflineModelCatalog.FormatPairShort(pairKey), ex.Message), isError: true);
            return false;
        }
        finally
        {
            if (_activeDownloads.Remove(pairKey, out var removed))
            {
                removed.Cts.Dispose();
            }
            if (!_isClosed)
                RefreshOfflineModelsUi();
        }
    }

    private void CancelOfflineDownload(string pairKey)
    {
        if (_activeDownloads.TryGetValue(pairKey, out var active))
        {
            active.Cts.Cancel();
        }
    }

    private void DeleteOfflineModel(string pairKey)
    {
        try
        {
            OfflineModelManager.Shared.DeleteModel(pairKey);
            FallbackTranslatorProvider.ClearSharedCache();
            RefreshOfflineModelsUi();
            SetOfflineStatus(LocalizationService.Format("Settings_Trans_StatusDeleted", OfflineModelCatalog.FormatPairShort(pairKey)), isError: false);
        }
        catch (Exception ex)
        {
            SetOfflineStatus(LocalizationService.Format("Settings_Trans_StatusDeleteFailed", ex.Message), isError: true);
        }
    }

    private void SetOfflineStatus(string message, bool isError)
    {
        TxtOfflineStatus.Text = message;
        TxtOfflineStatus.Foreground = isError
            ? new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xFF, 0x69, 0x61))
            : new SolidColorBrush(System.Windows.Media.Color.FromArgb(0xAA, 0xFF, 0xFF, 0xFF));
    }

    private void Window_Closed(object? sender, EventArgs e)
    {
        _isClosed = true;
        if (!_saved && LocalizationService.CurrentSetting != _originalLanguage)
        {
            LocalizationService.ApplyLanguage(_originalLanguage);
        }
        foreach (var active in _activeDownloads.Values.ToArray())
        {
            try
            {
                active.Cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Already disposed by DownloadOfflinePairAsync finally block.
            }
        }
    }
}

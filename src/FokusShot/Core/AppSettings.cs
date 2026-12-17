using System.Text.Json.Serialization;
using System.Windows.Input;
using FokusShot.Annotations;
using FokusShot.Annotations.Stamps;

namespace FokusShot.Core;

public enum BlurStyle
{
    Pixelate,
    SoftBlur
}

public enum TranslationDisplayMode
{
    SimpleCard,   // «Текстовое окно»
    LensOverlay   // «Поверх картинки»
}

public enum TranslatorProviderKind
{
    None,
    Google,
    Offline,
    MyMemory
}

public enum AppLanguage
{
    System,
    Russian,
    English
}

public sealed class HotkeyBinding
{
    public uint Modifiers { get; set; }
    public uint VirtualKey { get; set; }

    public HotkeyBinding()
    {
    }

    public HotkeyBinding(uint modifiers, uint virtualKey)
    {
        Modifiers = modifiers;
        VirtualKey = virtualKey;
    }

    public bool EqualsBinding(HotkeyBinding other) =>
        Modifiers == other.Modifiers && VirtualKey == other.VirtualKey;

    public bool MatchesKeyEvent(Key key, ModifierKeys mods, out bool reverseWithShift)
    {
        reverseWithShift = false;
        uint vk = (uint)KeyInterop.VirtualKeyFromKey(key);
        if (vk != VirtualKey) return false;

        bool ctrlPressed = (mods & ModifierKeys.Control) != 0;
        bool altPressed = (mods & ModifierKeys.Alt) != 0;
        bool shiftPressed = (mods & ModifierKeys.Shift) != 0;

        bool needCtrl = (Modifiers & NativeMethods.MOD_CONTROL) != 0;
        bool needAlt = (Modifiers & NativeMethods.MOD_ALT) != 0;
        bool needShift = (Modifiers & NativeMethods.MOD_SHIFT) != 0;

        if (ctrlPressed != needCtrl || altPressed != needAlt)
            return false;

        if (needShift)
            return shiftPressed;

        reverseWithShift = shiftPressed;
        return true;
    }

    public string FormatDisplay() => FormatKeyDisplay(Modifiers, VirtualKey);

    public static string FormatKeyDisplay(uint modifiers, uint virtualKey)
    {
        var parts = new List<string>();
        if ((modifiers & NativeMethods.MOD_CONTROL) != 0) parts.Add("Ctrl");
        if ((modifiers & NativeMethods.MOD_ALT) != 0) parts.Add("Alt");
        if ((modifiers & NativeMethods.MOD_SHIFT) != 0) parts.Add("Shift");
        if ((modifiers & NativeMethods.MOD_WIN) != 0) parts.Add("Win");

        parts.Add(VirtualKeyToName(virtualKey));
        return string.Join("+", parts);
    }

    public static string VirtualKeyToName(uint vk)
    {
        return vk switch
        {
            0x2C => "PrtSc",
            0x70 => "F1",
            0x71 => "F2",
            0x72 => "F3",
            0x73 => "F4",
            0x74 => "F5",
            0x75 => "F6",
            0x76 => "F7",
            0x77 => "F8",
            0x78 => "F9",
            0x79 => "F10",
            0x7A => "F11",
            0x7B => "F12",
            0x20 => "Space",
            0x1B => "Esc",
            0x0D => "Enter",
            0x09 => "Tab",
            0x2D => "Insert",
            0x2E => "Delete",
            0x24 => "Home",
            0x23 => "End",
            0x21 => "PgUp",
            0x22 => "PgDn",
            >= 0x30 and <= 0x39 => ((char)vk).ToString(),
            >= 0x41 and <= 0x5A => ((char)vk).ToString(),
            _ => $"VK_0x{vk:X2}"
        };
    }
}

public sealed class AppSettings
{
    public static readonly StampCategory[] DefaultStampCategoryOrder =
    {
        StampCategory.Statuses,
        StampCategory.Shapes,
        StampCategory.Arrows,
        StampCategory.ZraKip
    };

    public HotkeyBinding CaptureHotkey { get; set; } = new(NativeMethods.MOD_NONE, 0x2C); // PrtSc
    public HotkeyBinding LiveDrawHotkey { get; set; } = new(NativeMethods.MOD_CONTROL, 0x2C); // Ctrl+PrtSc
    public HotkeyBinding ClickThroughHotkey { get; set; } = new(NativeMethods.MOD_NONE, 0x71); // F2
    public HotkeyBinding RotateHotkey { get; set; } = new(NativeMethods.MOD_NONE, 0x20); // Space
    public HotkeyBinding TranslateHotkey { get; set; } = new(NativeMethods.MOD_ALT, 0x2C); // Alt+PrtSc

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public AnnotationTool LiveDrawDefaultTool { get; set; } = AnnotationTool.LaserPointer;

    public bool LiveDrawRememberLastTool { get; set; }

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public AnnotationTool LastLiveDrawTool { get; set; } = AnnotationTool.LaserPointer;

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public BlurStyle BlurStyle { get; set; } = BlurStyle.Pixelate;

    public int BlurStrength { get; set; } = 12;

    public bool RememberLastStyle { get; set; } = true;
    public string LastColorHex { get; set; } = "#FFFF3B30";
    public string LastLaserColorHex { get; set; } = "#FFFF2020";
    public double LastThickness { get; set; } = 3.0;
    public double LastFontSize { get; set; } = 18.0;

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public AnnotationTool LastCaptureTool { get; set; } = AnnotationTool.Arrow;

    public bool AutostartInitialized { get; set; }
    public bool SuppressSnippingToolPrompt { get; set; }
    public bool AutoCheckUpdates { get; set; } = true;
    public DateTime? LastUpdateCheckUtc { get; set; }
    public string? SkippedUpdateVersion { get; set; }

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public AppLanguage UiLanguage { get; set; } = AppLanguage.System;

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public TranslationDisplayMode TranslationDisplayMode { get; set; } = TranslationDisplayMode.LensOverlay;

    public string TranslateTargetLanguage { get; set; } = "ru";
    public string OcrLanguageTag { get; set; } = "auto";

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public TranslatorProviderKind PrimaryTranslator { get; set; } = TranslatorProviderKind.Google;

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public TranslatorProviderKind FallbackTranslator { get; set; } = TranslatorProviderKind.MyMemory;

    public string LastStampId { get; set; } = "status_check";
    public bool StampUseBackdrop { get; set; }
    public List<string> RecentStampIds { get; set; } = new();
    public List<StampCategory> StampCategoryOrder { get; set; } = new(DefaultStampCategoryOrder);
    public List<string> RecentCustomColors { get; set; } = new();

    public void RecordRecentStamp(string stampId)
    {
        LastStampId = stampId;
        RecentStampIds.RemoveAll(id => string.Equals(id, stampId, StringComparison.OrdinalIgnoreCase));
        RecentStampIds.Insert(0, stampId);
        if (RecentStampIds.Count > 6)
            RecentStampIds.RemoveRange(6, RecentStampIds.Count - 6);
    }

    public void RecordRecentCustomColor(string hex)
    {
        if (!ColorSpaceHelper.TryParseHex(hex, out var parsed))
            return;

        string normalized = ColorSpaceHelper.FormatArgbHex(parsed);
        RecentCustomColors.RemoveAll(c => string.Equals(c, normalized, StringComparison.OrdinalIgnoreCase));
        RecentCustomColors.Insert(0, normalized);
        if (RecentCustomColors.Count > 8)
            RecentCustomColors.RemoveRange(8, RecentCustomColors.Count - 8);
    }

    public AppSettings Clone()
    {
        var copy = new AppSettings();
        copy.CopyFrom(this);
        return copy;
    }

    // All open windows keep this instance. Publish only after a successful save.
    internal void CopyFrom(AppSettings source)
    {
        CaptureHotkey = new HotkeyBinding(source.CaptureHotkey.Modifiers, source.CaptureHotkey.VirtualKey);
        LiveDrawHotkey = new HotkeyBinding(source.LiveDrawHotkey.Modifiers, source.LiveDrawHotkey.VirtualKey);
        ClickThroughHotkey = new HotkeyBinding(source.ClickThroughHotkey.Modifiers, source.ClickThroughHotkey.VirtualKey);
        RotateHotkey = new HotkeyBinding(source.RotateHotkey.Modifiers, source.RotateHotkey.VirtualKey);
        TranslateHotkey = new HotkeyBinding(source.TranslateHotkey.Modifiers, source.TranslateHotkey.VirtualKey);
        LiveDrawDefaultTool = source.LiveDrawDefaultTool;
        LiveDrawRememberLastTool = source.LiveDrawRememberLastTool;
        LastLiveDrawTool = source.LastLiveDrawTool;
        BlurStyle = source.BlurStyle;
        BlurStrength = source.BlurStrength;
        RememberLastStyle = source.RememberLastStyle;
        LastColorHex = source.LastColorHex;
        LastLaserColorHex = source.LastLaserColorHex;
        LastThickness = source.LastThickness;
        LastFontSize = source.LastFontSize;
        LastCaptureTool = source.LastCaptureTool;
        AutostartInitialized = source.AutostartInitialized;
        SuppressSnippingToolPrompt = source.SuppressSnippingToolPrompt;
        AutoCheckUpdates = source.AutoCheckUpdates;
        LastUpdateCheckUtc = source.LastUpdateCheckUtc;
        SkippedUpdateVersion = source.SkippedUpdateVersion;
        UiLanguage = source.UiLanguage;
        TranslationDisplayMode = source.TranslationDisplayMode;
        TranslateTargetLanguage = source.TranslateTargetLanguage;
        OcrLanguageTag = source.OcrLanguageTag;
        PrimaryTranslator = source.PrimaryTranslator;
        FallbackTranslator = source.FallbackTranslator;
        LastStampId = source.LastStampId;
        StampUseBackdrop = source.StampUseBackdrop;
        RecentStampIds = new List<string>(source.RecentStampIds);
        StampCategoryOrder = new List<StampCategory>(source.StampCategoryOrder);
        RecentCustomColors = new List<string>(source.RecentCustomColors);
    }
}

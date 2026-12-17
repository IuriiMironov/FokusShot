using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using FokusShot.Annotations.Stamps;

namespace FokusShot.Core;

public sealed class SettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly string _settingsPath;

    public bool Exists => File.Exists(_settingsPath);

    public SettingsService(string? customPath = null)
    {
        if (!string.IsNullOrWhiteSpace(customPath))
        {
            _settingsPath = customPath;
        }
        else
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "FokusShot");
            _settingsPath = Path.Combine(dir, "settings.json");
        }
    }

    public AppSettings Load()
    {
        try
        {
            if (!File.Exists(_settingsPath))
                return new AppSettings();

            var json = File.ReadAllText(_settingsPath);
            var settings = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();
            MigrateLegacyTranslatorSettings(json, settings);
            return Normalize(settings);
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed to load settings, using defaults.", ex);
            return new AppSettings();
        }
    }

    public bool Save(AppSettings settings)
    {
        string? tempPath = null;
        try
        {
            string path = Path.GetFullPath(_settingsPath);
            string dir = Path.GetDirectoryName(path)!;
            Directory.CreateDirectory(dir);
            byte[] json = JsonSerializer.SerializeToUtf8Bytes(Normalize(settings), JsonOptions);
            tempPath = Path.Combine(dir, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
            using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(json);
                stream.Flush(flushToDisk: true);
            }
            File.Move(tempPath, path, overwrite: true);
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed to save settings.", ex);
            if (tempPath is not null)
            {
                try { File.Delete(tempPath); }
                catch (Exception cleanupError) { AppLogger.Error("Failed to remove temporary settings.", cleanupError); }
            }
            return false;
        }
    }

    internal string? SaveWithAutostart(AppSettings updated, bool previous, bool desired, Func<bool, bool> setEnabled)
    {
        if (previous != desired && !setEnabled(desired))
            return LocalizationService.Get("Settings_Err_Autostart");

        updated.AutostartInitialized = true;
        if (Save(updated)) return null;

        if (previous != desired && !setEnabled(previous))
            return LocalizationService.Get("Settings_Err_Rollback");
        return LocalizationService.Get("Settings_Err_Write");
    }

    private static void MigrateLegacyTranslatorSettings(string json, AppSettings settings)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return;

            var root = doc.RootElement;
            if (root.TryGetProperty(nameof(AppSettings.PrimaryTranslator), out _))
                return;

            string legacyMode = root.TryGetProperty("OfflineTranslatorMode", out var modeEl) &&
                                modeEl.ValueKind == JsonValueKind.String
                ? modeEl.GetString() ?? "Disabled"
                : "Disabled";

            bool legacyEnableFallback = !root.TryGetProperty("EnableFallbackTranslator", out var fbEl) ||
                                        fbEl.ValueKind != JsonValueKind.False;

            bool legacyOnlineFallback = !root.TryGetProperty("OfflineFallbackToOnlineIfModelMissing", out var ofEl) ||
                                        ofEl.ValueKind != JsonValueKind.False;

            if (string.Equals(legacyMode, "Primary", StringComparison.OrdinalIgnoreCase))
            {
                settings.PrimaryTranslator = TranslatorProviderKind.Offline;
                settings.FallbackTranslator = legacyOnlineFallback
                    ? TranslatorProviderKind.Google
                    : TranslatorProviderKind.None;
            }
            else if (string.Equals(legacyMode, "Fallback", StringComparison.OrdinalIgnoreCase))
            {
                settings.PrimaryTranslator = TranslatorProviderKind.Google;
                settings.FallbackTranslator = TranslatorProviderKind.Offline;
            }
            else
            {
                settings.PrimaryTranslator = TranslatorProviderKind.Google;
                settings.FallbackTranslator = legacyEnableFallback
                    ? TranslatorProviderKind.MyMemory
                    : TranslatorProviderKind.None;
            }
        }
        catch
        {
            // Ignore malformed legacy metadata; Normalize will sanitize defaults.
        }
    }

    private static AppSettings Normalize(AppSettings s)
    {
        s.CaptureHotkey ??= new HotkeyBinding(NativeMethods.MOD_NONE, 0x2C);
        s.LiveDrawHotkey ??= new HotkeyBinding(NativeMethods.MOD_CONTROL, 0x2C);
        s.ClickThroughHotkey ??= new HotkeyBinding(NativeMethods.MOD_NONE, 0x71);
        s.RotateHotkey ??= new HotkeyBinding(NativeMethods.MOD_NONE, 0x20);
        s.TranslateHotkey ??= new HotkeyBinding(NativeMethods.MOD_ALT, 0x2C);
        s.BlurStrength = Math.Clamp(s.BlurStrength, 4, 40);
        s.LastThickness = Math.Clamp(s.LastThickness, 1.0, 24.0);
        s.LastFontSize = Math.Clamp(s.LastFontSize, 10.0, 72.0);
        if (string.IsNullOrWhiteSpace(s.LastColorHex)) s.LastColorHex = "#FFFF3B30";
        if (string.IsNullOrWhiteSpace(s.LastLaserColorHex)) s.LastLaserColorHex = "#FFFF2020";
        if (string.IsNullOrWhiteSpace(s.TranslateTargetLanguage)) s.TranslateTargetLanguage = "ru";
        if (string.IsNullOrWhiteSpace(s.OcrLanguageTag)) s.OcrLanguageTag = "auto";
        if (s.PrimaryTranslator is not (TranslatorProviderKind.Google or TranslatorProviderKind.Offline))
            s.PrimaryTranslator = TranslatorProviderKind.Google;
        if (!Enum.IsDefined(s.FallbackTranslator) || s.FallbackTranslator == s.PrimaryTranslator)
            s.FallbackTranslator = TranslatorProviderKind.None;
        if (!Enum.IsDefined(s.UiLanguage))
            s.UiLanguage = AppLanguage.System;
        if (string.IsNullOrWhiteSpace(s.LastStampId)) s.LastStampId = "status_check";
        s.RecentStampIds ??= new List<string>();
        if (s.RecentStampIds.Count > 6)
            s.RecentStampIds = s.RecentStampIds.Take(6).ToList();
        s.RecentCustomColors ??= new List<string>();
        if (s.RecentCustomColors.Count > 8)
            s.RecentCustomColors = s.RecentCustomColors.Take(8).ToList();
        s.StampCategoryOrder = NormalizeStampCategoryOrder(s.StampCategoryOrder);
        return s;
    }

    public static List<StampCategory> NormalizeStampCategoryOrder(IEnumerable<StampCategory>? input)
    {
        var allowed = AppSettings.DefaultStampCategoryOrder;
        var result = new List<StampCategory>(allowed.Length);
        if (input is not null)
        {
            foreach (var cat in input)
            {
                if (Array.IndexOf(allowed, cat) >= 0 && !result.Contains(cat))
                    result.Add(cat);
            }
        }
        foreach (var cat in allowed)
        {
            if (!result.Contains(cat))
                result.Add(cat);
        }
        return result;
    }
}

using System.Diagnostics;
using Microsoft.Win32;

namespace FokusShot.Core;

public static class SnippingToolService
{
    private const string KeyboardKeyPath = @"Control Panel\Keyboard";
    private const string SnippingValueName = "PrintScreenKeyForSnippingEnabled";
    private const uint VkSnapshot = 0x2C;

    public static bool UsesPrintScreenKey(AppSettings settings) =>
        settings.CaptureHotkey.VirtualKey == VkSnapshot ||
        settings.LiveDrawHotkey.VirtualKey == VkSnapshot ||
        settings.TranslateHotkey.VirtualKey == VkSnapshot;

    public static bool IsPrintScreenSnippingEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(KeyboardKeyPath, writable: false);
            var raw = key?.GetValue(SnippingValueName);
            if (raw is int intVal)
                return intVal == 1;
            if (raw is long longVal)
                return longVal == 1;
            return false;
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed to read PrintScreenKeyForSnippingEnabled.", ex);
            return false;
        }
    }

    public static bool DisablePrintScreenSnipping()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(KeyboardKeyPath, writable: true)
                            ?? Registry.CurrentUser.CreateSubKey(KeyboardKeyPath, writable: true);
            if (key is null)
                return false;

            key.SetValue(SnippingValueName, 0, RegistryValueKind.DWord);
            NativeMethods.SendMessageTimeout(
                NativeMethods.HWND_BROADCAST,
                NativeMethods.WM_SETTINGCHANGE,
                UIntPtr.Zero,
                "Keyboard",
                NativeMethods.SMTO_ABORTIFHUNG,
                1000,
                out _);

            AppLogger.Info("Disabled system PrintScreenKeyForSnippingEnabled via registry.");
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed to disable PrintScreenKeyForSnippingEnabled.", ex);
            return false;
        }
    }

    public static void OpenKeyboardAccessibilitySettings()
    {
        try
        {
            Process.Start(new ProcessStartInfo("ms-settings:easeofaccess-keyboard")
            {
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed to open Windows keyboard accessibility settings.", ex);
        }
    }
}

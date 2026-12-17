using System.Runtime.InteropServices;
using System.Windows.Media.Imaging;

namespace FokusShot.Core;

/// <summary>
/// Provides resilient Windows clipboard operations with short retries on transient lock errors.
/// </summary>
public static class ClipboardHelper
{
    public static bool TrySetText(string text, int maxAttempts = 5, int delayMs = 25) =>
        TryExecute(() => System.Windows.Clipboard.SetText(text ?? string.Empty), "text", maxAttempts, delayMs);

    public static bool TrySetImage(BitmapSource image, int maxAttempts = 5, int delayMs = 25) =>
        TryExecute(() => System.Windows.Clipboard.SetImage(image), "image", maxAttempts, delayMs);

    private static bool TryExecute(Action action, string kind, int maxAttempts, int delayMs)
    {
        int attempts = Math.Max(1, maxAttempts);
        int sleepMs = Math.Max(0, delayMs);

        for (int i = 0; i < attempts; i++)
        {
            try
            {
                action();
                return true;
            }
            catch (ExternalException ex) when (i < attempts - 1)
            {
                AppLogger.Warn($"Clipboard {kind} copy attempt {i + 1}/{attempts} failed (0x{ex.HResult:X8}), retrying.");
                if (sleepMs > 0)
                    Thread.Sleep(sleepMs);
            }
            catch (Exception ex)
            {
                AppLogger.Error($"Failed to copy {kind} to clipboard.", ex);
                return false;
            }
        }

        return false;
    }
}

using System.IO;
using Microsoft.Win32;

namespace FokusShot.Core;

public static class AutostartService
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string AppValueName = "FokusShot";

    public static bool IsEnabled() => TryGetEnabled(out bool enabled) && enabled;

    internal static bool TryGetEnabled(out bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            var value = key?.GetValue(AppValueName) as string;
            enabled = IsRegisteredForExecutable(value, Environment.ProcessPath);
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed to read autostart registry key.", ex);
            enabled = false;
            return false;
        }
    }

    internal static string? ExtractExecutablePath(string? registryCommand)
    {
        if (string.IsNullOrWhiteSpace(registryCommand))
            return null;

        string trimmed = registryCommand.Trim();
        if (trimmed[0] == '"')
        {
            int closingQuote = trimmed.IndexOf('"', 1);
            if (closingQuote <= 1)
                return null;

            string quoted = trimmed.Substring(1, closingQuote - 1).Trim();
            return string.IsNullOrWhiteSpace(quoted) ? null : quoted;
        }

        int searchStart = 0;
        while (searchStart < trimmed.Length)
        {
            int exeIndex = trimmed.IndexOf(".exe", searchStart, StringComparison.OrdinalIgnoreCase);
            if (exeIndex < 0)
                break;

            int afterExe = exeIndex + 4;
            if (afterExe == trimmed.Length || char.IsWhiteSpace(trimmed[afterExe]))
                return trimmed[..afterExe];

            searchStart = afterExe;
        }

        return trimmed;
    }

    internal static bool IsRegisteredForExecutable(string? registryValue, string? currentExePath)
    {
        if (string.IsNullOrWhiteSpace(registryValue) || string.IsNullOrWhiteSpace(currentExePath))
            return false;

        string? candidatePath = ExtractExecutablePath(registryValue);
        if (string.IsNullOrWhiteSpace(candidatePath))
            return false;

        try
        {
            string normalizedCandidate = Path.GetFullPath(candidatePath);
            string normalizedCurrent = Path.GetFullPath(currentExePath);
            return string.Equals(normalizedCandidate, normalizedCurrent, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    internal static bool ShouldMigrateStaleExecutable(
        string? registryValue,
        string? currentExePath,
        Func<string, bool>? fileExists = null)
    {
        if (string.IsNullOrWhiteSpace(registryValue) || string.IsNullOrWhiteSpace(currentExePath))
            return false;

        string? registeredPath = ExtractExecutablePath(registryValue);
        if (string.IsNullOrWhiteSpace(registeredPath))
            return false;

        try
        {
            string normalizedRegistered = Path.GetFullPath(registeredPath);
            string normalizedCurrent = Path.GetFullPath(currentExePath);
            if (string.Equals(normalizedRegistered, normalizedCurrent, StringComparison.OrdinalIgnoreCase))
                return false;

            if (!string.Equals(Path.GetFileName(normalizedRegistered), "FokusShot.exe", StringComparison.OrdinalIgnoreCase))
                return false;

            fileExists ??= File.Exists;
            return !fileExists(normalizedRegistered);
        }
        catch
        {
            return false;
        }
    }

    public static void MigrateStalePathIfMissing()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            var value = key?.GetValue(AppValueName) as string;
            var currentExe = Environment.ProcessPath;
            if (!ShouldMigrateStaleExecutable(value, currentExe))
                return;

            key!.SetValue(AppValueName, $"\"{currentExe}\"", RegistryValueKind.String);
            AppLogger.Info($"Migrated stale autostart path to \"{currentExe}\".");
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed to migrate stale autostart path.", ex);
        }
    }

    public static bool SetEnabled(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true)
                            ?? Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
            if (key is null)
                return false;

            if (enabled)
            {
                var exePath = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(exePath))
                    return false;

                key.SetValue(AppValueName, $"\"{exePath}\"", RegistryValueKind.String);
                AppLogger.Info($"Autostart enabled: \"{exePath}\"");
            }
            else
            {
                if (key.GetValue(AppValueName) is not null)
                    key.DeleteValue(AppValueName, throwOnMissingValue: false);
                AppLogger.Info("Autostart disabled.");
            }

            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Error($"Failed to set autostart={enabled}.", ex);
            return false;
        }
    }
}

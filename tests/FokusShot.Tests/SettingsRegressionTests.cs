using System.IO;
using System.Text.Json.Nodes;
using System.Windows.Input;
using FokusShot.Core;
using FokusShot.Settings;
using Xunit;

namespace FokusShot.Tests;

public class SettingsRegressionTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("FokusShot-settings-");
    private string FileName => Path.Combine(_dir.FullName, "settings.json");

    public void Dispose() => _dir.Delete(recursive: true);

    [Fact]
    public void ExistingSettings_RoundTripPreservesValuesAndDoesNotModifyOriginal()
    {
        // Optional path for a one-off compatibility check against an existing installation.
        string? source = Environment.GetEnvironmentVariable("FOKUSSHOT_TEST_SETTINGS");
        string json = string.IsNullOrEmpty(source) ? """
            {
              "CaptureHotkey": { "Modifiers": 0, "VirtualKey": 44 },
              "RotateHotkey": { "Modifiers": 0, "VirtualKey": 32 },
              "PrimaryTranslator": "Offline",
              "FallbackTranslator": "None",
              "LastCaptureTool": "Rectangle",
              "BlurStyle": "SoftBlur",
              "LastColorHex": "#FF102030",
              "LastThickness": 7,
              "RememberLastStyle": false,
              "RecentCustomColors": ["#FFABCDEF"],
              "TranslateTargetLanguage": "ja",
              "UiLanguage": "Russian"
            }
            """ : File.ReadAllText(source);
        File.WriteAllText(FileName, json);
        var service = new SettingsService(FileName);
        var loaded = service.Load();
        Assert.True(service.Save(loaded.Clone()));
        var saved = JsonNode.Parse(File.ReadAllText(FileName))!.AsObject();
        foreach (var (key, value) in JsonNode.Parse(json)!.AsObject())
            Assert.True(JsonNode.DeepEquals(value, saved[key]), $"Changed setting {key}");
        if (!string.IsNullOrEmpty(source))
            Assert.Equal(json, File.ReadAllText(source));
    }

    [Fact]
    public void LockedSettings_KeepPreviousFileRemoveTempAndRollBackAutostart()
    {
        var service = new SettingsService(FileName);
        Assert.True(service.Save(new AppSettings { TranslateTargetLanguage = "en" }));
        var original = File.ReadAllBytes(FileName);
        using var fileLock = File.Open(FileName, FileMode.Open, FileAccess.Read, FileShare.Read);
        var calls = new List<bool>();
        string? error = service.SaveWithAutostart(new AppSettings(), false, true, enabled =>
        {
            calls.Add(enabled);
            return true;
        });
        Assert.NotNull(error);
        Assert.Equal(new[] { true, false }, calls);
        Assert.Equal(original, File.ReadAllBytes(FileName));
        Assert.Single(_dir.GetFiles());
    }

    [Fact]
    public void AutostartFailure_DoesNotPublishCandidate()
    {
        var service = new SettingsService(FileName);
        Assert.True(service.Save(new AppSettings { TranslateTargetLanguage = "ja" }));
        var error = service.SaveWithAutostart(new AppSettings(), true, false, _ => false);
        Assert.NotNull(error);
        Assert.Equal("ja", service.Load().TranslateTargetLanguage);
    }

    [Fact]
    public void AutostartUnchanged_NoRegistryWriteAndAtomicReplaceSucceeds()
    {
        var service = new SettingsService(FileName);
        Assert.True(service.Save(new AppSettings()));
        var updated = new AppSettings { TranslateTargetLanguage = "de" };
        Assert.Null(service.SaveWithAutostart(updated, true, true, _ => throw new InvalidOperationException()));
        Assert.Equal("de", service.Load().TranslateTargetLanguage);
        Assert.True(service.Load().AutostartInitialized);
        Assert.Single(_dir.GetFiles());
    }

    [Fact]
    public void Rotate_ConflictsWithAllGlobalsAndShiftReverse()
    {
        var settings = new AppSettings();
        Assert.False(SettingsWindow.HasRotateConflict(settings));
        foreach (var binding in new[] { settings.CaptureHotkey, settings.TranslateHotkey, settings.ClickThroughHotkey, settings.LiveDrawHotkey })
        {
            settings.RotateHotkey = binding;
            Assert.True(SettingsWindow.HasRotateConflict(settings));
        }
        settings.RotateHotkey = new HotkeyBinding(0, 0x20);
        settings.ClickThroughHotkey = new HotkeyBinding(NativeMethods.MOD_SHIFT, 0x20);
        Assert.True(SettingsWindow.HasRotateConflict(settings));
    }

    [Theory]
    [InlineData(Key.T, NativeMethods.MOD_CONTROL, true)]
    [InlineData(Key.S, NativeMethods.MOD_CONTROL | NativeMethods.MOD_SHIFT, true)]
    [InlineData(Key.Z, NativeMethods.MOD_CONTROL, true)]
    [InlineData(Key.C, NativeMethods.MOD_NONE, true)]
    [InlineData(Key.P, NativeMethods.MOD_SHIFT, true)]
    [InlineData(Key.Delete, NativeMethods.MOD_NONE, true)]
    [InlineData(Key.Back, NativeMethods.MOD_NONE, true)]
    [InlineData(Key.Enter, NativeMethods.MOD_NONE, true)]
    [InlineData(Key.F9, NativeMethods.MOD_NONE, false)]
    [InlineData(Key.Q, NativeMethods.MOD_CONTROL, false)]
    public void Rotate_ChecksEditorCommands(Key key, uint modifiers, bool conflict)
    {
        var settings = new AppSettings { RotateHotkey = new HotkeyBinding(modifiers, (uint)KeyInterop.VirtualKeyFromKey(key)) };
        Assert.Equal(conflict, SettingsWindow.HasRotateConflict(settings));
    }

    [Theory]
    [InlineData(null, @"C:\Apps\FokusShot.exe", false)]
    [InlineData("", @"C:\Apps\FokusShot.exe", false)]
    [InlineData("   ", @"C:\Apps\FokusShot.exe", false)]
    [InlineData(@"""C:\Apps\FokusShot.exe""", @"C:\Apps\FokusShot.exe", true)]
    [InlineData(@"""c:\apps\fokusshot.exe"" --minimized", @"C:\Apps\FokusShot.exe", true)]
    [InlineData(@"C:\Apps\FokusShot.exe", @"C:\Apps\FokusShot.exe", true)]
    [InlineData(@"C:\Apps\FokusShot.exe --tray", @"C:\Apps\FokusShot.exe", true)]
    [InlineData(@"""C:\OldFolder\FokusShot.exe""", @"C:\Apps\FokusShot.exe", false)]
    [InlineData(@"C:\Apps\OtherApp.exe", @"C:\Apps\FokusShot.exe", false)]
    public void AutostartService_IsRegisteredForExecutable_ValidatesPathFreshness(
        string? registryValue,
        string currentExePath,
        bool expected)
    {
        Assert.Equal(expected, AutostartService.IsRegisteredForExecutable(registryValue, currentExePath));
    }

    [Fact]
    public void AutostartService_ShouldMigrateStaleExecutable_OnlyWhenOldFokusShotExeMissing()
    {
        string existingOld = Path.Combine(_dir.FullName, "FokusShot.exe");
        File.WriteAllText(existingOld, "stub");

        Assert.False(AutostartService.ShouldMigrateStaleExecutable(
            $"\"{existingOld}\"",
            @"C:\Programs\FokusShot\FokusShot.exe"));

        Assert.True(AutostartService.ShouldMigrateStaleExecutable(
            @"""C:\DeletedFolder\FokusShot.exe""",
            @"C:\Programs\FokusShot\FokusShot.exe"));

        Assert.False(AutostartService.ShouldMigrateStaleExecutable(
            @"""C:\DeletedFolder\OtherApp.exe""",
            @"C:\Programs\FokusShot\FokusShot.exe"));

        Assert.False(AutostartService.ShouldMigrateStaleExecutable(
            @"""C:\Programs\FokusShot\FokusShot.exe""",
            @"C:\Programs\FokusShot\FokusShot.exe"));
    }

    [Fact]
    public void StartupSettings_EnablesAutostartOnlyOnFirstRun_AndPreservesExistingOrCorruptedSettings()
    {
        var previousLang = LocalizationService.CurrentSetting;
        try
        {
            // 1. Missing settings.json (first run): enables Windows autostart once and persists settings.
            var firstRunService = new SettingsService(FileName);
            Assert.False(firstRunService.Exists);
            var firstRunCalls = new List<bool>();
            var firstRunSettings = App.LoadAndInitializeStartupSettings(firstRunService, enabled =>
            {
                firstRunCalls.Add(enabled);
                return true;
            });
            Assert.Equal([true], firstRunCalls);
            Assert.True(firstRunSettings.AutostartInitialized);
            Assert.True(firstRunService.Exists);

            // 1b. Subsequent run with existing settings.json: does not force autostart again.
            var secondRunCalls = new List<bool>();
            var secondRunSettings = App.LoadAndInitializeStartupSettings(firstRunService, enabled =>
            {
                secondRunCalls.Add(enabled);
                return true;
            });
            Assert.Empty(secondRunCalls);
            Assert.True(secondRunSettings.AutostartInitialized);

            // 1c. First run when registry write fails: saves settings with AutostartInitialized=false.
            string failedAutostartPath = Path.Combine(_dir.FullName, "failed-autostart-settings.json");
            var failedService = new SettingsService(failedAutostartPath);
            var failedSettings = App.LoadAndInitializeStartupSettings(failedService, _ => false);
            Assert.False(failedSettings.AutostartInitialized);
            Assert.True(failedService.Exists);

            // 2. Corrupted settings.json: returns defaults without touching autostart or overwriting file on disk.
            string corruptedPath = Path.Combine(_dir.FullName, "corrupted-settings.json");
            const string corruptedContent = "{ invalid json !!!";
            File.WriteAllText(corruptedPath, corruptedContent);
            var corruptedService = new SettingsService(corruptedPath);
            var corruptedCalls = new List<bool>();
            var corruptedLoaded = App.LoadAndInitializeStartupSettings(corruptedService, enabled =>
            {
                corruptedCalls.Add(enabled);
                return true;
            });
            Assert.Empty(corruptedCalls);
            Assert.False(corruptedLoaded.AutostartInitialized);
            Assert.Equal(corruptedContent, File.ReadAllText(corruptedPath));

            // 3. Existing settings.json with AutostartInitialized=false: preserved untouched without forcing autostart.
            string existingPath = Path.Combine(_dir.FullName, "existing-settings.json");
            const string existingJson = """{ "AutostartInitialized": false, "TranslateTargetLanguage": "de" }""";
            File.WriteAllText(existingPath, existingJson);
            var existingService = new SettingsService(existingPath);
            var existingCalls = new List<bool>();
            var existingLoaded = App.LoadAndInitializeStartupSettings(existingService, enabled =>
            {
                existingCalls.Add(enabled);
                return true;
            });
            Assert.Empty(existingCalls);
            Assert.False(existingLoaded.AutostartInitialized);
            Assert.Equal("de", existingLoaded.TranslateTargetLanguage);
            Assert.Equal(existingJson, File.ReadAllText(existingPath));
        }
        finally
        {
            LocalizationService.ApplyLanguage(previousLang);
        }
    }
}

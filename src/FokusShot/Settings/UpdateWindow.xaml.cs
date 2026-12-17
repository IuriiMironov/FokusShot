using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Navigation;
using FokusShot.Core;

namespace FokusShot.Settings;

public partial class UpdateWindow : Window
{
    private readonly UpdateCheckResult _update;
    private readonly Action<string> _onSkipVersion;
    private readonly Action _onShutdownForUpdate;
    private CancellationTokenSource? _downloadCts;
    private bool _isDownloading;
    private string? _manualFilePath;

    public UpdateWindow(
        UpdateCheckResult update,
        Action<string> onSkipVersion,
        Action onShutdownForUpdate)
    {
        InitializeComponent();
        _update = update;
        _onSkipVersion = onSkipVersion;
        _onShutdownForUpdate = onShutdownForUpdate;

        TxtVersionFlow.Text = LocalizationService.Format(
            "Update_VersionFlow",
            _update.CurrentVersion,
            _update.LatestVersion);

        TxtInstallMode.Text = LocalizationService.Get(
            _update.InstallKind == AppInstallKind.Installed
                ? "Update_ModeInstalled"
                : "Update_ModePortable");

        TxtReleaseNotes.Text = string.IsNullOrWhiteSpace(_update.ReleaseNotes)
            ? LocalizationService.Get("Update_NoReleaseNotes")
            : _update.ReleaseNotes;

        if (Uri.TryCreate(_update.ReleaseUrl, UriKind.Absolute, out var uri))
            LinkReleasePage.NavigateUri = uri;

        if (!_update.CanAutoInstall)
        {
            BtnInstall.SetResourceReference(ContentProperty, "Update_Btn_DownloadPage");
        }
    }

    private void ReleaseLink_RequestNavigate(object sender, RequestNavigateEventArgs e)
    {
        AppLinks.OpenExternalUrl(e.Uri.AbsoluteUri);
        e.Handled = true;
    }

    private async void Install_Click(object sender, RoutedEventArgs e)
    {
        if (!_update.CanAutoInstall)
        {
            AppLinks.OpenExternalUrl(_update.ReleaseUrl);
            Close();
            return;
        }

        if (_isDownloading)
            return;

        _isDownloading = true;
        _manualFilePath = null;
        _downloadCts?.Dispose();
        _downloadCts = new CancellationTokenSource();

        TxtError.Visibility = Visibility.Collapsed;
        BtnOpenFolder.Visibility = Visibility.Collapsed;
        BtnSkip.Visibility = Visibility.Visible;
        PanelProgress.Visibility = Visibility.Visible;
        ProgressDownload.IsIndeterminate = false;
        ProgressDownload.Value = 0;
        TxtStatus.Text = LocalizationService.Get("Update_Stage_Downloading") + "…";

        BtnInstall.IsEnabled = false;
        BtnSkip.IsEnabled = false;
        BtnLaterOrCancel.SetResourceReference(ContentProperty, "Update_Btn_Cancel");

        var progress = new Progress<UpdateDownloadProgress>(p =>
        {
            string stage = LocalizationService.Get(p.StageKey);
            if (p.StageKey == "Update_Stage_Downloading")
            {
                if (p.TotalBytes is { } total && total > 0)
                {
                    ProgressDownload.IsIndeterminate = false;
                    ProgressDownload.Value = Math.Clamp(p.Fraction, 0, 1);
                    TxtStatus.Text = LocalizationService.Format(
                        "Update_ProgressWithTotal",
                        stage,
                        p.Fraction * 100.0,
                        p.DownloadedBytes / (1024.0 * 1024.0),
                        total / (1024.0 * 1024.0));
                }
                else
                {
                    ProgressDownload.IsIndeterminate = true;
                    TxtStatus.Text = LocalizationService.Format(
                        "Update_ProgressNoTotal",
                        stage,
                        p.DownloadedBytes / (1024.0 * 1024.0));
                }
            }
            else
            {
                ProgressDownload.IsIndeterminate = true;
                TxtStatus.Text = stage;
            }
        });

        try
        {
            var result = await UpdateService.DownloadAndApplyUpdateAsync(_update, progress, _downloadCts.Token);

            if (result.StartedInstaller)
            {
                _isDownloading = false;
                Close();
                _onShutdownForUpdate();
                return;
            }

            if (result.NeedsManualInstall)
            {
                _manualFilePath = result.DownloadedFilePath;
                PanelProgress.Visibility = Visibility.Collapsed;
                TxtError.Text = string.IsNullOrWhiteSpace(result.ErrorMessage)
                    ? LocalizationService.Get("Update_Status_ManualFolder")
                    : result.ErrorMessage;
                TxtError.Visibility = Visibility.Visible;

                if (!string.IsNullOrWhiteSpace(_manualFilePath) && File.Exists(_manualFilePath))
                {
                    BtnSkip.Visibility = Visibility.Collapsed;
                    BtnOpenFolder.Visibility = Visibility.Visible;
                }
                return;
            }

            PanelProgress.Visibility = Visibility.Collapsed;
            TxtError.Text = result.ErrorMessage ?? LocalizationService.Get("Update_Err_NoAsset");
            TxtError.Visibility = Visibility.Visible;
        }
        catch (OperationCanceledException)
        {
            if (IsLoaded)
            {
                PanelProgress.Visibility = Visibility.Collapsed;
                TxtError.Text = LocalizationService.Get("Update_Status_Cancelled");
                TxtError.Visibility = Visibility.Visible;
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("Unexpected error during update install.", ex);
            if (IsLoaded)
            {
                PanelProgress.Visibility = Visibility.Collapsed;
                TxtError.Text = ex.Message;
                TxtError.Visibility = Visibility.Visible;
            }
        }
        finally
        {
            _isDownloading = false;
            _downloadCts?.Dispose();
            _downloadCts = null;

            if (IsLoaded)
            {
                PanelProgress.Visibility = Visibility.Collapsed;
                BtnInstall.IsEnabled = true;
                BtnSkip.IsEnabled = true;
                BtnLaterOrCancel.SetResourceReference(ContentProperty, "Update_Btn_Later");
            }
        }
    }

    private void Skip_Click(object sender, RoutedEventArgs e)
    {
        if (_isDownloading)
            return;

        _onSkipVersion(_update.LatestVersion);
        Close();
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_manualFilePath) || !File.Exists(_manualFilePath))
            return;

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"/select,\"{_manualFilePath}\"",
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed to open update download folder.", ex);
        }
    }

    private void LaterOrCancel_Click(object sender, RoutedEventArgs e)
    {
        if (_isDownloading)
        {
            _downloadCts?.Cancel();
            return;
        }

        Close();
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_isDownloading)
        {
            _downloadCts?.Cancel();
        }
    }

    internal static async Task<(UpdateCheckResult? Result, string? Error)> ExecuteCheckAsync(
        Func<Task<(UpdateCheckResult? Result, string? Error)>>? customCheck)
    {
        if (customCheck is not null)
            return await customCheck();

        try
        {
            return (await UpdateService.CheckForUpdatesAsync(), null);
        }
        catch (Exception ex)
        {
            return (null, ex.Message);
        }
    }

    internal static void ApplyUpdateStatus(
        TextBlock label,
        UpdateCheckResult? cachedAvailable,
        (UpdateCheckResult? Result, string? Error)? checkOutcome)
    {
        if (checkOutcome is { } outcome)
        {
            if (!string.IsNullOrWhiteSpace(outcome.Error) || outcome.Result is null)
            {
                label.Text = LocalizationService.Format("Update_Status_CheckFailed", outcome.Error ?? "Unknown error");
                label.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xFF, 0x69, 0x61));
                return;
            }

            if (outcome.Result.IsUpdateAvailable)
            {
                label.Text = LocalizationService.Format("Update_Status_Available", outcome.Result.LatestVersion);
                label.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x4F, 0xB6, 0xFF));
                return;
            }

            label.Text = LocalizationService.Format("Update_Status_UpToDate", outcome.Result.CurrentVersion);
            label.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromArgb(0xB0, 0xFF, 0xFF, 0xFF));
            return;
        }

        if (cachedAvailable is { IsUpdateAvailable: true })
        {
            label.Text = LocalizationService.Format("Update_Status_Available", cachedAvailable.LatestVersion);
            label.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x4F, 0xB6, 0xFF));
            return;
        }

        label.Text = LocalizationService.Format("Update_Status_Idle", AppLinks.AppVersionNumber);
        label.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromArgb(0xB0, 0xFF, 0xFF, 0xFF));
    }
}

using System.Windows;
using System.Windows.Media;
using System.Windows.Navigation;
using FokusShot.Core;

namespace FokusShot.Settings;

public partial class AboutWindow : Window
{
    private readonly Action? _openSupportSettings;
    private readonly Func<Task<(UpdateCheckResult? Result, string? Error)>>? _checkForUpdates;
    private readonly Action<UpdateCheckResult>? _openUpdateWindow;
    private readonly Func<UpdateCheckResult?>? _getAvailableUpdate;
    private bool _isCheckingUpdates;

    public AboutWindow(
        Action? openSupportSettings = null,
        Func<Task<(UpdateCheckResult? Result, string? Error)>>? checkForUpdates = null,
        Action<UpdateCheckResult>? openUpdateWindow = null,
        Func<UpdateCheckResult?>? getAvailableUpdate = null)
    {
        InitializeComponent();
        TxtAppVersion.Text = AppLinks.AppVersionDisplay;
        _openSupportSettings = openSupportSettings;
        _checkForUpdates = checkForUpdates;
        _openUpdateWindow = openUpdateWindow;
        _getAvailableUpdate = getAvailableUpdate;
        UpdateWindow.ApplyUpdateStatus(TxtUpdateStatus, _getAvailableUpdate?.Invoke(), null);
    }

    private void MailLink_RequestNavigate(object sender, RequestNavigateEventArgs e)
    {
        AppLinks.OpenExternalUrl(e.Uri.AbsoluteUri);
        e.Handled = true;
    }

    private void CopyEmail_Click(object sender, RoutedEventArgs e)
    {
        if (ClipboardHelper.TrySetText(AppLinks.AuthorEmail))
            BtnCopyEmail.SetResourceReference(ContentProperty, "About_Copied");
    }

    private async void CheckUpdates_Click(object sender, RoutedEventArgs e)
    {
        if (_isCheckingUpdates)
            return;

        _isCheckingUpdates = true;
        BtnCheckUpdates.IsEnabled = false;
        BtnCheckUpdates.Content = LocalizationService.Get("Update_Btn_Checking");
        TxtUpdateStatus.Text = LocalizationService.Get("Update_Status_Checking");
        TxtUpdateStatus.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromArgb(0xB0, 0xFF, 0xFF, 0xFF));

        try
        {
            var outcome = await UpdateWindow.ExecuteCheckAsync(_checkForUpdates);

            if (!IsLoaded)
                return;

            UpdateWindow.ApplyUpdateStatus(TxtUpdateStatus, _getAvailableUpdate?.Invoke(), outcome);

            if (string.IsNullOrWhiteSpace(outcome.Error) &&
                outcome.Result is { IsUpdateAvailable: true } available)
            {
                _openUpdateWindow?.Invoke(available);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("Unexpected error while checking for updates in AboutWindow.", ex);
            if (IsLoaded)
            {
                UpdateWindow.ApplyUpdateStatus(TxtUpdateStatus, _getAvailableUpdate?.Invoke(), (null, ex.Message));
            }
        }
        finally
        {
            _isCheckingUpdates = false;
            if (IsLoaded)
            {
                BtnCheckUpdates.IsEnabled = true;
                BtnCheckUpdates.SetResourceReference(ContentProperty, "Update_Btn_Check");
            }
        }
    }

    private void SupportAuthor_Click(object sender, RoutedEventArgs e)
    {
        _openSupportSettings?.Invoke();
        Close();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}

using System.Windows;

namespace FokusShot.Settings;

public partial class SnippingPromptWindow : Window
{
    public bool ShouldDisable { get; private set; }
    public bool DontAskAgain => ChkDontAskAgain.IsChecked == true;

    public SnippingPromptWindow()
    {
        InitializeComponent();
    }

    private void Disable_Click(object sender, RoutedEventArgs e)
    {
        ShouldDisable = true;
        Close();
    }

    private void Keep_Click(object sender, RoutedEventArgs e)
    {
        ShouldDisable = false;
        Close();
    }
}

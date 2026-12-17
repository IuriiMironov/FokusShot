using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using FokusShot.Controls;
using FokusShot.Core;

namespace FokusShot.Overlays;

public partial class LiveDrawToolbarWindow : Window
{
    private readonly DispatcherTimer _toastTimer;
    private string? _stickyToastText;

    public FloatingToolbar FloatingToolbar => Toolbar;

    public event Action<System.Windows.Input.KeyEventArgs>? ToolbarKeyDown;
    public event Action? FocusReturnRequested;

    public LiveDrawToolbarWindow()
    {
        InitializeComponent();
        Toolbar.SetMode(ToolbarMode.LiveDraw);
        Toolbar.DragRequested += e =>
        {
            if (e.LeftButton == MouseButtonState.Pressed)
                DragMove();
            FocusReturnRequested?.Invoke();
        };
        Toolbar.PopupClosed += () => FocusReturnRequested?.Invoke();

        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.2) };
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer.Stop();
            if (!string.IsNullOrEmpty(_stickyToastText))
            {
                StatusText.Text = _stickyToastText;
                StatusPill.Visibility = Visibility.Visible;
            }
            else
            {
                StatusPill.Visibility = Visibility.Collapsed;
            }
        };

        Loaded += (_, _) => PositionAtTopCenter();
        Closed += (_, _) => _toastTimer.Stop();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
            ApplyNoActivateStyle(hwnd);
    }

    internal static long ApplyNoActivateStyle(IntPtr hwnd)
    {
        long style = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
        style |= NativeMethods.WS_EX_NOACTIVATE | NativeMethods.WS_EX_TOOLWINDOW;
        NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE, new IntPtr(style));
        return style;
    }

    private void Window_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        ToolbarKeyDown?.Invoke(e);
    }

    public void PositionAtTopCenter()
    {
        double screenW = SystemParameters.PrimaryScreenWidth;
        Toolbar.ApplyAdaptiveScale(Math.Max(320, screenW - 32));
        UpdateLayout();
        double w = ActualWidth > 0 ? ActualWidth : 640;
        Left = Math.Clamp((screenW - w) / 2.0, 8, Math.Max(8, screenW - w - 8));
        Top = 10;
    }

    public void ShowStatusToast(string text, bool sticky = false)
    {
        _toastTimer.Stop();
        if (sticky)
            _stickyToastText = text;
        StatusText.Text = text;
        StatusPill.Visibility = Visibility.Visible;
        if (!sticky)
        {
            _toastTimer.Start();
        }
    }

    public void HideStatusToast()
    {
        _toastTimer.Stop();
        _stickyToastText = null;
        StatusPill.Visibility = Visibility.Collapsed;
    }
}

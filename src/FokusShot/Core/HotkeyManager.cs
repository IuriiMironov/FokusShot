using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace FokusShot.Core;

public readonly record struct HotkeyRegistrationResult(bool Success, int ErrorCode, string? ErrorMessage)
{
    public bool IsConflict => ErrorCode == NativeMethods.ERROR_HOTKEY_ALREADY_REGISTERED;
}

public sealed class HotkeyManager : IDisposable
{
    public const int IdCapture = 1;
    public const int IdLiveDraw = 2;
    public const int IdClickThrough = 3;
    public const int IdTranslate = 4;

    private readonly HwndSource _source;
    private readonly HashSet<int> _registeredIds = new();
    private bool _disposed;

    public event Action<int>? HotkeyPressed;

    public HotkeyManager()
    {
        var parameters = new HwndSourceParameters("FokusShotHotkeySink")
        {
            Width = 0,
            Height = 0,
            PositionX = 0,
            PositionY = 0,
            WindowStyle = 0
        };
        _source = new HwndSource(parameters);
        _source.AddHook(WndProc);
    }

    public HotkeyRegistrationResult Register(int id, HotkeyBinding binding)
    {
        if (_disposed || _source.Handle == IntPtr.Zero)
        {
            string disposedMsg = LocalizationService.Format("Hotkey_RegisterFailed", binding.FormatDisplay(), 0);
            return new HotkeyRegistrationResult(false, 0, disposedMsg);
        }

        Unregister(id);

        uint mods = binding.Modifiers | NativeMethods.MOD_NOREPEAT;
        bool ok = NativeMethods.RegisterHotKey(_source.Handle, id, mods, binding.VirtualKey);
        if (ok)
        {
            _registeredIds.Add(id);
            AppLogger.Info($"Registered hotkey id={id}: {binding.FormatDisplay()}");
            return new HotkeyRegistrationResult(true, 0, null);
        }

        int err = Marshal.GetLastWin32Error();
        string msg = err == NativeMethods.ERROR_HOTKEY_ALREADY_REGISTERED
            ? LocalizationService.Format("Hotkey_AlreadyRegistered", binding.FormatDisplay(), err)
            : LocalizationService.Format("Hotkey_RegisterFailed", binding.FormatDisplay(), err);

        AppLogger.Warn($"Failed to register hotkey id={id} ({binding.FormatDisplay()}): err={err}");
        return new HotkeyRegistrationResult(false, err, msg);
    }

    public void Unregister(int id)
    {
        if (_registeredIds.Remove(id))
        {
            NativeMethods.UnregisterHotKey(_source.Handle, id);
        }
    }

    public void UnregisterAll()
    {
        foreach (var id in _registeredIds.ToArray())
        {
            NativeMethods.UnregisterHotKey(_source.Handle, id);
        }
        _registeredIds.Clear();
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_HOTKEY)
        {
            int id = unchecked((int)wParam.ToInt64());
            handled = true;
            HotkeyPressed?.Invoke(id);
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        UnregisterAll();
        _source.RemoveHook(WndProc);
        _source.Dispose();
    }
}

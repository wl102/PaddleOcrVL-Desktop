namespace PaddleOcrVL.Desktop.Platforms.Windows;

internal sealed class GlobalHotkeyManager : IDisposable
{
    private const int HotkeyIdRegion = 9001;
    private const int HotkeyIdWindow = 9002;
    private const nuint SubclassId = 9001;

    private nint _hwnd;
    private Action? _onRegion;
    private Action? _onWindow;
    private NativeMethods.SubclassProc? _subclassDelegate;
    private bool _registered;

    public void Register(nint hwnd, Action onRegion, Action onWindow)
    {
        Unregister();
        if (hwnd == nint.Zero)
        {
            return;
        }

        _hwnd = hwnd;
        _onRegion = onRegion;
        _onWindow = onWindow;
        _subclassDelegate = SubclassWindowProc;

        NativeMethods.SetWindowSubclass(_hwnd, _subclassDelegate, SubclassId, 0);
        // Alt + A -> Region screenshot
        NativeMethods.RegisterHotKey(_hwnd, HotkeyIdRegion, NativeMethods.MOD_ALT | NativeMethods.MOD_NOREPEAT, (uint)'A');
        // Alt + W -> Interactive window picker
        NativeMethods.RegisterHotKey(_hwnd, HotkeyIdWindow, NativeMethods.MOD_ALT | NativeMethods.MOD_NOREPEAT, (uint)'W');
        _registered = true;
    }

    private nint SubclassWindowProc(nint hWnd, uint uMsg, nint wParam, nint lParam, nuint uIdSubclass, nuint dwRefData)
    {
        if (uMsg == NativeMethods.WM_HOTKEY)
        {
            int id = (int)wParam;
            if (id == HotkeyIdRegion)
            {
                _onRegion?.Invoke();
                return nint.Zero;
            }
            if (id == HotkeyIdWindow)
            {
                _onWindow?.Invoke();
                return nint.Zero;
            }
        }

        return NativeMethods.DefSubclassProc(hWnd, uMsg, wParam, lParam);
    }

    public void Unregister()
    {
        if (!_registered || _hwnd == nint.Zero)
        {
            return;
        }

        NativeMethods.UnregisterHotKey(_hwnd, HotkeyIdRegion);
        NativeMethods.UnregisterHotKey(_hwnd, HotkeyIdWindow);

        if (_subclassDelegate is not null)
        {
            NativeMethods.RemoveWindowSubclass(_hwnd, _subclassDelegate, SubclassId);
        }

        _registered = false;
        _hwnd = nint.Zero;
    }

    public void Dispose() => Unregister();
}

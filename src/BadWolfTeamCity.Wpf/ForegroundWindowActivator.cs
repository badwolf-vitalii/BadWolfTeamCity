using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace BadWolfTeamCity.Wpf;

/// <summary>Raises a visible window in response to an explicit tray Open gesture.</summary>
internal static class ForegroundWindowActivator
{
    private static readonly IntPtr HwndTopmost = new(-1);
    private static readonly IntPtr HwndNotTopmost = new(-2);
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpNoOwnerZOrder = 0x0200;
    private const uint RaiseFlags = SwpNoSize | SwpNoMove | SwpNoActivate | SwpNoOwnerZOrder;

    private const int SwShowNormal = 1;
    private const int SwShowMaximized = 3;
    private const int SwRestore = 9;

    internal static bool IsMinimized(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        return window.WindowState == WindowState.Minimized ||
               (handle != IntPtr.Zero && IsIconic(handle));
    }

    /// <summary>Restore both WPF's state and the actual HWND, after the window is shown.</summary>
    internal static bool EnsureRestored(Window window, WindowState state)
    {
        if (state is not (WindowState.Normal or WindowState.Maximized))
            throw new ArgumentOutOfRangeException(nameof(state));

        if (!window.IsVisible) return false;
        window.SetCurrentValue(Window.WindowStateProperty, state);
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero) return false;

        // A managed WindowState assignment alone does not prove that the
        // native window has left the minimized state.
        if (IsIconic(handle))
            ShowWindow(handle, state == WindowState.Maximized ? SwShowMaximized : SwRestore);

        // SW_RESTORE may restore a previously maximized window. Honor the
        // state remembered before hiding even if native placement disagrees.
        if (state == WindowState.Maximized && !IsZoomed(handle))
            ShowWindow(handle, SwShowMaximized);
        else if (state == WindowState.Normal && (IsZoomed(handle) || IsIconic(handle)))
            ShowWindow(handle, SwShowNormal);

        return IsWindowVisible(handle) && !IsIconic(handle) &&
            IsZoomed(handle) == (state == WindowState.Maximized) &&
            window.WindowState == state;
    }

    internal static bool TryActivate(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero || !window.IsVisible || IsIconic(handle)) return false;

        // Native z-order and activation are distinct. Verify the actual
        // foreground HWND rather than treating a WPF Activate call as success.
        if (GetForegroundWindow() == handle) return true;
        window.Activate();
        BringWindowToTop(handle);
        SetForegroundWindow(handle);
        if (GetForegroundWindow() == handle) return true;

        // If foreground activation is denied, raise the visible window above
        // normal windows, then immediately return it to its original z-order
        // band. No permanent always-on-top behavior or injected keystrokes.
        // SetWindowPos(HWND_NOTOPMOST) leaves it above other non-topmost windows.
        if (!window.Topmost)
        {
            if (SetWindowPos(handle, HwndTopmost, 0, 0, 0, 0, RaiseFlags))
            {
                if (!SetWindowPos(handle, HwndNotTopmost, 0, 0, 0, 0, RaiseFlags))
                    Debug.WriteLine("Tray restore: could not reset the native topmost state.");
            }
        }

        // Do not attach this UI thread to another application's input queue:
        // an unresponsive foreground application could then hang our own UI.
        SetForegroundWindow(handle);
        return GetForegroundWindow() == handle;
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsZoomed(IntPtr hWnd);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BringWindowToTop(IntPtr hWnd);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter,
        int x, int y, int cx, int cy, uint flags);
}

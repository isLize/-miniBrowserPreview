using System;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using MiniBrowserPreview.Interop;

namespace MiniBrowserPreview.Services;

public enum BrowserWindowState
{
    Unknown,
    Normal,
    Minimized,
    Closed,
}

public sealed class BrowserWindowService : IDisposable
{
    private const string BrowserWindowClass = "Chrome_WidgetWin_1";
    private const int SM_XVIRTUALSCREEN = 76;
    private const int SM_YVIRTUALSCREEN = 77;
    private const int SM_CXVIRTUALSCREEN = 78;
    private const int SM_CYVIRTUALSCREEN = 79;
    private const int DefaultWindowX = 100;
    private const int DefaultWindowY = 100;
    private const int MinimumVisiblePixels = 50;

    private readonly BrowserLauncher _launcher;
    private readonly DispatcherTimer _timer;

    private IntPtr _hwnd;
    private int _knownPid;
    private int _missingTicks;
    private bool _positionChecked;
    private BrowserWindowState _state = BrowserWindowState.Unknown;

    public BrowserWindowService(BrowserLauncher launcher)
    {
        _launcher = launcher;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _timer.Tick += (_, _) => Poll();
    }

    public event Action<BrowserWindowState>? StateChanged;

    public BrowserWindowState State => _state;

    public void Start()
    {
        Poll();
        _timer.Start();
    }

    public void Dispose()
    {
        _timer.Stop();
    }

    public bool IsBrowserForeground()
    {
        var foreground = NativeMethods.GetForegroundWindow();
        if (foreground == IntPtr.Zero)
        {
            return false;
        }

        NativeMethods.GetWindowThreadProcessId(foreground, out var pid);
        return pid != 0 && pid == (uint)_launcher.BrowserPid;
    }

    private void Poll()
    {
        var pid = _launcher.BrowserPid;
        if (pid <= 0)
        {
            SetState(BrowserWindowState.Unknown);
            return;
        }

        if (_knownPid != pid)
        {
            _knownPid = pid;
            _missingTicks = 0;
            _hwnd = IntPtr.Zero;
            _positionChecked = false;
        }

        if (_hwnd == IntPtr.Zero || !NativeMethods.IsWindow(_hwnd))
        {
            _hwnd = FindMainWindow(pid);
            _positionChecked = false;
        }

        if (_hwnd == IntPtr.Zero)
        {
            // 浏览器刚启动时窗口可能尚未创建，连续多次找不到再判定为关闭。
            _missingTicks++;
            if (_missingTicks >= 6)
            {
                SetState(BrowserWindowState.Closed);
            }

            return;
        }

        _missingTicks = 0;

        if (!_positionChecked)
        {
            _positionChecked = EnsureWindowOnScreen();
        }

        SetState(NativeMethods.IsIconic(_hwnd)
            ? BrowserWindowState.Minimized
            : BrowserWindowState.Normal);
    }

    /// <summary>
    /// 浏览器可能记住了上次被移出屏幕的位置，启动时把它移回屏幕内；不激活、不改尺寸。
    /// </summary>
    private bool EnsureWindowOnScreen()
    {
        if (!NativeMethods.GetWindowRect(_hwnd, out var rect))
        {
            return false;
        }

        if (NativeMethods.IsIconic(_hwnd))
        {
            EnsureRestorePlacementOnScreen();
            return true;
        }

        if (rect.Right - rect.Left <= 0 || rect.Bottom - rect.Top <= 0)
        {
            // 窗口尚未完成初始化，下一轮再判断。
            return false;
        }

        if (IsOnScreen(rect))
        {
            return true;
        }

        NativeMethods.SetWindowPos(
            _hwnd,
            NativeMethods.HWND_NOTOPMOST,
            DefaultWindowX,
            DefaultWindowY,
            0,
            0,
            NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);

        return true;
    }

    private void EnsureRestorePlacementOnScreen()
    {
        var placement = new NativeMethods.WINDOWPLACEMENT
        {
            length = Marshal.SizeOf<NativeMethods.WINDOWPLACEMENT>(),
        };

        if (!NativeMethods.GetWindowPlacement(_hwnd, ref placement))
        {
            return;
        }

        var normal = placement.rcNormalPosition;
        if (IsOnScreen(normal))
        {
            return;
        }

        var width = normal.Right - normal.Left;
        var height = normal.Bottom - normal.Top;
        if (width <= 0 || height <= 0)
        {
            return;
        }
        placement.rcNormalPosition = new NativeMethods.RECT
        {
            Left = DefaultWindowX,
            Top = DefaultWindowY,
            Right = DefaultWindowX + width,
            Bottom = DefaultWindowY + height,
        };
        placement.showCmd = NativeMethods.SW_SHOWMINNOACTIVE;

        NativeMethods.SetWindowPlacement(_hwnd, ref placement);
    }

    private static bool IsOnScreen(NativeMethods.RECT rect)
    {
        var left = NativeMethods.GetSystemMetrics(SM_XVIRTUALSCREEN);
        var top = NativeMethods.GetSystemMetrics(SM_YVIRTUALSCREEN);
        var right = left + NativeMethods.GetSystemMetrics(SM_CXVIRTUALSCREEN);
        var bottom = top + NativeMethods.GetSystemMetrics(SM_CYVIRTUALSCREEN);

        return rect.Right > left + MinimumVisiblePixels &&
               rect.Left < right - MinimumVisiblePixels &&
               rect.Bottom > top + MinimumVisiblePixels &&
               rect.Top < bottom - MinimumVisiblePixels;
    }

    private static IntPtr FindMainWindow(int pid)
    {
        var result = IntPtr.Zero;

        NativeMethods.EnumWindows((hWnd, _) =>
        {
            NativeMethods.GetWindowThreadProcessId(hWnd, out var windowPid);
            if (windowPid != (uint)pid || !NativeMethods.IsWindowVisible(hWnd))
            {
                return true;
            }

            if (!string.Equals(NativeMethods.GetWindowClassName(hWnd), BrowserWindowClass,
                    StringComparison.Ordinal))
            {
                return true;
            }

            if (string.IsNullOrEmpty(NativeMethods.GetWindowTitle(hWnd)))
            {
                return true;
            }

            result = hWnd;
            return false;
        }, IntPtr.Zero);

        return result;
    }

    private void SetState(BrowserWindowState state)
    {
        if (_state == state)
        {
            return;
        }

        _state = state;
        StateChanged?.Invoke(state);
    }
}

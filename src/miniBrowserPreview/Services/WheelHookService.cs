using System;
using System.Runtime.InteropServices;
using System.Windows;
using MiniBrowserPreview.Interop;

namespace MiniBrowserPreview.Services;

public sealed class WheelHookService : IDisposable
{
    private NativeMethods.LowLevelMouseProc? _proc;
    private IntPtr _hook;

    /// <summary>
    /// 返回 true 表示事件已被悬浮框消费，不再传给其他应用。
    /// </summary>
    public Func<Point, int, bool, bool>? Handler { get; set; }

    public bool IsRunning => _hook != IntPtr.Zero;

    public bool Start()
    {
        if (_hook != IntPtr.Zero)
        {
            return true;
        }

        _proc = HookCallback;
        _hook = NativeMethods.SetWindowsHookExW(
            NativeMethods.WH_MOUSE_LL,
            _proc,
            NativeMethods.GetModuleHandleW(null),
            0);

        return _hook != IntPtr.Zero;
    }

    public void Dispose()
    {
        if (_hook != IntPtr.Zero)
        {
            NativeMethods.UnhookWindowsHookEx(_hook);
            _hook = IntPtr.Zero;
        }

        _proc = null;
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && wParam == (IntPtr)NativeMethods.WM_MOUSEWHEEL && Handler is not null)
        {
            var info = Marshal.PtrToStructure<NativeMethods.MSLLHOOKSTRUCT>(lParam);
            var delta = (short)((info.mouseData >> 16) & 0xFFFF);
            var ctrl = (NativeMethods.GetAsyncKeyState(NativeMethods.VK_CONTROL) & 0x8000) != 0;

            try
            {
                if (Handler(new Point(info.pt.X, info.pt.Y), delta, ctrl))
                {
                    return (IntPtr)1;
                }
            }
            catch
            {
                // 钩子回调中的异常不能抛回系统。
            }
        }

        return NativeMethods.CallNextHookEx(_hook, nCode, wParam, lParam);
    }
}

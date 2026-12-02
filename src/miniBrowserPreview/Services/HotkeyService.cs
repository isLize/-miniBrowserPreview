using System;
using System.Windows;
using System.Windows.Interop;
using MiniBrowserPreview.Interop;

namespace MiniBrowserPreview.Services;

public sealed class HotkeyService : IDisposable
{
    private const int ShowHideId = 0xB001;
    private const int ClickToggleId = 0xB002;

    private IntPtr _hwnd;
    private HwndSource? _source;
    private bool _hookAdded;
    private uint _showModifiers;
    private uint _showKey;
    private uint _clickModifiers;
    private uint _clickKey;

    public event Action? Pressed;

    public event Action? ClickTogglePressed;

    public bool Register(
        Window window,
        uint showModifiers,
        uint showKey,
        uint clickModifiers,
        uint clickKey)
    {
        _hwnd = new WindowInteropHelper(window).EnsureHandle();
        _source = HwndSource.FromHwnd(_hwnd);

        if (_source is not null && !_hookAdded)
        {
            _source.AddHook(WndProc);
            _hookAdded = true;
        }

        var showOk = TryRegister(ShowHideId, showModifiers, showKey);
        var clickOk = TryRegister(ClickToggleId, clickModifiers, clickKey);

        _showModifiers = showOk ? showModifiers : 0;
        _showKey = showOk ? showKey : 0;
        _clickModifiers = clickOk ? clickModifiers : 0;
        _clickKey = clickOk ? clickKey : 0;

        return showOk && clickOk;
    }

    public bool UpdateHotkeys(
        uint showModifiers,
        uint showKey,
        uint clickModifiers,
        uint clickKey)
    {
        if (_hwnd == IntPtr.Zero)
        {
            return false;
        }

        if (showModifiers == _showModifiers && showKey == _showKey &&
            clickModifiers == _clickModifiers && clickKey == _clickKey)
        {
            return true;
        }

        var oldShowModifiers = _showModifiers;
        var oldShowKey = _showKey;
        var oldClickModifiers = _clickModifiers;
        var oldClickKey = _clickKey;

        NativeMethods.UnregisterHotKey(_hwnd, ShowHideId);
        NativeMethods.UnregisterHotKey(_hwnd, ClickToggleId);

        var showOk = TryRegister(ShowHideId, showModifiers, showKey);
        var clickOk = TryRegister(ClickToggleId, clickModifiers, clickKey);

        if (showOk && clickOk)
        {
            _showModifiers = showModifiers;
            _showKey = showKey;
            _clickModifiers = clickModifiers;
            _clickKey = clickKey;
            return true;
        }

        if (showOk)
        {
            NativeMethods.UnregisterHotKey(_hwnd, ShowHideId);
        }

        if (clickOk)
        {
            NativeMethods.UnregisterHotKey(_hwnd, ClickToggleId);
        }

        var oldShowOk = TryRegister(ShowHideId, oldShowModifiers, oldShowKey);
        var oldClickOk = TryRegister(ClickToggleId, oldClickModifiers, oldClickKey);

        if (!oldShowOk)
        {
            _showModifiers = 0;
            _showKey = 0;
        }

        if (!oldClickOk)
        {
            _clickModifiers = 0;
            _clickKey = 0;
        }

        return false;
    }

    public void Dispose()
    {
        if (_source is not null && _hookAdded)
        {
            _source.RemoveHook(WndProc);
            _hookAdded = false;
        }

        if (_hwnd != IntPtr.Zero)
        {
            NativeMethods.UnregisterHotKey(_hwnd, ShowHideId);
            NativeMethods.UnregisterHotKey(_hwnd, ClickToggleId);
            _hwnd = IntPtr.Zero;
        }

        _source = null;
    }

    private bool TryRegister(int id, uint modifiers, uint key)
    {
        return modifiers != 0 && key != 0 &&
               NativeMethods.RegisterHotKey(_hwnd, id, modifiers | NativeMethods.MOD_NOREPEAT, key);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != NativeMethods.WM_HOTKEY)
        {
            return IntPtr.Zero;
        }

        var id = wParam.ToInt32();
        if (id == ShowHideId)
        {
            handled = true;
            Pressed?.Invoke();
        }
        else if (id == ClickToggleId)
        {
            handled = true;
            ClickTogglePressed?.Invoke();
        }

        return IntPtr.Zero;
    }
}

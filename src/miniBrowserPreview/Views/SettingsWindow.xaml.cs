using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using MiniBrowserPreview.Interop;
using MiniBrowserPreview.Models;
using MiniBrowserPreview.Services;

namespace MiniBrowserPreview.Views;

public partial class SettingsWindow : Window
{
    private const uint ModifierAlt = 0x0001;
    private const uint ModifierControl = 0x0002;
    private const uint ModifierShift = 0x0004;
    private const uint ModifierWin = 0x0008;

    private const uint DefaultShowModifiers = ModifierControl | ModifierAlt;
    private const uint DefaultShowKey = 0x50;
    private const uint DefaultClickModifiers = ModifierControl | ModifierAlt;
    private const uint DefaultClickKey = 0x4C;

    private readonly AppSettings _settings;
    private readonly SettingsStore _store;
    private readonly PreviewWindow _preview;
    private readonly HotkeyService _hotkey;
    private readonly double _originalOpacity;

    private bool _capturingShow;
    private bool _capturingClick;
    private bool _saved;
    private bool _cancelRequested;
    private uint _pendingShowModifiers;
    private uint _pendingShowKey;
    private uint _pendingClickModifiers;
    private uint _pendingClickKey;

    public SettingsWindow(
        AppSettings settings,
        SettingsStore store,
        PreviewWindow preview,
        HotkeyService hotkey)
    {
        _settings = settings;
        _store = store;
        _preview = preview;
        _hotkey = hotkey;
        _originalOpacity = preview.PreviewOpacity;
        _pendingShowModifiers = settings.HotkeyModifiers;
        _pendingShowKey = settings.HotkeyVirtualKey;
        _pendingClickModifiers = settings.ClickHotkeyModifiers;
        _pendingClickKey = settings.ClickHotkeyVirtualKey;

        InitializeComponent();

        OpacitySlider.Value = Math.Round(Math.Clamp(settings.PreviewOpacity, 0.2, 1.0) * 100);
        OpacitySlider.ValueChanged += OpacitySlider_ValueChanged;
        OpacityValueText.Text = $"{OpacitySlider.Value:0}%";
        HotkeyButton.Content = FormatHotkey(_pendingShowModifiers, _pendingShowKey);
        ClickHotkeyButton.Content = FormatHotkey(_pendingClickModifiers, _pendingClickKey);
        ClickForwardingCheckBox.IsChecked = settings.EnableClickForwarding;

        _preview.ClickForwardingChanged += OnClickForwardingChanged;
        Activated += (_, _) => ClickForwardingCheckBox.IsChecked = _settings.EnableClickForwarding;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        var handle = new WindowInteropHelper(this).Handle;
        var enabled = 1;
        if (NativeMethods.DwmSetWindowAttribute(handle, 20, ref enabled, sizeof(int)) != 0)
        {
            NativeMethods.DwmSetWindowAttribute(handle, 19, ref enabled, sizeof(int));
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_saved || _cancelRequested)
        {
            base.OnClosing(e);
            return;
        }

        if (!TrySave())
        {
            e.Cancel = true;
            return;
        }

        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _preview.ClickForwardingChanged -= OnClickForwardingChanged;

        if (!_saved)
        {
            _preview.SetPreviewOpacity(_originalOpacity);
        }

        base.OnClosed(e);
    }

    private void OpacitySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        var percent = Math.Clamp(e.NewValue, 20, 100);
        OpacityValueText.Text = $"{percent:0}%";
        _preview.SetPreviewOpacity(percent / 100.0);
    }

    private void HotkeyButton_Click(object sender, RoutedEventArgs e)
    {
        BeginCapture(false);
    }

    private void ClickHotkeyButton_Click(object sender, RoutedEventArgs e)
    {
        BeginCapture(true);
    }

    private void BeginCapture(bool click)
    {
        _capturingShow = !click;
        _capturingClick = click;

        var button = click ? ClickHotkeyButton : HotkeyButton;
        button.Content = "请按下组合键...";
        (click ? ClickHotkeyHint : HotkeyHint).Text = "按 Esc 取消";
        ErrorText.Visibility = Visibility.Collapsed;
        button.Focus();
    }

    private void HotkeyButton_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        CaptureKey(e, false);
    }

    private void ClickHotkeyButton_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        CaptureKey(e, true);
    }

    private void CaptureKey(KeyEventArgs e, bool click)
    {
        if (click ? !_capturingClick : !_capturingShow)
        {
            return;
        }

        e.Handled = true;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;

        if (key == Key.Escape)
        {
            CancelCapture(click);
            return;
        }

        if (IsModifierKey(key))
        {
            return;
        }

        var modifiers = ToWin32Modifiers(Keyboard.Modifiers);
        var virtualKey = (uint)KeyInterop.VirtualKeyFromKey(key);

        if (virtualKey == 0)
        {
            ShowError("无法识别该按键，请换一个。");
            return;
        }

        if (modifiers == 0)
        {
            ShowError("请至少包含 Ctrl、Alt、Shift 或 Win 之一。");
            return;
        }

        if (click)
        {
            _pendingClickModifiers = modifiers;
            _pendingClickKey = virtualKey;
            _capturingClick = false;
            ClickHotkeyButton.Content = FormatHotkey(modifiers, virtualKey);
            ClickHotkeyHint.Text = "点击后可重新设置";
        }
        else
        {
            _pendingShowModifiers = modifiers;
            _pendingShowKey = virtualKey;
            _capturingShow = false;
            HotkeyButton.Content = FormatHotkey(modifiers, virtualKey);
            HotkeyHint.Text = "点击后可重新设置";
        }

        ErrorText.Visibility = Visibility.Collapsed;
    }

    private void HotkeyButton_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (_capturingShow)
        {
            CancelCapture(false);
        }
    }

    private void ClickHotkeyButton_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (_capturingClick)
        {
            CancelCapture(true);
        }
    }

    private void ResetButton_Click(object sender, RoutedEventArgs e)
    {
        _capturingShow = false;
        _capturingClick = false;
        _pendingShowModifiers = DefaultShowModifiers;
        _pendingShowKey = DefaultShowKey;
        _pendingClickModifiers = DefaultClickModifiers;
        _pendingClickKey = DefaultClickKey;

        HotkeyButton.Content = FormatHotkey(_pendingShowModifiers, _pendingShowKey);
        ClickHotkeyButton.Content = FormatHotkey(_pendingClickModifiers, _pendingClickKey);
        HotkeyHint.Text = "点击后按下组合键，Esc 取消";
        ClickHotkeyHint.Text = "用于快速开启/关闭点击转发";
        OpacitySlider.Value = 100;
        ClickForwardingCheckBox.IsChecked = true;
        ErrorText.Visibility = Visibility.Collapsed;
    }

    private void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        if (TrySave())
        {
            Close();
        }
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        _cancelRequested = true;
        Close();
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && !_capturingShow && !_capturingClick)
        {
            _cancelRequested = true;
            Close();
            e.Handled = true;
        }
    }

    private bool TrySave()
    {
        if (_pendingShowModifiers == 0 || _pendingShowKey == 0 ||
            _pendingClickModifiers == 0 || _pendingClickKey == 0)
        {
            ShowError("请先设置两个有效的快捷键。");
            return false;
        }

        if (_pendingShowModifiers == _pendingClickModifiers &&
            _pendingShowKey == _pendingClickKey)
        {
            ShowError("显示/隐藏与左键点击开关不能使用同一个快捷键。");
            return false;
        }

        if (!_hotkey.UpdateHotkeys(
                _pendingShowModifiers,
                _pendingShowKey,
                _pendingClickModifiers,
                _pendingClickKey))
        {
            ShowError("快捷键无法注册（可能已被其他程序占用），请换一个组合。");
            return false;
        }

        var opacity = Math.Clamp(OpacitySlider.Value / 100.0, 0.2, 1.0);
        _settings.PreviewOpacity = opacity;
        _settings.HotkeyModifiers = _pendingShowModifiers;
        _settings.HotkeyVirtualKey = _pendingShowKey;
        _settings.ClickHotkeyModifiers = _pendingClickModifiers;
        _settings.ClickHotkeyVirtualKey = _pendingClickKey;
        _settings.EnableClickForwarding = ClickForwardingCheckBox.IsChecked == true;
        _preview.SetPreviewOpacity(opacity);
        _store.Save(_settings);

        _saved = true;
        return true;
    }

    private void OnClickForwardingChanged()
    {
        ClickForwardingCheckBox.IsChecked = _settings.EnableClickForwarding;
    }

    private void CancelCapture(bool click)
    {
        if (click)
        {
            _capturingClick = false;
            ClickHotkeyButton.Content = FormatHotkey(_pendingClickModifiers, _pendingClickKey);
            ClickHotkeyHint.Text = "用于快速开启/关闭点击转发";
        }
        else
        {
            _capturingShow = false;
            HotkeyButton.Content = FormatHotkey(_pendingShowModifiers, _pendingShowKey);
            HotkeyHint.Text = "点击后按下组合键，Esc 取消";
        }
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }

    private static bool IsModifierKey(Key key)
    {
        return key is Key.LeftCtrl or Key.RightCtrl
            or Key.LeftAlt or Key.RightAlt
            or Key.LeftShift or Key.RightShift
            or Key.LWin or Key.RWin;
    }

    private static uint ToWin32Modifiers(ModifierKeys modifiers)
    {
        uint result = 0;
        if (modifiers.HasFlag(ModifierKeys.Control))
        {
            result |= ModifierControl;
        }

        if (modifiers.HasFlag(ModifierKeys.Alt))
        {
            result |= ModifierAlt;
        }

        if (modifiers.HasFlag(ModifierKeys.Shift))
        {
            result |= ModifierShift;
        }

        if (modifiers.HasFlag(ModifierKeys.Windows))
        {
            result |= ModifierWin;
        }

        return result;
    }

    private static string FormatHotkey(uint modifiers, uint virtualKey)
    {
        var parts = new List<string>(5);
        if ((modifiers & ModifierControl) != 0)
        {
            parts.Add("Ctrl");
        }

        if ((modifiers & ModifierAlt) != 0)
        {
            parts.Add("Alt");
        }

        if ((modifiers & ModifierShift) != 0)
        {
            parts.Add("Shift");
        }

        if ((modifiers & ModifierWin) != 0)
        {
            parts.Add("Win");
        }

        parts.Add(FormatKey(virtualKey));
        return string.Join("+", parts);
    }

    private static string FormatKey(uint virtualKey)
    {
        var key = KeyInterop.KeyFromVirtualKey((int)virtualKey);
        if (key is >= Key.D0 and <= Key.D9)
        {
            return ((int)key - (int)Key.D0).ToString();
        }

        return key switch
        {
            Key.Space => "Space",
            Key.Return => "Enter",
            Key.Back => "Backspace",
            Key.OemPlus => "=",
            Key.OemMinus => "-",
            Key.OemComma => ",",
            Key.OemPeriod => ".",
            _ => key.ToString(),
        };
    }
}

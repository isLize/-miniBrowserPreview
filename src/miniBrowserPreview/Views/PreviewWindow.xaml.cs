using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MiniBrowserPreview.Interop;
using MiniBrowserPreview.Models;
using MiniBrowserPreview.Services;
using MiniBrowserPreview.Services.Cdp;

namespace MiniBrowserPreview.Views;

public partial class PreviewWindow : Window
{
    private readonly AppSettings _settings;
    private readonly SettingsStore _store;
    private readonly BrowserLauncher _launcher;
    private readonly BrowserWindowService _windowService;
    private readonly WheelHookService _wheelHook;

    private readonly DispatcherTimer _frameTimer;
    private readonly DispatcherTimer _resizeTimer;
    private readonly DispatcherTimer _saveBoundsTimer;
    private readonly DispatcherTimer _foregroundTimer;
    private readonly DispatcherTimer _toastTimer;
    private readonly SemaphoreSlim _connectGate = new(1, 1);

    private PageSession? _session;
    private HwndSource? _hwndSource;
    private BrowserTab? _currentTab;
    private TabPickerWindow? _picker;
    private CancellationTokenSource? _connectCts;
    private DispatcherTimer? _noFrameTimer;

    private BitmapSource? _pendingFrame;
    private int _decoding;
    private volatile bool _hasReceivedFrame;
    private bool _pausedByForeground;
    private bool _pausedByVisibility;
    private bool _pausedByMinimized;
    private bool _loaded;
    private bool _allowClose;
    private (int Width, int Height)? _lastScreencastSize;
    private double _zoom;
    private bool _pointerForwarded;
    private bool _pointerCaptured;
    private int _pointerClickCount = 1;
    private double _pointerCssX;
    private double _pointerCssY;
    private Action? _statusAction;

    public event Action? SettingsRequested;

    public event Action? ClickForwardingChanged;

    public double PreviewOpacity => Opacity;

    public void ToggleClickForwarding()
    {
        _settings.EnableClickForwarding = !_settings.EnableClickForwarding;
        _store.Save(_settings);
        ClickForwardingChanged?.Invoke();
        ShowToast(_settings.EnableClickForwarding ? "左键点击已开启" : "左键点击已关闭");
    }

    public PreviewWindow(
        AppSettings settings,
        SettingsStore store,
        BrowserLauncher launcher,
        BrowserWindowService windowService,
        WheelHookService wheelHook)
    {
        _settings = settings;
        _store = store;
        _launcher = launcher;
        _windowService = windowService;
        _wheelHook = wheelHook;

        InitializeComponent();

        Width = settings.PreviewWidth;
        Height = settings.PreviewHeight;
        Opacity = Math.Clamp(settings.PreviewOpacity, 0.2, 1.0);
        ApplyInitialPosition();

        _zoom = Math.Clamp(settings.Zoom, 0.5, 3.0);
        UpdateZoomText();

        _frameTimer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(Math.Max(16, 1000 / Math.Max(1, settings.MaxFps))),
        };
        _frameTimer.Tick += FrameTimer_Tick;
        _frameTimer.Start();

        _resizeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        _resizeTimer.Tick += ResizeTimer_Tick;

        _saveBoundsTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        _saveBoundsTimer.Tick += (_, _) =>
        {
            _saveBoundsTimer.Stop();
            SaveBounds();
        };

        _foregroundTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _foregroundTimer.Tick += (_, _) => _ = CheckForegroundAsync();
        _foregroundTimer.Start();

        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2500) };
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer.Stop();
            Toast.Visibility = Visibility.Collapsed;
        };

        SizeChanged += (_, _) =>
        {
            _resizeTimer.Stop();
            _resizeTimer.Start();
            ScheduleSaveBounds();
        };
        LocationChanged += (_, _) => ScheduleSaveBounds();
        DpiChanged += (_, _) =>
        {
            _resizeTimer.Stop();
            _resizeTimer.Start();
        };
        IsVisibleChanged += (_, _) => _ = OnVisibilityChangedAsync();
        Closing += OnClosing;
        Loaded += (_, _) =>
        {
            if (_session is not null)
            {
                _ = StartStreamingAsync(force: true);
            }
        };

        _windowService.StateChanged += OnBrowserStateChanged;
        _wheelHook.Handler = OnGlobalWheel;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        var handle = new WindowInteropHelper(this).Handle;
        var exStyle = NativeMethods.GetWindowLongPtrW(handle, NativeMethods.GWL_EXSTYLE).ToInt64();
        NativeMethods.SetWindowLongPtrW(
            handle,
            NativeMethods.GWL_EXSTYLE,
            new IntPtr(exStyle | NativeMethods.WS_EX_TOOLWINDOW));
        NativeMethods.SetWindowPos(
            handle,
            IntPtr.Zero,
            0,
            0,
            0,
            0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER |
            NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_FRAMECHANGED);

        _hwndSource = HwndSource.FromHwnd(handle);
        _hwndSource?.AddHook(WndProc);
    }

    protected override void OnClosed(EventArgs e)
    {
        if (_hwndSource is not null)
        {
            _hwndSource.RemoveHook(WndProc);
            _hwndSource = null;
        }

        base.OnClosed(e);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != NativeMethods.WM_NCHITTEST ||
            !NativeMethods.GetWindowRect(hwnd, out var rect) ||
            !NativeMethods.GetCursorPos(out var cursor))
        {
            return IntPtr.Zero;
        }

        var dpi = VisualTreeHelper.GetDpi(this);
        var border = Math.Max(3, (int)Math.Round(6 * dpi.DpiScaleX));

        var left = cursor.X >= rect.Left && cursor.X < rect.Left + border;
        var right = cursor.X <= rect.Right - 1 && cursor.X > rect.Right - 1 - border;
        var top = cursor.Y >= rect.Top && cursor.Y < rect.Top + border;
        var bottom = cursor.Y <= rect.Bottom - 1 && cursor.Y > rect.Bottom - 1 - border;

        if (!left && !right && !top && !bottom)
        {
            return IntPtr.Zero;
        }

        handled = true;

        if (left && top)
        {
            return (IntPtr)NativeMethods.HTTOPLEFT;
        }

        if (right && top)
        {
            return (IntPtr)NativeMethods.HTTOPRIGHT;
        }

        if (left && bottom)
        {
            return (IntPtr)NativeMethods.HTBOTTOMLEFT;
        }

        if (right && bottom)
        {
            return (IntPtr)NativeMethods.HTBOTTOMRIGHT;
        }

        if (left)
        {
            return (IntPtr)NativeMethods.HTLEFT;
        }

        if (right)
        {
            return (IntPtr)NativeMethods.HTRIGHT;
        }

        return top ? (IntPtr)NativeMethods.HTTOP : (IntPtr)NativeMethods.HTBOTTOM;
    }

    public void SetPreviewOpacity(double opacity)
    {
        Opacity = Math.Clamp(opacity, 0.2, 1.0);
    }

    public async Task InitializeAsync()
    {
        _loaded = true;
        ShowStatus("正在获取标签页...");
        await RefreshTargetsAndConnectAsync();
    }

    public void ToggleVisibility()
    {
        if (IsVisible)
        {
            Hide();
        }
        else
        {
            Show();
        }
    }

    public void ShowPreview()
    {
        if (!IsVisible)
        {
            Show();
        }
    }

    public void ShowTabPicker()
    {
        if (_picker is { IsVisible: true })
        {
            _picker.Activate();
            return;
        }

        _picker = new TabPickerWindow(_launcher) { Owner = this };
        _picker.TabSelected += tab =>
        {
            _picker?.Close();
            _ = ConnectToTabAsync(tab);
        };
        _picker.Show();
    }

    public async Task ReloadPageAsync()
    {
        if (_session is null)
        {
            return;
        }

        try
        {
            await _session.ReloadAsync();
        }
        catch (Exception ex)
        {
            ShowStatus($"刷新失败：{ex.Message}", "重试", () => _ = ReloadPageAsync());
        }
    }

    public async Task RestartBrowserAsync()
    {
        ShowStatus("正在重启浏览器...");
        await DisposeSessionAsync();

        var result = await _launcher.RestartAsync();
        if (!result.Success)
        {
            ShowStatus(result.Message, "重试", () => _ = RestartBrowserAsync());
            return;
        }

        await RefreshTargetsAndConnectAsync();
    }

    public async Task EnsureBrowserAndConnectAsync()
    {
        ShowStatus("正在启动浏览器...");
        var result = await _launcher.EnsureRunningAsync();
        if (!result.Success)
        {
            ShowStatus(result.Message, "重试", () => _ = EnsureBrowserAndConnectAsync());
            return;
        }

        await RefreshTargetsAndConnectAsync();
    }

    public async Task ShutdownAsync()
    {
        _allowClose = true;
        StopTimers();
        SaveBounds();

        _connectCts?.Cancel();
        _connectCts?.Dispose();
        _connectCts = null;

        await DisposeSessionAsync();
        _wheelHook.Handler = null;
        Close();
    }

    public void ShowStatus(string text, string? actionText = null, Action? action = null)
    {
        StatusText.Text = text;

        if (actionText is not null && action is not null)
        {
            StatusActionButton.Content = actionText;
            StatusActionButton.Visibility = Visibility.Visible;
            _statusAction = action;
        }
        else
        {
            StatusActionButton.Visibility = Visibility.Collapsed;
            _statusAction = null;
        }

        StatusOverlay.Visibility = Visibility.Visible;
    }

    private void HideStatus()
    {
        StatusOverlay.Visibility = Visibility.Collapsed;
        _statusAction = null;
    }

    private async Task RefreshTargetsAndConnectAsync()
    {
        var tabs = await _launcher.GetTargetsAsync();
        if (tabs.Count == 0)
        {
            ShowStatus("没有可预览的标签页。请在浏览器中打开网页后重试。", "刷新列表",
                () => _ = RefreshTargetsAndConnectAsync());
            return;
        }

        var tab = tabs.FirstOrDefault(item => item.Id == _settings.LastTargetId) ?? tabs[0];
        await ConnectToTabAsync(tab);
    }

    private async Task ConnectToTabAsync(BrowserTab tab)
    {
        await _connectGate.WaitAsync();
        try
        {
            var previousCts = _connectCts;
            _connectCts = null;
            previousCts?.Cancel();
            previousCts?.Dispose();

            var cts = new CancellationTokenSource();
            _connectCts = cts;

            await DisposeSessionAsync();

            _currentTab = tab;
            TitleText.Text = tab.DisplayTitle;
            ShowStatus($"正在连接：{tab.DisplayTitle}");

            var session = new PageSession();
            session.FrameReceived += OnFrameReceived;
            session.StateChanged += OnSessionStateChanged;

            try
            {
                await session.AttachAsync(tab.WebSocketDebuggerUrl, cts.Token);
                if (cts.IsCancellationRequested)
                {
                    await session.DisposeAsync();
                    return;
                }

                _session = session;
                _hasReceivedFrame = false;
                _lastScreencastSize = null;

                _settings.LastTargetId = tab.Id;
                _store.Save(_settings);

                await StartStreamingAsync(force: true);
            }
            catch (Exception ex)
            {
                session.FrameReceived -= OnFrameReceived;
                session.StateChanged -= OnSessionStateChanged;
                await session.DisposeAsync();

                if (!cts.IsCancellationRequested)
                {
                    ShowStatus($"连接页面失败：{ex.Message}", "重试", () => _ = ConnectToTabAsync(tab));
                }
            }
        }
        finally
        {
            _connectGate.Release();
        }
    }

    private async Task DisposeSessionAsync()
    {
        var session = _session;
        _session = null;
        _pausedByForeground = false;
        _pausedByMinimized = false;
        _lastScreencastSize = null;
        _noFrameTimer?.Stop();

        if (session is null)
        {
            return;
        }

        session.FrameReceived -= OnFrameReceived;
        session.StateChanged -= OnSessionStateChanged;

        try
        {
            await session.StopScreencastAsync();
        }
        catch
        {
            // 忽略推流停止失败。
        }

        await session.DisposeAsync();
    }

    private async Task StartStreamingAsync(bool force = false)
    {
        if (_session is null || IsPaused || !IsVisible)
        {
            return;
        }

        var viewport = ComputeViewport();
        if (viewport is null)
        {
            return;
        }

        var vp = viewport.Value;
        try
        {
            await _session.ApplyViewportAsync(vp.CssWidth, vp.CssHeight, vp.DeviceScaleFactor);

            if (force || _lastScreencastSize != (vp.PixelWidth, vp.PixelHeight))
            {
                await _session.StartScreencastAsync(vp.PixelWidth, vp.PixelHeight, _settings.JpegQuality);
                _lastScreencastSize = (vp.PixelWidth, vp.PixelHeight);
                _hasReceivedFrame = false;
                StartFrameWatchdog();
            }
        }
        catch (Exception ex)
        {
            ShowStatus($"启动预览失败：{ex.Message}", "重试", () => _ = StartStreamingAsync(force: true));
        }
    }

    private async Task ApplyViewportOnlyAsync()
    {
        if (_session is null || IsPaused || !IsVisible)
        {
            return;
        }

        var viewport = ComputeViewport();
        if (viewport is null)
        {
            return;
        }

        try
        {
            await _session.ApplyViewportAsync(
                viewport.Value.CssWidth,
                viewport.Value.CssHeight,
                viewport.Value.DeviceScaleFactor);
        }
        catch
        {
            // 视口更新失败时保持上一帧。
        }
    }

    private ViewportInfo? ComputeViewport()
    {
        var dipWidth = ContentHost.ActualWidth;
        var dipHeight = ContentHost.ActualHeight;
        if (dipWidth < 16 || dipHeight < 16)
        {
            return null;
        }

        var dpi = VisualTreeHelper.GetDpi(this);
        var cssWidth = Math.Max(64, dipWidth / _zoom);
        var cssHeight = Math.Max(64, dipHeight / _zoom);
        var deviceScaleFactor = Math.Clamp(dpi.DpiScaleX * _zoom, 0.5, 4.0);
        var pixelWidth = Math.Max(16, (int)Math.Round(dipWidth * dpi.DpiScaleX));
        var pixelHeight = Math.Max(16, (int)Math.Round(dipHeight * dpi.DpiScaleY));

        return new ViewportInfo(cssWidth, cssHeight, deviceScaleFactor, pixelWidth, pixelHeight);
    }

    private void OnFrameReceived(byte[] bytes)
    {
        _hasReceivedFrame = true;

        if (Interlocked.Exchange(ref _decoding, 1) == 1)
        {
            return;
        }

        _ = Task.Run(() =>
        {
            try
            {
                var bitmap = DecodeJpeg(bytes);
                if (bitmap is not null)
                {
                    Interlocked.Exchange(ref _pendingFrame, bitmap);
                }
            }
            finally
            {
                Interlocked.Exchange(ref _decoding, 0);
            }
        });
    }

    private static BitmapSource? DecodeJpeg(byte[] bytes)
    {
        try
        {
            using var stream = new MemoryStream(bytes);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch
        {
            return null;
        }
    }

    private void FrameTimer_Tick(object? sender, EventArgs e)
    {
        var frame = Interlocked.Exchange(ref _pendingFrame, null);
        if (frame is null)
        {
            return;
        }

        FrameImage.Source = frame;
        _noFrameTimer?.Stop();

        if (StatusOverlay.Visibility == Visibility.Visible && !IsPaused)
        {
            HideStatus();
        }
    }

    private void ResizeTimer_Tick(object? sender, EventArgs e)
    {
        _resizeTimer.Stop();
        _ = StartStreamingAsync();
    }

    private void StartFrameWatchdog()
    {
        _noFrameTimer?.Stop();

        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (!_hasReceivedFrame && _session is not null && !IsPaused)
            {
                ShowStatus("暂未收到画面。若该标签页在后台未渲染，请切换到它之后再试。", "重试",
                    () => _ = StartStreamingAsync(force: true));
            }
        };

        _noFrameTimer = timer;
        timer.Start();
    }

    private void OnSessionStateChanged(SessionState state)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => OnSessionStateChanged(state)));
            return;
        }

        if (state != SessionState.Disconnected)
        {
            return;
        }

        ShowStatus("与浏览器的调试连接已断开。", "重新连接",
            () => _ = ReconnectAsync());
    }

    private async Task ReconnectAsync()
    {
        if (_currentTab is not null)
        {
            await ConnectToTabAsync(_currentTab);
        }
        else
        {
            await RefreshTargetsAndConnectAsync();
        }
    }

    private void OnBrowserStateChanged(BrowserWindowState state)
    {
        if (!_loaded)
        {
            return;
        }

        switch (state)
        {
            case BrowserWindowState.Closed:
                _pausedByMinimized = false;
                _ = DisposeSessionAsync();
                ShowStatus("浏览器窗口已关闭。", "重启浏览器", () => _ = RestartBrowserAsync());
                break;

            case BrowserWindowState.Minimized:
                if (!_pausedByMinimized)
                {
                    _pausedByMinimized = true;
                    _ = PauseForMinimizedAsync();
                }

                ShowStatus("浏览器已最小化，预览已暂停。恢复浏览器窗口后将自动继续。");
                break;

            case BrowserWindowState.Normal:
                if (_pausedByMinimized)
                {
                    _pausedByMinimized = false;
                    _ = StartStreamingAsync(force: true);
                }

                break;
        }
    }

    private async Task PauseForMinimizedAsync()
    {
        if (_session is null)
        {
            return;
        }

        _lastScreencastSize = null;
        try
        {
            await _session.StopScreencastAsync();
        }
        catch
        {
            // 推流可能已随页面一起停止。
        }
    }

    private async Task OnVisibilityChangedAsync()
    {
        if (!_loaded)
        {
            return;
        }

        if (IsVisible)
        {
            _pausedByVisibility = false;
            await StartStreamingAsync(force: true);
        }
        else
        {
            _pausedByVisibility = true;
            if (_session is not null)
            {
                try
                {
                    await _session.StopScreencastAsync();
                    await _session.ClearViewportOverrideAsync();
                }
                catch
                {
                    // 隐藏过程中的清理失败可忽略。
                }
            }
        }
    }

    private async Task CheckForegroundAsync()
    {
        if (!_settings.PauseWhenBrowserForeground || _session is null || !IsVisible)
        {
            return;
        }

        var browserForeground = _windowService.IsBrowserForeground();

        if (browserForeground && !_pausedByForeground)
        {
            _pausedByForeground = true;
            try
            {
                await _session.StopScreencastAsync();
                await _session.ClearViewportOverrideAsync();
            }
            catch
            {
                // 忽略。
            }

            ShowStatus("浏览器正在前台使用，预览已暂停。");
        }
        else if (!browserForeground && _pausedByForeground)
        {
            _pausedByForeground = false;
            HideStatus();
            await StartStreamingAsync(force: true);
        }
    }

    private bool OnGlobalWheel(Point screenPoint, int delta, bool ctrl)
    {
        if (!IsVisible)
        {
            return false;
        }

        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero || !NativeMethods.GetWindowRect(hwnd, out var windowRect))
        {
            return false;
        }

        if (screenPoint.X < windowRect.Left || screenPoint.X >= windowRect.Right ||
            screenPoint.Y < windowRect.Top || screenPoint.Y >= windowRect.Bottom)
        {
            return false;
        }

        if (_session is null || IsPaused)
        {
            return true;
        }

        var notches = delta / 120;
        if (notches == 0)
        {
            notches = Math.Sign(delta);
        }

        if (notches == 0)
        {
            return true;
        }

        if (ctrl)
        {
            ZoomBy(notches);
            return true;
        }

        if (!TryGetCssPoint(screenPoint, windowRect, out var cssX, out var cssY))
        {
            return true;
        }

        _session.Wheel(cssX, cssY, -notches * _settings.ScrollStepPx);
        return true;
    }

    private bool TryGetCssPoint(
        Point screenPoint,
        NativeMethods.RECT windowRect,
        out double cssX,
        out double cssY)
    {
        cssX = 0;
        cssY = 0;

        var source = PresentationSource.FromVisual(this);
        var toDip = source?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;

        var localPhysical = new Point(
            screenPoint.X - windowRect.Left,
            screenPoint.Y - windowRect.Top);
        var localDip = toDip.Transform(localPhysical);
        var imageOrigin = ContentHost.TranslatePoint(new Point(0, 0), this);

        var x = localDip.X - imageOrigin.X;
        var y = localDip.Y - imageOrigin.Y;

        if (x < 0 || y < 0 || x > ContentHost.ActualWidth || y > ContentHost.ActualHeight)
        {
            return false;
        }

        cssX = x / _zoom;
        cssY = y / _zoom;
        return true;
    }

    private void ZoomBy(int notches)
    {
        var target = Math.Clamp(_zoom * Math.Pow(1.1, notches), 0.5, 3.0);
        if (Math.Abs(target - _zoom) < 0.0005)
        {
            return;
        }

        _zoom = target;
        _settings.Zoom = target;
        _store.Save(_settings);

        UpdateZoomText();
        ShowToast($"{target * 100:0}%");
        _ = ApplyViewportOnlyAsync();
    }

    private void UpdateZoomText()
    {
        ZoomText.Text = $"{_zoom * 100:0}%";
    }

    private void ShowToast(string text)
    {
        ToastText.Text = text;
        Toast.Visibility = Visibility.Visible;
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    private bool IsPaused => _pausedByForeground || _pausedByVisibility || _pausedByMinimized;

    private void ApplyInitialPosition()
    {
        var workArea = SystemParameters.WorkArea;
        var x = _settings.PreviewX;
        var y = _settings.PreviewY;

        var bounds = new Rect(x, y, Width, Height);
        var virtualScreen = new Rect(
            SystemParameters.VirtualScreenLeft,
            SystemParameters.VirtualScreenTop,
            SystemParameters.VirtualScreenWidth,
            SystemParameters.VirtualScreenHeight);

        if (x < 0 || y < 0 || !virtualScreen.IntersectsWith(bounds))
        {
            x = workArea.Right - Width - 24;
            y = workArea.Bottom - Height - 56;
        }

        Left = x;
        Top = y;
    }

    private void ScheduleSaveBounds()
    {
        _saveBoundsTimer.Stop();
        _saveBoundsTimer.Start();
    }

    private void SaveBounds()
    {
        if (!IsLoaded || ActualWidth <= 0 || ActualHeight <= 0)
        {
            return;
        }

        _settings.PreviewX = Left;
        _settings.PreviewY = Top;
        _settings.PreviewWidth = ActualWidth;
        _settings.PreviewHeight = ActualHeight;
        _store.Save(_settings);
    }

    private void StopTimers()
    {
        _frameTimer.Stop();
        _resizeTimer.Stop();
        _saveBoundsTimer.Stop();
        _foregroundTimer.Stop();
        _toastTimer.Stop();
        _noFrameTimer?.Stop();
    }

    private void ContentHost_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_pointerForwarded ||
            !_settings.EnableClickForwarding ||
            _session is null ||
            IsPaused ||
            StatusOverlay.Visibility == Visibility.Visible)
        {
            return;
        }

        if (!TryGetCssPointFromDip(e.GetPosition(this), out var cssX, out var cssY))
        {
            return;
        }

        _pointerForwarded = true;
        _pointerCaptured = ContentHost.CaptureMouse();
        _pointerClickCount = Math.Max(1, e.ClickCount);
        _pointerCssX = cssX;
        _pointerCssY = cssY;

        _session.MouseMove(cssX, cssY);
        _session.MouseDown(cssX, cssY, _pointerClickCount);
        e.Handled = true;
    }

    private void ContentHost_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_pointerForwarded)
        {
            return;
        }

        var cssX = _pointerCssX;
        var cssY = _pointerCssY;
        if (TryGetCssPointFromDip(e.GetPosition(this), out var upX, out var upY))
        {
            cssX = upX;
            cssY = upY;
        }

        _session?.MouseUp(cssX, cssY, _pointerClickCount);
        _pointerForwarded = false;

        if (_pointerCaptured)
        {
            ContentHost.ReleaseMouseCapture();
            _pointerCaptured = false;
        }

        e.Handled = true;
    }

    private void ContentHost_LostMouseCapture(object sender, MouseEventArgs e)
    {
        if (!_pointerForwarded)
        {
            _pointerCaptured = false;
            return;
        }

        _session?.MouseUp(_pointerCssX, _pointerCssY, _pointerClickCount);
        _pointerForwarded = false;
        _pointerCaptured = false;
    }

    private bool TryGetCssPointFromDip(Point dipPoint, out double cssX, out double cssY)
    {
        cssX = 0;
        cssY = 0;

        var origin = ContentHost.TranslatePoint(new Point(0, 0), this);
        var x = dipPoint.X - origin.X;
        var y = dipPoint.Y - origin.Y;

        if (x < 0 || y < 0 || x > ContentHost.ActualWidth || y > ContentHost.ActualHeight)
        {
            return false;
        }

        cssX = x / _zoom;
        cssY = y / _zoom;
        return true;
    }

    private void Window_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (_wheelHook.IsRunning)
        {
            return;
        }

        // 钩子不可用时的降级路径：只有悬停滚动能送达本窗口时才有效。
        var hwnd = new WindowInteropHelper(this).Handle;
        if (!NativeMethods.GetWindowRect(hwnd, out var rect))
        {
            return;
        }

        var dpi = VisualTreeHelper.GetDpi(this);
        var local = e.GetPosition(this);
        var screenPoint = new Point(
            rect.Left + local.X * dpi.DpiScaleX,
            rect.Top + local.Y * dpi.DpiScaleY);
        var ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;

        if (OnGlobalWheel(screenPoint, e.Delta, ctrl))
        {
            e.Handled = true;
        }
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState != MouseButtonState.Pressed)
        {
            return;
        }

        try
        {
            DragMove();
        }
        catch (InvalidOperationException)
        {
            // 拖动过程中鼠标释放过快时忽略。
        }
    }

    private void SettingsButton_Click(object sender, RoutedEventArgs e)
    {
        SettingsRequested?.Invoke();
    }

    private void PickButton_Click(object sender, RoutedEventArgs e)
    {
        ShowTabPicker();
    }

    private void ReloadButton_Click(object sender, RoutedEventArgs e)
    {
        _ = ReloadPageAsync();
    }

    private void HideButton_Click(object sender, RoutedEventArgs e)
    {
        Hide();
    }

    private void StatusActionButton_Click(object sender, RoutedEventArgs e)
    {
        _statusAction?.Invoke();
    }

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_allowClose)
        {
            return;
        }

        e.Cancel = true;
        Hide();
    }

    private readonly record struct ViewportInfo(
        double CssWidth,
        double CssHeight,
        double DeviceScaleFactor,
        int PixelWidth,
        int PixelHeight);
}

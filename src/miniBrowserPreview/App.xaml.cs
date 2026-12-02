using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using MiniBrowserPreview.Models;
using MiniBrowserPreview.Services;
using MiniBrowserPreview.Views;

namespace MiniBrowserPreview;

public partial class App : Application
{
    private Mutex? _mutex;
    private EventWaitHandle? _activateEvent;
    private SettingsStore? _store;
    private AppSettings? _settings;
    private BrowserLauncher? _launcher;
    private BrowserWindowService? _windowService;
    private WheelHookService? _wheelHook;
    private HotkeyService? _hotkey;
    private TrayService? _tray;
    private PreviewWindow? _preview;
    private SettingsWindow? _settingsWindow;
    private AboutWindow? _aboutWindow;
    private bool _exiting;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        _mutex = new Mutex(true, @"Local\miniBrowserPreview.SingleInstance", out var isNewInstance);
        if (!isNewInstance)
        {
            try
            {
                EventWaitHandle.OpenExisting(@"Local\miniBrowserPreview.Activate").Set();
            }
            catch
            {
                // 旧实例未就绪时直接退出即可。
            }

            Shutdown();
            return;
        }

        _activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\miniBrowserPreview.Activate");
        ThreadPool.RegisterWaitForSingleObject(
            _activateEvent,
            (_, _) => Dispatcher.BeginInvoke(() => _preview?.ShowPreview()),
            null,
            Timeout.Infinite,
            false);

        _store = new SettingsStore();
        var settings = _settings = _store.Load();
        _launcher = new BrowserLauncher(settings, _store);
        _windowService = new BrowserWindowService(_launcher);
        _wheelHook = new WheelHookService();

        var preview = new PreviewWindow(settings, _store, _launcher, _windowService, _wheelHook);
        _preview = preview;
        MainWindow = preview;
        preview.Show();

        if (!_wheelHook.Start())
        {
            preview.ShowStatus("全局滚轮钩子安装失败，悬停滚动可能不可用。");
        }

        _hotkey = new HotkeyService();
        _hotkey.Pressed += preview.ToggleVisibility;
        _hotkey.ClickTogglePressed += preview.ToggleClickForwarding;
        _hotkey.Register(
            preview,
            settings.HotkeyModifiers,
            settings.HotkeyVirtualKey,
            settings.ClickHotkeyModifiers,
            settings.ClickHotkeyVirtualKey);

        preview.SettingsRequested += OpenSettingsWindow;

        _tray = new TrayService();
        _tray.ToggleRequested += preview.ToggleVisibility;
        _tray.PickTabRequested += () =>
        {
            preview.ShowPreview();
            preview.ShowTabPicker();
        };
        _tray.ReloadRequested += () => _ = preview.ReloadPageAsync();
        _tray.RestartBrowserRequested += () => _ = preview.RestartBrowserAsync();
        _tray.SettingsRequested += OpenSettingsWindow;
        _tray.OpenSettingsRequested += OpenSettingsDirectory;
        _tray.AboutRequested += OpenAboutWindow;
        _tray.ExitRequested += () => _ = ExitAsync();

        _windowService.Start();
        preview.ShowStatus("正在启动浏览器...");

        try
        {
            var result = await _launcher.EnsureRunningAsync();
            if (!result.Success)
            {
                preview.ShowStatus(result.Message, "重试", () => _ = preview.EnsureBrowserAndConnectAsync());
                return;
            }

            await preview.InitializeAsync();
        }
        catch (Exception ex)
        {
            preview.ShowStatus($"启动失败：{ex.Message}", "重试", () => _ = preview.EnsureBrowserAndConnectAsync());
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _aboutWindow?.Close();
        _aboutWindow = null;
        _settingsWindow?.Close();
        _settingsWindow = null;
        _hotkey?.Dispose();
        _hotkey = null;
        _wheelHook?.Dispose();
        _wheelHook = null;
        _tray?.Dispose();
        _tray = null;
        _windowService?.Dispose();
        _windowService = null;
        _activateEvent?.Dispose();
        _activateEvent = null;

        base.OnExit(e);
    }

    private async Task ExitAsync()
    {
        if (_exiting)
        {
            return;
        }

        _exiting = true;

        _aboutWindow?.Close();
        _aboutWindow = null;
        _settingsWindow?.Close();
        _settingsWindow = null;

        _hotkey?.Dispose();
        _hotkey = null;
        _wheelHook?.Dispose();
        _wheelHook = null;
        _tray?.Dispose();
        _tray = null;
        _windowService?.Dispose();
        _windowService = null;

        if (_preview is not null)
        {
            await _preview.ShutdownAsync();
            _preview = null;
        }

        if (_settings is not null)
        {
            _store?.Save(_settings);
        }

        _activateEvent?.Dispose();
        _activateEvent = null;

        if (_mutex is not null)
        {
            try
            {
                _mutex.ReleaseMutex();
            }
            catch
            {
                // 未持有互斥锁时忽略。
            }

            _mutex.Dispose();
            _mutex = null;
        }

        Shutdown();
    }

    private void OpenSettingsWindow()
    {
        if (_settingsWindow is { IsVisible: true })
        {
            _settingsWindow.Activate();
            return;
        }

        if (_settings is null || _store is null || _preview is null || _hotkey is null)
        {
            return;
        }

        var window = new SettingsWindow(_settings, _store, _preview, _hotkey);
        _settingsWindow = window;
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_settingsWindow, window))
            {
                _settingsWindow = null;
            }
        };

        window.Show();
    }

    private void OpenAboutWindow()
    {
        if (_aboutWindow is { IsVisible: true })
        {
            _aboutWindow.Activate();
            return;
        }

        var window = new AboutWindow();
        _aboutWindow = window;
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_aboutWindow, window))
            {
                _aboutWindow = null;
            }
        };

        window.Show();
        window.Activate();
    }

    private void OpenSettingsDirectory()
    {
        try
        {
            var directory = _store?.SettingsDirectory;
            if (string.IsNullOrEmpty(directory))
            {
                return;
            }

            Directory.CreateDirectory(directory);
            Process.Start(new ProcessStartInfo
            {
                FileName = directory,
                UseShellExecute = true,
            });
        }
        catch
        {
            // 打开目录失败时忽略。
        }
    }
}

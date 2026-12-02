using System;
using Forms = System.Windows.Forms;
using Drawing = System.Drawing;

namespace MiniBrowserPreview.Services;

public sealed class TrayService : IDisposable
{
    private readonly Forms.NotifyIcon _icon;
    private readonly Forms.ContextMenuStrip _menu;
    private bool _disposed;

    public TrayService()
    {
        _menu = new Forms.ContextMenuStrip();

        var toggleItem = new Forms.ToolStripMenuItem("显示 / 隐藏预览 (Ctrl+Alt+P)");
        toggleItem.Click += (_, _) => ToggleRequested?.Invoke();

        var pickItem = new Forms.ToolStripMenuItem("选择页面...");
        pickItem.Click += (_, _) => PickTabRequested?.Invoke();

        var reloadItem = new Forms.ToolStripMenuItem("重新加载页面");
        reloadItem.Click += (_, _) => ReloadRequested?.Invoke();

        var restartItem = new Forms.ToolStripMenuItem("重启浏览器");
        restartItem.Click += (_, _) => RestartBrowserRequested?.Invoke();

        var settingsWindowItem = new Forms.ToolStripMenuItem("设置...");
        settingsWindowItem.Click += (_, _) => SettingsRequested?.Invoke();

        var settingsItem = new Forms.ToolStripMenuItem("打开配置目录");
        settingsItem.Click += (_, _) => OpenSettingsRequested?.Invoke();

        var aboutItem = new Forms.ToolStripMenuItem("关于 miniBrowserPreview...");
        aboutItem.Click += (_, _) => AboutRequested?.Invoke();

        var exitItem = new Forms.ToolStripMenuItem("退出");
        exitItem.Click += (_, _) => ExitRequested?.Invoke();

        _menu.Items.AddRange(new Forms.ToolStripItem[]
        {
            toggleItem,
            pickItem,
            new Forms.ToolStripSeparator(),
            reloadItem,
            restartItem,
            new Forms.ToolStripSeparator(),
            settingsWindowItem,
            settingsItem,
            new Forms.ToolStripSeparator(),
            aboutItem,
            new Forms.ToolStripSeparator(),
            exitItem,
        });

        _icon = new Forms.NotifyIcon
        {
            Icon = Drawing.SystemIcons.Application,
            Text = "miniBrowserPreview",
            Visible = true,
            ContextMenuStrip = _menu,
        };
        _icon.DoubleClick += (_, _) => ToggleRequested?.Invoke();
    }

    public event Action? ToggleRequested;

    public event Action? PickTabRequested;

    public event Action? ReloadRequested;

    public event Action? RestartBrowserRequested;

    public event Action? SettingsRequested;

    public event Action? OpenSettingsRequested;

    public event Action? AboutRequested;

    public event Action? ExitRequested;

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _icon.Visible = false;
        _icon.Dispose();
        _menu.Dispose();
    }
}

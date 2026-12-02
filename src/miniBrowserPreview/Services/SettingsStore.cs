using System;
using System.IO;
using System.Text.Json;
using MiniBrowserPreview.Models;

namespace MiniBrowserPreview.Services;

public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    public SettingsStore()
    {
        SettingsDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "miniBrowserPreview");
        SettingsPath = Path.Combine(SettingsDirectory, "settings.json");
    }

    public string SettingsDirectory { get; }

    public string SettingsPath { get; }

    public AppSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                var json = File.ReadAllText(SettingsPath);
                var settings = JsonSerializer.Deserialize<AppSettings>(json, Options);
                if (settings is not null)
                {
                    return Normalize(settings);
                }
            }
        }
        catch
        {
            // 设置文件损坏时回落到默认值。
        }

        return new AppSettings();
    }

    public void Save(AppSettings settings)
    {
        try
        {
            Directory.CreateDirectory(SettingsDirectory);
            var json = JsonSerializer.Serialize(settings, Options);
            File.WriteAllText(SettingsPath, json);
        }
        catch
        {
            // 设置保存失败不应影响主流程。
        }
    }

    private static AppSettings Normalize(AppSettings settings)
    {
        settings.DebugPort = settings.DebugPort is > 0 and < 65536 ? settings.DebugPort : 9333;
        settings.Zoom = Math.Clamp(settings.Zoom, 0.5, 3.0);
        settings.PreviewOpacity = Math.Clamp(settings.PreviewOpacity, 0.2, 1.0);

        settings.HotkeyModifiers &= 0x000Fu;
        if (settings.HotkeyModifiers == 0 || settings.HotkeyVirtualKey is 0 or > 0xFF)
        {
            settings.HotkeyModifiers = 0x0003;
            settings.HotkeyVirtualKey = 0x50;
        }

        settings.ClickHotkeyModifiers &= 0x000Fu;
        if (settings.ClickHotkeyModifiers == 0 || settings.ClickHotkeyVirtualKey is 0 or > 0xFF)
        {
            settings.ClickHotkeyModifiers = 0x0003;
            settings.ClickHotkeyVirtualKey = 0x4C;
        }

        if (settings.HotkeyModifiers == settings.ClickHotkeyModifiers &&
            settings.HotkeyVirtualKey == settings.ClickHotkeyVirtualKey)
        {
            settings.ClickHotkeyModifiers = 0x0003;
            settings.ClickHotkeyVirtualKey = 0x4C;
            if (settings.HotkeyModifiers == settings.ClickHotkeyModifiers &&
                settings.HotkeyVirtualKey == settings.ClickHotkeyVirtualKey)
            {
                settings.ClickHotkeyVirtualKey = 0x4D;
            }
        }
        settings.JpegQuality = Math.Clamp(settings.JpegQuality, 20, 95);
        settings.MaxFps = Math.Clamp(settings.MaxFps, 1, 60);
        settings.ScrollStepPx = Math.Clamp(settings.ScrollStepPx, 20, 400);
        settings.PreviewWidth = Math.Max(settings.PreviewWidth, 200);
        settings.PreviewHeight = Math.Max(settings.PreviewHeight, 140);
        return settings;
    }
}

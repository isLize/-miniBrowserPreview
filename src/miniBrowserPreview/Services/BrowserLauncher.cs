using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MiniBrowserPreview.Models;

namespace MiniBrowserPreview.Services;

public sealed record BrowserLaunchResult(bool Success, string Message, string? BrowserVersion);

public sealed class BrowserLauncher
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private readonly AppSettings _settings;
    private readonly SettingsStore _store;
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(2) };

    public BrowserLauncher(AppSettings settings, SettingsStore store)
    {
        _settings = settings;
        _store = store;

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        ProfileDirectory = Path.Combine(localAppData, "miniBrowserPreview", "EdgeProfile");
    }

    public string ProfileDirectory { get; }

    public int BrowserPid { get; private set; }

    public string Endpoint => $"http://127.0.0.1:{_settings.DebugPort}";

    public async Task<BrowserLaunchResult> EnsureRunningAsync()
    {
        var version = await GetBrowserVersionAsync();
        if (version is not null)
        {
            RestorePidFromSettings();
            return new BrowserLaunchResult(true, "浏览器已在运行", version);
        }

        var executable = BrowserLocator.FindEdgeExecutable();
        if (executable is null)
        {
            return new BrowserLaunchResult(false,
                "未找到 Microsoft Edge。本工具仅支持 Edge，请确认已安装。", null);
        }

        Directory.CreateDirectory(ProfileDirectory);

        Process? process;
        try
        {
            process = Process.Start(new ProcessStartInfo
            {
                FileName = executable,
                Arguments = BuildArguments(),
                UseShellExecute = false,
                WorkingDirectory = Path.GetDirectoryName(executable) ?? Environment.CurrentDirectory,
            });
        }
        catch (Exception ex)
        {
            return new BrowserLaunchResult(false, $"启动浏览器失败：{ex.Message}", null);
        }

        if (process is not null)
        {
            BrowserPid = process.Id;
            _settings.BrowserPid = BrowserPid;
            _store.Save(_settings);
        }

        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (DateTime.UtcNow < deadline)
        {
            await Task.Delay(300);
            version = await GetBrowserVersionAsync();
            if (version is not null)
            {
                return new BrowserLaunchResult(true, "浏览器已启动", version);
            }
        }

        return new BrowserLaunchResult(false,
            $"浏览器调试端点未就绪（端口 {_settings.DebugPort} 可能被占用或浏览器启动被拦截）。", null);
    }

    public async Task<BrowserLaunchResult> RestartAsync()
    {
        KillOwnedBrowser();
        BrowserPid = 0;
        _settings.BrowserPid = 0;
        _store.Save(_settings);

        await Task.Delay(500);
        return await EnsureRunningAsync();
    }

    public async Task<string?> GetBrowserVersionAsync()
    {
        try
        {
            var json = await _http.GetStringAsync($"{Endpoint}/json/version");
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.TryGetProperty("Browser", out var browser))
            {
                return browser.GetString();
            }

            return "unknown";
        }
        catch
        {
            return null;
        }
    }

    public async Task<List<BrowserTab>> GetTargetsAsync()
    {
        var tabs = new List<BrowserTab>();
        try
        {
            var json = await _http.GetStringAsync($"{Endpoint}/json/list");
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                return tabs;
            }

            foreach (var item in document.RootElement.EnumerateArray())
            {
                var type = GetString(item, "type");
                var wsUrl = GetString(item, "webSocketDebuggerUrl");
                var url = GetString(item, "url");
                var id = GetString(item, "id");
                if (!string.Equals(type, "page", StringComparison.Ordinal) ||
                    string.IsNullOrWhiteSpace(wsUrl) ||
                    string.IsNullOrWhiteSpace(id) ||
                    url.StartsWith("devtools://", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                tabs.Add(new BrowserTab(id, GetString(item, "title"), url, wsUrl));
            }
        }
        catch
        {
            // 端点不可用时返回空列表，由调用方展示错误态。
        }

        return tabs;
    }

    private static string GetString(JsonElement element, string name)
    {
        return element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;
    }

    private string BuildArguments()
    {
        var builder = new StringBuilder();
        builder.Append($"--remote-debugging-port={_settings.DebugPort} ");
        builder.Append($"--user-data-dir=\"{ProfileDirectory}\" ");
        builder.Append("--no-first-run --no-default-browser-check --remote-allow-origins=* ");
        builder.Append("--disable-backgrounding-occluded-windows --disable-renderer-backgrounding ");
        builder.Append("--disable-background-timer-throttling ");
        builder.Append("--disable-features=CalculateNativeWinOcclusion ");
        builder.Append("--disable-session-crashed-bubble --hide-crash-restore-bubble");
        return builder.ToString();
    }

    private void RestorePidFromSettings()
    {
        if (_settings.BrowserPid <= 0)
        {
            return;
        }

        try
        {
            var process = Process.GetProcessById(_settings.BrowserPid);
            if (!process.HasExited &&
                process.ProcessName.Contains("msedge", StringComparison.OrdinalIgnoreCase))
            {
                BrowserPid = process.Id;
            }
        }
        catch
        {
            // PID 已失效，忽略。
        }
    }

    private void KillOwnedBrowser()
    {
        var pid = BrowserPid > 0 ? BrowserPid : _settings.BrowserPid;
        if (pid <= 0)
        {
            return;
        }

        try
        {
            var process = Process.GetProcessById(pid);
            if (process.HasExited ||
                !process.ProcessName.Contains("msedge", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            process.Kill(entireProcessTree: true);
            process.WaitForExit(5000);
        }
        catch
        {
            // 进程可能已退出。
        }
    }
}

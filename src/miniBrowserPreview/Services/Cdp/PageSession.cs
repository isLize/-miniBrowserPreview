using System;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace MiniBrowserPreview.Services.Cdp;

public enum SessionState
{
    Connecting,
    Connected,
    Disconnected,
}

public sealed class PageSession : IAsyncDisposable
{
    private CdpClient? _client;
    private bool _screencasting;

    public event Action<byte[]>? FrameReceived;

    public event Action<SessionState>? StateChanged;

    public bool IsStreaming => _screencasting && _client is { IsConnected: true };

    public async Task AttachAsync(string webSocketDebuggerUrl, CancellationToken cancellationToken = default)
    {
        StateChanged?.Invoke(SessionState.Connecting);

        var client = new CdpClient();
        client.EventReceived += OnEventReceived;
        client.Disconnected += () => StateChanged?.Invoke(SessionState.Disconnected);

        await client.ConnectAsync(new Uri(webSocketDebuggerUrl), cancellationToken);
        await client.SendAsync("Page.enable", null, cancellationToken: cancellationToken);
        await client.SendAsync("Emulation.setFocusEmulationEnabled", new { enabled = true },
            cancellationToken: cancellationToken);

        _client = client;
        StateChanged?.Invoke(SessionState.Connected);
    }

    public async Task ApplyViewportAsync(
        double cssWidth,
        double cssHeight,
        double deviceScaleFactor,
        CancellationToken cancellationToken = default)
    {
        if (_client is null)
        {
            return;
        }

        await _client.SendAsync("Emulation.setDeviceMetricsOverride", new
        {
            width = (int)Math.Round(cssWidth),
            height = (int)Math.Round(cssHeight),
            deviceScaleFactor,
            mobile = false,
        }, cancellationToken: cancellationToken);
    }

    public async Task ClearViewportOverrideAsync(CancellationToken cancellationToken = default)
    {
        if (_client is null)
        {
            return;
        }

        await _client.SendAsync("Emulation.clearDeviceMetricsOverride", null,
            cancellationToken: cancellationToken);
    }

    public async Task StartScreencastAsync(
        int maxWidth,
        int maxHeight,
        int quality,
        CancellationToken cancellationToken = default)
    {
        if (_client is null)
        {
            return;
        }

        if (_screencasting)
        {
            await StopScreencastAsync(cancellationToken);
        }

        await _client.SendAsync("Page.startScreencast", new
        {
            format = "jpeg",
            quality,
            maxWidth,
            maxHeight,
            everyNthFrame = 1,
        }, cancellationToken: cancellationToken);

        _screencasting = true;
    }

    public async Task StopScreencastAsync(CancellationToken cancellationToken = default)
    {
        if (_client is null || !_screencasting)
        {
            return;
        }

        _screencasting = false;
        try
        {
            await _client.SendAsync("Page.stopScreencast", null, 3000, cancellationToken);
        }
        catch
        {
            // 推流可能已随页面一起结束。
        }
    }

    public void Wheel(double xCss, double yCss, double deltaY)
    {
        if (_client is null || !_screencasting)
        {
            return;
        }

        _ = SendWheelAsync(_client, xCss, yCss, deltaY);
    }

    public void MouseMove(double xCss, double yCss)
    {
        SendMouse("mouseMoved", xCss, yCss, "none", 0, 0);
    }

    public void MouseDown(double xCss, double yCss, int clickCount)
    {
        SendMouse("mousePressed", xCss, yCss, "left", 1, Math.Max(1, clickCount));
    }

    public void MouseUp(double xCss, double yCss, int clickCount)
    {
        SendMouse("mouseReleased", xCss, yCss, "left", 0, Math.Max(1, clickCount));
    }

    public async Task ReloadAsync(CancellationToken cancellationToken = default)
    {
        if (_client is null)
        {
            return;
        }

        await _client.SendAsync("Page.reload", new { ignoreCache = false },
            cancellationToken: cancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        var client = _client;
        _client = null;
        _screencasting = false;

        if (client is null)
        {
            return;
        }

        client.EventReceived -= OnEventReceived;
        await client.DisposeAsync();
    }

    private void SendMouse(string type, double x, double y, string button, int buttons, int clickCount)
    {
        if (_client is null || !_screencasting)
        {
            return;
        }

        _ = SendMouseAsync(_client, type, x, y, button, buttons, clickCount);
    }

    private async Task SendMouseAsync(
        CdpClient client,
        string type,
        double x,
        double y,
        string button,
        int buttons,
        int clickCount)
    {
        try
        {
            await client.SendAsync("Input.dispatchMouseEvent", new
            {
                type,
                x,
                y,
                button,
                buttons,
                clickCount,
                modifiers = 0,
            }, 3000);
        }
        catch
        {
            // 单次点击失败不影响后续操作。
        }
    }

    private async Task SendWheelAsync(CdpClient client, double x, double y, double deltaY)
    {
        try
        {
            await client.SendAsync("Input.dispatchMouseEvent", new
            {
                type = "mouseWheel",
                x,
                y,
                deltaX = 0,
                deltaY,
                modifiers = 0,
                button = "none",
                clickCount = 0,
            }, 3000);
        }
        catch
        {
            // 单次滚轮失败不影响后续操作。
        }
    }

    private void OnEventReceived(string method, JsonElement parameters)
    {
        if (method != "Page.screencastFrame" || parameters.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        try
        {
            if (!parameters.TryGetProperty("data", out var dataElement) ||
                !parameters.TryGetProperty("sessionId", out var sessionElement))
            {
                return;
            }

            var base64 = dataElement.GetString();
            var frameSessionId = sessionElement.GetInt32();

            _ = AckFrameAsync(frameSessionId);

            if (string.IsNullOrEmpty(base64))
            {
                return;
            }

            var bytes = Convert.FromBase64String(base64);
            FrameReceived?.Invoke(bytes);
        }
        catch
        {
            // 单帧解析失败时丢弃该帧。
        }
    }

    private async Task AckFrameAsync(int frameSessionId)
    {
        var client = _client;
        if (client is null)
        {
            return;
        }

        try
        {
            await client.SendAsync("Page.screencastFrameAck", new { sessionId = frameSessionId }, 3000);
        }
        catch
        {
            // 连接断开时忽略。
        }
    }
}

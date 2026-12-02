using System;
using System.Collections.Generic;
using System.IO;
using System.Net.WebSockets;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace MiniBrowserPreview.Services.Cdp;

public sealed class CdpException : Exception
{
    public CdpException(string message) : base(message)
    {
    }
}

public sealed class CdpClient : IAsyncDisposable
{
    private readonly ClientWebSocket _socket = new();
    private readonly Dictionary<int, TaskCompletionSource<JsonElement>> _pending = new();
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly CancellationTokenSource _receiveCts = new();

    private int _nextId;
    private Task? _receiveTask;

    public event Action<string, JsonElement>? EventReceived;

    public event Action? Disconnected;

    public bool IsConnected => _socket.State == WebSocketState.Open;

    public async Task ConnectAsync(Uri uri, CancellationToken cancellationToken = default)
    {
        _socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
        await _socket.ConnectAsync(uri, cancellationToken);
        _receiveTask = Task.Run(() => ReceiveLoopAsync(_receiveCts.Token));
    }

    public async Task<JsonElement> SendAsync(
        string method,
        object? parameters = null,
        int timeoutMs = 10000,
        CancellationToken cancellationToken = default)
    {
        if (_socket.State != WebSocketState.Open)
        {
            throw new CdpException("调试连接已断开。");
        }

        var id = Interlocked.Increment(ref _nextId);
        var completion = new TaskCompletionSource<JsonElement>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        lock (_pending)
        {
            _pending[id] = completion;
        }

        var payload = new Dictionary<string, object?>
        {
            ["id"] = id,
            ["method"] = method,
        };
        if (parameters is not null)
        {
            payload["params"] = parameters;
        }

        try
        {
            await SendRawAsync(JsonSerializer.SerializeToUtf8Bytes(payload), cancellationToken);

            var timeout = Task.Delay(timeoutMs, cancellationToken);
            var finished = await Task.WhenAny(completion.Task, timeout);
            if (finished != completion.Task)
            {
                cancellationToken.ThrowIfCancellationRequested();
                throw new TimeoutException($"CDP 调用超时：{method}");
            }

            return await completion.Task;
        }
        finally
        {
            lock (_pending)
            {
                _pending.Remove(id);
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        _receiveCts.Cancel();

        try
        {
            if (_socket.State == WebSocketState.Open)
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
                await _socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", cts.Token);
            }
        }
        catch
        {
            // 连接已关闭。
        }

        if (_receiveTask is not null)
        {
            try
            {
                await _receiveTask.WaitAsync(TimeSpan.FromSeconds(1));
            }
            catch
            {
                // 忽略收尾异常。
            }
        }

        _socket.Dispose();
        _sendLock.Dispose();
        _receiveCts.Dispose();

        FailPending(new CdpException("调试连接已关闭。"));
    }

    private async Task SendRawAsync(byte[] bytes, CancellationToken cancellationToken)
    {
        await _sendLock.WaitAsync(cancellationToken);
        try
        {
            await _socket.SendAsync(bytes, WebSocketMessageType.Text, true, cancellationToken);
        }
        finally
        {
            _sendLock.Release();
        }
    }

    private async Task ReceiveLoopAsync(CancellationToken cancellationToken)
    {
        var buffer = new byte[64 * 1024];
        using var message = new MemoryStream();

        try
        {
            while (!cancellationToken.IsCancellationRequested && _socket.State == WebSocketState.Open)
            {
                message.SetLength(0);
                WebSocketReceiveResult result;

                do
                {
                    result = await _socket.ReceiveAsync(buffer, cancellationToken);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        return;
                    }

                    message.Write(buffer, 0, result.Count);
                }
                while (!result.EndOfMessage);

                if (message.Length == 0)
                {
                    continue;
                }

                Dispatch(message.ToArray());
            }
        }
        catch
        {
            // 连接异常，统一按断开处理。
        }
        finally
        {
            FailPending(new CdpException("调试连接已断开。"));
            Disconnected?.Invoke();
        }
    }

    private void Dispatch(byte[] payload)
    {
        try
        {
            using var document = JsonDocument.Parse(payload);
            var root = document.RootElement;

            if (root.TryGetProperty("id", out var idElement) && idElement.TryGetInt32(out var id))
            {
                CompleteRequest(id, root);
                return;
            }

            if (root.TryGetProperty("method", out var methodElement))
            {
                var method = methodElement.GetString() ?? string.Empty;
                var parameters = root.TryGetProperty("params", out var paramsElement)
                    ? paramsElement.Clone()
                    : default;

                EventReceived?.Invoke(method, parameters);
            }
        }
        catch
        {
            // 非法消息直接忽略。
        }
    }

    private void CompleteRequest(int id, JsonElement root)
    {
        TaskCompletionSource<JsonElement>? completion;
        lock (_pending)
        {
            if (!_pending.Remove(id, out completion))
            {
                return;
            }
        }

        if (root.TryGetProperty("error", out var error))
        {
            var message = error.TryGetProperty("message", out var messageElement)
                ? messageElement.GetString()
                : "未知错误";
            completion.TrySetException(new CdpException(message ?? "未知错误"));
            return;
        }

        completion.TrySetResult(root.TryGetProperty("result", out var result)
            ? result.Clone()
            : default);
    }

    private void FailPending(Exception exception)
    {
        List<TaskCompletionSource<JsonElement>> pending;
        lock (_pending)
        {
            pending = new List<TaskCompletionSource<JsonElement>>(_pending.Values);
            _pending.Clear();
        }

        foreach (var completion in pending)
        {
            completion.TrySetException(exception);
        }
    }
}

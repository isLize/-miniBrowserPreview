namespace MiniBrowserPreview.Models;

public sealed class BrowserTab
{
    public BrowserTab(string id, string title, string url, string webSocketDebuggerUrl)
    {
        Id = id;
        Title = title;
        Url = url;
        WebSocketDebuggerUrl = webSocketDebuggerUrl;
    }

    public string Id { get; }

    public string Title { get; }

    public string Url { get; }

    public string WebSocketDebuggerUrl { get; }

    public string DisplayTitle => string.IsNullOrWhiteSpace(Title) ? Url : Title;

    public override string ToString() => DisplayTitle;
}

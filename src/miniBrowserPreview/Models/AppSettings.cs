namespace MiniBrowserPreview.Models;

public sealed class AppSettings
{
    public int DebugPort { get; set; } = 9333;

    public double PreviewX { get; set; } = -1;

    public double PreviewY { get; set; } = -1;

    public double PreviewWidth { get; set; } = 420;

    public double PreviewHeight { get; set; } = 300;

    public double Zoom { get; set; } = 1.0;

    public double PreviewOpacity { get; set; } = 1.0;

    public uint HotkeyModifiers { get; set; } = 0x0003;

    public uint HotkeyVirtualKey { get; set; } = 0x50;

    public uint ClickHotkeyModifiers { get; set; } = 0x0003;

    public uint ClickHotkeyVirtualKey { get; set; } = 0x4C;

    public int JpegQuality { get; set; } = 70;

    public int MaxFps { get; set; } = 25;

    public int ScrollStepPx { get; set; } = 100;

    public bool PauseWhenBrowserForeground { get; set; } = true;

    public bool EnableClickForwarding { get; set; } = true;

    public string? LastTargetId { get; set; }

    public int BrowserPid { get; set; }
}

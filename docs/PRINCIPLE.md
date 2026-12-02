# 工作原理与实现细节

本文说明 miniBrowserPreview 为什么能在 Edge 位于后台时持续显示页面，以及滚动、缩放、改大小、不透明度和热键分别是怎么落到真实标签页上的。

## 1. 目标与硬约束

**目标**：镜像你正在使用的真实 Edge 标签页，而不是重新打开一个页面。因此页面状态、滚动位置与预览专用 Edge 配置目录里的登录态都是同一个（**不是**日常 Edge 的登录态）。

三个硬约束决定了架构：

1. **Chrome/Edge 136+ 的调试端口限制**：在默认用户数据目录下，`--remote-debugging-port` 会被忽略。必须给预览实例一个独立的 `--user-data-dir`。
2. **最小化窗口没有绘制表面**：Windows 一旦把窗口最小化，浏览器合成器就停止产帧，任何截图或推流方案都会超时。
3. **不能移动用户的浏览器**：应用只负责预览，不替用户决定浏览器放在哪、是否被遮挡。

因此：

- 画面走 **CDP `Page.startScreencast`**，不截屏。
- 浏览器被遮挡时，靠启动参数关闭 Chromium 的遮挡检测与后台节流，让它继续渲染。
- 真正最小化时，预览暂停并提示；应用不会把浏览器移出屏幕。

## 2. 总体数据流

```mermaid
flowchart LR
    E["Edge 调试实例<br/>--remote-debugging-port=9333"] -->|"Page.startScreencast<br/>JPEG 帧"| C["CDP 会话<br/>WebSocket"]
    C -->|"最新帧"| P["WPF 悬浮窗<br/>Topmost + 不透明度"]
    P -->|"滚轮 / 缩放"| C
    C -->|"Input / Emulation"| E
    H["全局滚轮钩子<br/>WH_MOUSE_LL"] --> P
    S["设置 / 热键<br/>RegisterHotKey"] --> P
```

一次完整的帧循环：

```mermaid
sequenceDiagram
    participant App as miniBrowserPreview
    participant Edge as Edge CDP
    App->>Edge: Page.enable
    App->>Edge: Emulation.setFocusEmulationEnabled(true)
    App->>Edge: Emulation.setDeviceMetricsOverride(width, height, dsf)
    App->>Edge: Page.startScreencast(jpeg, quality, maxWidth, maxHeight)
    loop 每帧
        Edge-->>App: Page.screencastFrame(base64 JPEG)
        App-->>Edge: Page.screencastFrameAck(sessionId)
        App->>App: 解码并显示最新帧
    end
    App->>Edge: Input.dispatchMouseEvent(mouseWheel)
    App->>Edge: Emulation.setDeviceMetricsOverride(zoom)
```

## 3. 启动与连接

启动顺序（`App.xaml.cs`）：

1. 单实例 `Mutex`。重复启动会通知已有实例显示悬浮窗，然后退出。
2. 读取 `%APPDATA%\miniBrowserPreview\settings.json`；文件不存在则使用默认值。
3. 显示悬浮窗，注册全局热键和全局滚轮钩子。
4. `BrowserLauncher.EnsureRunningAsync()` 探测 `http://127.0.0.1:9333/json/version`：
   - 已有端点：直接复用；
   - 没有端点：定位 Edge，创建专用配置目录并启动。
5. `GET /json/list` 枚举 `type == "page"` 的标签页，连接其 `webSocketDebuggerUrl`。
6. `PageSession.AttachAsync()`：`Page.enable`、`Emulation.setFocusEmulationEnabled(true)`，让失焦页面继续运行。

### 3.1 启动参数

| 参数 | 作用 |
|---|---|
| `--remote-debugging-port=9333` | 打开 CDP 的本地调试端口 |
| `--user-data-dir=...\miniBrowserPreview\EdgeProfile` | 独立配置目录，满足 Chrome/Edge 136+ 的调试限制 |
| `--remote-allow-origins=*` | 允许原生 WebSocket 客户端连接（本项目的 `ClientWebSocket` 不带 Origin，加上更稳） |
| `--disable-backgrounding-occluded-windows` | 被遮挡时不降低窗口优先级 |
| `--disable-renderer-backgrounding` | 不在后台时降低渲染进程优先级 |
| `--disable-background-timer-throttling` | 不节流后台定时器 |
| `--disable-features=CalculateNativeWinOcclusion` | 关闭 Chromium 的原生遮挡检测，被盖住也继续绘制 |
| `--no-first-run` / `--no-default-browser-check` | 跳过首次运行/默认浏览器提示 |
| `--disable-session-crashed-bubble` / `--hide-crash-restore-bubble` | 避免崩溃恢复气泡遮挡 |

> 端口只监听回环地址；专用配置目录与日常浏览器隔离，首次需要单独登录，详见 §3.2。

### 3.2 专用配置目录与登录态

Chrome/Edge 136+ 出于安全考虑，在默认用户数据目录下会忽略 `--remote-debugging-port`，因此预览实例必须使用独立的 `--user-data-dir`：

```text
%LOCALAPPDATA%\miniBrowserPreview\EdgeProfile
```

这是一个完整的 Edge 配置目录，拥有独立的 Cookie、localStorage、缓存、扩展和历史记录：

- 第一次需要登录时，请在应用打开的 Edge 窗口里完成登录；预览窗目前只转发左键点击，不能输入账号密码；
- 登录态保存在该目录中，后续启动继续有效；
- 公开页面不需要登录；
- 应用不会读取、复制或同步日常 Edge 的 Cookie，也没有云端或遥测；
- 想换账号或清空登录：退出应用并关闭预览 Edge，删除该目录，下次重新登录。

为什么不复用日常配置：

- 默认用户数据目录下调试端口会被浏览器忽略；
- 日常 Edge 正在运行时会锁住配置目录；
- 直接复制 Chrome/Edge 配置目录不受官方支持，可能遇到锁文件、DPAPI 加密 Cookie、缓存损坏等问题。

> 调试端口只监听回环地址；配置目录中的 Cookie 属于敏感数据，请按敏感数据处理。

## 4. 实时画面

### 4.1 取帧

```json
{
  "method": "Page.startScreencast",
  "params": {
    "format": "jpeg",
    "quality": 70,
    "maxWidth": 418,
    "maxHeight": 270,
    "everyNthFrame": 1
  }
}
```

- 每一帧以 `Page.screencastFrame` 事件到达，内容是 base64 JPEG。
- **必须回 `Page.screencastFrameAck`**，参数是事件里的 `sessionId`；不回 ACK，浏览器会停止继续推送。
- 帧的像素尺寸由「CSS 视口 × deviceScaleFactor」决定，见下一节。

### 4.2 帧管线

```text
WebSocket 接收线程
  → 解析 JSON / base64 解码
  → 线程池 JPEG 解码为冻结的 BitmapSource
  → 只保留“最新帧”
UI 定时器（MaxFps，默认 25）
  → 取最新帧赋给 Image
  → 解码忙时直接丢弃旧帧，避免排队
```

- 收到帧立刻 ACK，不等待解码完成。
- 静态页面本身不产帧，空闲时几乎没有传输开销；视频/动画/滚动时才持续刷新。
- `JpegQuality` 默认 70，`MaxFps` 默认 25，可在设置文件中调整。

### 4.3 为什么不用其他方案

| 方案 | 问题 |
|---|---|
| `PrintWindow` / BitBlt 截屏 | 被遮挡或最小化时返回黑帧/旧帧；无法只取页面内容 |
| DWM 窗口缩略图 | 最小化后不刷新；会带浏览器边框/地址栏；缩放只能改真实浏览器 |
| 扩展 `chrome.tabCapture` | 需要安装扩展；最小化同样停止；分发成本高 |
| **CDP screencast** | **只取页面内容、可精确注入输入、跨 Chromium 通用** |

## 5. 视口与缩放

### 5.1 视口公式

设：

- `W_dip`、`H_dip`：悬浮窗内容区的 DIP 尺寸（去掉标题栏和边框）
- `zoom`：缩放倍数
- `dpi`：当前屏幕缩放（100% = 1.0）

下发：

```text
cssWidth        = W_dip / zoom
cssHeight       = H_dip / zoom
deviceScaleFactor = dpi * zoom
framePixels     = cssWidth * deviceScaleFactor = W_dip * dpi
```

因此帧的物理像素尺寸始终等于内容区的物理像素，缩放只改变页面排版，不会让画面变糊。

**示例**：420×300 的悬浮窗，内容区 418×270，100% 时页面视口就是 418×270；缩放到 110% 后视口变为 380×245，`devicePixelRatio = 1.1`。

### 5.2 改大小

- `SizeChanged` 防抖 150ms。
- 重新下发 `Emulation.setDeviceMetricsOverride`。
- 如果内容区物理像素尺寸变了，`Page.stopScreencast` + `Page.startScreencast` 更新 `maxWidth/maxHeight`。

### 5.3 浏览器回到前台

预览会实时改写该标签页的模拟视口。如果用户切回浏览器直接看，页面会保持预览尺寸，体验很怪。因此每 500ms 检查前台窗口：

- 浏览器在前台：停止 screencast，`Emulation.clearDeviceMetricsOverride`，提示“浏览器正在前台使用”；
- 浏览器回到后台：重新下发视口并恢复推流。

## 6. 输入

### 6.1 无焦点滚轮

Windows 默认把滚轮消息发给焦点窗口。悬浮窗通常不是焦点，所以使用全局低级鼠标钩子 `WH_MOUSE_LL`：

1. 收到 `WM_MOUSEWHEEL`；
2. 光标在悬浮窗矩形内才处理；
3. `GetAsyncKeyState(VK_CONTROL)` 判断 Ctrl 是否按下；
4. 光标坐标换算成页面 CSS 坐标：

```text
cssX = (光标DIP_X - 内容区原点_X) / zoom
cssY = (光标DIP_Y - 内容区原点_Y) / zoom
```

5. 调用 `Input.dispatchMouseEvent`：

```json
{
  "type": "mouseWheel",
  "x": 123,
  "y": 45,
  "deltaX": 0,
  "deltaY": -100,
  "modifiers": 0,
  "button": "none"
}
```

6. 返回 `1` 吞掉这次滚轮，避免背后的应用也被滚动。

一格滚轮默认滚动 100 CSS 像素，可通过 `ScrollStepPx` 调整。

### 6.2 Ctrl+滚轮缩放

- 钩子读到 Ctrl 后不发送滚轮，而是修改本地 `zoom`（50%–300%，步进 1.1 倍）。
- 重新下发视口（见 §5.1）。
- 悬浮窗右上角短暂显示百分比。

### 6.3 点击转发

左键点击开关有独立全局热键（默认 `Ctrl+Alt+L`，可在设置中修改），切换后立即写入配置并在悬浮窗提示。内容区（标题栏、边缘缩放区之外）的 WPF 左键事件会映射成 CDP 鼠标事件：

- `PreviewMouseLeftButtonDown` → `mouseMoved` + `mousePressed`，`buttons=1`，`clickCount` 取自 WPF 的 `ClickCount`（双击时为 2）。
- `PreviewMouseLeftButtonUp` → `mouseReleased`，`buttons=0`。
- 按下时捕获鼠标（`CaptureMouse`）；如果鼠标在窗口外释放，`LostMouseCapture` 会补发 release，避免页面卡在按下状态。
- 坐标换算与滚轮相同：`css = (光标DIP - 内容区原点) / zoom`。
- 设置项 `EnableClickForwarding` 控制是否转发，默认开启。

双击不需要额外计时：WPF 第二次按下时 `ClickCount=2`，直接把 `clickCount=2` 发给页面即可触发 `dblclick`。

### 6.4 当前不转发的内容

- 只转发左键单击/双击；右键、拖拽选择、键盘输入暂不转发。
- 点击打开的新标签页不会自动切换预览，需要去「选页」选择。
- 输入框获得焦点后无法打字，因为还没有做键盘转发和中文输入法处理。

## 7. 悬浮窗

- **置顶**：WPF `Topmost=true`；额外设置 `WS_EX_TOOLWINDOW`，让它不出现在 Alt+Tab 和任务栏里。
- **无边框**：`WindowStyle=None`，标题区 28px 用于拖动（`DragMove()`）。
- **整窗不透明度**：`AllowsTransparency=True` + `Window.Opacity`。
  - WPF 不允许在运行时给普通窗口加 `WS_EX_LAYERED`，手动加会被 WPF 拒绝；
  - 透明窗方案由 WPF 自己管理合成，20%–100% 都可用。
- **边框缩放**：透明窗下 `WindowChrome` 的边缘缩放不可靠，因此自行处理 `WM_NCHITTEST`：
  - 光标距边缘 6px（按 DPI 缩放）内返回 `HTLEFT/HTRIGHT/HTTOP/HTBOTTOM` 或四角；
  - 其余区域交给 WPF 正常命中测试，标题栏拖动和按钮点击不受影响。
- **DPI**：manifest 声明 PerMonitorV2；`VisualTreeHelper.GetDpi()` 用于计算物理像素和 `deviceScaleFactor`。

## 8. 最小化、遮挡与屏幕外

| 场景 | 行为 |
|---|---|
| 浏览器被其他窗口遮挡 | 启动参数关闭遮挡检测，继续渲染，预览正常刷新 |
| 浏览器失去焦点但没有最小化 | 正常刷新；只有“浏览器在前台”才暂停 |
| 浏览器真正最小化 | 系统不再提供绘制表面，暂停推流并显示提示；恢复窗口后自动继续 |
| 浏览器窗口位置在屏幕外 | 启动时把窗口移回屏幕内 `(100,100)`，不激活、不改尺寸 |
| 应用退出 | 不改变浏览器窗口状态 |

应用**不会**把浏览器停靠到屏幕外。是否遮挡、是否最小化完全由用户决定。

## 9. 设置与热键

配置文件：`%APPDATA%\miniBrowserPreview\settings.json`

| 字段 | 说明 |
|---|---|
| `DebugPort` | 调试端口，默认 9333 |
| `PreviewWidth/Height/X/Y` | 悬浮窗位置与尺寸（DIP） |
| `Zoom` | 当前缩放，0.5–3.0 |
| `PreviewOpacity` | 整窗不透明度，0.2–1.0 |
| `HotkeyModifiers` | 显示/隐藏热键的 Win32 修饰键位掩码：Alt=1, Ctrl=2, Shift=4, Win=8 |
| `HotkeyVirtualKey` | 显示/隐藏热键虚拟键码，默认 0x50（P） |
| `ClickHotkeyModifiers` | 左键点击开关热键的修饰键位掩码，默认 3（Ctrl+Alt） |
| `ClickHotkeyVirtualKey` | 左键点击开关热键虚拟键码，默认 0x4C（L） |
| `JpegQuality` / `MaxFps` | 帧质量与帧率上限 |
| `ScrollStepPx` | 一格滚轮滚动的 CSS 像素，默认 100 |
| `PauseWhenBrowserForeground` | 浏览器在前台时是否暂停预览，默认 true |
| `EnableClickForwarding` | 是否转发左键单击/双击，默认 true |
| `LastTargetId` | 上次预览的标签页，下次优先恢复 |
| `BrowserPid` | 本应用启动的浏览器进程 PID |

### 热键

- 两个全局热键都通过 `RegisterHotKey` 注册到悬浮窗句柄：
  - 显示/隐藏：默认 `Ctrl+Alt+P`；
  - 左键点击开关：默认 `Ctrl+Alt+L`。
- 设置窗口录制时要求至少一个修饰键（Ctrl/Alt/Shift/Win），Esc 取消；两个热键不能相同。
- 保存时先注销旧键，再注册新键；只要其中一个失败就回滚两个旧键，并提示“可能已被其他程序占用”。
- 左键点击开关热键会立即切换并写入配置，同时在悬浮窗显示“左键点击已开启/已关闭”。

### 设置保存

- 点「保存」或直接关闭设置窗口（标题栏 X）都会保存：不透明度、两个热键、点击开关。
- 只有点「取消」或按 Esc 才丢弃本次修改，并还原打开设置前的不透明度。
- 悬浮窗位置与尺寸在移动/缩放后防抖 600ms 写入 `PreviewX/Y/Width/Height`，退出应用时再保存一次；下次启动若位置仍在可见屏幕内就恢复。

### 不透明度

- 设置窗口拖动滑块时实时修改 `Window.Opacity`。
- 点「取消」或关闭窗口会还原到打开设置前的值。
- 点「保存」写入配置文件。

## 10. 线程与性能

| 工作 | 线程 |
|---|---|
| WebSocket 收发、CDP 消息分发 | 后台线程 |
| base64 解码、JPEG 解码 | 线程池 |
| 画面渲染、窗口、定时器 | WPF UI 线程 |
| 全局滚轮钩子回调 | 安装钩子的 UI 线程（系统消息泵） |

背压策略：

- 每帧立即 ACK，保证推流不阻塞；
- 解码忙时丢弃新帧，只保留最新一帧；
- UI 按 `MaxFps` 刷新，不做逐帧排队。

典型开销：静态页面几乎为 0；滚动/动画时约为每秒 20–25 张几百 KB 以内的 JPEG（取决于页面内容与窗口尺寸）。

## 11. 安全与隐私

- 调试端口默认只监听 `127.0.0.1`。
- 预览专用配置目录与日常浏览器隔离；其中保存该实例的 Cookie/登录信息，请按敏感数据处理，详见 §3.2。删除该目录即可重置登录态。
- 所有画面与输入都在本机内存中处理，没有上传、遥测或云服务。
- CDP 调试端口具有较高权限；不要把端口暴露到局域网，也不要使用来源不明的脚本连接。

## 12. 失败模式

| 现象 | 可能原因 | 处理 |
|---|---|---|
| 悬浮窗一直“正在连接” | 页面目标不可调试/已关闭 | 选页重新选择；刷新标签页 |
| 有窗口无画面 | 浏览器最小化 / 后台标签页未渲染 | 恢复窗口；切换到该标签页 |
| 画面停在最后一帧 | 浏览器被最小化或推流停止 | 恢复窗口；点「刷新」或重新选页 |
| 端口占用 | 其他程序使用 9333 | 修改 `DebugPort` |
| 热键无效 | 被其他程序占用 | 在设置中换组合键 |
| 改完设置关窗后恢复默认 | 旧版本关闭窗口会丢弃修改 | 现在关闭窗口即保存；只有取消/Esc 才丢弃 |
| 预览里没有登录态 | 预览使用独立的 Edge 配置目录 | 在该 Edge 窗口登录一次，见 §3.2 |
| 找不到 Edge | 未安装或路径异常 | 安装 Microsoft Edge |

## 13. 代码地图

| 路径 | 职责 |
|---|---|
| [`App.xaml.cs`](../src/miniBrowserPreview/App.xaml.cs) | 单实例、启动流程、托盘、热键、退出清理 |
| [`Services/BrowserLauncher.cs`](../src/miniBrowserPreview/Services/BrowserLauncher.cs) | 定位/启动 Edge、端点探测、标签页枚举、重启 |
| [`Services/BrowserWindowService.cs`](../src/miniBrowserPreview/Services/BrowserWindowService.cs) | 窗口监控、屏幕外纠正、最小化状态 |
| [`Services/Cdp/CdpClient.cs`](../src/miniBrowserPreview/Services/Cdp/CdpClient.cs) | WebSocket + CDP 请求/响应/事件 |
| [`Services/Cdp/PageSession.cs`](../src/miniBrowserPreview/Services/Cdp/PageSession.cs) | 视口、推流、滚轮/点击、页面重载 |
| [`Services/WheelHookService.cs`](../src/miniBrowserPreview/Services/WheelHookService.cs) | 全局低级鼠标钩子 |
| [`Services/HotkeyService.cs`](../src/miniBrowserPreview/Services/HotkeyService.cs) | `RegisterHotKey`、冲突回滚 |
| [`Models/AppInfo.cs`](../src/miniBrowserPreview/Models/AppInfo.cs) | 版本、作者、仓库、许可证、致谢等关于信息 |
| [`Views/AboutWindow.xaml.cs`](../src/miniBrowserPreview/Views/AboutWindow.xaml.cs) | 关于窗、外部链接、复制版本信息 |
| [`Views/PreviewWindow.xaml.cs`](../src/miniBrowserPreview/Views/PreviewWindow.xaml.cs) | 悬浮窗、帧渲染、输入映射、边缘缩放 |
| [`Views/SettingsWindow.xaml.cs`](../src/miniBrowserPreview/Views/SettingsWindow.xaml.cs) | 不透明度、热键录制、点击开关 |
| [`Interop/NativeMethods.cs`](../src/miniBrowserPreview/Interop/NativeMethods.cs) | Win32 P/Invoke |

## 14. 自检样例

在一台 Windows 11、Edge 158、100% DPI 的机器上：

| 项目 | 结果 |
|---|---|
| Release 构建 | 0 警告 / 0 错误 |
| 悬浮窗 | 420×300 |
| 页面视口 | 418×270（100%） |
| 悬停滚轮 3 格 | `scrollY` 0 → 300 |
| `Ctrl+滚轮` 一格 | 110%，视口 380×245，`devicePixelRatio=1.1` |
| 单击 / 双击 | 单击计数 0 → 1；双击后 `clicks=3`、`dbl=1` |
| 关闭点击转发 | 点击后计数保持 0 |

这些数值会随窗口尺寸、DPI 和缩放倍数变化；上表只用于说明链路是通的。

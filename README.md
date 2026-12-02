# miniBrowserPreview

把 Microsoft Edge 的一个标签页变成 **始终置顶、可滚动、可缩放** 的 Windows 悬浮预览窗。

![悬浮预览](docs/images/preview.png)

> 个人实验项目，仅支持 Microsoft Edge。浏览器可以留在后台或被其他应用遮挡，悬浮窗保持最前；是否遮挡、是否最小化完全由你决定。

## 它解决什么问题

- 想把某个网页一直放在屏幕角落，又不想让整个浏览器挡住工作区。
- 想让浏览器留在后台，悬浮窗里仍能实时看到页面变化。
- 想在不切回浏览器的情况下，用滚轮和 `Ctrl+滚轮` 浏览页面。

## 功能

- **实时画面**：通过 Chrome DevTools Protocol 获取页面帧，不是截屏。
- **悬停滚动**：鼠标移进悬浮窗，滚轮直接滚动页面，不需要点击或聚焦。
- **缩放**：`Ctrl+滚轮`，50%–300%，页面按缩放后的视口重新排版。
- **点击**：内容区左键单击/双击会转发到真实页面，可在设置中关闭。
- **移动/改大小**：拖标题条移动，拖四边/四角缩放，页面实时重排。
- **始终置顶**：即使浏览器被其他窗口挡住，悬浮窗也保持最前。
- **整窗不透明度**：20%–100%，适合把预览放在角落。
- **自定义热键**：显示/隐藏默认 `Ctrl+Alt+P`；左键点击开关默认 `Ctrl+Alt+L`。
- **托盘菜单、单实例、Per-Monitor DPI 适配**。
- **仅支持 Microsoft Edge**

## 设置界面

![设置](docs/images/settings.png)

## 工作原理（简要）

```mermaid
flowchart LR
    E["Edge 调试实例<br/>:9333"] -->|"Page.startScreencast<br/>JPEG 帧"| C["CDP 会话<br/>WebSocket"]
    C -->|"最新帧"| P["WPF 悬浮窗<br/>Topmost"]
    P -->|"滚轮 / 缩放"| C
    C -->|"Input / Emulation"| E
    H["全局滚轮钩子<br/>WH_MOUSE_LL"] --> P
    S["设置 / 热键<br/>RegisterHotKey"] --> P
```

- 画面来自 CDP 的 `Page.startScreencast`；每帧必须回 `Page.screencastFrameAck`，否则推流会停。
- 用 `Emulation.setDeviceMetricsOverride` 把页面 CSS 视口设成悬浮窗内容尺寸，页面会像浏览器缩放一样重新排版，而不是把一张大截图缩小。
- 悬停滚轮由全局低级鼠标钩子 `WH_MOUSE_LL` 捕获，换算成页面 CSS 坐标后通过 `Input.dispatchMouseEvent` 注入真实标签页。
- 浏览器最小化后系统不再提供绘制表面，此时预览暂停并提示；应用不会把浏览器移出屏幕。

完整的调用顺序、坐标公式、线程模型与限制见 **[工作原理与实现细节](docs/PRINCIPLE.md)**。

## 系统要求

- Windows 10 / 11（x64）
- Microsoft Edge
- .NET 10 Desktop Runtime（仅框架依赖发布版需要；自包含发布版无需安装。从源码构建需要 .NET 10 SDK）

## 快速开始

### 直接运行发布版

1. 下载 `miniBrowserPreview.exe`（Releases）。自包含版可直接运行；框架依赖版需要 .NET 10 Desktop Runtime。
2. 双击运行。
3. 首次启动会创建专用 Edge 配置目录 `%LOCALAPPDATA%\miniBrowserPreview\EdgeProfile`，需要在该实例里登录一次，详见[关于登录](#关于登录)。
4. 悬浮窗出现后，标题栏可「选页」切换标签页，「设置」调整不透明度和热键。

### 从源码构建

```powershell
dotnet build miniBrowserPreview.slnx -c Release
dotnet publish src/miniBrowserPreview -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true
```

产物：

```text
src/miniBrowserPreview/bin/Release/net10.0-windows/win-x64/publish/miniBrowserPreview.exe
```

这个版本体积小，但用户需要安装 .NET 10 Desktop Runtime。

### 自包含发布（用户无需安装 .NET）

```powershell
dotnet publish src/miniBrowserPreview -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true `
  -p:DebugType=None `
  -o src/miniBrowserPreview/bin/Release/self-contained
```

产物：

```text
src/miniBrowserPreview/bin/Release/self-contained/miniBrowserPreview.exe
```

- `--self-contained true` 把 .NET 运行时一起打包，用户不需要安装 Desktop Runtime。
- `IncludeNativeLibrariesForSelfExtract=true` 把 WPF 原生库也收进单文件，避免旁边出现一堆 DLL。
- `EnableCompressionInSingleFile=true` 减小体积，启动会略慢；不需要可去掉。
- **不要加** `-p:PublishTrimmed=true`：WPF 对裁剪支持不好，容易运行时缺类型。
- 体积会明显增大（通常几十 MB 到上百 MB），适合发给没有 .NET 环境的用户。

## 关于登录

miniBrowserPreview 本身没有账号系统，也不会要求你登录。文档里说的「登录」，是指**在预览专用的 Edge 实例里登录网站**。

应用启动 Edge 时会指定一个独立配置目录：

```text
%LOCALAPPDATA%\miniBrowserPreview\EdgeProfile
```

| 项目 | 日常 Edge | 预览 Edge |
|---|---|---|
| 配置目录 | 默认目录 | `...\miniBrowserPreview\EdgeProfile` |
| 登录态 | 你的日常账号 | 独立，首次需登录一次 |
| 调试端口 | 关闭 | 9333，仅监听 `127.0.0.1` |
| 用途 | 日常浏览 | 被 miniBrowserPreview 预览/控制 |

为什么必须分开：Chrome/Edge 136+ 出于安全考虑，在默认用户配置目录下会忽略 `--remote-debugging-port`。预览实例必须使用非默认的 `--user-data-dir`。

实际影响：

- 第一次需要登录时，请在应用打开的 **Edge 窗口** 里完成登录；悬浮预览窗目前只转发左键点击，不能输入账号密码；
- 同一个预览 Edge 配置目录里的所有标签页共享这个登录态，在任意标签页登录一次即可；
- 登录 Cookie 会保存在这个专用目录，之后启动仍保持登录；
- 公开页面不需要登录；
- 应用不会读取、复制或同步你日常 Edge 的 Cookie，也没有云端或遥测；
- 想换账号或清空登录：退出应用并关闭预览 Edge，删除 `%LOCALAPPDATA%\miniBrowserPreview\EdgeProfile`，下次重新登录。

> 这个目录里会有 Cookie 等敏感数据，请按敏感数据处理；不建议把它当作日常浏览的主配置。

## 使用说明

- **悬停滚动**：鼠标移到悬浮窗内，滚轮直接滚动页面，不需要点击。
- **缩放**：`Ctrl + 滚轮`，范围 50%–300%。
- **点击**：内容区左键单击/双击作用到真实页面；默认开启，可在设置中关闭。
- **移动/改大小**：拖标题条移动，拖四边/四角缩放。
- **显示/隐藏**：默认 `Ctrl+Alt+P`，可在设置中录制新组合键。
- **左键点击开关**：默认 `Ctrl+Alt+L`，切换后会提示并立即保存。
- **设置保存**：点「保存」或直接关闭设置窗口都会保存；点「取消」或按 Esc 才丢弃。
- **托盘菜单**：显示/隐藏、选择页面、重新加载、重启浏览器、设置、打开配置目录、关于、退出。
- **设置窗口**：不透明度滑块、显示/隐藏快捷键、左键点击开关快捷键、点击开关、恢复默认。
- **配置文件**：`%APPDATA%\miniBrowserPreview\settings.json`。

## 已知限制

- **真正最小化时无法取帧**：Windows 不再为最小化窗口提供绘制表面，这是系统限制。应用会暂停预览并提示，恢复窗口后自动继续；不会把浏览器移出屏幕。
- **仅支持 Edge**：360 极速浏览器实测启动即崩溃，因此移除了自定义浏览器路径。
- **内部页**：部分 `edge://` 页面不允许注入或被调试，可能显示空白或报错。
- **全屏独占游戏**：普通窗口和标题栏全屏可以置顶，但全屏独占程序之上不一定可见。
- **只转发左键单击/双击**：右键、拖拽选择和键盘输入暂不转发；点击打开的新标签页不会自动切换预览。
- **专用配置目录**：预览实例与日常浏览器的登录态是分开的，首次需要登录；原因和清理方法见[关于登录](#关于登录)。

## 常见问题

| 问题 | 处理 |
|---|---|
| 画面黑屏/不更新 | 检查浏览器是否最小化；恢复窗口或点「刷新」；后台标签页可能需要切到该标签再预览。 |
| 端口 9333 被占用 | 修改 `settings.json` 的 `DebugPort`。 |
| 点击没反应 | 检查设置中的「允许在预览中点击」是否开启，或按左键点击开关热键确认；浏览器最小化或预览暂停时不会转发。 |
| 改完设置关窗后恢复默认 | 现在直接关闭设置窗也会保存；只有点「取消」或按 Esc 才会丢弃。 |
| 热键无效 | 可能被其他程序占用，在设置中换一个组合键。 |
| 找不到 Edge | 确认已安装 Microsoft Edge。 |
| 预览里没有我平时的登录态 | 预览使用独立的 Edge 配置目录，需要在该实例登录一次，见[关于登录](#关于登录)。 |
| 想清空预览的登录/Cookie | 退出应用并关闭预览 Edge，删除 `%LOCALAPPDATA%\miniBrowserPreview\EdgeProfile`。 |
| 会同步我日常 Edge 的账号吗 | 不会；两个配置目录完全独立。 |
| 首次运行被 SmartScreen 拦截 | 程序未签名，选择「更多信息 → 仍要运行」。 |

## 隐私与安全

- 调试端口默认只监听 `127.0.0.1`，不对外网开放。
- 所有数据都在本机；没有上传、遥测或云服务。
- 预览专用配置目录里保存该实例的 Cookie/登录信息；可删除目录重置，它不等同于日常 Edge 配置（见[关于登录](#关于登录)）。

## 项目结构

```text
src/miniBrowserPreview/
├─ Services/       # 浏览器启动、CDP、窗口监控、滚轮钩子、热键
├─ Views/          # 预览窗、选页窗、设置窗
├─ Models/         # 设置与标签页模型
└─ Interop/        # Win32 P/Invoke
```

## 文档

- [工作原理与实现细节](docs/PRINCIPLE.md)

## 许可证

本项目使用 [MIT License](LICENSE)。

## 致谢

- Chrome DevTools Protocol
- WPF / .NET
- Microsoft Edge

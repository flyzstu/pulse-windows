# Pulse Windows

[Pulse](../pulse) 个人通知中心的 Windows 轻量系统托盘伴侣（C# / .NET 8 WPF）。

专为桌面端接收 Pulse 实时通知与 **短信/邮件验证码自动复制** 打造，原生 `windows` 设备类型（旧版服务端自动兼容回退 `desktop_pwa`），复用 Pulse 现有 WS/OIDC 协议。

## 界面预览

> 下图为脱敏示例界面，展示托盘历史浮窗（频道 + `#tag` 双过滤）、Windows 原生 Toast 通知与桌面设置窗口（按标签配置验证码自动复制与弹窗白/黑名单）。

![Pulse Windows 界面预览](docs/screenshots/windows-overview.png)

## 主要功能

- **实时 WebSocket 推送（`< 200ms` 延迟）**：通过 `POST /api/v1/ws-ticket` + `/api/v1/ws` 保持长连接，支持游标断点续传（`client.resume`）、心跳保活、指数退避重连，并监听 Windows 休眠唤醒与网络恢复事件自动重连补拉。
- **验证码自动提取与剪贴板联动**：
  - 完整复刻 `pulse-android` 的中英文 4–8 位验证码识别规则（过滤日期、金额、尾号与普通数字）；
  - 实时新消息命中验证码后**自动写入剪贴板**，弹窗提示「已自动复制 601910」，直接 `Ctrl+V` 即可；
  - 超过 60 秒的断线补拉历史消息仅入列表/弹窗，不误覆盖当前剪贴板；
  - 全局快捷键 `Ctrl+Alt+V` 与托盘右键菜单随时重新复制最新验证码。
- **Windows 原生 Toast 通知**：
  - 支持「复制验证码」「标为已读」交互按钮与点击浏览器打开详情；
  - 监听 `message.updated` / `message.deleted`，在手机或 Web 端已读后自动撤回桌面通知中心里的对应弹窗。
- **极简历史浮窗 + 系统托盘**：
  - 左键托盘图标弹出贴合右下角任务栏的历史浮窗（支持频道 + `#tag` 双过滤、关键词/标签搜索、复制验证码/正文、标已读、全部已读）；
  - 支持在设置页按频道或 `#tag` 配置弹窗白/黑名单及自动复制验证码标签范围；
  - 右键菜单支持快速复制最新验证码、暂停弹窗 1 小时、立即重连、打开 Web 控制台与开机自启。
- **双轨安全登录**：
  - 支持浏览器 OIDC 一键登录（自动在 `HKCU\Software\Classes\pulse` 注册 `pulse://` 协议回跳，免管理员权限）；
  - 支持直接粘贴 `pulse_session` 令牌登录；
  - 会话凭据使用 Windows DPAPI（`CurrentUser`）加密存储在 `%LOCALAPPDATA%\PulseWindows\session.dpapi`，无明文落盘。

## 下载与安装

前往 [Releases](https://github.com/flyzstu/pulse-windows/releases) 页面下载（推荐 MSI 安装包，免管理员权限安装到当前用户目录，支持自动检测更新与一键 MSI 覆盖升级）：

- **`PulseWindows-win-x64-lite.msi`（轻量 MSI，推荐）**：需安装微软官方 [.NET 8 Desktop Runtime (x64)](https://aka.ms/dotnet/8.0/windowsdesktop-runtime-win-x64.exe)（若未安装，首次启动会自动弹出安装引导）。
- **`PulseWindows-win-x64-standalone.msi`（自包含 MSI）**：无需安装任何依赖，双击安装即用。
- 同时也提供绿色免安装单文件 `PulseWindows-win-x64-lite.exe` / `PulseWindows-win-x64-standalone.exe`。

## 构建与测试

```bash
# 运行核心单元测试（Pulse.Core）
dotnet test tests/Pulse.Core.Tests/Pulse.Core.Tests.csproj

# Windows 下构建轻量版（框架依赖）
dotnet publish src/Pulse.Windows/Pulse.Windows.csproj \
  -c Release -r win-x64 --self-contained false \
  -p:PublishSingleFile=true \
  -p:DebugType=none -p:DebugSymbols=false -o dist/lite

# Windows 下构建自包含压缩版
dotnet publish src/Pulse.Windows/Pulse.Windows.csproj \
  -c Release -r win-x64 --self-contained true \
  -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true \
  -p:IncludeNativeLibrariesForSelfExtract=true \
  -p:DebugType=none -p:DebugSymbols=false -o dist/standalone
```

## 首次使用

1. 双击运行 `PulseWindows.exe`，首次启动会自动弹出设置窗口；
2. 填入你的 Pulse 服务地址（如 `https://pulse.example.com:8443`）；
3. 点击 **浏览器 OIDC 登录**（或粘贴 `pulse_session` 令牌登录）；
4. 按需配置监听频道 / `#tag`（如 `sms, otp`）、自动复制验证码标签及开机自启，点击 **保存设置**。

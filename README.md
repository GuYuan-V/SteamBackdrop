# SteamBackdrop

独立单项目 Steam 桌面客户端美化与主题定制工具，面向现代 64 位 CEF 版 Steam 客户端，提供零多余后台常驻软件的完整美化体验。

## 核心特性

- **双运行模式自由一键切换**：
  - **DLL 代理模式（无感直启）**：单 x64 `version.dll` 透明转发 `System32\version.dll` 全部 17 个导出函数，仅随 `steam.exe` 启停、零后台软件、不修改 Steam 官方文件。
  - **`index.html` 补丁模式（零 DLL 更安全）**：移除 `version.dll`，利用 `SharedJSContext` 原生窗口管理器零 DLL 注入样式与视频，自动在桌面生成带 Steam 图标的 `Steam (美化版).lnk` 快捷方式，并在检测到 Steam 更新重置 `index.html` 时自动弹窗提示一键重新补丁。
- **多美化包管理与热切换**：在 `steam_mh\packs\` 下存放任意数量独立美化包（独立配置、壁纸、自定义 CSS），支持新建、复制、一键切换，约 1 秒内热生效，无需重启 Steam。
- **6 个独立 Steam 界面背景槽位**：主界面/游戏库（`MainBG`）、好友列表（`FriendsBG`）、聊天窗口（`ChatBG`）、登录界面（`LoginBG`）、设置与属性弹窗（`SettingsBG`）、游戏内覆盖层（`OverlayBG`）。
- **静态与动态视频壁纸全支持**：支持 `.mp4`（H.264）、`.webm`（VP8/VP9/AV1）、`.mov`、`.gif`、动态 `.webp`、`.png`、`.jpg`、`.svg`，内置 `visibilitychange` 监听，最小化 Steam 或全屏游戏时自动暂停视频解码，降低资源占用。
- **分区模糊与通透度控制**：支持独立调节全局壁纸暗度、左侧游戏列表模糊度/透明度、右侧主内容模糊度/暗度、壁纸对齐方式与自定义字体。
- **实机界面实时预览配置器（`ConfigTool.exe`）**：原生暗色 WPF 单文件桌面工具（按需打开、关闭即退、不常驻后台），支持拖拽图片/视频实时循环预览，并可自动拉取或唤起当前运行的 Steam 窗口抓取透明实机界面叠加预览。

## 目录结构

```text
├── src/                    # x64 version.dll 代理加载器（C++20 + x64 汇编转发 + WinHTTP CDP）
├── ConfigToolWpf/          # 独立 WPF 主题配置与实机预览工具（.NET 10 单文件发布）
├── theme_pack/             # 默认主题样式、DOM 适配脚本、零 DLL 启动脚本与默认矢量壁纸
├── build.ps1               # 一键编译打包至 dist/
├── install.ps1             # 一键部署到本机 Steam 目录
└── uninstall.ps1           # 一键彻底卸载并还原 Steam 原版状态
```

## 编译与使用

### 环境要求
- Windows 10 / 11 (x64)
- LLVM-MinGW (`clang++`, UCRT x86_64) — 用于编译 `version.dll`
- .NET 10 SDK (Windows Desktop / WPF) — 用于发布 `ConfigTool.exe`

### 构建与安装
```powershell
# 1. 编译打包到 dist/
powershell -ExecutionPolicy Bypass -File .\build.ps1

# 2. 自动安装到本机 Steam 目录（也可手动把 dist/ 下文件放入 Steam 根目录）
powershell -ExecutionPolicy Bypass -File .\install.ps1

# 3. 彻底卸载并恢复原版 Steam
powershell -ExecutionPolicy Bypass -File .\uninstall.ps1
```

## 说明
- 本项目仅作 Steam 客户端界面视觉美化，不读写任何游戏进程内存。
- 若需彻底移除代理 DLL，可在配置器顶部切换为 **`index.html 补丁 (零DLL)`** 模式，或运行 `uninstall.ps1` 一键还原原版状态。

# SteamBackdrop

Windows 上的 Steam 客户端美化制作与切换工具：支持图片/动态视频壁纸、登录与加载动画定制、商店/社区美化及一键导出分享包。

## 主要特性

- **多页面美化与动态壁纸**：独立配置库、商店/社区、好友、聊天、登录、加载页、设置与覆盖层的壁纸/视频、暗度、模糊度与字体配色，并支持自定义加载动画（即刻隐藏原生转圈）。
- **双运行模式 & 商店/社区秒开**：方案 A 支持同源 `IndexedDB` 单条目缓存、`document-start` 预注入与首帧海报绘制，切换与跳转商店/社区无需重复传输大图或视频。
- **Steam 内快捷菜单**：主窗口与登录页顶部单行紧凑栏（不被商店/社区子窗口遮挡），支持切换美化包、恢复原版、快速微调（7 项滑块 + 文字阴影）、选取样式、查看日志与一键卸载。
- **背景编辑与自适应遮罩**：支持为静态图裁剪/移动/调色及导出分层 PSD，并可为图片或视频添加随窗口缩放的压暗/毛玻璃遮罩。
- **真实 Steam 截图模拟底图**：通过「模拟底图 ▾」截取或导入真实透明 Steam 界面层，离线预览与「编辑背景 → 叠加参考」可直接复用。
- **一键导出与独立安装**：导出的美化包附带 `美化包安装器.exe`、`loader\version.dll` 与安装说明，支持合并导入（保留已有主题）、选择模式及无制作器卸载。

## 下载与安装

前往 [GitHub Releases](https://github.com/GuYuan-V/SteamBackdrop/releases/latest) 下载 `SteamBackdrop-<版本>-Setup-x64.exe`（Windows 10/11 x64，内置 .NET 10 桌面运行时；本地预览另需 [WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/)）。

安装包未做代码签名，可用以下命令核对同一版本的 `.sha256` 文件：

```powershell
Get-FileHash .\SteamBackdrop-1.0.0-Setup-x64.exe -Algorithm SHA256
```

### 运行模式对比

| 模式 | 说明 | 商店 / 社区 | Steam 更新后 |
| --- | --- | --- | --- |
| **方案 A（`version.dll`）** | 不改 `index.html`，直接用官方入口启动，随 Steam 启停 | 支持注入与秒开缓存 | 校验不失效 |
| **方案 B（零 DLL）** | 仅写静态脚本入口，零 DLL 文件 | 保持原版网页 | 需用 `-noverifyfiles` 快捷方式 |

## 快速上手

1. **编辑外观**：在顶栏「草稿 / 管理 ▾」新建、导入或切换草稿，选择目标界面并拖入图片或视频，调整模糊、暗度、配色与遮罩（草稿位于 `%LOCALAPPDATA%\SteamBackdrop\packs\`）。
2. **导入或实时同步**：在「安装与模式」确认 Steam 目录与应用模式后，点击「快速导入 Steam」或勾选「实时同步」。首次启用或更新 `version.dll` 后请完整重启一次 Steam。
3. **导出分享**：点击「导出美化包…」，勾选单个或多个草稿导出；接收方运行包内 `美化包安装器.exe` 即可一键安装。
4. **停用与卸载**：临时停用可在 Steam 顶部「美化包」中选择「恢复原版」；彻底移除可点击菜单里的「卸载」（未安装制作器且删掉安装包时仍可使用内置卸载向导），或在制作器 / 安装程序卸载向导中勾选清理。

## 进阶：自定义 CSS / JS

- 在「效果编辑器」中可编写自定义 CSS/JS（保存在草稿 `effects/` 目录，支持 `Ctrl+S` 与自动保存）。
- 不确定类名时，可使用「原版样式」浏览本机 `steamui/css/*.css`，或在 Steam 顶部点击「美化包 → 选取」直接点选元素复制规则。
- 自定义 JS 运行在独立透明隔离层（适合 Canvas/粒子特效），不直接读写 Steam DOM。

## 从源码构建与测试

需 Windows x64、.NET 10 SDK；编译 `version.dll` 需 `clang++`（LLVM-MinGW），构建安装包需 [NSIS 3.13](https://nsis.sourceforge.io/Download)。

```powershell
.\build.ps1 -Legacy                                         # 编译 version.dll 与 dist\SteamBackdrop.exe
dotnet run --project tests\Exports.csproj -c Release        # 运行导出/安装/模板单元测试
npm install --prefix build/switcher --no-save playwright@1.66.1
node tests/switcher.cjs                                     # 运行 Steam 内切换与运行时测试
.\installer\build.ps1                                       # 输出安装包与 .sha256 到 dist\release\
```

（若 NSIS 未安装在默认路径，可传入 `-MakeNsis 'path\to\makensis.exe'`。）

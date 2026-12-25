# MirrorSpeed · GitHub 加速下载助手

粘贴一个 GitHub 链接，自动识别链接类型，按类型匹配可用的镜像通道并测速，用内置下载器完成下载。
单文件绿色程序（`MirrorSpeed.exe`），Windows 10/11 x64 双击即可运行，无需安装 .NET。

[![License: MIT](https://img.shields.io/badge/License-MIT-2F6BFF.svg)](LICENSE)

![icon](Assets/icon256.png)

## 功能

- **自动识别链接**：Release 附件、仓库主页、Release 页面 / 标签页、源码压缩包（archive / codeload）、目录页、Raw 文件、文件页面（blob）、Gist 与 Gist 文件。
- **自动匹配镜像**：每个镜像都标注了能力（Release / Raw / 源码包 / Clone / Gist / API），只会出现在它真正支持的下载方式里。
- **自动测速**：解析完成后对可用通道测速，标出「最快」；也可对单个通道重新检测。
- **仓库主页 / Release 页**：通过 GitHub API（直连优先，失败自动切换 API 镜像）读取最新 Release，列出全部附件及其各镜像下载入口；没有 Release 时自动提供源码包与 `git clone` 命令。
- **内置下载器**：实时进度 / 速度 / 剩余时间，最多同时下载 2 个文件；支持暂停与断点续传（`.part` + Range）；当前通道失败时自动切换到下一条（设置中可关闭）；下载前会校验文件大小，并识别「返回 HTML 错误页」这类假成功。
- **镜像与设置**：启用 / 停用镜像、添加自定义镜像、恢复默认、修改保存目录、**在线更新镜像列表**。
- **历史记录**：自动记住最近 8 条链接，点击即可重新解析。

## 支持的链接示例

| 类型 | 示例 |
| --- | --- |
| Release 附件 | `https://github.com/BurntSushi/ripgrep/releases/download/14.1.1/ripgrep-14.1.1-x86_64-pc-windows-msvc.zip` |
| 仓库主页 | `https://github.com/BurntSushi/ripgrep` |
| Release 页面 | `https://github.com/BurntSushi/ripgrep/releases`、`https://github.com/owner/repo/releases/tag/v1.0.0` |
| 源码压缩包 | `https://github.com/octocat/Hello-World/archive/refs/heads/master.zip`（或 codeload 链接） |
| 目录页面 | `https://github.com/octocat/Hello-World/tree/master` |
| Raw 文件 | `https://raw.githubusercontent.com/octocat/Hello-World/master/README` |
| 文件页面 | `https://github.com/owner/repo/blob/main/README.md` |
| Gist | `https://gist.github.com/<user>/<id>`、`https://gist.github.com/<user>/<id>/raw/...` |

## 安全提示

- 只处理**公开链接**，不需要也不会索要 GitHub Token、密码或任何凭据；不支持私有仓库、推送等写操作。
- 第三方镜像属于不可信中间人，可能记录访问日志或篡改内容。下载可执行文件后请务必到官方发布页核对 SHA256。
- 程序不会自动运行下载的文件；`git clone` 命令只提供复制，由你在终端里自行执行。

## 安装版与绿色版

- **安装版**：`MirrorSpeed-Setup-1.0.1.exe`。中文安装向导，按当前用户安装（默认 `%LocalAppData%\Programs\MirrorSpeed`，无需管理员权限），自动创建开始菜单与桌面快捷方式，并注册到「设置 → 应用」；卸载时会询问是否同时删除配置与历史记录（不会删除已下载的文件）。
- **绿色版**：`MirrorSpeed.exe`。单文件自包含，放到任意目录双击即可运行；配置与历史记录保存在 `%AppData%\MirrorSpeed`。

## 使用

1. 双击 `MirrorSpeed.exe`（或安装后从开始菜单 / 桌面启动）。
2. 粘贴 GitHub 链接（或点输入框右侧的粘贴按钮 / 按 `Enter`），等待解析与测速。
3. 点击任意通道药丸直接下载；点文件卡片右侧的展开按钮可查看每条通道并单独测速或下载。
4. 右上角下载图标查看队列（暂停 / 继续 / 在文件夹中显示 / 移除 / 清理已完成），齿轮图标打开「镜像与设置」管理镜像与在线更新。
5. 快捷键：`Ctrl+L` 聚焦输入框，`Ctrl+D` 开关下载队列，`Esc` 关闭抽屉。

## 在线更新镜像列表

「镜像与设置 → 在线更新镜像列表」默认从内置地址拉取 `mirrors.json`（主地址失效时自动尝试备用地址），也可以换成自己的 JSON 地址。支持以下格式：

- MirrorSpeed 格式：`{ "mirrors": [ { "name", "prefix", "release", "raw", "archive", "clone", "gist", "api", "note" } ] }`
- 社区列表格式：`{ "github_mirrors": { "urls": [ "https://..." ] } }`、`{ "prefixes": [...] }`、`{ "urls": [...] }` 或纯字符串数组。只有域名、没有能力声明的地址会先探测 Raw 可用性，通过后才会加入。

本仓库的 `Assets/mirrors.json` 就是内置默认列表对应的文件，镜像有变动时更新它并重新发布到你的在线地址即可。

## 配置与文件位置

- 配置：`%AppData%\MirrorSpeed\settings.json`（保存目录、镜像启用状态、自定义镜像、在线更新地址、历史记录）
- 错误日志：`%AppData%\MirrorSpeed\error.log`
- 默认保存目录：`%USERPROFILE%\Downloads\MirrorSpeed`

## 从源码构建

需要 .NET 9 SDK。

```powershell
# 运行调试版
dotnet build MirrorSpeed.csproj -c Debug
.\bin\Debug\net9.0-windows\win-x64\MirrorSpeed.exe

# 发布单文件 exe
dotnet publish MirrorSpeed.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true -o dist

# 打包安装程序（需要 NSIS 3；脚本在 installer\MirrorSpeed.nsi）
makensis /INPUTCHARSET UTF8 installer\MirrorSpeed.nsi
```

- 技术栈：C# / WPF（`net9.0-windows`），无任何第三方 NuGet 依赖，仅使用内置的 `System.Text.Json` 与 WPF。
- 目录结构：
  - `Models/`：`GitHubTarget`、`MirrorConfig`、`AppSettings`、Release 模型、`ChannelOption`
  - `Services/`：`GitHubLinkParser`、`DefaultMirrors`、`ChannelBuilder`、`GitHubApiService`、`HealthCheckService`、`DownloadManager`、`MirrorUpdateService`、`SettingsService`、`Formats`
  - `ViewModels/`：`ChannelViewModel`、`AssetViewModel`、`DownloadTask`、`MirrorRowViewModel`
  - `MainWindow.xaml(.cs)`、`MainWindow.Analyze.cs`、`MainWindow.Settings.cs`：界面与交互
  - `Themes/Theme.xaml`、`Controls/NeuSurface.cs`、`Controls/SmoothScroll.cs`：灰白 Neumorphism 主题（纯色点缀）、柔和阴影容器与平滑滚动
  - `Assets/`：`icon256.png`、`app.ico`、`icon-master.png`（图标源图；`tools/make-icon.ps1` 可重新生成前两者）、`mirrors.json`
  - `tests/MirrorSpeed.Tests/`：控制台测试（解析器 / 通道构建 / 设置 / 在线 API / 测速 / 下载器）

## 已知限制

- 第三方免费镜像随时可能失效或限速；测速只代表当时的连通性，实际速度以下载为准，失败时下载器会自动切换通道。
- Gist、仓库与 Release 信息依赖 GitHub API 的匿名额度（每小时 60 次）；受限时会优先尝试带 API 能力的镜像。
- 未签名的自发布 exe 可能触发 SmartScreen 提示，选择「仍要运行」即可。

## 许可证

本项目基于 [MIT License](LICENSE) 开源，Copyright © 2026 ThinkCX。

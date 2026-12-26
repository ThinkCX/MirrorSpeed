# MirrorSpeed · GitHub 加速下载助手

粘贴一个 GitHub 链接，自动识别链接类型，按类型匹配可用的镜像通道，**下载样本实测吞吐**，再用内置下载器完成下载。

单文件绿色程序（`MirrorSpeed.exe`），Windows 10/11 x64 双击即可运行，无需安装 .NET。

当前版本：**v1.2.1** · MIT License

## v1.2.1 界面与交互更新

- **Apple 风格浅色材质**：软白圆角卡片、低饱和蓝 / 紫环境光、克制阴影与细描边，统一采用系统蓝、绿、琥珀、红与紫作为状态色。
- **全新首页**：品牌区、更轻的搜索卡片、胶囊式示例与历史记录；标题栏、图标按钮与主按钮重新打磨。
- **更顺滑的动效**：首页与结果卡片分层淡入上浮、抽屉以长尾缓出滑入、Toast 采用深色悬浮胶囊；按钮按下有轻微缩放回弹。
- **细节控件**：渐变主按钮、圆角进度条、iOS 风格开关、轻量输入框、细滚动条与统一 Tooltip。
- **更完整的抽屉体验**：右侧抽屉采用大圆角与更深邃的投影，下载空状态重新设计；设置分组留白更舒展。
- **尊重减弱动态效果**：当 Windows 关闭客户端动画时，自动禁用进场、抽屉、滚动与 Toast 动效。
- 功能逻辑、配置格式与历史记录保持不变，可直接从 v1.2.0 覆盖升级。

## v1.2.0 核心能力更新

- **真实吞吐探测**：每个可用通道最多读取 256KB 样本，记录首字节耗时、稳定吞吐、Range 支持、总大小和 ETag；按吞吐（而非响应头延迟）选出「最快」。
- **SHA-256 完整性校验**：自动读取 GitHub Release API 的 `digest`，下载完成后先校验再改成正式文件；校验失败不会显示完成，也不会复用损坏的 `.part`。
- **8 段并发下载**：文件 ≥8MB 且支持 Range 时，默认使用 8 段并发；每段独立重试，完成后合并、校验并清理临时分片。
- **更稳的换源策略**：回退候选按本次实测吞吐排序；429/503 尊重 `Retry-After` 并有限重试；持续低速达到阈值后只替换当前低速分片/通道。
- **清晰的验证状态**：下载完成后显示「SHA-256 已验证」「未验证」或「校验失败」；没有官方摘要的文件类型不会假装已经校验。
- **镜像清单安全加固**：默认在线清单迁出匿名粘贴站，改为本仓库固定路径；新镜像的 Release / Raw / Archive / API / Gist / Clone 能力逐项实测后才启用，并拒绝清单版本回滚。

## 功能

- **自动识别链接**：Release 附件，仓库主页，Release 页面 / 标签页，源码压缩包（archive / codeload），目录页，Raw 文件，文件页面（blob），Gist 与 Gist 文件。
- **自动匹配镜像**：每个镜像都标注了能力（Release / Raw / 源码包 / Clone / Gist / API），只会出现在它真正支持的下载体里。
- **真实吞吐测速**：解析完成后对可用通道做样本探测，标出「最快」；也可对单个通道重新检测。多附件页面仅对展开的附件做探测。
- **仓库主页 / Release 页**：通过 GitHub API（直连优先，失败自动切换 API 镜像）读取最新 Release，列出全部附件及各镜像入口；没有 Release 时提供源码包与 `git clone` 命令。
- **内置下载器**：实时进度 / 速度 / 剩余时间；默认同时下载 2 个任务；同一文件可用 8 段并发下载（大文件 + Range）；暂停 / 继续；当前通道失败自动切换（设置中可关闭）；HTML 错误页识别。
- **完整性**：官方 `digest` 自动校验；没有摘要时记录并显示实际 SHA-256，但明确标记「未验证」。校验失败可自动尝试下一镜像，且必须从零重下。
- **镜像与设置**：启用 / 停用镜像，添加自定义镜像，恢复默认，修改保存目录，在线更新镜像列表。
- **历史记录**：自动记住最近 8 条解析过的链接，点击即可重新解析。

### 支持的链接示例

| 类型 | 示例 |
|---|---|
| Release 附件 | `https://github.com/BurntSushi/ripgrep/releases/download/14.1.1/ripgrep-14.1.1-x86_64-pc-windows-msvc.zip` |
| 仓库主页 | `https://github.com/BurntSushi/ripgrep` |
| Release 页面 | `https://github.com/BurntSushi/ripgrep/releases`、`https://github.com/owner/repo/releases/tag/v1.0.0` |
| 源码压缩包 | `https://github.com/octocat/Hello-World/archive/refs/heads/master.zip`（或 codeload 链接） |
| 目录页面 | `https://github.com/octocat/Hello-World/tree/master` |
| Raw 文件 | `https://raw.githubusercontent.com/octocat/Hello-World/master/README` |
| 文件页面 | `https://github.com/owner/repo/blob/main/README.md` |
| Gist | `https://gist.github.com/<user>/<id>`、`https://gist.github.com/<user>/<id>/raw/...` |

## 安全模型与提示

- 只处理**公开链接**，不需要也不会索要 GitHub Token、密码或任何凭据；不支持私有仓库、推送等写操作。
- **第三方镜像属于不可信中继**，可能记录访问日志或篡改内容。官方 `digest` 可用时会自动校验，但这只能证明内容与官方摘要一致，不能消除流量暴露风险。
- **没有官方摘要的文件（Raw / 源码包 / Gist 等）不会显示为已验证**。下载可执行文件后，请到官方 Release 页核对 SHA256，或自行从可信来源获取摘要。
- 分段下载只使用来源可信、**总大小与强 ETag 一致**的镜像拼片；无法确认一致性时，该文件的所有分片只走同一个主镜像。跨源续传同理，不会把旧断点拼到不同版本上。
- 校验失败的数据不会改成正式文件名；之前留下的损坏 `.part` 不会被用于下一次续传。
- 程序不会自动运行下载的文件；`git clone` 命令只提供复制，由你在终端里自行执行。
- 镜像清单默认来源已迁至本仓库 `main` 分支的 `Assets/mirrors.json`，不再经第三方镜像中转获取清单。清单版本只前进不回退；**当前默认清单尚未做离线数字签名**，新增能力会逐项实测，后续版本可继续加签名发布链。

## 安装版与绿色版

- **安装版**：`MirrorSpeed-Setup-1.2.1.exe`。中文安装向导，按当前用户安装（默认 `%LocalAppData%\Programs\MirrorSpeed`，无需管理员权限），自动创建开始菜单与桌面快捷方式，并注册到「设置 → 应用」；卸载时会询问是否同时删除配置与历史记录（不会删除已下载的文件）。
- **绿色版**：`MirrorSpeed.exe`。单文件自包含，放到任意目录双击即可运行；配置与历史记录保存在 `%AppData%\MirrorSpeed`。

## 使用

1. 双击 `MirrorSpeed.exe`（或安装后从开始菜单 / 桌面启动）。
2. 粘贴 GitHub 链接（或点输入框右侧的粘贴按钮 / 按 Enter），等待解析与真实吞吐探测。
3. 点击任意通道药丸开始下载；点文件卡片右侧的展开按钮可查看每条通道、单独重测或下载。
4. 右上角下载图标查看队列（暂停 / 继续 / 在文件夹中显示 / 移除 / 清理已完成）；齿轮图标打开「镜像与设置」。
5. 完成后查看任务底部的验证状态：**SHA-256 已验证**、**未验证** 或 **校验失败**。
6. 快捷键：`Ctrl+L` 聚焦输入框，`Ctrl+D` 开关下载队列，`Esc` 关闭抽屉。

### 下载机制说明

- **单流**：小文件、大小未知、服务器不支持 Range，或探测时未确认支持分段时使用。
- **分段并发**：文件 ≥8MB 且主候选支持 Range 时，默认 8 段并发（每段 1–4MB 自动分片）；全部段完成后顺序合并为临时文件，边合并边计算 SHA-256，最后原子改名。
- **续传**：同一应用会话内暂停后可继续；跨源续传需要强 ETag 相同或同一来源。关闭应用会清理未完成任务与临时分片，当前版本不提供跨重启任务恢复。
- **429 / 503**：优先遵守 `Retry-After`，否则指数退避 + 抖动；有限重试耗尽后才换源。
- **低速切换**：预热后按滑动窗口监测；低于本次探测吞吐约 25% 并持续一段时间才切换，不会因短暂波动立即换源。

## 在线更新镜像列表

「镜像与设置 → 在线更新镜像列表」默认从本仓库固定路径拉取 `mirrors.json`（主地址失效时尝试 jsDelivr 备用地址），也可以换成自己的 JSON 地址。

- 默认主地址：`https://raw.githubusercontent.com/ThinkCX/MirrorSpeed/main/Assets/mirrors.json`
- 备用地址：`https://cdn.jsdelivr.net/gh/ThinkCX/MirrorSpeed@main/Assets/mirrors.json`
- 格式：
  - MirrorSpeed 格式：`{ "version": 2, "mirrors": [ { "name", "prefix", "release", "raw", "archive", "clone", "gist", "api", "note" } ] }`
  - 社区列表格式：`{ "github_mirrors": { "urls": [ "https://..." ] } }`、`{ "prefixes": [...] }`、`{ "urls": [...] }` 或纯字符串数组。
- 新镜像会**逐项**验证所声称能力；未通过的能力不会启用。社区纯 URL 列表只验证 Raw 能力并按 Raw 镜像加入。
- 拒绝版本号低于当前 `manifestVersion` 的清单；本仓库 `Assets/mirrors.json` 为清单 v2，是内置默认列表的同步文件。
- 自定义更新地址和自定义镜像不会被在线更新覆盖。内置列表始终作为离线兜底保留。

## 配置与文件位置

- 配置：`%AppData%\MirrorSpeed\settings.json`（保存目录、镜像启用状态、自定义镜像、在线更新地址、历史记录、清单版本）
- 错误日志：`%AppData%\MirrorSpeed\error.log`
- 默认保存目录：`%USERPROFILE%\Downloads\MirrorSpeed`
- 下载未完成临时文件：目标文件同目录的 `<文件名>.part`；分段下载临时目录：`<文件名>.parts`（成功后自动清理）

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
# 注意传入绝对路径，避免不同 NSIS 版本对相对 __FILEDIR__ 的解析差异
makensis /INPUTCHARSET UTF8 "$((Resolve-Path installer\MirrorSpeed.nsi).Path)"
```

- 技术栈：C# / WPF（`net9.0-windows`），运行时无任何第三方 NuGet 依赖，仅使用内置的 `System.Text.Json`、`System.Net.Http` 与 WPF。
- 目录结构：
  - `Models/`：`GitHubTarget`、`MirrorConfig`、`AppSettings`、`Release` 模型、`ChannelOption`、`ProbeResult`、`DownloadOptions`
  - `Services/`：`GitHubLinkParser`、`DefaultMirrors`、`ChannelBuilder`、`GitHubApiService`、`ChannelProbeService`、`HttpRetryPolicy`、`DownloadManager`、`MirrorUpdateService`、`SettingsService`、`Formats`
  - `ViewModels/`：`ChannelViewModel`、`AssetViewModel`、`DownloadTask`、`MirrorRowViewModel`
  - `MainWindow.xaml(.cs)`、`MainWindow.Analyze.cs`、`MainWindow.Settings.cs`：界面与交互
  - `Themes/`、`Controls/`：Apple 风格浅色轻材质主题、动效与控件
  - `Assets/`：图标与 `mirrors.json`
  - `installer/`：NSIS 安装脚本与向导侧栏图
  - `tests/MirrorSpeed.Tests/`：离线 mock HTTP 测试（无公网依赖）

## 测试与 CI

```powershell
# 运行全部离线测试（本地环回 mock HTTP，不访问公网）
dotnet run --project tests\MirrorSpeed.Tests\MirrorSpeed.Tests.csproj -c Release
```

测试覆盖链接解析、通道构建、配置迁移、SHA-256 规范化、真实样本探测、HTML 错误页、慢通道超时降级、镜像清单版本回滚与能力逐项验证、单流 / 分段下载、摘要失败重下、Range 回退单流、429 `Retry-After`、持续低速切换、暂停续传及跨源断点安全。GitHub Actions 在 `windows-latest` 上执行主工程构建、离线测试和发布冒烟（见 `.github/workflows/ci.yml`）。

## 已知限制

- 第三方免费镜像随时可能失效或限速；实际速度以下载为准，失败时下载器会自动切换通道。
- Gist、仓库与 Release 信息依赖 GitHub API 的匿名额度（每小时 60 次）；受限时会优先尝试带 API 能力的镜像。
- 默认在线清单当前未做离线数字签名；它从本仓库 `main` 获取，所有新镜像必须通过实测，清单版本只增不减。仓库更新后请同步推送 `Assets/mirrors.json`，否则默认在线更新仍会看到旧版清单。
- 未签名的自发布 exe 可能触发 SmartScreen 提示，选择「仍要运行」即可。
- 不支持私有仓库、断点任务跨进程恢复、GitHub Token 或代理设置。

## 许可证

本项目基于 [MIT License](LICENSE) 开源，Copyright © 2026 ThinkCX。

# MirrorSpeed

[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](LICENSE)
[![.NET 9](https://img.shields.io/badge/.NET-9-512BD4.svg)](https://dotnet.microsoft.com/)
![Platform: Windows](https://img.shields.io/badge/Platform-Windows-0078D4.svg)

MirrorSpeed 是一个 Windows 桌面端 GitHub 链接下载与访问工具（WPF / .NET 9）。粘贴 GitHub 链接后，程序会识别资源类型、匹配可用镜像，并用小样本实测吞吐后选择下载通道；也可以通过 Hosts 优选 IP 加速访问 GitHub。

## 功能

- 支持 Release 附件、仓库与 Release 页面、源码包、Raw、blob、目录及 Gist 链接。
- 按最多 256KB 样本实测各镜像吞吐，排序并标出“最快”通道。
- 内置下载器支持单流、大文件 8 段并发、暂停续传与通道失败自动切换。
- GitHub Release API 提供摘要时校验 SHA-256；未提供时标记为“未验证”。
- 支持镜像启停与自定义、在线更新镜像清单、下载队列与历史记录。
- 一键开启 GitHub 访问加速：解析 GitHub 相关域名，实测候选 IP 后写入 hosts；可重新优选。
- 自动识别浏览器与剪贴板中的 GitHub 链接：无论是否开启访问加速，都会显示当前/最近访问的工程，并在启用自动复制时把链接写入剪贴板、填入搜索框；支持夸克、Edge、Chrome、Firefox 等浏览器窗口。

## 下载与使用

1. 前往 [Releases](https://github.com/ThinkCX/MirrorSpeed/releases) 下载绿色版 `MirrorSpeed.exe` 或安装版。
2. 运行程序；访问 GitHub 或复制 GitHub 链接后，识别到的链接会自动填入搜索框（也可手动粘贴），等待解析和测速。
3. 选择通道开始下载；在下载队列中可暂停、继续或打开所在文件夹。
4. 在设置中管理镜像、保存目录、自动切换以及“自动复制并填入当前工程链接”选项。
5. 点击标题栏的“加速访问 GitHub”并确认管理员授权即可开启；再次点击可关闭并恢复 hosts。
6. 自动复制开启时，即使没有开启访问加速，程序也会识别前台浏览器的 GitHub 链接和剪贴板中新复制的 GitHub 链接，自动填入搜索框并复制到剪贴板；关闭主窗口会驻留托盘继续工作，右键托盘图标可重新打开或退出。

绿色版为单文件自包含程序，无需安装 .NET；安装版按当前用户安装，无需管理员权限。配置与历史记录保存在 `%AppData%\MirrorSpeed`。

## 安全说明

- 下载功能只处理公开资源，不需要 GitHub 凭据；不支持私有仓库内容或写操作。
- 访问加速只改写本机 hosts 中由 MirrorSpeed 标记的区块。开启和关闭恢复都需要管理员授权；若程序被强制结束或系统关机，区块可能保留，下次启动会被识别并可关闭。
- 当前工程识别读取前台浏览器的地址栏/页面标题以及剪贴板文本中的 GitHub 链接；仅保留或填入 GitHub 链接，不读取页面内容或 HTTPS 流量，不保存、不上传。关闭“自动复制并填入当前工程链接”后不会读取剪贴板正文。
- 自动复制开启时会覆盖剪贴板，可在设置中关闭。
- 第三方镜像可能记录访问日志或修改内容。SHA-256 校验只在官方提供摘要时生效；无摘要的文件会明确标记为“未验证”。
- 发布包未做代码签名，首次运行可能触发 SmartScreen 提示。
- 镜像清单未做离线数字签名。

## 仓库结构

```text
MirrorSpeed/
├─ MirrorSpeed.sln
├─ src/MirrorSpeed/              WPF 主工程
│  ├─ Controls/                 可复用控件
│  ├─ Models/                   数据模型
│  ├─ Platform/                 浏览器、托盘等平台适配
│  ├─ Services/                 下载、探测、更新与 Hosts
│  ├─ Themes/                   主题与控件模板
│  ├─ ViewModels/               展示模型
│  ├─ Views/                    MainWindow 与按职责拆分的代码后置
│  ├─ App.xaml(.cs)
│  └─ MirrorSpeed.csproj
├─ tests/MirrorSpeed.Tests/      离线回归与性能测试
├─ Assets/                       图标与在线镜像清单（保持稳定原始 URL）
├─ installer/                    NSIS 安装脚本与向导图
├─ tools/                        图标生成脚本
├─ dist/                         本地发布输出（Git 忽略）
└─ .github/workflows/
```

## 构建

需要 .NET 9 SDK；生成安装包需要 NSIS 3。

```powershell
# 构建整个解决方案
dotnet build MirrorSpeed.sln -c Release

# 运行离线测试
dotnet run --project tests\MirrorSpeed.Tests\MirrorSpeed.Tests.csproj -c Release

# 发布绿色版
dotnet publish src\MirrorSpeed\MirrorSpeed.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true -o dist

# 生成安装包
makensis /INPUTCHARSET UTF8 "$((Resolve-Path installer\MirrorSpeed.nsi).Path)"
```

## 许可证

本项目基于 [MIT License](LICENSE) 开源。

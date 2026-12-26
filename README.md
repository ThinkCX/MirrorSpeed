# MirrorSpeed

[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](LICENSE)
[![.NET 9](https://img.shields.io/badge/.NET-9-512BD4.svg)](https://dotnet.microsoft.com/)
![Platform: Windows](https://img.shields.io/badge/Platform-Windows-0078D4.svg)

MirrorSpeed 是一个 Windows 桌面端 GitHub 链接下载工具（WPF / .NET 9）。粘贴 GitHub 链接后，程序会识别资源类型、匹配可用镜像，并用小样本实测吞吐后选择下载通道。

## 功能

- 支持 Release 附件、仓库与 Release 页面、源码包、Raw、blob、目录及 Gist 链接。
- 按最多 256KB 样本实测各镜像吞吐，排序并标出“最快”通道。
- 内置下载器支持单流、大文件 8 段并发、暂停续传与通道失败自动切换。
- GitHub Release API 提供摘要时校验 SHA-256；未提供时标记为“未验证”。
- 支持镜像启停与自定义、在线更新镜像清单、下载队列与历史记录。

## 下载与使用

1. 前往 [Releases](https://github.com/ThinkCX/MirrorSpeed/releases) 下载绿色版 `MirrorSpeed.exe` 或安装版。
2. 运行程序，粘贴 GitHub 链接，等待解析和测速。
3. 选择通道开始下载；在下载队列中可暂停、继续或打开所在文件夹。
4. 在设置中管理镜像、保存目录与自动切换选项。

绿色版为单文件自包含程序，无需安装 .NET；安装版按当前用户安装，无需管理员权限。配置与历史记录保存在 `%AppData%\MirrorSpeed`。

## 安全说明

- 仅处理公开链接，不需要 GitHub 凭据；不支持私有仓库或写操作。
- 第三方镜像可能记录访问日志或修改内容。SHA-256 校验只在官方提供摘要时生效；无摘要的文件会明确标记为“未验证”。
- 发布包未做代码签名，首次运行可能触发 SmartScreen 提示。
- 镜像清单未做离线数字签名。

## 构建

需要 .NET 9 SDK；生成安装包需要 NSIS 3。

```powershell
# 构建
dotnet build MirrorSpeed.csproj -c Release

# 运行离线测试
dotnet run --project tests\MirrorSpeed.Tests\MirrorSpeed.Tests.csproj -c Release

# 发布绿色版
dotnet publish MirrorSpeed.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true -o dist

# 生成安装包
makensis /INPUTCHARSET UTF8 "$((Resolve-Path installer\MirrorSpeed.nsi).Path)"
```

## 许可证

本项目基于 [MIT License](LICENSE) 开源，Copyright © 2026 ThinkCX。

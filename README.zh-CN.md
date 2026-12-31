<div align="center">

# WinKit

**面向 Windows 用户与 AI 智能体的轻量原生工具箱。**

[![Windows](https://img.shields.io/badge/Windows-x64%20%7C%20ARM64-0078D4?logo=windows&logoColor=white)](https://github.com/techstay/winkit)
[![.NET 10](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/)
[![CI](https://github.com/techstay/winkit/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/techstay/winkit/actions/workflows/ci.yml)
[![License](https://img.shields.io/badge/license-MIT-2EA44F)](LICENSE)

[English](README.md) · 简体中文

</div>

一个可执行文件，覆盖日常 Windows 自动化操作。人可以直接使用命令行，脚本和智能体可以获得结构化 JSON 与完整命令定义。采用 C# 和 Windows 原生 API，不依赖第三方 NuGet 包。

## 快速开始

WinKit 0.2.0 为 .NET 重写版。在 Windows 上使用 **.NET 10 SDK** 构建。在新版正式打标签发布之前，GitHub 旧版本仍可能是 Rust 实现。

```powershell
dotnet publish WinKit/WinKit.csproj -c Release -r win-x64 --no-self-contained -p:PublishSingleFile=true -o out/win-x64
.\out\win-x64\winkit.exe doctor
```

此精简版需要已安装 .NET 10 运行时。ARM64 Windows 使用 `win-arm64`。如需无需预装运行时的独立可执行文件，将 `--no-self-contained` 替换为 `--self-contained true -p:PublishTrimmed=false -p:IncludeNativeLibrariesForSelfExtract=true`。

正式发布后，从 [Releases](https://github.com/techstay/winkit/releases) 下载对应压缩包，解压后运行其中的 `install.ps1`。默认安装到 `~/.local/bin`；远程下载会验证 SHA-256。

## 常用示例

```powershell
winkit sys info
winkit audio volume
winkit win list --json
winkit display screenshot --dry-run
winkit sys restart --dry-run
winkit schema
```

### 桌面图标记忆

先保存喜欢的布局，图标位置被打乱后预览并恢复。

```powershell
winkit icons save everyday
winkit icons saved
winkit icons restore everyday --dry-run
winkit icons restore everyday
```

恢复前校验显示器几何与 DPI，移动前自动创建安全快照，恢复后逐个检查坐标。此功能只恢复图标位置，不会找回丢失的文件；需要交互式 Explorer 桌面。

### 终端语音

```powershell
winkit tts voices
winkit tts speak "你好，世界"
"通过管道朗读文字" | winkit tts speak --stdin
winkit tts speak "你好" --engine mimo --voice 茉莉 --dry-run
```

默认采用离线 Windows SAPI。显式启用小米 MiMo（`mimo-v2.5-tts`）时，将 `MIMO_API_KEY` 配置在环境变量或现有的用户级 `~/.config/secrets/.env` 中，再移除 `--dry-run`。在线引擎会将文字发送给小米，请查看[当前定价](https://mimo.mi.com/platform/docs/zh-CN/price/pay-as-you-go)。不会自动切换付费模型或记录语音正文。

## 功能速览

| 命令域 | 功能 |
| --- | --- |
| `sys` | 系统信息、电池、运行时间、会话和电源 |
| `audio` | 音量、静音、音频设备 |
| `display` | 显示器、亮度、截图、显示器开关 |
| `win` | 窗口查找、聚焦、移动、尺寸、状态 |
| `proc` | 进程列表、优先级、终止 |
| `clip` | 剪贴板文本 |
| `reg` | 注册表查询与编辑 |
| `fs` | 回收站、快捷方式、文件时间 |
| `icons` | 桌面图标位置保存、列表、恢复 |
| `env` | 环境变量 |
| `time` | 时间与时区 |
| `tweak` | TOML 系统设置预设与回滚快照 |
| `tts` | 离线 SAPI 与可选 MiMo 语音 |

具体参数参见 `winkit <domain> <action> --help`；智能体可用 `winkit schema` 获取完整命令树（契约版本 1）。终端默认表格，使用 `--json` 或 `--format json` 获取结构化输出。

## 安全与隐私

- 全部 45 个可变更状态的子命令支持 **`--dry-run`**。预览允许读取目标元数据，但不修改设置、不写文件或审计日志、不截取像素、不播放语音、不调用 MiMo。
- 关机、重启、注销、清空回收站及覆盖已有备份、快捷方式等操作，按需确认或使用 `--yes`；预览不会弹出确认。
- 文件回收仅支持本地固定磁盘，且必须确认回收成功；注册表保护与预设回滚机制会拒绝不安全操作。
- 桌面恢复拒绝不匹配的显示器配置。预览无法预测实际截图内容或之后的权限变化。
- 审计、预设与图标数据保存在 `%LOCALAPPDATA%\winkit`；不记录密钥、剪贴板或语音正文。

## 开发

```powershell
dotnet build WinKit.sln -c Release -warnaserror
dotnet run --project WinKit.Tests/WinKit.Tests.csproj -c Release --no-build
```

解决方案包含 CLI 与零第三方包的测试运行器。测试按功能拆分为单元测试、命令契约和预览矩阵。参见[验证记录](VALIDATION.md)与[更新日志](CHANGELOG.md)。GitHub Actions 自动验证 `main` 提交和 PR；推送与项目版本一致的 `vX.Y.Z` 标签会自动测试、构建 x64/ARM64 自包含压缩包、校验 SHA-256 并发布 Release。发布物保留 COM 所需的完整运行时。

[MIT License](LICENSE) © techstay

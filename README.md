<div align="center">

# WinKit

**A small, native Windows toolkit for humans and AI agents.**

[![Windows](https://img.shields.io/badge/Windows-x64%20%7C%20ARM64-0078D4?logo=windows&logoColor=white)](https://github.com/techstay/winkit)
[![.NET 10](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/)
[![CI](https://github.com/techstay/winkit/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/techstay/winkit/actions/workflows/ci.yml)
[![License](https://img.shields.io/badge/license-MIT-2EA44F)](LICENSE)

English · [简体中文](README.zh-CN.md)

</div>

WinKit brings everyday Windows automation into one executable: a human-friendly CLI, structured JSON for scripts, and discoverable commands for agents. It uses C# and native Windows APIs, without third-party NuGet dependencies.

## Getting started

WinKit 0.2.0 is the .NET rewrite. Build it with the **.NET 10 SDK** on Windows. Existing GitHub releases may still contain the previous Rust implementation until a new release is tagged.

```powershell
dotnet publish WinKit/WinKit.csproj -c Release -r win-x64 --no-self-contained -p:PublishSingleFile=true -o out/win-x64
.\out\win-x64\winkit.exe doctor
```

This compact build requires the .NET 10 runtime. Use `win-arm64` for Windows on Arm. To produce a self-contained executable without a preinstalled runtime, replace `--no-self-contained` with `--self-contained true -p:PublishTrimmed=false -p:IncludeNativeLibrariesForSelfExtract=true`.

For a tagged release, download the matching archive from [Releases](https://github.com/techstay/winkit/releases), extract it and run its `install.ps1`. The installer places `winkit.exe` in `~/.local/bin` by default; remote downloads are SHA-256 verified.

## Quick examples

```powershell
winkit sys info
winkit audio volume
winkit win list --json
winkit display screenshot --dry-run
winkit sys restart --dry-run
winkit schema
```

### Restore your desktop

Save a layout before changing icon positions, then preview and restore it when needed.

```powershell
winkit icons save everyday
winkit icons saved
winkit icons restore everyday --dry-run
winkit icons restore everyday
```

WinKit checks display geometry and DPI, saves a safety snapshot before moving icons, and verifies coordinates after restoration. It restores positions, not missing files. An interactive Explorer desktop is required.

### Speak from the terminal

```powershell
winkit tts voices
winkit tts speak "Hello from WinKit"
"Read this aloud" | winkit tts speak --stdin
winkit tts speak "你好" --engine mimo --voice 茉莉 --dry-run
```

Windows SAPI is the offline default. To explicitly use Xiaomi MiMo (`mimo-v2.5-tts`), configure `MIMO_API_KEY` in your environment or in the existing user-level `~/.config/secrets/.env` file, then remove `--dry-run`. The online engine sends text to Xiaomi; consult [current pricing](https://mimo.mi.com/platform/docs/zh-CN/price/pay-as-you-go). No automatic paid fallback or speech-text audit.

## Command overview

| Domain | Capabilities |
| --- | --- |
| `sys` | System information, battery, uptime, session and power |
| `audio` | Volume, mute and audio devices |
| `display` | Monitors, brightness, screenshots and monitor power |
| `win` | Find, focus, move, resize and manage windows |
| `proc` | Process list, priority and termination |
| `clip` | Clipboard text |
| `reg` | Registry queries and edits |
| `fs` | Recycle Bin, shortcuts and file timestamps |
| `icons` | Desktop layout save, list and restore |
| `env` | Environment variables |
| `time` | Local time and time zone |
| `tweak` | TOML-based Windows settings with rollback snapshots |
| `tts` | Offline SAPI and optional MiMo speech |

Discover arguments via `winkit <domain> <action> --help`. For automation, `winkit schema` describes the complete command tree (contract version 1). Use `--json` or `--format json` for structured output; terminals default to tables.

## Safety and privacy

- All 45 mutation-capable subcommands support **`--dry-run`**. Previews can read target metadata but do not modify settings, write files or audit logs, capture pixels, play speech or call MiMo.
- Destructive operations such as shutdown, restart, logoff, emptying the Recycle Bin, and overwriting existing backups or shortcuts require confirmation or `--yes` where applicable. A preview never prompts.
- File trash is restricted to local fixed drives and must successfully recycle the item. Registry protection and tweak rollback guards deliberately reject unsafe actions.
- Desktop restore refuses incompatible display geometry. A screenshot preview cannot predict actual pixels or later permission changes.
- Local audit, tweak and layout data live in `%LOCALAPPDATA%\winkit`; credentials, clipboard text and speech text are not logged.

## Development

```powershell
dotnet build WinKit.sln -c Release -warnaserror
dotnet run --project WinKit.Tests/WinKit.Tests.csproj -c Release --no-build
```

The solution contains the CLI and a package-free test runner. Tests are grouped by feature: unit tests, CLI contracts, and a dry-run matrix. See [validation notes](VALIDATION.md) and [changelog](CHANGELOG.md). GitHub Actions validates pushes to `main` and pull requests. A matching `vX.Y.Z` tag on `main` triggers tests, self-contained x64/ARM64 packaging, checksum verification and publication to GitHub Releases. Releases are untrimmed for COM compatibility.

[MIT License](LICENSE) © techstay

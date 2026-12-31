# Changelog

This project follows [Semantic Versioning](https://semver.org/) and [Keep a Changelog](https://keepachangelog.com/en/1.1.0/). The CLI JSON contract version remains 1 for compatible, additive changes.

## [0.2.0] - 2026-12-31

### Added

- Desktop icon layout backup and verified restore, including multi-monitor/DPI guards and automatic safety snapshots.
- Native Windows SAPI speech and explicit opt-in Xiaomi MiMo speech.
- Complete dry-run regression matrix and zero-package test harness.

### Changed

- Reimplemented the toolkit in C# / .NET 10 using native Windows APIs and COM, retaining historical commands.
- Grouped command handlers, icon layout, tweaks and tests by responsibility.
- CI and release packaging target Windows x64 and ARM64.
- Updated bilingual documentation and made installation compatible with single-file .NET release archives.

### Fixed

- Confirmation and preview safeguards for destructive commands and overwrites.
- Strict recycle-only deletion, protected registry paths, tweak snapshots and rollback.
- System voice playback and window-opacity ownership handling.

## [0.1.0]

- Initial release with system, audio, display, window, process, clipboard, registry, filesystem, environment, time and tweak commands.
- Machine-readable JSON, command schema, installer, and x64/ARM64 release archives.

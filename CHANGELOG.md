# Changelog

All notable changes to this project are documented here. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and the project follows
[Semantic Versioning](https://semver.org/). The JSON envelope is the public contract; any change
to its shape, error codes or exit codes bumps `contract_version` in `winkit schema`.

## [Unreleased]

### Added

- `contract_version` field at the root of `winkit schema` output.
- GitHub Actions CI (fmt, clippy, unit tests, prettier) and an automated release workflow (on `main`
  pushes and `v*` tags) that publishes x64 and arm64 zips with SHA-256 checksums plus `install.ps1`.
- `install.ps1` one-liner installer (remote GitHub Release download with SHA-256 verification or
  offline local-archive install, plus persistent User `PATH` setup).
- `deny.toml` for `cargo-deny` (advisories, licenses, bans, sources).
- Contract tests for the real write path of `reg set` / `reg del` against a throwaway HKCU key.

## [0.1.0]

### Added

- Initial release: `sys`, `audio`, `display`, `win`, `proc`, `clip`, `reg`, `fs`, `env`, `time`
  and `tweak` domains behind a single JSON envelope, with `--dry-run` on every mutating command.
- Screenshots, window geometry, process priority and session actions.

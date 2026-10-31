# winkit

**English** · [简体中文](README.zh-CN.md)

![Windows 10+](https://img.shields.io/badge/Windows-10%2B-0078D6?style=flat-square&logo=windows11&logoColor=white) ![Rust 1.85+](https://img.shields.io/badge/Rust-1.85%2B-B7410E?style=flat-square&logo=rust&logoColor=white) ![MIT licensed](https://img.shields.io/badge/license-MIT-3DA639?style=flat-square) ![965 KB single binary](https://img.shields.io/badge/binary-965%20KB-4B5563?style=flat-square) ![no runtime](https://img.shields.io/badge/runtime-none-4B5563?style=flat-square)

**One binary. One envelope. Every Windows primitive an agent needs.**

`winkit` wraps the Windows operations an agent keeps needing — windows, processes,
registry, audio, clipboard, power, environment, files, screenshots — behind one
two-level command tree (`winkit <domain> <action>`) that always answers in a
machine-readable JSON envelope (or a human-readable table when interactive). One
965 KB executable, no runtime, no installer, no dependencies.

```powershell
# Install the latest prebuilt release to ~/.local/bin and add it to User PATH:
irm https://github.com/techstay/winkit/releases/latest/download/install.ps1 | iex

# Or build from source:
cargo build --release          # target/release/winkit.exe
cargo install --path .         # or put it on PATH
```

## Global flags & root commands

| Flag / Command                 | Effect                                                        |
| ------------------------------ | ------------------------------------------------------------- |
| `--json`                       | shorthand for `--format json`                                 |
| `--format <auto\|json\|table>` | override format inference (`auto` emits JSON when piped)      |
| `--dry-run`                    | preview as `{current, intended}`, write nothing, never prompt |
| `-y, --yes`                    | skip the confirmation that destructive operations require     |
| `-q, --quiet`                  | suppress informational notes on stderr                        |
| `--tweaks-path <DIR>`          | load extra tweak definitions from disk                        |
| `winkit doctor`                | report platform, privileges, and capability availability      |
| `winkit schema [PATH...]`      | dump the machine-readable command contract as JSON            |

Exit codes: `0` success · `1` failure (`WIN32_ERROR`, `IO_ERROR`) · `2` bad input
(`INVALID_INPUT`) · `3` access denied (`ACCESS_DENIED`) · `4` not found
(`NOT_FOUND`) · `5` unsupported (`UNSUPPORTED`) · `130` cancelled (`CANCELLED`).

## Command reference

### `sys` — machine and session

| Action                                  | Effect                                                                     |
| --------------------------------------- | -------------------------------------------------------------------------- |
| `info`                                  | OS name/version/build/arch, CPU, memory, hostname, uptime, elevation       |
| `battery`                               | charge percent, AC state, time remaining; desktops report `present: false` |
| `uptime`                                | seconds, human duration, boot time                                         |
| `lock`                                  | lock the current session                                                   |
| `logoff`                                | sign the current user out; other sessions keep running                     |
| `refresh`                               | broadcast `WM_SETTINGCHANGE` so applications re-read the registry          |
| `sleep`                                 | suspend to RAM                                                             |
| `hibernate`                             | hibernate to disk                                                          |
| `shutdown [--in N] [--force] [--abort]` | delayed or immediate shutdown; `--abort` cancels a pending one             |
| `restart [--in N] [--force]`            | delayed or immediate restart                                               |

### `audio` — default output device

| Action                       | Effect                                                            |
| ---------------------------- | ----------------------------------------------------------------- |
| `volume [LEVEL]`             | read level + mute state, or set 0–100                             |
| `mute` / `unmute` / `toggle` | mute state, idempotent except `toggle`                            |
| `devices`                    | active render endpoints, with their names and the default flagged |

### `display` — monitors and capture

| Action                                                   | Effect                                                               |
| -------------------------------------------------------- | -------------------------------------------------------------------- |
| `list`                                                   | every physical panel: description, DDC/CI controllable, level, range |
| `brightness [LEVEL] [--monitor N]`                       | read or set brightness (0–100), optionally on a specific panel       |
| `off` / `on`                                             | power off all monitors, or power them back on                        |
| `screenshot [PATH] [--region X,Y,W,H] [--window TARGET]` | capture screen, region, or window to a PNG (defaults to `%TEMP%`)    |

### `win` — top-level windows

Targets accept a process ID (`1234` or `pid:1234`), an exact handle (`hwnd:132586`),
or a case-insensitive title/process substring.

| Action                         | Effect                                                                                    |
| ------------------------------ | ----------------------------------------------------------------------------------------- |
| `list [--filter TEXT] [--all]` | on-screen windows (visible, uncloaked, on a monitor); `--all` adds hidden and parked ones |
| `focus TARGET`                 | raise and activate                                                                        |
| `close TARGET`                 | ask the window to close gracefully (`WM_CLOSE`)                                           |
| `min` / `max` / `restore`      | minimize, maximize, or restore `TARGET`                                                   |
| `hide` / `show`                | hide or show `TARGET`                                                                     |
| `top TARGET [--off]`           | set or clear always-on-top                                                                |
| `opacity TARGET VALUE`         | set opacity (`0` transparent – `255` opaque)                                              |
| `move TARGET X Y`              | move the top-left corner; negative coordinates are accepted                               |
| `resize TARGET W H`            | resize, keeping the current top-left corner                                               |
| `center TARGET`                | centre on the work area of the monitor it currently occupies                              |

### `proc` — processes

| Action                                                             | Effect                                                                                      |
| ------------------------------------------------------------------ | ------------------------------------------------------------------------------------------- |
| `list [--filter TEXT] [--sort memory\|cpu\|name\|pid] [--limit N]` | processes with memory, CPU time (`--sort cpu` samples `cpu_percent`), thread count          |
| `kill TARGET [--force]`                                            | terminate by PID or name; critical processes refuse without `--force`                       |
| `priority TARGET [LEVEL]`                                          | read or set priority (`idle`, `below-normal`, `normal`, `above-normal`, `high`, `realtime`) |

### `clip` — clipboard

| Action                     | Effect                         |
| -------------------------- | ------------------------------ |
| `get`                      | current text, or `empty: true` |
| `set TEXT` / `set --stdin` | write text                     |
| `clear`                    | empty the clipboard            |

### `reg` — registry

| Action                                                                | Effect                                                     |
| --------------------------------------------------------------------- | ---------------------------------------------------------- |
| `get KEY [NAME]`                                                      | read a typed value; omitted `NAME` reads the default value |
| `set KEY NAME VALUE [--type sz\|expand\|dword\|qword\|multi\|binary]` | write a value, reporting the previous value                |
| `del KEY [NAME] [--recursive]`                                        | delete a value; deleting a key requires `--yes`            |
| `list KEY [--values] [--keys]`                                        | inspect a key; lists both values and subkeys by default    |

### `fs` — files, recycle bin, and shortcuts

| Action                                                  | Effect                                                                 |
| ------------------------------------------------------- | ---------------------------------------------------------------------- |
| `trash PATH...`                                         | move to the recycle bin as one undo unit (`FOF_ALLOWUNDO`)             |
| `empty-trash`                                           | empty the recycle bin on all drives (requires `--yes`)                 |
| `shortcut TARGET LINK [--args] [--workdir] [--icon]`    | create a `.lnk` shortcut                                               |
| `touch-time PATH [--created] [--modified] [--accessed]` | read or set timestamps (`now`, unix seconds, or `YYYY-MM-DDTHH:MM:SS`) |

### `env` — environment variables

| Action                                  | Effect                                                        |
| --------------------------------------- | ------------------------------------------------------------- |
| `list [--scope process\|user\|machine]` | list variables in a scope (defaults to `process`)             |
| `get NAME [--scope ...]`                | read one variable (defaults to `process`)                     |
| `set NAME VALUE [--scope ...]`          | persist and broadcast `WM_SETTINGCHANGE` (defaults to `user`) |
| `del NAME [--scope ...]`                | remove a persisted variable (defaults to `user`)              |

### `time` — clock and timezone

| Action | Effect                                    |
| ------ | ----------------------------------------- |
| `get`  | local time, UTC, epoch, timezone, offset  |
| `tz`   | timezone configuration and daylight rules |

### `tweak` — curated registry presets

| Action                                         | Effect                                                             |
| ---------------------------------------------- | ------------------------------------------------------------------ |
| `list [--tag TAG] [--risk LEVEL] [--ids-only]` | list built-in and custom tweaks                                    |
| `show ID`                                      | show the full definition of one tweak                              |
| `status [IDS...] [--tag TAG]`                  | compare live registry values (`applied`, `partial`, `not-applied`) |
| `apply [IDS...] [--tag TAG]`                   | snapshot previous values, apply tweaks, and broadcast change       |
| `revert [IDS...] [--tag TAG]`                  | restore the values saved before `apply`                            |

## License

MIT — see [LICENSE](LICENSE).

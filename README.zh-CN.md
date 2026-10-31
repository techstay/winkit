# winkit

[English](README.md) · **简体中文**

![Windows 10+ 平台](https://img.shields.io/badge/Windows-10%2B-0078D6?style=flat-square&logo=windows11&logoColor=white) ![Rust 1.85+](https://img.shields.io/badge/Rust-1.85%2B-B7410E?style=flat-square&logo=rust&logoColor=white) ![MIT 许可](https://img.shields.io/badge/license-MIT-3DA639?style=flat-square) ![965 KB 单文件](https://img.shields.io/badge/binary-965%20KB-4B5563?style=flat-square) ![零运行时依赖](https://img.shields.io/badge/runtime-none-4B5563?style=flat-square)

**一个二进制，一个信封，agent 需要的每一种 Windows 原语。**

`winkit` 是面向 AI agent 与脚本化自动化的单文件 Windows 工具箱。它把常用的系统操作 —— 窗口、进程、注册表、音频、剪贴板、电源、环境变量、文件、截图 —— 收进一棵两级命令树（`winkit <domain> <action>`），每次调用都以机器可读的 JSON 信封（或交互终端下的表格）作答。单个 965 KB 可执行文件，无运行时、无安装器、无外部依赖。

```powershell
# 一键下载最新预编译 Release 到 ~/.local/bin 并自动写入用户 PATH：
irm https://github.com/techstay/winkit/releases/latest/download/install.ps1 | iex

# 或从源码编译：
cargo build --release          # 产出 target/release/winkit.exe
cargo install --path .         # 或安装到 PATH
```

## 全局参数与根命令

| 参数 / 命令                    | 作用                                                      |
| ------------------------------ | --------------------------------------------------------- |
| `--json`                       | `--format json` 的简写                                    |
| `--format <auto\|json\|table>` | 覆盖格式推断（`auto` 在管道下输出 JSON，终端下输出表格）  |
| `--dry-run`                    | 以 `{current, intended}` 预览变更，不执行写入、不弹窗提示 |
| `-y, --yes`                    | 跳过高危或破坏性操作所需的确认                            |
| `-q, --quiet`                  | 抑制 stderr 上的提示信息                                  |
| `--tweaks-path <DIR>`          | 从指定目录加载额外的 TOML tweak 定义                      |
| `winkit doctor`                | 检查当前平台、提权状态与硬件能力可用性                    |
| `winkit schema [PATH...]`      | 输出机器可读的完整（或指定子命令）JSON 契约               |

退出码：`0` 成功 · `1` 一般失败（`WIN32_ERROR`, `IO_ERROR`） · `2` 输入有误（`INVALID_INPUT`） · `3` 拒绝访问（`ACCESS_DENIED`） · `4` 未找到（`NOT_FOUND`） · `5` 不支持（`UNSUPPORTED`） · `130` 用户取消（`CANCELLED`）。

## 命令行功能速查

### `sys` —— 系统与会话电源

| 动作                                    | 作用                                                           |
| --------------------------------------- | -------------------------------------------------------------- |
| `info`                                  | 系统名/版本/构建号/架构、CPU、内存、主机名、运行时长、提权状态 |
| `battery`                               | 电量百分比、交流电状态、剩余时间；台式机报 `present: false`    |
| `uptime`                                | 运行秒数、人类可读时长、启动时间                               |
| `lock`                                  | 锁定当前会话                                                   |
| `logoff`                                | 注销当前用户；其它会话继续运行                                 |
| `refresh`                               | 广播 `WM_SETTINGCHANGE`，让运行中的应用重读注册表              |
| `sleep` / `hibernate`                   | 挂起到内存（睡眠） / 休眠到磁盘                                |
| `shutdown [--in N] [--force] [--abort]` | 延时或立即关机；`--abort` 取消待执行的关机                     |
| `restart [--in N] [--force]`            | 延时或立即重启                                                 |

### `audio` —— 默认音频输出

| 动作                         | 作用                                     |
| ---------------------------- | ---------------------------------------- |
| `volume [LEVEL]`             | 读取当前音量与静音状态，或设置 0–100     |
| `mute` / `unmute` / `toggle` | 静音、取消静音或切换状态                 |
| `devices`                    | 列出活动的播放设备名称并标记默认输出设备 |

### `display` —— 显示器与截图

| 动作                                                     | 作用                                                    |
| -------------------------------------------------------- | ------------------------------------------------------- |
| `list`                                                   | 列出每块物理屏幕：描述、DDC/CI 支持状态、当前亮度与范围 |
| `brightness [LEVEL] [--monitor N]`                       | 读取或设置亮度（0–100），可指定屏幕索引                 |
| `off` / `on`                                             | 关闭所有显示器电源，或重新点亮                          |
| `screenshot [PATH] [--region X,Y,W,H] [--window TARGET]` | 截取全屏、矩形区域或单个窗口为 PNG（默认存至 `%TEMP%`） |

### `win` —— 顶层窗口控制

目标选择器 `TARGET` 支持进程 ID（`1234` 或 `pid:1234`）、精确窗口句柄（`hwnd:132586`），或窗口标题/进程名的不区分大小写子串。

| 动作                           | 作用                                               |
| ------------------------------ | -------------------------------------------------- |
| `list [--filter TEXT] [--all]` | 列出屏上可见窗口；`--all` 追加隐藏与停放的后台窗口 |
| `focus TARGET`                 | 提升并激活目标窗口到前台                           |
| `close TARGET`                 | 请求窗口优雅关闭（`WM_CLOSE`）                     |
| `min` / `max` / `restore`      | 最小化、最大化或还原窗口                           |
| `hide` / `show`                | 隐藏或显示窗口                                     |
| `top TARGET [--off]`           | 置顶窗口，或使用 `--off` 取消置顶                  |
| `opacity TARGET VALUE`         | 设置窗口透明度（`0` 全透明 – `255` 不透明）        |
| `move TARGET X Y`              | 移动窗口左上角坐标（支持多屏负坐标）               |
| `resize TARGET W H`            | 调整窗口宽高，保持当前左上角位置                   |
| `center TARGET`                | 在窗口当前所在显示器的工作区居中                   |

### `proc` —— 进程管理

| 动作                                                               | 作用                                                                                         |
| ------------------------------------------------------------------ | -------------------------------------------------------------------------------------------- |
| `list [--filter TEXT] [--sort memory\|cpu\|name\|pid] [--limit N]` | 列出进程的内存、CPU 时间（`--sort cpu` 会采样 `cpu_percent`）与线程数                        |
| `kill TARGET [--force]`                                            | 按 PID 或名称终止进程；关键系统进程不带 `--force` 会拒绝                                     |
| `priority TARGET [LEVEL]`                                          | 读取或设置进程优先级（`idle`, `below-normal`, `normal`, `above-normal`, `high`, `realtime`） |

### `clip` —— 剪贴板

| 动作                       | 作用                         |
| -------------------------- | ---------------------------- |
| `get`                      | 读取当前文本或 `empty: true` |
| `set TEXT` / `set --stdin` | 写入文本（支持从标准输入读） |
| `clear`                    | 清空剪贴板                   |

### `reg` —— 注册表读写

| 动作                                                                  | 作用                                         |
| --------------------------------------------------------------------- | -------------------------------------------- |
| `get KEY [NAME]`                                                      | 读取保留类型的注册表值；省略 `NAME` 读默认值 |
| `set KEY NAME VALUE [--type sz\|expand\|dword\|qword\|multi\|binary]` | 写入值并返回修改前的旧值                     |
| `del KEY [NAME] [--recursive]`                                        | 删除值；省略 `NAME` 删除整个键（需 `--yes`） |
| `list KEY [--values] [--keys]`                                        | 枚举键下的值与子键（默认同时列出）           |

### `fs` —— 文件、回收站与快捷方式

| 动作                                                    | 作用                                                            |
| ------------------------------------------------------- | --------------------------------------------------------------- |
| `trash PATH...`                                         | 作为单个撤销单元移入回收站（`FOF_ALLOWUNDO`）                   |
| `empty-trash`                                           | 清空所有驱动器的回收站（需 `--yes`）                            |
| `shortcut TARGET LINK [--args] [--workdir] [--icon]`    | 创建 `.lnk` 快捷方式                                            |
| `touch-time PATH [--created] [--modified] [--accessed]` | 读取或修改时间戳（支持 `now`、unix 秒或 `YYYY-MM-DDTHH:MM:SS`） |

### `env` —— 环境变量

| 动作                                    | 作用                                               |
| --------------------------------------- | -------------------------------------------------- |
| `list [--scope process\|user\|machine]` | 列出作用域内的变量（默认 `process`）               |
| `get NAME [--scope ...]`                | 读取单个环境变量（默认 `process`）                 |
| `set NAME VALUE [--scope ...]`          | 持久化变量并广播 `WM_SETTINGCHANGE`（默认 `user`） |
| `del NAME [--scope ...]`                | 删除已持久化的变量（默认 `user`）                  |

### `time` —— 时间与时区

| 动作  | 作用                             |
| ----- | -------------------------------- |
| `get` | 本地时间、UTC、epoch、时区与偏移 |
| `tz`  | 时区配置与夏令时规则             |

### `tweak` —— 系统注册表预设

| 动作                                           | 作用                                                      |
| ---------------------------------------------- | --------------------------------------------------------- |
| `list [--tag TAG] [--risk LEVEL] [--ids-only]` | 列出内置与自定义 tweak 预设                               |
| `show ID`                                      | 查看某条 tweak 的完整注册表定义                           |
| `status [IDS...] [--tag TAG]`                  | 对比实时注册表状态（`applied`, `partial`, `not-applied`） |
| `apply [IDS...] [--tag TAG]`                   | 备份旧值、应用预设并广播设置刷新                          |
| `revert [IDS...] [--tag TAG]`                  | 恢复 `apply` 前保存的注册表快照                           |

## 许可

MIT，详见 [LICENSE](LICENSE)。

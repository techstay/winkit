//! Command tree.
//!
//! Design rules, in order of precedence:
//!
//! 1. Exactly two levels: `<domain> <action>`. Everything else is a flag or a
//!    positional argument. Deeper nesting wastes an agent's tokens and makes
//!    the next command harder to guess.
//! 2. One action = one verb. No hidden modes toggled by a flag when a separate
//!    verb would be clearer. The two exceptions (`volume`, `brightness`) take
//!    an optional value: absent means read, present means write.
//! 3. Every action is self-describing through `--help`, and the whole tree is
//!    machine-readable through `winkit schema`.

use clap::{Args, Parser, Subcommand, ValueEnum};
use std::path::PathBuf;

#[derive(Copy, Clone, Debug, PartialEq, Eq, ValueEnum)]
pub enum OutputFormat {
    /// JSON when piped, table when interactive
    Auto,
    /// Always a JSON envelope
    Json,
    /// Always a human-readable table
    Table,
}

#[derive(Parser, Debug)]
#[command(
    name = "winkit",
    version,
    about = "Windows system toolkit for humans and AI agents",
    long_about = "A single-binary toolbox for the Windows operations agents keep needing: \
                  windows, processes, registry, audio, clipboard, power, tweaks.\n\n\
                  Output is a table for humans and a JSON envelope for programs. \
                  Run `winkit schema` for the full machine-readable contract.",
    disable_help_subcommand = true,
    arg_required_else_help = true,
    propagate_version = true,
    after_help = "Exit codes: 0 ok · 1 failure · 2 bad input · 3 access denied · 4 not found · 5 unsupported"
)]
pub struct Cli {
    /// Emit a JSON envelope (default when stdout is not a terminal)
    #[arg(long, global = true)]
    pub json: bool,

    /// Force an output format instead of inferring it from the terminal
    #[arg(long, global = true, value_enum, default_value_t = OutputFormat::Auto)]
    pub format: OutputFormat,

    /// Show what would change without writing anything
    #[arg(long, global = true)]
    pub dry_run: bool,

    /// Skip confirmation for destructive operations
    #[arg(short = 'y', long = "yes", global = true)]
    pub assume_yes: bool,

    /// Suppress informational notes on stderr
    #[arg(short, long, global = true)]
    pub quiet: bool,

    /// Load additional tweak definitions from a directory
    #[arg(long, global = true, value_name = "DIR")]
    pub tweaks_path: Option<PathBuf>,

    #[command(subcommand)]
    pub cmd: Cmd,
}

#[derive(Subcommand, Debug)]
pub enum Cmd {
    /// System information, session and power control
    Sys(SysArgs),
    /// Master output volume and devices
    Audio(AudioArgs),
    /// Monitor power and brightness
    Display(DisplayArgs),
    /// Top-level window control
    Win(WinArgs),
    /// Process listing and termination
    Proc(ProcArgs),
    /// Clipboard text
    Clip(ClipArgs),
    /// Registry read and write
    Reg(RegArgs),
    /// Files, recycle bin and shell links
    Fs(FsArgs),
    /// Environment variables
    Env(EnvArgs),
    /// Time, date and timezone
    Time(TimeArgs),
    /// Curated registry tweaks (privacy, explorer, taskbar)
    Tweak(TweakArgs),
    /// Report platform, privileges and capability availability
    Doctor,
    /// Dump the machine-readable command contract
    Schema {
        /// Narrow to one command path, e.g. `audio volume`
        path: Vec<String>,
    },
}

impl Cmd {
    pub fn label(&self) -> String {
        match self {
            Self::Sys(a) => format!("sys {}", a.action.label()),
            Self::Audio(a) => format!("audio {}", a.action.label()),
            Self::Display(a) => format!("display {}", a.action.label()),
            Self::Win(a) => format!("win {}", a.action.label()),
            Self::Proc(a) => format!("proc {}", a.action.label()),
            Self::Clip(a) => format!("clip {}", a.action.label()),
            Self::Reg(a) => format!("reg {}", a.action.label()),
            Self::Fs(a) => format!("fs {}", a.action.label()),
            Self::Env(a) => format!("env {}", a.action.label()),
            Self::Time(a) => format!("time {}", a.action.label()),
            Self::Tweak(a) => format!("tweak {}", a.action.label()),
            Self::Doctor => "doctor".into(),
            Self::Schema { .. } => "schema".into(),
        }
    }
}

// ---------------------------------------------------------------- sys

#[derive(Args, Debug)]
pub struct SysArgs {
    #[command(subcommand)]
    pub action: SysAction,
}

#[derive(Subcommand, Debug)]
pub enum SysAction {
    /// OS build, CPU, memory, hostname and uptime
    Info,
    /// Battery charge and AC state
    Battery,
    /// Time since last boot
    Uptime,
    /// Lock the current session
    Lock,
    /// Sign the current user out
    Logoff,
    /// Broadcast a settings change so running applications re-read the registry
    Refresh,
    /// Suspend to RAM
    Sleep,
    /// Hibernate to disk
    Hibernate,
    /// Shut down the machine
    Shutdown {
        /// Delay in seconds before shutting down
        #[arg(long = "in", value_name = "SECONDS", default_value_t = 0)]
        in_secs: u64,
        /// Force close of hung applications
        #[arg(long)]
        force: bool,
        /// Cancel a pending shutdown instead
        #[arg(long)]
        abort: bool,
    },
    /// Restart the machine
    Restart {
        /// Delay in seconds before restarting
        #[arg(long = "in", value_name = "SECONDS", default_value_t = 0)]
        in_secs: u64,
        /// Force close of hung applications
        #[arg(long)]
        force: bool,
    },
}

impl SysAction {
    pub fn label(&self) -> &'static str {
        match self {
            Self::Info => "info",
            Self::Battery => "battery",
            Self::Uptime => "uptime",
            Self::Lock => "lock",
            Self::Logoff => "logoff",
            Self::Refresh => "refresh",
            Self::Sleep => "sleep",
            Self::Hibernate => "hibernate",
            Self::Shutdown { .. } => "shutdown",
            Self::Restart { .. } => "restart",
        }
    }
}

// ---------------------------------------------------------------- audio

#[derive(Args, Debug)]
pub struct AudioArgs {
    #[command(subcommand)]
    pub action: AudioAction,
}

#[derive(Subcommand, Debug)]
pub enum AudioAction {
    /// Read the master volume, or set it when LEVEL is given
    Volume {
        /// Target level 0-100. Omit to read.
        level: Option<u8>,
    },
    /// Mute the default output
    Mute,
    /// Unmute the default output
    Unmute,
    /// Flip the mute state
    Toggle,
    /// List active render devices
    Devices,
}

impl AudioAction {
    pub fn label(&self) -> &'static str {
        match self {
            Self::Volume { .. } => "volume",
            Self::Mute => "mute",
            Self::Unmute => "unmute",
            Self::Toggle => "toggle",
            Self::Devices => "devices",
        }
    }
}

// ---------------------------------------------------------------- display

#[derive(Args, Debug)]
pub struct DisplayArgs {
    #[command(subcommand)]
    pub action: DisplayAction,
}

#[derive(Subcommand, Debug)]
pub enum DisplayAction {
    /// Power off all monitors
    Off,
    /// Power the monitors back on
    On,
    /// Read brightness, or set it when LEVEL is given (DDC/CI panels only)
    Brightness {
        /// Target level 0-100. Omit to read.
        level: Option<u8>,
        /// Panel to act on, as reported by `display list`
        #[arg(long, value_name = "INDEX")]
        monitor: Option<usize>,
    },
    /// Enumerate monitors
    List,
    /// Capture the screen, a region, or a single window as a PNG
    Screenshot {
        /// Output file. Defaults to a timestamped file under %TEMP%\winkit.
        path: Option<PathBuf>,
        /// Region to capture, as `X,Y,WIDTH,HEIGHT` in virtual-screen pixels
        #[arg(long, value_name = "X,Y,W,H", conflicts_with = "window")]
        region: Option<String>,
        /// Capture one window instead of the desktop
        #[arg(long, value_name = "TARGET", conflicts_with = "region")]
        window: Option<String>,
    },
}

impl DisplayAction {
    pub fn label(&self) -> &'static str {
        match self {
            Self::Off => "off",
            Self::On => "on",
            Self::Brightness { .. } => "brightness",
            Self::List => "list",
            Self::Screenshot { .. } => "screenshot",
        }
    }
}

// ---------------------------------------------------------------- win

#[derive(Args, Debug)]
pub struct WinArgs {
    #[command(subcommand)]
    pub action: WinAction,
}

#[derive(Subcommand, Debug)]
pub enum WinAction {
    /// List top-level windows
    List {
        /// Filter by title or process name substring
        #[arg(long, value_name = "TEXT")]
        filter: Option<String>,
        /// Include hidden and helper windows, not just on-screen ones
        #[arg(long)]
        all: bool,
    },
    /// Bring a window to the foreground
    Focus { target: String },
    /// Ask a window to close gracefully
    Close { target: String },
    /// Minimize a window
    Min { target: String },
    /// Maximize a window
    Max { target: String },
    /// Restore a window to its normal state
    Restore { target: String },
    /// Hide a window
    Hide { target: String },
    /// Show a previously hidden window
    Show { target: String },
    /// Toggle always-on-top, or disable it with --off
    Top {
        target: String,
        /// Remove the topmost flag instead of setting it
        #[arg(long)]
        off: bool,
    },
    /// Set window opacity (0 transparent - 255 opaque)
    Opacity { target: String, value: u8 },
    /// Move a window so its top-left corner lands on X,Y
    ///
    /// Negative coordinates are normal on multi-monitor setups (a panel to the
    /// left of the primary reports a negative X), so they are accepted as-is.
    #[command(allow_negative_numbers = true)]
    Move { target: String, x: i32, y: i32 },
    /// Resize a window
    Resize {
        target: String,
        width: i32,
        height: i32,
    },
    /// Centre a window on the monitor it currently occupies
    Center { target: String },
}

impl WinAction {
    pub fn label(&self) -> &'static str {
        match self {
            Self::List { .. } => "list",
            Self::Focus { .. } => "focus",
            Self::Close { .. } => "close",
            Self::Min { .. } => "min",
            Self::Max { .. } => "max",
            Self::Restore { .. } => "restore",
            Self::Hide { .. } => "hide",
            Self::Show { .. } => "show",
            Self::Top { .. } => "top",
            Self::Opacity { .. } => "opacity",
            Self::Move { .. } => "move",
            Self::Resize { .. } => "resize",
            Self::Center { .. } => "center",
        }
    }
}

// ---------------------------------------------------------------- proc

#[derive(Copy, Clone, Debug, PartialEq, Eq, ValueEnum)]
pub enum SortKey {
    Memory,
    Cpu,
    Name,
    Pid,
}

/// Maps onto the Win32 `*_PRIORITY_CLASS` constants.
#[derive(Copy, Clone, Debug, PartialEq, Eq, ValueEnum)]
pub enum Priority {
    Idle,
    BelowNormal,
    Normal,
    AboveNormal,
    High,
    /// Needs the `SeIncreaseBasePriority` privilege; refused without elevation
    Realtime,
}

impl Priority {
    pub fn as_str(self) -> &'static str {
        match self {
            Self::Idle => "idle",
            Self::BelowNormal => "below-normal",
            Self::Normal => "normal",
            Self::AboveNormal => "above-normal",
            Self::High => "high",
            Self::Realtime => "realtime",
        }
    }
}

#[derive(Args, Debug)]
pub struct ProcArgs {
    #[command(subcommand)]
    pub action: ProcAction,
}

#[derive(Subcommand, Debug)]
pub enum ProcAction {
    /// List processes
    List {
        /// Filter by process name substring
        #[arg(long, value_name = "TEXT")]
        filter: Option<String>,
        /// Sort order
        #[arg(long, value_enum, default_value_t = SortKey::Memory)]
        sort: SortKey,
        /// Maximum rows to return
        #[arg(long, default_value_t = 25)]
        limit: usize,
    },
    /// Terminate a process by PID or name
    Kill {
        target: String,
        /// Terminate immediately without a graceful close
        #[arg(long)]
        force: bool,
    },
    /// Read a process priority class, or set it when LEVEL is given
    Priority {
        target: String,
        /// New priority class. Omit to read the current one.
        #[arg(value_enum)]
        level: Option<Priority>,
    },
}

impl ProcAction {
    pub fn label(&self) -> &'static str {
        match self {
            Self::List { .. } => "list",
            Self::Kill { .. } => "kill",
            Self::Priority { .. } => "priority",
        }
    }
}

// ---------------------------------------------------------------- clip

#[derive(Args, Debug)]
pub struct ClipArgs {
    #[command(subcommand)]
    pub action: ClipAction,
}

#[derive(Subcommand, Debug)]
pub enum ClipAction {
    /// Print clipboard text
    Get,
    /// Write text to the clipboard
    Set {
        /// Text to write
        text: Option<String>,
        /// Read the text from stdin instead
        #[arg(long)]
        stdin: bool,
    },
    /// Empty the clipboard
    Clear,
}

impl ClipAction {
    pub fn label(&self) -> &'static str {
        match self {
            Self::Get => "get",
            Self::Set { .. } => "set",
            Self::Clear => "clear",
        }
    }
}

// ---------------------------------------------------------------- reg

#[derive(Copy, Clone, Debug, PartialEq, Eq, ValueEnum)]
pub enum RegType {
    Sz,
    Expand,
    Dword,
    Qword,
    Multi,
    Binary,
}

#[derive(Args, Debug)]
pub struct RegArgs {
    #[command(subcommand)]
    pub action: RegAction,
}

#[derive(Subcommand, Debug)]
pub enum RegAction {
    /// Read a value, or the default value when NAME is omitted
    Get {
        /// Key path, e.g. HKCU\Software\Microsoft\Windows\CurrentVersion
        key: String,
        /// Value name
        name: Option<String>,
    },
    /// Write a value
    Set {
        key: String,
        name: String,
        value: String,
        /// Registry value type
        #[arg(long = "type", value_enum, default_value_t = RegType::Sz)]
        value_type: RegType,
    },
    /// Delete a value, or a key when NAME is omitted
    Del {
        key: String,
        name: Option<String>,
        /// Delete the whole subtree (requires NAME to be omitted)
        #[arg(long)]
        recursive: bool,
    },
    /// Inspect a key
    List {
        key: String,
        /// Include values (default when neither flag is given)
        #[arg(long)]
        values: bool,
        /// Include subkeys
        #[arg(long)]
        keys: bool,
    },
}

impl RegAction {
    pub fn label(&self) -> &'static str {
        match self {
            Self::Get { .. } => "get",
            Self::Set { .. } => "set",
            Self::Del { .. } => "del",
            Self::List { .. } => "list",
        }
    }
}

// ---------------------------------------------------------------- fs

#[derive(Args, Debug)]
pub struct FsArgs {
    #[command(subcommand)]
    pub action: FsAction,
}

#[derive(Subcommand, Debug)]
pub enum FsAction {
    /// Move paths to the recycle bin
    Trash {
        #[arg(required = true)]
        paths: Vec<PathBuf>,
    },
    /// Empty the recycle bin on all drives
    EmptyTrash,
    /// Create a .lnk shortcut
    Shortcut {
        /// Existing file or folder the shortcut points at
        target: PathBuf,
        /// Shortcut file to create
        link: PathBuf,
        /// Command line arguments baked into the shortcut
        #[arg(long)]
        args: Option<String>,
        /// Working directory for the shortcut
        #[arg(long)]
        workdir: Option<PathBuf>,
        /// Icon location, e.g. `shell32.dll,3`
        #[arg(long)]
        icon: Option<String>,
    },
    /// Read or set file timestamps
    TouchTime {
        path: PathBuf,
        /// Creation time: `now`, unix seconds, or RFC 3339
        #[arg(long, value_name = "TIME")]
        created: Option<String>,
        /// Last write time
        #[arg(long, value_name = "TIME")]
        modified: Option<String>,
        /// Last access time
        #[arg(long, value_name = "TIME")]
        accessed: Option<String>,
    },
}

impl FsAction {
    pub fn label(&self) -> &'static str {
        match self {
            Self::Trash { .. } => "trash",
            Self::EmptyTrash => "empty-trash",
            Self::Shortcut { .. } => "shortcut",
            Self::TouchTime { .. } => "touch-time",
        }
    }
}

// ---------------------------------------------------------------- env

#[derive(Copy, Clone, Debug, PartialEq, Eq, ValueEnum)]
pub enum Scope {
    Process,
    User,
    Machine,
}

impl Scope {
    pub fn as_str(self) -> &'static str {
        match self {
            Self::Process => "process",
            Self::User => "user",
            Self::Machine => "machine",
        }
    }
}

#[derive(Args, Debug)]
pub struct EnvArgs {
    #[command(subcommand)]
    pub action: EnvAction,
}

#[derive(Subcommand, Debug)]
pub enum EnvAction {
    /// List variables in a scope
    List {
        #[arg(long, value_enum, default_value_t = Scope::Process)]
        scope: Scope,
    },
    /// Read one variable
    Get {
        name: String,
        #[arg(long, value_enum, default_value_t = Scope::Process)]
        scope: Scope,
    },
    /// Persist a variable and broadcast the change
    Set {
        name: String,
        value: String,
        #[arg(long, value_enum, default_value_t = Scope::User)]
        scope: Scope,
    },
    /// Remove a persisted variable
    Del {
        name: String,
        #[arg(long, value_enum, default_value_t = Scope::User)]
        scope: Scope,
    },
}

impl EnvAction {
    pub fn label(&self) -> &'static str {
        match self {
            Self::List { .. } => "list",
            Self::Get { .. } => "get",
            Self::Set { .. } => "set",
            Self::Del { .. } => "del",
        }
    }
}

// ---------------------------------------------------------------- time

#[derive(Args, Debug)]
pub struct TimeArgs {
    #[command(subcommand)]
    pub action: TimeAction,
}

#[derive(Subcommand, Debug)]
pub enum TimeAction {
    /// Local time, UTC time and epoch
    Get,
    /// Current timezone and daylight configuration
    Tz,
}

impl TimeAction {
    pub fn label(&self) -> &'static str {
        match self {
            Self::Get => "get",
            Self::Tz => "tz",
        }
    }
}

// ---------------------------------------------------------------- tweak

#[derive(Args, Debug)]
pub struct TweakArgs {
    #[command(subcommand)]
    pub action: TweakAction,
}

#[derive(Subcommand, Debug)]
pub enum TweakAction {
    /// List available tweaks
    List {
        /// Filter by tag
        #[arg(long)]
        tag: Option<String>,
        /// Filter by risk level (low, medium, high)
        #[arg(long)]
        risk: Option<String>,
        /// Return only the ids, as a flat array
        #[arg(long)]
        ids_only: bool,
    },
    /// Show the full definition of one tweak
    Show { id: String },
    /// Report whether tweaks are currently applied
    Status {
        /// Tweak ids; omit to use --tag
        ids: Vec<String>,
        /// Select by tag instead
        #[arg(long)]
        tag: Option<String>,
    },
    /// Apply tweaks, saving the previous values first
    Apply {
        ids: Vec<String>,
        #[arg(long)]
        tag: Option<String>,
    },
    /// Restore the values saved by a previous apply
    Revert {
        ids: Vec<String>,
        #[arg(long)]
        tag: Option<String>,
    },
}

impl TweakAction {
    pub fn label(&self) -> &'static str {
        match self {
            Self::List { .. } => "list",
            Self::Show { .. } => "show",
            Self::Status { .. } => "status",
            Self::Apply { .. } => "apply",
            Self::Revert { .. } => "revert",
        }
    }
}

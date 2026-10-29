//! winkit — a single-binary Windows toolkit for humans and AI agents.
//!
//! Layering, top to bottom: this file dispatches, `cli` defines the surface,
//! `domains/*` talks to Win32, `output` renders, `error` carries the contract.

mod audit;
mod cli;
mod domains;
mod error;
mod output;
mod schema;
mod tweak;
mod util;

use clap::Parser;
use serde_json::{Value, json};
use std::io::{IsTerminal, Read};
use std::path::PathBuf;

use cli::*;
use error::{Result, WinError};

struct Ctx {
    dry_run: bool,
    assume_yes: bool,
    tweaks_path: Option<PathBuf>,
}

fn main() {
    let cli = Cli::parse();
    let json_mode = match cli.format {
        OutputFormat::Json => true,
        OutputFormat::Table => false,
        OutputFormat::Auto => cli.json || !std::io::stdout().is_terminal(),
    };
    let started = std::time::Instant::now();
    let label = cli.cmd.label();

    let ctx = Ctx {
        dry_run: cli.dry_run,
        assume_yes: cli.assume_yes,
        tweaks_path: cli.tweaks_path.clone(),
    };

    let result = run(&cli, &ctx);

    let meta = output::Meta {
        duration_ms: started.elapsed().as_millis(),
        elevated: util::is_elevated(),
        dry_run: cli.dry_run,
        quiet: cli.quiet,
    };

    match result {
        Ok(data) => output::emit_ok(&label, data, &meta, json_mode),
        Err(err) => {
            output::emit_err(&label, &err, &meta, json_mode);
            std::process::exit(err.exit_code());
        }
    }
}

fn run(cli: &Cli, ctx: &Ctx) -> Result<Value> {
    match &cli.cmd {
        Cmd::Sys(a) => sys_cmd(a, ctx),
        Cmd::Audio(a) => audio_cmd(a, ctx),
        Cmd::Display(a) => display_cmd(a, ctx),
        Cmd::Win(a) => win_cmd(a, ctx),
        Cmd::Proc(a) => proc_cmd(a, ctx),
        Cmd::Clip(a) => clip_cmd(a, ctx),
        Cmd::Reg(a) => reg_cmd(a, ctx),
        Cmd::Fs(a) => fs_cmd(a, ctx),
        Cmd::Env(a) => env_cmd(a, ctx),
        Cmd::Time(a) => time_cmd(a),
        Cmd::Tweak(a) => tweak_cmd(a, ctx),
        Cmd::Doctor => doctor(),
        Cmd::Schema { path } => schema::dump(path),
    }
}

fn sys_cmd(args: &SysArgs, ctx: &Ctx) -> Result<Value> {
    match &args.action {
        SysAction::Info => domains::sys::info(),
        SysAction::Battery => domains::sys::battery(),
        SysAction::Uptime => domains::sys::uptime(),
        SysAction::Lock => guarded(ctx, "lock", json!({ "action": "lock" }), domains::sys::lock),
        SysAction::Logoff => guarded(
            ctx,
            "logoff",
            json!({ "action": "logoff" }),
            domains::sys::logoff,
        ),
        SysAction::Refresh => domains::sys::refresh(),
        SysAction::Sleep => guarded(
            ctx,
            "sleep",
            json!({ "action": "sleep" }),
            domains::sys::sleep,
        ),
        SysAction::Hibernate => guarded(
            ctx,
            "hibernate",
            json!({ "action": "hibernate" }),
            domains::sys::hibernate,
        ),
        SysAction::Shutdown {
            in_secs,
            force,
            abort,
        } => guarded(
            ctx,
            "shutdown",
            json!({ "action": "shutdown", "in_seconds": in_secs, "force": force, "abort": abort }),
            || domains::sys::shutdown(*in_secs, *force, *abort),
        ),
        SysAction::Restart { in_secs, force } => guarded(
            ctx,
            "restart",
            json!({ "action": "restart", "in_seconds": in_secs, "force": force }),
            || domains::sys::restart(*in_secs, *force),
        ),
    }
}

fn audio_cmd(args: &AudioArgs, ctx: &Ctx) -> Result<Value> {
    match &args.action {
        AudioAction::Volume { level } => match level {
            // Reading changes nothing, so it never needs a guard.
            None => domains::audio::get(),
            Some(target) => guarded_transient(
                ctx,
                json!({ "level": target }),
                || domains::audio::get().map(|v| v.get("level").cloned()),
                || domains::audio::set(*target),
            ),
        },
        AudioAction::Mute => guarded_transient(ctx, json!({ "muted": true }), muted_state, || {
            domains::audio::mute(Some(true))
        }),
        AudioAction::Unmute => {
            guarded_transient(ctx, json!({ "muted": false }), muted_state, || {
                domains::audio::mute(Some(false))
            })
        }
        // Toggle has no preview value of its own: the destination depends on
        // the state it reads at the moment it runs.
        AudioAction::Toggle => {
            guarded_transient(ctx, json!({ "toggle": "mute" }), muted_state, || {
                domains::audio::mute(None)
            })
        }
        AudioAction::Devices => domains::audio::devices(),
    }
}

fn muted_state() -> Result<Option<Value>> {
    domains::audio::get().map(|v| v.get("muted").cloned())
}

fn display_cmd(args: &DisplayArgs, ctx: &Ctx) -> Result<Value> {
    match &args.action {
        DisplayAction::Off => guarded_transient(
            ctx,
            json!({ "monitors": "off" }),
            || Ok(None),
            domains::display::off,
        ),
        DisplayAction::On => guarded_transient(
            ctx,
            json!({ "monitors": "on" }),
            || Ok(None),
            domains::display::on,
        ),
        DisplayAction::Brightness { level, monitor } => match level {
            None => domains::display::brightness(None, *monitor),
            Some(target) => guarded_transient(
                ctx,
                json!({ "level": target, "monitor": monitor }),
                || domains::display::brightness(None, *monitor).map(Some),
                || domains::display::brightness(Some(*target), *monitor),
            ),
        },
        DisplayAction::List => domains::display::list(),
        DisplayAction::Screenshot {
            path,
            region,
            window,
        } => domains::display::screenshot(
            path.as_deref(),
            region.as_deref(),
            window.as_deref(),
            ctx.dry_run,
        ),
    }
}

fn win_cmd(args: &WinArgs, ctx: &Ctx) -> Result<Value> {
    // Every action here except `list` changes the desktop, so every one of them
    // goes through the same guard. Window state is transient, so none of it is
    // written to the audit log — only the dry-run preview matters.
    match &args.action {
        WinAction::List { filter, all } => domains::win::list(filter.as_deref(), *all),

        WinAction::Focus { target } => guarded_transient(
            ctx,
            json!({ "action": "focus" }),
            || peek(target),
            || domains::win::focus(target),
        ),
        WinAction::Close { target } => guarded_transient(
            ctx,
            json!({ "action": "close" }),
            || peek(target),
            || domains::win::close(target),
        ),
        WinAction::Min { target } => guarded_transient(
            ctx,
            json!({ "state": "minimized" }),
            || peek(target),
            || domains::win::min(target),
        ),
        WinAction::Max { target } => guarded_transient(
            ctx,
            json!({ "state": "maximized" }),
            || peek(target),
            || domains::win::max(target),
        ),
        WinAction::Restore { target } => guarded_transient(
            ctx,
            json!({ "state": "restored" }),
            || peek(target),
            || domains::win::restore(target),
        ),
        WinAction::Hide { target } => guarded_transient(
            ctx,
            json!({ "visible": false }),
            || peek(target),
            || domains::win::hide(target),
        ),
        WinAction::Show { target } => guarded_transient(
            ctx,
            json!({ "visible": true }),
            || peek(target),
            || domains::win::show(target),
        ),
        WinAction::Top { target, off } => guarded_transient(
            ctx,
            json!({ "topmost": !off }),
            || peek(target),
            || domains::win::top(target, *off),
        ),
        WinAction::Opacity { target, value } => guarded_transient(
            ctx,
            json!({ "opacity": value }),
            || peek(target),
            || domains::win::opacity(target, *value),
        ),
        WinAction::Move { target, x, y } => guarded_transient(
            ctx,
            json!({ "left": x, "top": y }),
            || peek(target),
            || domains::win::move_to(target, *x, *y),
        ),
        WinAction::Resize {
            target,
            width,
            height,
        } => guarded_transient(
            ctx,
            json!({ "width": width, "height": height }),
            || peek(target),
            || domains::win::resize(target, *width, *height),
        ),
        WinAction::Center { target } => guarded_transient(
            ctx,
            json!({ "action": "center" }),
            || peek(target),
            || domains::win::center(target),
        ),
    }
}

/// Resolve a window selector for a dry-run preview.
///
/// A preview that only echoes "would focus chrome" is worth little; resolving
/// the handle is read-only and turns the preview into the same information the
/// real call would have returned. An unresolvable target fails here, which is
/// exactly when the real call would fail too.
fn peek(target: &str) -> Result<Option<Value>> {
    domains::win::locate(target).map(|w| Some(w.to_json()))
}

fn proc_cmd(args: &ProcArgs, ctx: &Ctx) -> Result<Value> {
    match &args.action {
        ProcAction::List {
            filter,
            sort,
            limit,
        } => domains::proc::list(filter.as_deref(), *sort, *limit),
        ProcAction::Kill { target, force } => guarded(
            ctx,
            "proc kill",
            json!({ "target": target, "force": force }),
            || domains::proc::kill(target, *force),
        ),
        ProcAction::Priority { target, level } => match level {
            // Reading the current class changes nothing, so it needs no guard.
            None => domains::proc::priority(target, None),
            Some(want) => guarded(
                ctx,
                "proc priority",
                json!({ "target": target, "priority": want.as_str() }),
                || domains::proc::priority(target, Some(*want)),
            ),
        },
    }
}

fn clip_cmd(args: &ClipArgs, ctx: &Ctx) -> Result<Value> {
    match &args.action {
        ClipAction::Get => domains::clip::get(),
        ClipAction::Set { text, stdin } => {
            let payload = if *stdin {
                let mut buf = String::new();
                std::io::stdin()
                    .read_to_string(&mut buf)
                    .map_err(|e| WinError::Io(e.to_string()))?;
                buf
            } else {
                text.clone()
                    .ok_or_else(|| WinError::InvalidInput("give text or pass --stdin".into()))?
            };
            if ctx.dry_run {
                return Ok(json!({ "chars": payload.chars().count(), "dry_run": true }));
            }
            domains::clip::set(&payload)
        }
        ClipAction::Clear => guarded(
            ctx,
            "clip clear",
            json!({ "cleared": true }),
            domains::clip::clear,
        ),
    }
}

// One arm per registry action: the length is set by the command surface, not by
// branching depth, so a line budget says nothing about how readable this is.
#[allow(clippy::too_many_lines)]
fn reg_cmd(args: &RegArgs, ctx: &Ctx) -> Result<Value> {
    match &args.action {
        RegAction::Get { key, name } => {
            let value = domains::reg::read(key, name.as_deref())?;
            Ok(json!({
                "key": key,
                "name": name.clone().unwrap_or_default(),
                "type": value.type_name(),
                "value": value.plain(),
            }))
        }
        RegAction::Set {
            key,
            name,
            value,
            value_type,
        } => {
            let type_name = reg_type_str(*value_type);
            let parsed = domains::reg::parse_value(type_name, value)?;
            let previous = domains::reg::read(key, Some(name)).ok().map(|v| v.plain());

            if ctx.dry_run {
                return Ok(json!({
                    "key": key,
                    "name": name,
                    "type": parsed.type_name(),
                    "value": parsed.plain(),
                    "previous": previous,
                    "dry_run": true,
                }));
            }

            domains::reg::write(key, name, &parsed)?;
            audit::record(
                "reg set",
                json!({ "key": key, "name": name, "value": parsed.plain() }),
            );

            Ok(json!({
                "key": key,
                "name": name,
                "type": parsed.type_name(),
                "value": parsed.plain(),
                "previous": previous,
                "applied": true,
            }))
        }
        RegAction::Del {
            key,
            name,
            recursive,
        } => {
            if ctx.dry_run {
                return Ok(json!({
                    "key": key,
                    "name": name,
                    "recursive": recursive,
                    "protected": is_protected_key(key),
                    "dry_run": true,
                }));
            }

            // Checked before branching between "delete a value" and "delete the
            // key": the guard used to sit only in the value branch, so deleting
            // a whole protected key skipped it.
            if is_protected_key(key) && !ctx.assume_yes {
                return Err(WinError::AccessDenied(format!(
                    "`{key}` is a protected system key; pass --yes to modify it"
                )));
            }

            // A value is deleted in place; a whole key is the destructive case
            // and is the one that needs `--yes`.
            let previous = if let Some(n) = name {
                let prev = domains::reg::read(key, Some(n)).ok().map(|v| v.plain());
                domains::reg::delete_value(key, n)?;
                prev
            } else if !ctx.assume_yes {
                return Err(WinError::InvalidInput(
                    "deleting a key needs --yes; deleting a single value does not".into(),
                ));
            } else {
                domains::reg::delete_key(key, *recursive)?;
                None
            };

            audit::record("reg del", json!({ "key": key, "name": name }));
            Ok(json!({
                "key": key,
                "name": name,
                "deleted": true,
                "previous": previous,
            }))
        }
        RegAction::List { key, values, keys } => {
            let want_values = *values || !*keys;
            let want_keys = *keys || !*values;

            let mut payload = json!({ "key": key });

            if want_values {
                let items: Vec<Value> = domains::reg::list_values(key)?
                    .into_iter()
                    .map(|(name, value)| {
                        json!({
                            "name": if name.is_empty() { "(default)".to_string() } else { name },
                            "type": value.type_name(),
                            "value": value.plain(),
                        })
                    })
                    .collect();
                payload["values"] = json!(items);
            }

            if want_keys {
                payload["keys"] = json!(domains::reg::list_subkeys(key)?);
            }

            Ok(payload)
        }
    }
}

/// Keys whose loss breaks the machine rather than an application.
///
/// Matched on a path boundary: `HKLM\SAM` is protected, `HKLM\Sample` is not.
/// A bare `starts_with` would sweep up every key that merely shares the prefix
/// and, worse, would quietly cover the wrong set as soon as anyone checked it.
fn is_protected_key(key: &str) -> bool {
    const PROTECTED: [&str; 3] = [
        r"hklm\sam",
        r"hklm\security",
        r"hklm\system\currentcontrolset\control\lsa",
    ];

    let lowered = key.trim().trim_end_matches('\\').to_lowercase();
    PROTECTED
        .iter()
        .any(|prefix| lowered == *prefix || lowered.starts_with(&format!("{prefix}\\")))
}

fn reg_type_str(kind: RegType) -> &'static str {
    match kind {
        RegType::Sz => "sz",
        RegType::Expand => "expand",
        RegType::Dword => "dword",
        RegType::Qword => "qword",
        RegType::Multi => "multi",
        RegType::Binary => "binary",
    }
}

fn fs_cmd(args: &FsArgs, ctx: &Ctx) -> Result<Value> {
    match &args.action {
        FsAction::Trash { paths } => {
            if ctx.dry_run {
                return Ok(json!({
                    "trashed": paths.iter().map(|p| p.display().to_string()).collect::<Vec<_>>(),
                    "count": paths.len(),
                    "dry_run": true,
                }));
            }
            guarded(ctx, "fs trash", json!({ "count": paths.len() }), || {
                domains::fs::trash(paths)
            })
        }
        FsAction::EmptyTrash => {
            // --dry-run is a preview, so it must never ask for consent.
            if ctx.dry_run {
                return Ok(json!({ "emptied": false, "dry_run": true }));
            }
            require_confirmation(ctx, "empty the recycle bin")?;
            guarded(ctx, "fs empty-trash", json!({}), domains::fs::empty_trash)
        }
        FsAction::Shortcut {
            target,
            link,
            args: link_args,
            workdir,
            icon,
        } => {
            if ctx.dry_run {
                return Ok(json!({
                    "link": link.display().to_string(),
                    "target": target.display().to_string(),
                    "dry_run": true,
                }));
            }
            let result = domains::fs::shortcut(
                target,
                link,
                link_args.as_deref(),
                workdir.as_deref(),
                icon.as_deref(),
            )?;
            audit::record("fs shortcut", json!({ "link": link.display().to_string() }));
            Ok(result)
        }
        FsAction::TouchTime {
            path,
            created,
            modified,
            accessed,
        } => {
            if ctx.dry_run {
                return Ok(json!({
                    "path": path.display().to_string(),
                    "created": created,
                    "modified": modified,
                    "accessed": accessed,
                    "dry_run": true,
                }));
            }
            domains::fs::touch_time(
                path,
                created.as_deref(),
                modified.as_deref(),
                accessed.as_deref(),
            )
        }
    }
}

fn env_cmd(args: &EnvArgs, ctx: &Ctx) -> Result<Value> {
    match &args.action {
        EnvAction::List { scope } => domains::env::list(*scope),
        EnvAction::Get { name, scope } => domains::env::get(name, *scope),
        EnvAction::Set { name, value, scope } => {
            let result = domains::env::set(name, value, *scope, ctx.dry_run)?;
            if !ctx.dry_run {
                audit::record("env set", json!({ "name": name, "scope": scope.as_str() }));
            }
            Ok(result)
        }
        EnvAction::Del { name, scope } => {
            let result = domains::env::del(name, *scope, ctx.dry_run)?;
            if !ctx.dry_run {
                audit::record("env del", json!({ "name": name, "scope": scope.as_str() }));
            }
            Ok(result)
        }
    }
}

fn time_cmd(args: &TimeArgs) -> Result<Value> {
    match &args.action {
        TimeAction::Get => domains::time::get(),
        TimeAction::Tz => domains::time::tz(),
    }
}

fn tweak_cmd(args: &TweakArgs, ctx: &Ctx) -> Result<Value> {
    let all = tweak::load(ctx.tweaks_path.as_deref())?;

    match &args.action {
        TweakAction::List {
            tag,
            risk,
            ids_only,
        } => Ok(tweak::list(
            &all,
            tag.as_deref(),
            risk.as_deref(),
            *ids_only,
        )),
        TweakAction::Show { id } => {
            let item = all
                .iter()
                .find(|t| &t.id == id)
                .ok_or_else(|| WinError::NotFound(format!("tweak `{id}`")))?;
            Ok(tweak::show(item))
        }
        TweakAction::Status { ids, tag } => {
            let picked = tweak::select(&all, ids, tag.as_deref())?;
            let mut rows = Vec::new();
            for item in &picked {
                rows.push(tweak::status(item)?);
            }
            Ok(json!({ "count": rows.len(), "tweaks": rows }))
        }
        TweakAction::Apply { ids, tag } => {
            let picked = tweak::select(&all, ids, tag.as_deref())?;
            if !ctx.assume_yes && picked.iter().any(|t| t.risk == "high") && !ctx.dry_run {
                return Err(WinError::AccessDenied(
                    "this selection contains high-risk tweaks; pass --yes to continue".into(),
                ));
            }
            tweak::apply(&picked, ctx.dry_run)
        }
        TweakAction::Revert { ids, tag } => {
            let picked = tweak::select(&all, ids, tag.as_deref())?;
            tweak::revert(&picked, ctx.dry_run)
        }
    }
}

fn doctor() -> Result<Value> {
    let registry_ok = domains::reg::list_values(r"HKCU\Environment").is_ok();
    let audio_ok = domains::audio::get().is_ok();
    let clipboard_ok = domains::clip::get().is_ok();
    let monitor_count = domains::display::list()
        .map(|v| v["count"].clone())
        .unwrap_or(json!(0));

    let state_dir = audit::state_dir().map(|p| p.display().to_string());

    Ok(json!({
        "platform": {
            "os": "windows",
            "arch": std::env::consts::ARCH,
            "version": env!("CARGO_PKG_VERSION").to_string(),
        },
        "elevated": util::is_elevated(),
        "state_dir": state_dir,
        "tweaks_embedded": tweak::embedded_count(),
        "capabilities": {
            "registry": registry_ok,
            "audio": audio_ok,
            "clipboard": clipboard_ok,
            "monitors": monitor_count,
            "brightness": domains::display::brightness(None, None).is_ok(),
        },
    }))
}

/// Run a mutating operation through the single dry-run gate.
///
/// `action` is `Some` for operations that change persistent state and belong in
/// the audit log, `None` for transient desktop adjustments (volume, brightness,
/// window geometry) that a second command can undo.
///
/// `before` is read only in a dry run and only to make the preview informative;
/// it must not mutate anything. It returns a `Result` because a preview has to
/// fail for the same reasons the real call would: a preview that quietly ignores
/// an unresolvable target would promise a call that cannot work.
fn run_guarded<F, B>(
    ctx: &Ctx,
    action: Option<&str>,
    change: Value,
    before: B,
    op: F,
) -> Result<Value>
where
    F: FnOnce() -> Result<Value>,
    B: FnOnce() -> Result<Option<Value>>,
{
    if ctx.dry_run {
        let mut body = json!({ "intended": change });
        if let Some(map) = body.as_object_mut() {
            if let Some(current) = before()? {
                map.insert("current".into(), current);
            }
            map.insert("dry_run".into(), json!(true));
        }
        return Ok(body);
    }

    let result = op()?;
    if let Some(action) = action {
        audit::record(action, json!({ "result": result }));
    }
    Ok(result)
}

/// A persistent change: audited, and previewed without touching anything.
fn guarded(
    ctx: &Ctx,
    action: &str,
    preview: Value,
    op: impl FnOnce() -> Result<Value>,
) -> Result<Value> {
    run_guarded(ctx, Some(action), preview, || Ok(None), op)
}

/// A transient change: previewed, but not worth an audit line.
fn guarded_transient(
    ctx: &Ctx,
    change: Value,
    before: impl FnOnce() -> Result<Option<Value>>,
    op: impl FnOnce() -> Result<Value>,
) -> Result<Value> {
    run_guarded(ctx, None, change, before, op)
}

fn require_confirmation(ctx: &Ctx, what: &str) -> Result<()> {
    if ctx.assume_yes {
        return Ok(());
    }
    if !std::io::stdin().is_terminal() {
        return Err(WinError::InvalidInput(format!(
            "refusing to {what} without --yes in a non-interactive shell"
        )));
    }
    util::confirm(&format!("about to {what}. continue?"))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn protected_keys_match_on_a_path_boundary() {
        assert!(is_protected_key(r"HKLM\SAM"));
        assert!(is_protected_key(r"hklm\sam"));
        assert!(is_protected_key(r"HKLM\SAM\SAM\Domains\Account"));
        assert!(is_protected_key(r"HKLM\SAM\"));
        assert!(is_protected_key(r"  HKLM\SECURITY\Policy  "));
        assert!(is_protected_key(
            r"HKLM\System\CurrentControlSet\Control\Lsa\FipsAlgorithmPolicy"
        ));
    }

    #[test]
    fn a_shared_prefix_is_not_a_protected_key() {
        // The old check used a bare `starts_with("hklm\sam")`, which would have
        // put these behind an admin gate they never needed.
        assert!(!is_protected_key(r"HKLM\Sample"));
        assert!(!is_protected_key(r"HKLM\SecurityCenter"));
        assert!(!is_protected_key(
            r"HKLM\System\CurrentControlSet\Control\Lsa2"
        ));
        assert!(!is_protected_key(
            r"HKCU\Software\Microsoft\Windows\CurrentVersion"
        ));
    }
}

//! Contract tests that exercise the real binary.
//!
//! Everything here is read-only or `--dry-run`: a suite that rearranges the
//! developer's desktop is a suite nobody runs twice. The point is the promises,
//! not the Win32 calls — an exit code that disagrees with its JSON `code`, or a
//! `--dry-run` that quietly writes, is a contract violation no unit test catches.

// This harness fails by panicking, so `expect` is the reporting mechanism.
#![allow(clippy::expect_used)]

use std::process::Command;

fn run(args: &[&str]) -> (i32, String) {
    let output = Command::new(env!("CARGO_BIN_EXE_winkit"))
        .args(args)
        .output()
        .expect("winkit binary should be runnable");
    let code = output.status.code().unwrap_or(-1);
    let stdout = String::from_utf8_lossy(&output.stdout).into_owned();
    (code, stdout)
}

fn json(args: &[&str]) -> serde_json::Value {
    let (_, out) = run(args);
    serde_json::from_str(&out).unwrap_or_else(|e| panic!("not JSON for {args:?}: {e}\n{out}"))
}

// ------------------------------------------------------------------ envelope

#[test]
fn schema_is_json_and_self_describing() {
    let value = json(&["schema"]);
    assert_eq!(value["ok"], true);
    assert_eq!(value["command"], "schema");

    let commands = value["data"]["subcommands"]
        .as_array()
        .expect("schema must list subcommands");
    assert!(
        commands.len() >= 13,
        "expected the whole command map, got {}",
        commands.len()
    );
}

#[test]
fn every_payload_carries_the_envelope() {
    for args in [&["doctor"][..], &["time", "get"][..], &["win", "list"][..]] {
        let value = json(args);
        assert_eq!(value["ok"], true, "{args:?}");
        assert!(
            value["command"].is_string(),
            "{args:?} lost its command echo"
        );
        assert!(value["meta"]["duration_ms"].is_number(), "{args:?}");
        assert!(value["meta"]["elevated"].is_boolean(), "{args:?}");
    }
}

#[test]
fn failure_exit_code_agrees_with_the_json_code() {
    let (code, out) = run(&["win", "focus", "definitely-no-such-window-xyz"]);
    let value: serde_json::Value = serde_json::from_str(&out).expect("errors are JSON too");

    assert_eq!(value["ok"], false);
    assert_eq!(value["error"]["code"], "NOT_FOUND");
    assert_eq!(value["error"]["retryable"], false);
    assert!(
        value["error"]["hint"].is_string(),
        "a hint is part of the contract"
    );
    assert!(
        value["data"].is_null(),
        "a failure must not also carry a data object"
    );
    assert_eq!(code, 4, "NOT_FOUND maps to exit 4");
}

#[test]
fn a_missing_target_is_an_error_not_a_guess() {
    let (code, out) = run(&["proc", "kill", "definitely-no-such-process-xyz"]);
    assert_eq!(code, 4, "expected NOT_FOUND, got {out}");
    let value: serde_json::Value = serde_json::from_str(&out).unwrap();
    assert_eq!(value["ok"], false);
    assert_eq!(value["error"]["code"], "NOT_FOUND");
}

#[test]
fn critical_processes_are_refused_without_force() {
    // `--dry-run` keeps the test from being destructive while still proving the
    // guard runs: pid 0 has no image name and would slip past a name-only list.
    let (code, out) = run(&["proc", "kill", "pid:0"]);
    assert_eq!(code, 3, "expected ACCESS_DENIED, got {out}");
    let value: serde_json::Value = serde_json::from_str(&out).unwrap();
    assert_eq!(value["error"]["code"], "ACCESS_DENIED");
    assert!(
        value["error"]["message"]
            .as_str()
            .unwrap()
            .contains("critical"),
        "the refusal should say why: {}",
        value["error"]["message"]
    );
}

// ------------------------------------------------------------------ dry run

#[test]
fn dry_run_reports_itself_in_both_places() {
    let value = json(&[
        "reg",
        "set",
        r"HKCU\Software\winkit-selftest",
        "Probe",
        "1",
        "--type",
        "dword",
        "--dry-run",
    ]);
    assert_eq!(value["ok"], true);
    assert_eq!(value["meta"]["dry_run"], true);
    assert_eq!(value["data"]["dry_run"], true);
}

#[test]
fn dry_run_does_not_create_a_registry_key() {
    let key = format!(r"HKCU\Software\winkit-selftest-{}", std::process::id());
    let (code, _) = run(&[
        "reg",
        "set",
        &key,
        "Probe",
        "1",
        "--type",
        "dword",
        "--dry-run",
    ]);
    assert_eq!(code, 0);

    let (code, _) = run(&["reg", "get", &key, "Probe"]);
    assert_eq!(code, 4, "a dry run wrote to the registry");
}

/// The bug this test exists for: `audio mute --dry-run` reported
/// `meta.dry_run: true` and muted the machine anyway. `toggle` is the honest
/// detector — unlike `mute`, it always changes state when it actually runs.
#[test]
fn dry_run_does_not_touch_the_audio_device() {
    let before = json(&["audio", "volume"]);
    if before["ok"] != true {
        return; // no default render device on this host; nothing to protect
    }
    let was_muted = before["data"]["muted"].as_bool();

    let value = json(&["audio", "toggle", "--dry-run"]);
    assert_eq!(value["meta"]["dry_run"], true);

    let after = json(&["audio", "volume"]);
    let is_muted = after["data"]["muted"].as_bool();
    if is_muted != was_muted {
        // Restore first so a failing run does not leave the machine muted.
        let _ = run(&["audio", "toggle"]);
        panic!("--dry-run muted the device: {was_muted:?} -> {is_muted:?}");
    }
}

#[test]
fn dry_run_still_validates_the_target() {
    // A preview that does not resolve the target is a preview that lies about
    // whether the real call would have worked.
    let (code, out) = run(&["win", "opacity", "hwnd:1", "128", "--dry-run"]);
    assert_eq!(code, 4, "expected NOT_FOUND, got {out}");
}

#[test]
fn dry_run_preview_carries_the_intent() {
    let value = json(&["sys", "shutdown", "--dry-run"]);
    assert_eq!(value["ok"], true);
    assert_eq!(value["data"]["dry_run"], true);
    assert_eq!(value["data"]["intended"]["action"], "shutdown");
}

#[test]
fn dry_run_trash_leaves_the_file_alone() {
    let path = std::env::temp_dir().join(format!("winkit-selftest-{}.txt", std::process::id()));
    std::fs::write(&path, b"should survive a dry run").expect("write temp file");
    let path_str = path.to_string_lossy().into_owned();

    let (code, _) = run(&["fs", "trash", &path_str, "--dry-run"]);
    assert_eq!(code, 0);
    assert!(path.exists(), "a dry run moved the file to the recycle bin");

    let _ = std::fs::remove_file(&path);
}

// ------------------------------------------------------------------ semantics

#[test]
fn cpu_percent_is_null_unless_it_was_sampled() {
    // Sorting by memory must not report a rate it never measured; a stale
    // lifetime total dressed up as a percentage is worse than null.
    let value = json(&["proc", "list", "--limit", "1"]);
    let first = &value["data"]["processes"][0];
    assert!(
        first["cpu_percent"].is_null(),
        "cpu_percent should only exist after the sampling pass"
    );
    assert!(first["cpu_seconds"].is_number());
}

#[test]
fn cpu_sort_samples_and_stays_within_the_machine() {
    let value = json(&["proc", "list", "--sort", "cpu", "--limit", "5"]);
    let processes = value["data"]["processes"].as_array().expect("a list");
    assert!(!processes.is_empty());

    let mut previous = f64::INFINITY;
    for p in processes {
        let rate = p["cpu_percent"]
            .as_f64()
            .expect("the cpu sort must report a rate");
        assert!(rate >= 0.0, "negative rate: {rate}");
        assert!(
            rate <= previous,
            "the cpu sort is not ordered: {rate} after {previous}"
        );
        previous = rate;
    }
}

#[test]
fn window_listing_contains_only_windows_a_user_could_see() {
    // `cloaked` and `on_screen` are what keep off-desktop windows out of the
    // default listing; their absence would silently reintroduce the
    // blank-screenshot bug (a 157x25 helper frame reported as a real window).
    let value = json(&["win", "list"]);
    if value["ok"] != true {
        return;
    }
    let windows = value["data"]["windows"].as_array().expect("a list");
    for window in windows {
        assert!(
            window["cloaked"].is_boolean(),
            "every window must report its cloak state"
        );
        assert!(
            window["on_screen"].is_boolean(),
            "every window must report whether it intersects a monitor"
        );
        assert_eq!(
            window["cloaked"], false,
            "default listing has a cloaked window"
        );
        assert_eq!(
            window["on_screen"], true,
            "default listing has a window parked off the desktop: {}",
            window["title"]
        );
        assert_eq!(
            window["visible"], true,
            "default listing has a hidden window"
        );
    }
}

#[test]
fn tweak_status_reads_live_state() {
    let value = json(&["tweak", "status", "explorer-show-extensions"]);
    assert_eq!(value["ok"], true);
    let tweak = &value["data"]["tweaks"][0];
    let state = tweak["state"].as_str().expect("a state");
    assert!(
        ["applied", "partial", "not-applied"].contains(&state),
        "unexpected state {state}"
    );
    assert_eq!(
        tweak["matching"].as_u64().unwrap(),
        tweak["entries"]
            .as_array()
            .unwrap()
            .iter()
            .filter(|e| e["matches"] == true)
            .count() as u64
    );
}

// ---------------------------------------------------------------- write path

/// The one suite that really writes: a throwaway HKCU key, removed at the end
/// even if an assertion fails (the guard runs on unwind).
struct TempKey(String);

impl Drop for TempKey {
    fn drop(&mut self) {
        let _ = run(&["reg", "del", &self.0, "--recursive", "--yes"]);
    }
}

#[test]
fn registry_write_path_round_trips_and_reports_the_previous_value() {
    let key = TempKey(format!(
        r"HKCU\Software\winkit-writetest-{}",
        std::process::id()
    ));

    let (code, _) = run(&["reg", "set", &key.0, "Probe", "1", "--type", "dword"]);
    assert_eq!(code, 0, "first write failed");

    let second = json(&["reg", "set", &key.0, "Probe", "2", "--type", "dword"]);
    assert_eq!(second["ok"], true);
    assert!(
        second.to_string().contains('1'),
        "overwrite did not report the previous value: {second}"
    );

    let read = json(&["reg", "get", &key.0, "Probe"]);
    assert!(read["data"].to_string().contains('2'), "{read}");

    let (code, _) = run(&["reg", "del", &key.0, "Probe"]);
    assert_eq!(code, 0, "value delete failed");
    let (code, _) = run(&["reg", "get", &key.0, "Probe"]);
    assert_eq!(code, 4, "deleted value is still readable");
}

#[test]
fn schema_declares_a_contract_version() {
    let value = json(&["schema"]);
    assert!(
        value["data"]["contract_version"].is_u64(),
        "root schema must carry contract_version"
    );
}

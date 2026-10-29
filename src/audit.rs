//! Append-only audit trail.
//!
//! Every mutating operation lands here as one JSON object per line. This is
//! what makes an agent-driven system diagnosable after the fact: when something
//! changed and nobody remembers why, the log says who, when, and from what.

use serde_json::Value;
use std::io::Write;
use std::path::PathBuf;

pub fn state_dir() -> Option<PathBuf> {
    std::env::var_os("LOCALAPPDATA").map(|base| PathBuf::from(base).join("winkit"))
}

pub fn ensure_state_dir() -> Option<PathBuf> {
    let dir = state_dir()?;
    let _ = std::fs::create_dir_all(&dir);
    Some(dir)
}

/// Cap on one audit file before it is rotated to `audit.jsonl.1`.
///
/// An append-only log with no ceiling is a slow disk leak: an agent that changes
/// a setting every few seconds fills the user's profile and nobody notices until
/// the file is too large to open. One retained generation is enough to diagnose
/// "what changed just before this broke".
const MAX_AUDIT_BYTES: u64 = 4 * 1024 * 1024;

fn rotate(path: &std::path::Path) {
    match std::fs::metadata(path) {
        Ok(meta) if meta.len() >= MAX_AUDIT_BYTES => {}
        _ => return,
    }
    let rotated = path.with_file_name("audit.jsonl.1");
    // Renaming over an existing file is a silent failure on some Windows
    // configurations, so clear the old generation first.
    let _ = std::fs::remove_file(&rotated);
    let _ = std::fs::rename(path, &rotated);
}

pub fn record(command: &str, detail: Value) {
    let Some(dir) = ensure_state_dir() else {
        return;
    };
    let path = dir.join("audit.jsonl");
    rotate(&path);
    let Ok(mut file) = std::fs::OpenOptions::new()
        .create(true)
        .append(true)
        .open(path)
    else {
        return;
    };

    let entry = serde_json::json!({
        "ts": crate::util::now_local_iso(),
        "pid": std::process::id(),
        "command": command,
        "detail": detail,
    });

    if let Ok(line) = serde_json::to_string(&entry) {
        let _ = writeln!(file, "{line}");
    }
}

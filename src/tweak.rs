//! Data-driven registry tweak engine.
//!
//! The engine knows nothing about privacy, Explorer or taskbars. It knows how to
//! read a TOML definition, compare the live registry against it, snapshot the
//! previous values, apply, and roll back. Adding a tweak means editing a TOML
//! file — never touching Rust.
//!
//! Two properties make this worth building instead of shipping 200 functions:
//! every change is reversible, and every tweak can report its own state.

use serde::{Deserialize, Serialize};
use serde_json::{Value as Json, json};
use std::collections::BTreeMap;
use std::path::{Path, PathBuf};

use crate::domains::reg::{self, RegValue};
use crate::error::{Result, WinError};

const EMBEDDED: &[(&str, &str)] = &[
    ("explorer", include_str!("tweaks/explorer.toml")),
    ("input", include_str!("tweaks/input.toml")),
    ("privacy", include_str!("tweaks/privacy.toml")),
    ("taskbar", include_str!("tweaks/taskbar.toml")),
];

fn default_type() -> String {
    "dword".into()
}

fn default_risk() -> String {
    "low".into()
}

#[derive(Debug, Clone, Deserialize)]
pub struct TweakSet {
    pub hive: String,
    pub path: String,
    pub name: String,
    #[serde(rename = "type", default = "default_type")]
    pub value_type: String,
    pub value: toml::Value,
}

#[derive(Debug, Clone, Deserialize)]
pub struct Tweak {
    pub id: String,
    pub title: String,
    #[serde(default)]
    pub description: String,
    #[serde(default)]
    pub tags: Vec<String>,
    #[serde(default = "default_risk")]
    pub risk: String,
    #[serde(default)]
    pub requires: String,
    #[serde(default)]
    pub set: Vec<TweakSet>,
}

#[derive(Deserialize)]
struct TweakFile {
    #[serde(default)]
    tweak: Vec<Tweak>,
}

fn full_key(set: &TweakSet) -> String {
    format!("{}\\{}", set.hive, set.path)
}

fn to_reg_value(ty: &str, value: &toml::Value) -> Result<RegValue> {
    match ty {
        "dword" => match value {
            toml::Value::Integer(i) => Ok(RegValue::Dword(*i as u32)),
            toml::Value::Boolean(b) => Ok(RegValue::Dword(u32::from(*b))),
            other => Err(WinError::InvalidInput(format!(
                "dword tweak value must be an integer or boolean, got {other:?}"
            ))),
        },
        "qword" => match value {
            toml::Value::Integer(i) => Ok(RegValue::Qword(*i as u64)),
            other => Err(WinError::InvalidInput(format!(
                "qword tweak value must be an integer, got {other:?}"
            ))),
        },
        "sz" => Ok(RegValue::Sz(scalar_string(value)?)),
        "expand" => Ok(RegValue::Expand(scalar_string(value)?)),
        "multi" => match value {
            toml::Value::Array(items) => Ok(RegValue::Multi(
                items
                    .iter()
                    .filter_map(|i| i.as_str().map(str::to_string))
                    .collect(),
            )),
            other => Err(WinError::InvalidInput(format!(
                "multi tweak value must be an array, got {other:?}"
            ))),
        },
        other => Err(WinError::InvalidInput(format!(
            "unknown tweak value type `{other}`"
        ))),
    }
}

fn scalar_string(value: &toml::Value) -> Result<String> {
    match value {
        toml::Value::String(s) => Ok(s.clone()),
        toml::Value::Integer(i) => Ok(i.to_string()),
        toml::Value::Boolean(b) => Ok(b.to_string()),
        other => Err(WinError::InvalidInput(format!(
            "expected a scalar tweak value, got {other:?}"
        ))),
    }
}

pub fn load(extra: Option<&Path>) -> Result<Vec<Tweak>> {
    let mut by_id: BTreeMap<String, Tweak> = BTreeMap::new();

    for (name, source) in EMBEDDED {
        let file: TweakFile = toml::from_str(source)
            .map_err(|e| WinError::Io(format!("embedded tweaks/{name}.toml: {e}")))?;
        for tweak in file.tweak {
            by_id.insert(tweak.id.clone(), tweak);
        }
    }

    if let Some(dir) = extra {
        if !dir.is_dir() {
            return Err(WinError::NotFound(format!(
                "tweaks directory {}",
                dir.display()
            )));
        }
        let mut files: Vec<PathBuf> = std::fs::read_dir(dir)
            .map_err(|e| WinError::Io(e.to_string()))?
            .filter_map(|e| e.ok())
            .map(|e| e.path())
            .filter(|p| p.extension().is_some_and(|x| x == "toml"))
            .collect();
        files.sort();

        for file in files {
            let text = std::fs::read_to_string(&file).map_err(|e| WinError::Io(e.to_string()))?;
            let parsed: TweakFile = toml::from_str(&text)
                .map_err(|e| WinError::Io(format!("{}: {e}", file.display())))?;
            for tweak in parsed.tweak {
                by_id.insert(tweak.id.clone(), tweak);
            }
        }
    }

    Ok(by_id.into_values().collect())
}

pub fn select(all: &[Tweak], ids: &[String], tag: Option<&str>) -> Result<Vec<Tweak>> {
    if ids.is_empty() && tag.is_none() {
        return Err(WinError::InvalidInput(
            "give at least one tweak id, or use --tag".into(),
        ));
    }

    let mut picked: Vec<Tweak> = Vec::new();

    for id in ids {
        match all.iter().find(|t| &t.id == id) {
            Some(t) => picked.push(t.clone()),
            None => return Err(WinError::NotFound(format!("tweak `{id}`"))),
        }
    }

    if let Some(tag) = tag {
        for tweak in all {
            if tweak.tags.iter().any(|t| t == tag) && !picked.iter().any(|p| p.id == tweak.id) {
                picked.push(tweak.clone());
            }
        }
    }

    if picked.is_empty() {
        return Err(WinError::NotFound(format!(
            "no tweaks tagged `{}`",
            tag.unwrap_or("")
        )));
    }
    Ok(picked)
}

pub fn list(all: &[Tweak], tag: Option<&str>, risk: Option<&str>, ids_only: bool) -> Json {
    let filtered: Vec<&Tweak> = all
        .iter()
        .filter(|t| tag.is_none_or(|x| t.tags.iter().any(|g| g == x)))
        .filter(|t| risk.is_none_or(|x| t.risk == x))
        .collect();

    if ids_only {
        return Json::Array(filtered.iter().map(|t| json!(t.id)).collect());
    }

    json!({
        "count": filtered.len(),
        "tweaks": filtered
            .iter()
            .map(|t| json!({
                "id": t.id,
                "title": t.title,
                "tags": t.tags,
                "risk": t.risk,
                "keys": t.set.len(),
            }))
            .collect::<Vec<_>>(),
    })
}

pub fn show(tweak: &Tweak) -> Json {
    json!({
        "id": tweak.id,
        "title": tweak.title,
        "description": tweak.description,
        "tags": tweak.tags,
        "risk": tweak.risk,
        "requires": tweak.requires,
        "set": tweak
            .set
            .iter()
            .map(|s| json!({
                "key": full_key(s),
                "name": s.name,
                "type": s.value_type,
                "value": reg_value_preview(s),
            }))
            .collect::<Vec<_>>(),
    })
}

fn reg_value_preview(set: &TweakSet) -> Json {
    match to_reg_value(&set.value_type, &set.value) {
        Ok(v) => v.plain(),
        Err(_) => Json::Null,
    }
}

pub fn status(tweak: &Tweak) -> Result<Json> {
    let mut entries = Vec::new();
    let mut matching = 0usize;

    for set in &tweak.set {
        let key = full_key(set);
        let expected = to_reg_value(&set.value_type, &set.value)?;
        let current = reg::read(&key, Some(&set.name)).ok();
        let is_match = current
            .as_ref()
            .map(|c| c.plain() == expected.plain())
            .unwrap_or(false);
        if is_match {
            matching += 1;
        }

        entries.push(json!({
            "key": key,
            "name": set.name,
            "expected": expected.plain(),
            "current": current.as_ref().map(|c| c.plain()),
            "matches": is_match,
        }));
    }

    let state = if matching == tweak.set.len() && matching > 0 {
        "applied"
    } else if matching == 0 {
        "not-applied"
    } else {
        "partial"
    };

    Ok(json!({
        "id": tweak.id,
        "state": state,
        "matching": matching,
        "total": tweak.set.len(),
        "entries": entries,
    }))
}

// ------------------------------------------------------------------ snapshot

#[derive(Debug, Serialize, Deserialize, Default)]
struct State {
    applied: BTreeMap<String, Applied>,
}

#[derive(Debug, Serialize, Deserialize)]
struct Applied {
    at: String,
    entries: Vec<Snapshot>,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
struct Snapshot {
    hive: String,
    path: String,
    name: String,
    existed: bool,
    #[serde(skip_serializing_if = "Option::is_none")]
    prev_type: Option<String>,
    #[serde(skip_serializing_if = "Option::is_none")]
    prev_value: Option<Json>,
}

fn state_path() -> Result<PathBuf> {
    let dir = crate::audit::ensure_state_dir()
        .ok_or_else(|| WinError::Io("LOCALAPPDATA is not set".into()))?;
    Ok(dir.join("state.json"))
}

fn load_state() -> State {
    let Ok(path) = state_path() else {
        return State::default();
    };
    let Ok(text) = std::fs::read_to_string(path) else {
        return State::default();
    };
    serde_json::from_str(&text).unwrap_or_default()
}

fn save_state(state: &State) -> Result<()> {
    let path = state_path()?;
    let text = serde_json::to_string_pretty(state)?;
    // Write beside the target and rename: a snapshot file truncated by a crash
    // mid-write would take every revert with it, since `load_state` treats
    // unparsable JSON as "nothing was ever applied".
    let temp = path.with_extension("json.tmp");
    std::fs::write(&temp, text).map_err(|e| WinError::Io(e.to_string()))?;
    std::fs::rename(&temp, &path).map_err(|e| WinError::Io(e.to_string()))?;
    Ok(())
}

// ------------------------------------------------------------------ apply

pub fn apply(tweaks: &[Tweak], dry_run: bool) -> Result<Json> {
    let mut state = load_state();
    let mut applied_ids = Vec::new();
    let mut changes = Vec::new();

    for tweak in tweaks {
        let mut snapshots = Vec::new();

        for set in &tweak.set {
            let key = full_key(set);
            let expected = to_reg_value(&set.value_type, &set.value)?;
            let previous = reg::read(&key, Some(&set.name)).ok();

            snapshots.push(Snapshot {
                hive: set.hive.clone(),
                path: set.path.clone(),
                name: set.name.clone(),
                existed: previous.is_some(),
                prev_type: previous.as_ref().map(|v| v.type_name().to_string()),
                prev_value: previous.as_ref().map(|v| v.plain()),
            });

            let unchanged = previous
                .as_ref()
                .map(|p| p.plain() == expected.plain())
                .unwrap_or(false);

            changes.push(json!({
                "tweak": tweak.id,
                "key": key,
                "name": set.name,
                "from": previous.as_ref().map(|v| v.plain()),
                "to": expected.plain(),
                "changed": !unchanged,
            }));

            if !dry_run && !unchanged {
                reg::write(&key, &set.name, &expected)?;
            }
        }

        if !dry_run {
            state.applied.insert(
                tweak.id.clone(),
                Applied {
                    at: crate::util::now_local_iso(),
                    entries: snapshots,
                },
            );
            applied_ids.push(tweak.id.clone());
        }
    }

    if !dry_run {
        save_state(&state)?;
        crate::audit::record(
            "tweak apply",
            json!({ "ids": applied_ids, "keys": changes.len() }),
        );
        // A registry write is invisible until the shell is told to re-read it.
        // `env set` has always broadcast; a batch of tweaks needs the same nudge,
        // otherwise `status` says "applied" while Explorer looks untouched.
        crate::util::broadcast_setting_change(None);
    }

    let keys_changed = changes
        .iter()
        .filter(|c| c["changed"] == json!(true))
        .count();

    Ok(json!({
        "dry_run": dry_run,
        "applied": applied_ids,
        "keys_total": changes.len(),
        "keys_changed": keys_changed,
        "changes": changes,
        "broadcast": !dry_run,
        "note": if dry_run { Json::Null } else { json!("run `winkit tweak revert <id>` to undo") },
    }))
}

pub fn revert(tweaks: &[Tweak], dry_run: bool) -> Result<Json> {
    let mut state = load_state();
    let mut reverted = Vec::new();
    let mut skipped = Vec::new();
    let mut changes = Vec::new();

    for tweak in tweaks {
        let Some(saved) = state.applied.get(&tweak.id).map(|a| a.entries.clone()) else {
            skipped.push(json!({ "id": tweak.id, "reason": "no snapshot recorded" }));
            continue;
        };

        for snapshot in &saved {
            let key = format!("{}\\{}", snapshot.hive, snapshot.path);

            if snapshot.existed {
                let type_name = snapshot.prev_type.as_deref().unwrap_or("REG_SZ");
                let value = restore_value(type_name, snapshot.prev_value.as_ref())?;
                changes.push(json!({
                    "tweak": tweak.id,
                    "key": key,
                    "name": snapshot.name,
                    "restore": value.plain(),
                }));
                if !dry_run {
                    reg::write(&key, &snapshot.name, &value)?;
                }
            } else {
                changes.push(json!({
                    "tweak": tweak.id,
                    "key": key,
                    "name": snapshot.name,
                    "restore": Json::Null,
                    "deleted": true,
                }));
                if !dry_run {
                    // The value did not exist before, so removing it is the
                    // only faithful restore. A missing value is not an error.
                    let _ = reg::delete_value(&key, &snapshot.name);
                }
            }
        }

        if !dry_run {
            state.applied.remove(&tweak.id);
            reverted.push(tweak.id.clone());
        }
    }

    if !dry_run {
        save_state(&state)?;
        crate::audit::record("tweak revert", json!({ "ids": reverted }));
        crate::util::broadcast_setting_change(None);
    }

    Ok(json!({
        "dry_run": dry_run,
        "reverted": reverted,
        "skipped": skipped,
        "changes": changes,
    }))
}

fn restore_value(type_name: &str, value: Option<&Json>) -> Result<RegValue> {
    let Some(value) = value else {
        return Ok(RegValue::Sz(String::new()));
    };

    match type_name {
        "REG_SZ" => Ok(RegValue::Sz(value.as_str().unwrap_or_default().to_string())),
        "REG_EXPAND_SZ" => Ok(RegValue::Expand(
            value.as_str().unwrap_or_default().to_string(),
        )),
        "REG_DWORD" => Ok(RegValue::Dword(value.as_u64().unwrap_or(0) as u32)),
        "REG_QWORD" => Ok(RegValue::Qword(value.as_u64().unwrap_or(0))),
        "REG_MULTI_SZ" => Ok(RegValue::Multi(
            value
                .as_array()
                .map(|a| {
                    a.iter()
                        .filter_map(|x| x.as_str().map(str::to_string))
                        .collect()
                })
                .unwrap_or_default(),
        )),
        other => Err(WinError::Unsupported(format!(
            "cannot restore value type `{other}`"
        ))),
    }
}

/// Number of tweaks shipped in the binary, used by `doctor`.
pub fn embedded_count() -> usize {
    EMBEDDED
        .iter()
        .filter_map(|(_, src)| toml::from_str::<TweakFile>(src).ok())
        .map(|f| f.tweak.len())
        .sum()
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn boolean_tweaks_become_dwords() {
        assert!(matches!(
            to_reg_value("dword", &toml::Value::Boolean(true)),
            Ok(RegValue::Dword(1))
        ));
        assert!(matches!(
            to_reg_value("dword", &toml::Value::Boolean(false)),
            Ok(RegValue::Dword(0))
        ));
    }

    #[test]
    fn typed_values_refuse_the_wrong_shape() {
        assert_eq!(
            to_reg_value("dword", &toml::Value::String("1".into()))
                .unwrap_err()
                .code(),
            "INVALID_INPUT"
        );
        assert_eq!(
            to_reg_value("multi", &toml::Value::Integer(1))
                .unwrap_err()
                .code(),
            "INVALID_INPUT"
        );
        assert_eq!(
            to_reg_value("nonsense", &toml::Value::Integer(1))
                .unwrap_err()
                .code(),
            "INVALID_INPUT"
        );
    }

    #[test]
    fn multi_and_string_types_convert() {
        let items = toml::Value::Array(vec![
            toml::Value::String("a".into()),
            toml::Value::String("b".into()),
        ]);
        assert!(matches!(to_reg_value("multi", &items), Ok(RegValue::Multi(v)) if v == ["a", "b"]));
        assert!(matches!(
            to_reg_value("sz", &toml::Value::Integer(3)),
            Ok(RegValue::Sz(ref s)) if s == "3"
        ));
    }

    #[test]
    fn every_embedded_tweak_parses_and_is_addressable() {
        let all = load(None).expect("embedded tweaks must always parse");
        assert_eq!(
            all.len(),
            embedded_count(),
            "duplicate ids collapse silently"
        );

        for tweak in &all {
            assert!(!tweak.id.is_empty(), "a tweak needs an id");
            assert!(!tweak.set.is_empty(), "{} writes nothing", tweak.id);
            assert!(
                ["low", "medium", "high"].contains(&tweak.risk.as_str()),
                "{} has risk `{}`",
                tweak.id,
                tweak.risk
            );
            for set in &tweak.set {
                assert!(
                    ["HKCU", "HKLM", "HKCR", "HKU", "HKCC"].contains(&set.hive.as_str()),
                    "{} targets an unknown hive `{}`",
                    tweak.id,
                    set.hive
                );
                assert!(
                    !set.path.is_empty() && !set.name.is_empty(),
                    "{} has an incomplete registry target",
                    tweak.id
                );
                // The preview path must agree with the apply path, or `show`
                // would print values the engine cannot write.
                assert!(
                    to_reg_value(&set.value_type, &set.value).is_ok(),
                    "{}: `{}` cannot be converted",
                    tweak.id,
                    set.name
                );
            }
        }
    }

    #[test]
    fn selecting_nothing_is_an_error_not_an_empty_apply() {
        let all = load(None).unwrap();
        assert_eq!(select(&all, &[], None).unwrap_err().code(), "INVALID_INPUT");
        assert_eq!(
            select(&all, &["no-such-tweak".into()], None)
                .unwrap_err()
                .code(),
            "NOT_FOUND"
        );
    }

    #[test]
    fn a_tag_selects_every_member_and_no_duplicates() {
        let all = load(None).unwrap();
        let picked = select(&all, &[], Some("privacy")).unwrap();
        assert!(picked.len() >= 2);
        assert!(picked.iter().all(|t| t.tags.iter().any(|g| g == "privacy")));

        // Combining an explicit id with the same tag must not list it twice.
        let id = picked[0].id.clone();
        let again = select(&all, std::slice::from_ref(&id), Some("privacy")).unwrap();
        assert_eq!(
            again.iter().filter(|t| t.id == id).count(),
            1,
            "select duplicated an explicitly named tweak"
        );
    }
}

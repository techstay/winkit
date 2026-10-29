//! Environment variables across the three scopes that actually matter.

use serde_json::{Value, json};

use crate::cli::Scope;
use crate::domains::reg::{self, RegValue};
use crate::error::{Result, WinError};
use crate::util::broadcast_setting_change;

const USER_KEY: &str = r"HKCU\Environment";
const MACHINE_KEY: &str = r"HKLM\SYSTEM\CurrentControlSet\Control\Session Manager\Environment";

fn key_for(scope: Scope) -> Result<&'static str> {
    match scope {
        Scope::Process => Err(WinError::InvalidInput(
            "the process scope has no persistent storage; use `list` or `get`".into(),
        )),
        Scope::User => Ok(USER_KEY),
        Scope::Machine => Ok(MACHINE_KEY),
    }
}

pub fn list(scope: Scope) -> Result<Value> {
    let mut items: Vec<(String, String)> = match scope {
        Scope::Process => std::env::vars_os()
            .map(|(k, v)| {
                (
                    k.to_string_lossy().into_owned(),
                    v.to_string_lossy().into_owned(),
                )
            })
            .collect(),
        Scope::User | Scope::Machine => {
            let key = key_for(scope)?;
            reg::list_values(key)?
                .into_iter()
                .filter_map(|(name, value)| {
                    if name.is_empty() {
                        None
                    } else {
                        Some((name, value.as_string()))
                    }
                })
                .collect()
        }
    };
    items.sort_by_key(|a| a.0.to_lowercase());

    Ok(json!({
        "scope": scope.as_str(),
        "count": items.len(),
        "variables": items
            .into_iter()
            .map(|(name, value)| json!({ "name": name, "value": value }))
            .collect::<Vec<_>>(),
    }))
}

pub fn get(name: &str, scope: Scope) -> Result<Value> {
    let value = match scope {
        Scope::Process => {
            std::env::var(name).map_err(|_| WinError::NotFound(format!("variable `{name}`")))?
        }
        Scope::User | Scope::Machine => reg::read(key_for(scope)?, Some(name))
            // The registry layer reports a missing value; from here it is a
            // missing variable, and the caller should not have to translate.
            .map_err(|e| match e {
                WinError::NotFound(_) => {
                    WinError::NotFound(format!("variable `{name}` in {} scope", scope.as_str()))
                }
                other => other,
            })?
            .as_string(),
    };

    Ok(json!({
        "scope": scope.as_str(),
        "name": name,
        "value": value,
    }))
}

pub fn set(name: &str, value: &str, scope: Scope, dry_run: bool) -> Result<Value> {
    if name.is_empty() || name.contains('=') {
        return Err(WinError::InvalidInput(
            "variable names cannot be empty or contain `=`".into(),
        ));
    }
    let key = key_for(scope)?;

    if dry_run {
        return Ok(json!({
            "scope": scope.as_str(),
            "name": name,
            "value": value,
            "applied": false,
        }));
    }

    let previous = reg::read(key, Some(name)).ok().map(|v| v.as_string());
    reg::write(key, name, &RegValue::Sz(value.to_string()))?;
    broadcast_setting_change(Some("Environment"));

    Ok(json!({
        "scope": scope.as_str(),
        "name": name,
        "value": value,
        "previous": previous,
        "applied": true,
        "note": "already-running processes keep their old copy until restarted",
    }))
}

pub fn del(name: &str, scope: Scope, dry_run: bool) -> Result<Value> {
    let key = key_for(scope)?;
    let previous = reg::read(key, Some(name)).map(|v| v.as_string())?;

    if dry_run {
        return Ok(json!({
            "scope": scope.as_str(),
            "name": name,
            "previous": previous,
            "applied": false,
        }));
    }

    reg::delete_value(key, name)?;
    broadcast_setting_change(Some("Environment"));

    Ok(json!({
        "scope": scope.as_str(),
        "name": name,
        "previous": previous,
        "applied": true,
    }))
}

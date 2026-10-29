//! Output layer.
//!
//! Two consumers, one implementation: a JSON envelope for agents and a
//! width-aware table for humans. Every command returns `serde_json::Value`,
//! so the human renderer only has to be written once.

// This is the only module allowed to write to the process streams: the envelope
// and the table *are* the output contract. Everywhere else returns a `Value`.
#![allow(clippy::print_stdout, clippy::print_stderr)]

use serde_json::{Map, Value};
use std::io::{IsTerminal, Write};

use crate::error::WinError;

pub struct Meta {
    pub duration_ms: u128,
    pub elevated: bool,
    pub dry_run: bool,
    pub quiet: bool,
}

pub fn stdout_is_tty() -> bool {
    std::io::stdout().is_terminal()
}

fn colorize(s: &str, code: &str, enabled: bool) -> String {
    if enabled {
        format!("\x1b[{code}m{s}\x1b[0m")
    } else {
        s.to_string()
    }
}

pub fn emit_ok(command: &str, data: Value, meta: &Meta, json: bool) {
    if json {
        let body = serde_json::json!({
            "ok": true,
            "command": command,
            "data": data,
            "meta": {
                "duration_ms": meta.duration_ms,
                "elevated": meta.elevated,
                "dry_run": meta.dry_run,
            }
        });
        let mut out = std::io::stdout().lock();
        let _ = serde_json::to_writer(&mut out, &body);
        let _ = writeln!(out);
        let _ = out.flush();
        return;
    }

    let tty = stdout_is_tty();
    if meta.dry_run && !meta.quiet {
        eprintln!(
            "{}",
            colorize("dry run: no changes were written", "33", tty)
        );
    }
    print_human(&data, tty);
}

pub fn emit_err(command: &str, err: &WinError, meta: &Meta, json: bool) {
    if json {
        let body = serde_json::json!({
            "ok": false,
            "command": command,
            "error": err.body(),
            "meta": {
                "duration_ms": meta.duration_ms,
                "elevated": meta.elevated,
                "dry_run": meta.dry_run,
            }
        });
        let mut out = std::io::stdout().lock();
        let _ = serde_json::to_writer(&mut out, &body);
        let _ = writeln!(out);
        let _ = out.flush();
        return;
    }

    let tty = std::io::stderr().is_terminal();
    let mut err_out = std::io::stderr().lock();
    let _ = writeln!(err_out, "{} {}", colorize("error:", "31;1", tty), err);
    let _ = writeln!(err_out, "{} {}", colorize("code: ", "2", tty), err.code());
    if let Some(hint) = err.hint() {
        let _ = writeln!(err_out, "{} {}", colorize("hint: ", "2", tty), hint);
    }
}

fn is_scalar(v: &Value) -> bool {
    matches!(
        v,
        Value::Null | Value::Bool(_) | Value::Number(_) | Value::String(_)
    )
}

fn scalar_text(v: &Value) -> String {
    match v {
        Value::Null => "-".into(),
        Value::Bool(b) => b.to_string(),
        Value::Number(n) => n.to_string(),
        Value::String(s) => s.clone(),
        // An inline object is usually a small coordinate box or a bounds
        // record. `height=594 left=760` fits a column; raw JSON does not.
        Value::Object(map) => map
            .iter()
            .map(|(k, v)| format!("{k}={}", scalar_text(v)))
            .collect::<Vec<_>>()
            .join(" "),
        Value::Array(items) => items.iter().map(scalar_text).collect::<Vec<_>>().join(", "),
    }
}

fn print_human(value: &Value, tty: bool) {
    match value {
        Value::Null => println!("{}", colorize("ok", "2", tty)),
        Value::Array(items) if items.is_empty() => {
            println!("{}", colorize("(nothing to show)", "2", tty));
        }
        Value::Array(items) if items.iter().all(|i| i.is_object()) => print_table(items, 0, tty),
        Value::Array(items) => {
            for item in items {
                println!("{}", scalar_text(item));
            }
        }
        Value::Object(map) if map.values().all(is_scalar) => print_pairs(map, 0, tty),
        Value::Object(map) => print_nested(map, 0, tty),
        other => println!("{}", scalar_text(other)),
    }
}

fn print_pairs(map: &Map<String, Value>, indent: usize, tty: bool) {
    let width = map.keys().map(|k| k.chars().count()).max().unwrap_or(0);
    let pad = " ".repeat(indent);
    for (k, v) in map {
        println!(
            "{pad}{}  {}",
            colorize(&format!("{k:<width$}"), "2", tty),
            scalar_text(v)
        );
    }
}

fn print_nested(map: &Map<String, Value>, indent: usize, tty: bool) {
    let pad = " ".repeat(indent);
    for (k, v) in map {
        match v {
            Value::Object(inner) if inner.values().all(is_scalar) => {
                println!("{pad}{}", colorize(k, "1", tty));
                print_pairs(inner, indent + 2, tty);
            }
            Value::Array(items) if items.iter().all(|i| i.is_object()) => {
                println!("{pad}{}", colorize(k, "1", tty));
                print_table(items, indent + 2, tty);
            }
            _ => println!(
                "{pad}{}  {}",
                colorize(&format!("{k}:"), "2", tty),
                match v {
                    Value::Array(a) => a.iter().map(scalar_text).collect::<Vec<_>>().join(", "),
                    other => scalar_text(other),
                }
            ),
        }
    }
}

/// Column-aligned table. Falls back to stacked blocks when the natural width
/// would overflow a terminal, because a wrapped table is worse than no table.
fn print_table(rows: &[Value], indent: usize, tty: bool) {
    let pad = " ".repeat(indent);
    let mut cols: Vec<String> = Vec::new();
    for row in rows {
        if let Value::Object(map) = row {
            for key in map.keys() {
                if !cols.iter().any(|c| c == key) {
                    cols.push(key.clone());
                }
            }
        }
    }

    let cell =
        |row: &Value, col: &str| -> String { row.get(col).map(scalar_text).unwrap_or_default() };

    let mut widths: Vec<usize> = cols.iter().map(|c| c.chars().count()).collect();
    for (i, col) in cols.iter().enumerate() {
        for row in rows {
            widths[i] = widths[i].max(cell(row, col).chars().count());
        }
    }

    let total: usize = widths.iter().sum::<usize>() + 2 * cols.len().saturating_sub(1);
    if total > 130 || cols.len() > 8 {
        for row in rows {
            if let Value::Object(map) = row {
                print_pairs(map, indent, tty);
                println!();
            }
        }
        return;
    }

    let header: Vec<String> = cols
        .iter()
        .zip(&widths)
        .map(|(c, w)| format!("{c:<w$}"))
        .collect();
    println!("{pad}{}", colorize(header.join("  ").trim_end(), "1", tty));

    for row in rows {
        let line: Vec<String> = cols
            .iter()
            .zip(&widths)
            .map(|(c, w)| format!("{:<w$}", cell(row, c), w = w))
            .collect();
        println!("{pad}{}", line.join("  ").trim_end());
    }
}

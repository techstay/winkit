//! Registry access on top of `RegOpenKeyExW` and friends.
//!
//! Hand-rolled rather than delegated to a wrapper crate: the tweak engine needs
//! exact control over value types, type preservation on read, and enumeration
//! order, and none of that survives an extra abstraction layer.

use serde::Serialize;
use serde_json::{Value, json};
use windows::Win32::System::Registry::{
    HKEY, HKEY_CLASSES_ROOT, HKEY_CURRENT_CONFIG, HKEY_CURRENT_USER, HKEY_LOCAL_MACHINE,
    HKEY_USERS, KEY_READ, KEY_WRITE, REG_BINARY, REG_DWORD, REG_EXPAND_SZ, REG_MULTI_SZ,
    REG_OPEN_CREATE_OPTIONS, REG_QWORD, REG_SZ, REG_VALUE_TYPE, RegCloseKey, RegCreateKeyExW,
    RegDeleteKeyW, RegDeleteTreeW, RegDeleteValueW, RegEnumKeyExW, RegEnumValueW, RegOpenKeyExW,
    RegQueryValueExW, RegSetValueExW,
};
use windows::core::PCWSTR;

use crate::error::{Result, WinError};
use crate::util::{from_wide, to_wide};

/// `REG_BINARY` round-trips as uppercase hex, so a value read and written back
/// is recognisably the same string.
fn hex(bytes: &[u8]) -> String {
    use std::fmt::Write as _;

    bytes
        .iter()
        .fold(String::with_capacity(bytes.len() * 2), |mut out, byte| {
            let _ = write!(out, "{byte:02X}");
            out
        })
}

#[derive(Debug, Clone, Serialize)]
#[serde(tag = "type", content = "value")]
pub enum RegValue {
    #[serde(rename = "REG_SZ")]
    Sz(String),
    #[serde(rename = "REG_EXPAND_SZ")]
    Expand(String),
    #[serde(rename = "REG_MULTI_SZ")]
    Multi(Vec<String>),
    #[serde(rename = "REG_DWORD")]
    Dword(u32),
    #[serde(rename = "REG_QWORD")]
    Qword(u64),
    #[serde(rename = "REG_BINARY")]
    Binary(Vec<u8>),
}

impl RegValue {
    pub fn type_name(&self) -> &'static str {
        match self {
            Self::Sz(_) => "REG_SZ",
            Self::Expand(_) => "REG_EXPAND_SZ",
            Self::Multi(_) => "REG_MULTI_SZ",
            Self::Dword(_) => "REG_DWORD",
            Self::Qword(_) => "REG_QWORD",
            Self::Binary(_) => "REG_BINARY",
        }
    }

    /// Human/JSON payload without the type tag, for flat rendering.
    pub fn plain(&self) -> Value {
        match self {
            Self::Sz(s) | Self::Expand(s) => Value::String(s.clone()),
            Self::Multi(v) => Value::Array(v.iter().map(|s| Value::String(s.clone())).collect()),
            Self::Dword(n) => json!(n),
            Self::Qword(n) => json!(n),
            Self::Binary(b) => Value::String(hex(b)),
        }
    }

    pub fn as_string(&self) -> String {
        match self {
            Self::Sz(s) | Self::Expand(s) => s.clone(),
            Self::Multi(v) => v.join(";"),
            Self::Dword(n) => n.to_string(),
            Self::Qword(n) => n.to_string(),
            Self::Binary(b) => hex(b),
        }
    }
}

fn parse_hive(root: &str) -> Result<HKEY> {
    let upper = root.to_ascii_uppercase();
    match upper.as_str() {
        "HKCU" | "HKEY_CURRENT_USER" => Ok(HKEY_CURRENT_USER),
        "HKLM" | "HKEY_LOCAL_MACHINE" => Ok(HKEY_LOCAL_MACHINE),
        "HKCR" | "HKEY_CLASSES_ROOT" => Ok(HKEY_CLASSES_ROOT),
        "HKU" | "HKEY_USERS" => Ok(HKEY_USERS),
        "HKCC" | "HKEY_CURRENT_CONFIG" => Ok(HKEY_CURRENT_CONFIG),
        other => Err(WinError::InvalidInput(format!(
            "unknown hive `{other}` (use HKCU, HKLM, HKCR, HKU or HKCC)"
        ))),
    }
}

/// Split `HKCU\Software\Foo` into the root handle and the subkey path.
pub fn split(path: &str) -> Result<(HKEY, String)> {
    let trimmed = path.trim();
    if trimmed.is_empty() {
        return Err(WinError::InvalidInput("empty registry path".into()));
    }
    let (root, rest) = match trimmed.find('\\') {
        Some(i) => (&trimmed[..i], trimmed[i + 1..].to_string()),
        None => (trimmed, String::new()),
    };
    Ok((parse_hive(root)?, rest))
}

struct KeyGuard(HKEY);

impl Drop for KeyGuard {
    fn drop(&mut self) {
        unsafe {
            let _ = RegCloseKey(self.0);
        }
    }
}

fn open(
    path: &str,
    access: windows::Win32::System::Registry::REG_SAM_FLAGS,
) -> Result<(KeyGuard, String)> {
    let (root, sub) = split(path)?;
    let mut hkey = HKEY::default();
    let rc = unsafe {
        RegOpenKeyExW(
            root,
            PCWSTR(to_wide(&sub).as_ptr()),
            None,
            access,
            &mut hkey,
        )
    };
    if rc.is_err() {
        let code = rc.0;
        return Err(match code {
            2 => WinError::NotFound(format!("registry key `{path}`")),
            5 => WinError::AccessDenied(format!("registry key `{path}`")),
            _ => WinError::Win32 {
                api: "RegOpenKeyExW",
                code,
            },
        });
    }
    Ok((KeyGuard(hkey), sub))
}

fn create(path: &str) -> Result<(KeyGuard, String)> {
    let (root, sub) = split(path)?;
    if sub.is_empty() {
        return Err(WinError::InvalidInput(
            "refusing to create a registry root hive".into(),
        ));
    }
    let mut hkey = HKEY::default();
    let rc = unsafe {
        RegCreateKeyExW(
            root,
            PCWSTR(to_wide(&sub).as_ptr()),
            None,
            PCWSTR::null(),
            REG_OPEN_CREATE_OPTIONS::default(),
            KEY_READ | KEY_WRITE,
            None,
            &mut hkey,
            None,
        )
    };
    rc.ok().map_err(|_| WinError::Win32 {
        api: "RegCreateKeyExW",
        code: rc.0,
    })?;
    Ok((KeyGuard(hkey), sub))
}

pub fn read(path: &str, name: Option<&str>) -> Result<RegValue> {
    let (guard, _) = open(path, KEY_READ)?;
    query(guard.0, name)
}

fn query(hkey: HKEY, name: Option<&str>) -> Result<RegValue> {
    let name_wide = name.map(to_wide);
    let name_ptr = match &name_wide {
        Some(w) => PCWSTR(w.as_ptr()),
        None => PCWSTR::null(),
    };

    let mut ty = REG_VALUE_TYPE::default();
    let mut len: u32 = 0;
    let rc = unsafe { RegQueryValueExW(hkey, name_ptr, None, Some(&mut ty), None, Some(&mut len)) };
    if rc.is_err() {
        let code = rc.0;
        return Err(match code {
            2 => WinError::NotFound(format!("value `{}`", name.unwrap_or("(default)"))),
            5 => WinError::AccessDenied("reading registry value".into()),
            _ => WinError::Win32 {
                api: "RegQueryValueExW",
                code,
            },
        });
    }

    let mut buf = vec![0u8; len.max(1) as usize];
    let rc = unsafe {
        RegQueryValueExW(
            hkey,
            name_ptr,
            None,
            Some(&mut ty),
            Some(buf.as_mut_ptr()),
            Some(&mut len),
        )
    };
    if rc.is_err() {
        return Err(WinError::Win32 {
            api: "RegQueryValueExW",
            code: rc.0,
        });
    }
    buf.truncate(len as usize);

    Ok(match ty {
        REG_SZ => RegValue::Sz(decode_utf16(&buf)),
        REG_EXPAND_SZ => RegValue::Expand(decode_utf16(&buf)),
        REG_MULTI_SZ => RegValue::Multi(decode_multi(&buf)),
        REG_DWORD => RegValue::Dword(u32::from_le_bytes(pad4(&buf))),
        REG_QWORD => RegValue::Qword(u64::from_le_bytes(pad8(&buf))),
        // Anything unrecognised is surfaced raw instead of guessed at.
        _ => RegValue::Binary(buf),
    })
}

fn pad4(buf: &[u8]) -> [u8; 4] {
    let mut out = [0u8; 4];
    for (i, b) in buf.iter().take(4).enumerate() {
        out[i] = *b;
    }
    out
}

fn pad8(buf: &[u8]) -> [u8; 8] {
    let mut out = [0u8; 8];
    for (i, b) in buf.iter().take(8).enumerate() {
        out[i] = *b;
    }
    out
}

fn decode_utf16(buf: &[u8]) -> String {
    let units: Vec<u16> = buf
        .chunks_exact(2)
        .map(|c| u16::from_le_bytes([c[0], c[1]]))
        .collect();
    from_wide(&units)
}

fn decode_multi(buf: &[u8]) -> Vec<String> {
    let units: Vec<u16> = buf
        .chunks_exact(2)
        .map(|c| u16::from_le_bytes([c[0], c[1]]))
        .collect();
    let mut out = Vec::new();
    let mut start = 0usize;
    for (i, &u) in units.iter().enumerate() {
        if u == 0 {
            if i == start {
                break;
            }
            out.push(String::from_utf16_lossy(&units[start..i]));
            start = i + 1;
        }
    }
    if start < units.len() {
        let tail = from_wide(&units[start..]);
        if !tail.is_empty() {
            out.push(tail);
        }
    }
    out
}

pub fn write(path: &str, name: &str, value: &RegValue) -> Result<()> {
    let (guard, _) = create(path)?;
    let wide = to_wide(name);

    let (ty, data): (REG_VALUE_TYPE, Vec<u8>) = match value {
        RegValue::Sz(s) => (REG_SZ, encode_utf16(s)),
        RegValue::Expand(s) => (REG_EXPAND_SZ, encode_utf16(s)),
        RegValue::Multi(items) => {
            let mut buf = Vec::new();
            for item in items {
                for u in item.encode_utf16() {
                    buf.extend_from_slice(&u.to_le_bytes());
                }
                buf.extend_from_slice(&0u16.to_le_bytes());
            }
            buf.extend_from_slice(&0u16.to_le_bytes());
            (REG_MULTI_SZ, buf)
        }
        RegValue::Dword(n) => (REG_DWORD, n.to_le_bytes().to_vec()),
        RegValue::Qword(n) => (REG_QWORD, n.to_le_bytes().to_vec()),
        RegValue::Binary(b) => (REG_BINARY, b.clone()),
    };

    let rc = unsafe { RegSetValueExW(guard.0, PCWSTR(wide.as_ptr()), None, ty, Some(&data)) };
    rc.ok().map_err(|_| {
        let code = rc.0;
        if code == 5 {
            WinError::AccessDenied(format!("writing `{path}\\{name}`"))
        } else {
            WinError::Win32 {
                api: "RegSetValueExW",
                code,
            }
        }
    })
}

fn encode_utf16(s: &str) -> Vec<u8> {
    let mut buf = Vec::with_capacity(s.len() * 2 + 2);
    for u in s.encode_utf16() {
        buf.extend_from_slice(&u.to_le_bytes());
    }
    buf.extend_from_slice(&0u16.to_le_bytes());
    buf
}

pub fn delete_value(path: &str, name: &str) -> Result<()> {
    let (guard, _) = open(path, KEY_WRITE)?;
    let wide = to_wide(name);
    let rc = unsafe { RegDeleteValueW(guard.0, PCWSTR(wide.as_ptr())) };
    rc.ok().map_err(|_| {
        let code = rc.0;
        if code == 5 {
            WinError::AccessDenied(format!("deleting `{path}\\{name}`"))
        } else {
            WinError::Win32 {
                api: "RegDeleteValueW",
                code,
            }
        }
    })
}

/// Delete a single key. Windows refuses when the key still has children,
/// which is exactly the guard rail we want by default.
pub fn delete_key(path: &str, recursive: bool) -> Result<()> {
    let (root, sub) = split(path)?;
    if sub.is_empty() {
        return Err(WinError::InvalidInput(
            "refusing to delete a registry root hive".into(),
        ));
    }
    let wide = to_wide(&sub);
    let rc = unsafe {
        if recursive {
            RegDeleteTreeW(root, PCWSTR(wide.as_ptr()))
        } else {
            RegDeleteKeyW(root, PCWSTR(wide.as_ptr()))
        }
    };
    rc.ok().map_err(|_| {
        let code = rc.0;
        match code {
            2 => WinError::NotFound(format!("registry key `{path}`")),
            5 => WinError::AccessDenied(format!("deleting `{path}`")),
            _ => WinError::Win32 {
                api: "RegDeleteKeyW",
                code,
            },
        }
    })
}

pub fn list_values(path: &str) -> Result<Vec<(String, RegValue)>> {
    let (guard, _) = open(path, KEY_READ)?;
    let mut out = Vec::new();
    let mut index = 0u32;
    loop {
        let mut name_buf = [0u16; 1024];
        let mut name_len = name_buf.len() as u32;

        let rc = unsafe {
            RegEnumValueW(
                guard.0,
                index,
                Some(windows::core::PWSTR(name_buf.as_mut_ptr())),
                &mut name_len,
                None,
                None,
                None,
                None,
            )
        };
        if rc.is_err() {
            break;
        }

        let name = if name_len == 0 {
            String::new()
        } else {
            String::from_utf16_lossy(&name_buf[..name_len as usize])
        };
        let value = query(guard.0, if name.is_empty() { None } else { Some(&name) })?;
        out.push((name, value));
        index += 1;
    }
    Ok(out)
}

pub fn list_subkeys(path: &str) -> Result<Vec<String>> {
    let (guard, _) = open(path, KEY_READ)?;
    let mut out = Vec::new();
    let mut index = 0u32;
    loop {
        let mut buf = [0u16; 512];
        let mut len = buf.len() as u32;
        let rc = unsafe {
            RegEnumKeyExW(
                guard.0,
                index,
                Some(windows::core::PWSTR(buf.as_mut_ptr())),
                &mut len,
                None,
                None,
                None,
                None,
            )
        };
        if rc.is_err() {
            break;
        }
        out.push(String::from_utf16_lossy(&buf[..len as usize]));
        index += 1;
    }
    Ok(out)
}

/// Convenience for internal reads that only need a string.
pub fn get_string(path: &str, name: &str) -> Option<String> {
    read(path, Some(name)).ok().map(|v| v.as_string())
}

pub fn get_u32(path: &str, name: &str) -> Option<u32> {
    match read(path, Some(name)).ok()? {
        RegValue::Dword(n) => Some(n),
        RegValue::Qword(n) => Some(n as u32),
        _ => None,
    }
}

pub fn parse_value(type_name: &str, raw: &str) -> Result<RegValue> {
    match type_name {
        "sz" => Ok(RegValue::Sz(raw.to_string())),
        "expand" => Ok(RegValue::Expand(raw.to_string())),
        "dword" => {
            let n = parse_u32(raw)?;
            Ok(RegValue::Dword(n))
        }
        "qword" => {
            let n = raw
                .parse::<u64>()
                .map_err(|_| WinError::InvalidInput(format!("`{raw}` is not a qword")))?;
            Ok(RegValue::Qword(n))
        }
        "multi" => Ok(RegValue::Multi(
            raw.split(';').map(|s| s.trim().to_string()).collect(),
        )),
        "binary" => {
            let cleaned: String = raw.chars().filter(|c| !c.is_whitespace()).collect();
            if cleaned.len() % 2 != 0 {
                return Err(WinError::InvalidInput(
                    "binary value must have an even number of hex digits".into(),
                ));
            }
            let mut bytes = Vec::new();
            for i in (0..cleaned.len()).step_by(2) {
                let byte = u8::from_str_radix(&cleaned[i..i + 2], 16).map_err(|_| {
                    WinError::InvalidInput(format!("`{}` is not valid hex", &cleaned[i..i + 2]))
                })?;
                bytes.push(byte);
            }
            Ok(RegValue::Binary(bytes))
        }
        other => Err(WinError::InvalidInput(format!(
            "unknown registry type `{other}`"
        ))),
    }
}

fn parse_u32(raw: &str) -> Result<u32> {
    let t = raw.trim();
    let parsed = if let Some(hex) = t.strip_prefix("0x").or_else(|| t.strip_prefix("0X")) {
        u32::from_str_radix(hex, 16)
    } else {
        t.parse::<u32>()
    };
    parsed.map_err(|_| WinError::InvalidInput(format!("`{raw}` is not a 32-bit integer")))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn dword_accepts_decimal_and_hex() {
        assert!(matches!(
            parse_value("dword", "30"),
            Ok(RegValue::Dword(30))
        ));
        assert!(matches!(
            parse_value("dword", "0x1E"),
            Ok(RegValue::Dword(30))
        ));
        assert!(matches!(
            parse_value("dword", " 0X1e "),
            Ok(RegValue::Dword(30))
        ));
    }

    #[test]
    fn dword_rejects_overflow_instead_of_wrapping() {
        assert_eq!(
            parse_value("dword", "4294967296").unwrap_err().code(),
            "INVALID_INPUT"
        );
        assert_eq!(
            parse_value("dword", "-1").unwrap_err().code(),
            "INVALID_INPUT"
        );
    }

    #[test]
    fn binary_needs_an_even_number_of_hex_digits() {
        assert!(
            matches!(parse_value("binary", "00 ff"), Ok(RegValue::Binary(b)) if b == vec![0x00, 0xFF])
        );
        assert_eq!(
            parse_value("binary", "ABC").unwrap_err().code(),
            "INVALID_INPUT"
        );
        assert_eq!(
            parse_value("binary", "ZZ").unwrap_err().code(),
            "INVALID_INPUT"
        );
    }

    #[test]
    fn multi_splits_on_semicolons() {
        assert!(
            matches!(parse_value("multi", "a; b ;c"), Ok(RegValue::Multi(v)) if v == ["a", "b", "c"])
        );
    }

    #[test]
    fn unknown_value_type_is_refused_rather_than_guessed() {
        assert_eq!(
            parse_value("reg_whatever", "1").unwrap_err().code(),
            "INVALID_INPUT"
        );
    }

    #[test]
    fn hive_aliases_resolve_and_unknown_hives_do_not() {
        assert!(split(r"HKCU\Software").is_ok());
        assert!(split(r"hkey_local_machine\SOFTWARE").is_ok());
        assert!(split(r"HKCC\System").is_ok());

        assert_eq!(split("").unwrap_err().code(), "INVALID_INPUT");
        assert_eq!(split(r"HKXX\Foo").unwrap_err().code(), "INVALID_INPUT");
    }

    #[test]
    fn split_separates_root_from_subkey() {
        let (root, sub) = split(r"HKLM\SOFTWARE\Microsoft").unwrap();
        assert_eq!(root, HKEY_LOCAL_MACHINE);
        assert_eq!(sub, r"SOFTWARE\Microsoft");

        let (root, sub) = split("HKCU").unwrap();
        assert_eq!(root, HKEY_CURRENT_USER);
        assert!(sub.is_empty());
    }

    #[test]
    fn bytes_and_strings_round_trip_through_plain() {
        assert_eq!(RegValue::Dword(7).plain(), serde_json::json!(7));
        assert_eq!(RegValue::Binary(vec![0xDE, 0xAD]).plain(), "DEAD");
        assert_eq!(
            RegValue::Multi(vec!["a".into(), "b".into()]).as_string(),
            "a;b"
        );
    }
}

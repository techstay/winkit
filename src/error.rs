//! Typed error model.
//!
//! Every failure surfaced to a caller carries a stable machine-readable code,
//! a process exit code, and an optional hint. The stability of these values is
//! part of the public contract, so they are kept in one place.

use serde::Serialize;

#[derive(Debug, thiserror::Error)]
pub enum WinError {
    #[error("not found: {0}")]
    NotFound(String),

    #[error("access denied: {0}")]
    AccessDenied(String),

    #[error("invalid input: {0}")]
    InvalidInput(String),

    #[error("{api} failed with win32 error {code}")]
    Win32 { api: &'static str, code: u32 },

    #[error("unsupported: {0}")]
    Unsupported(String),

    #[error("{0}")]
    Io(String),

    #[error("cancelled by user")]
    Cancelled,
}

impl WinError {
    /// Stable identifier consumed by agents. Never renumber, never rename.
    pub fn code(&self) -> &'static str {
        match self {
            Self::NotFound(_) => "NOT_FOUND",
            Self::AccessDenied(_) => "ACCESS_DENIED",
            Self::InvalidInput(_) => "INVALID_INPUT",
            Self::Unsupported(_) => "UNSUPPORTED",
            Self::Io(_) => "IO_ERROR",
            Self::Cancelled => "CANCELLED",
            Self::Win32 { code, .. } => match code {
                2 | 3 => "NOT_FOUND",
                5 => "ACCESS_DENIED",
                _ => "WIN32_ERROR",
            },
        }
    }

    /// Exit codes are a four-way classification, not a dump of the raw error.
    /// Derived from `code()` on purpose so the JSON `code` field and the process
    /// exit status can never disagree about the same failure.
    pub fn exit_code(&self) -> i32 {
        match self {
            Self::Cancelled => 130,
            _ => match self.code() {
                "INVALID_INPUT" => 2,
                "ACCESS_DENIED" => 3,
                "NOT_FOUND" => 4,
                "UNSUPPORTED" => 5,
                _ => 1,
            },
        }
    }

    /// Short, actionable next step. Kept terse on purpose: agents pay per token.
    pub fn hint(&self) -> Option<String> {
        match self {
            Self::NotFound(_) => {
                Some("check the identifier with the matching `list` command".into())
            }
            Self::AccessDenied(_) | Self::Win32 { code: 5, .. } => Some(
                "this needs administrator rights, or the override flag the message names".into(),
            ),
            Self::Win32 { code: 2 | 3, .. } => Some("verify the target exists".into()),
            Self::Unsupported(_) => Some(
                "the host does not offer this capability; `winkit doctor` maps what works".into(),
            ),
            Self::InvalidInput(_) => Some("run `winkit schema` for the expected shape".into()),
            _ => None,
        }
    }

    pub fn retryable(&self) -> bool {
        matches!(self.code(), "WIN32_ERROR" | "IO_ERROR")
    }

    pub fn body(&self) -> ErrorBody {
        ErrorBody {
            code: self.code(),
            message: self.to_string(),
            hint: self.hint(),
            retryable: self.retryable(),
        }
    }
}

#[derive(Debug, Serialize)]
pub struct ErrorBody {
    pub code: &'static str,
    pub message: String,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub hint: Option<String>,
    pub retryable: bool,
}

impl From<std::io::Error> for WinError {
    fn from(e: std::io::Error) -> Self {
        Self::Io(e.to_string())
    }
}

impl From<serde_json::Error> for WinError {
    fn from(e: serde_json::Error) -> Self {
        Self::Io(format!("json: {e}"))
    }
}

impl From<toml::de::Error> for WinError {
    fn from(e: toml::de::Error) -> Self {
        Self::Io(format!("toml: {e}"))
    }
}

pub type Result<T> = std::result::Result<T, WinError>;

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn exit_code_is_derived_from_the_json_code() {
        // The two must never disagree: a caller that reads one and branches on
        // the other is the whole reason the table exists.
        for (err, code, exit) in [
            (WinError::InvalidInput("x".into()), "INVALID_INPUT", 2),
            (WinError::AccessDenied("x".into()), "ACCESS_DENIED", 3),
            (WinError::NotFound("x".into()), "NOT_FOUND", 4),
            (WinError::Unsupported("x".into()), "UNSUPPORTED", 5),
            (WinError::Cancelled, "CANCELLED", 130),
            (WinError::Io("x".into()), "IO_ERROR", 1),
        ] {
            assert_eq!(err.code(), code);
            assert_eq!(err.exit_code(), exit, "wrong exit for {code}");
        }
    }

    #[test]
    fn win32_codes_are_classified_by_meaning() {
        let not_found = WinError::Win32 { api: "a", code: 2 };
        assert_eq!(not_found.code(), "NOT_FOUND");
        assert!(!not_found.retryable());
        assert_eq!(not_found.exit_code(), 4);

        let path_missing = WinError::Win32 { api: "a", code: 3 };
        assert_eq!(path_missing.code(), "NOT_FOUND");
        assert!(!path_missing.retryable());
        assert!(path_missing.hint().is_some());
        assert_eq!(path_missing.exit_code(), 4);

        let denied = WinError::Win32 { api: "a", code: 5 };
        assert_eq!(denied.code(), "ACCESS_DENIED");
        assert!(!denied.retryable());
        assert_eq!(denied.exit_code(), 3);

        // Anything else stays raw, and stays retryable.
        let other = WinError::Win32 { api: "a", code: 87 };
        assert_eq!(other.code(), "WIN32_ERROR");
        assert!(other.retryable());
        assert_eq!(other.exit_code(), 1);
    }

    #[test]
    fn non_transient_failures_are_not_retryable() {
        assert!(!WinError::NotFound("x".into()).retryable());
        assert!(!WinError::AccessDenied("x".into()).retryable());
        assert!(!WinError::InvalidInput("x".into()).retryable());
        assert!(!WinError::Cancelled.retryable());
        assert!(WinError::Io("x".into()).retryable());
    }

    #[test]
    fn hints_are_absent_rather_than_empty() {
        assert!(WinError::Cancelled.hint().is_none());
        assert!(WinError::NotFound("x".into()).hint().is_some());
    }
}

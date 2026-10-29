//! One module per command domain. Each module exposes plain functions that
//! return `serde_json::Value`; rendering and policy live one layer up.

pub mod audio;
pub mod clip;
pub mod display;
pub mod env;
pub mod fs;
pub mod proc;
pub mod reg;
pub mod sys;
pub mod time;
pub mod win;

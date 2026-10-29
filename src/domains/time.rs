//! Clock and timezone reporting.

use serde_json::{Value, json};
use windows::Win32::System::SystemInformation::{GetLocalTime, GetSystemTime};
use windows::Win32::System::Time::{GetTimeZoneInformation, TIME_ZONE_INFORMATION};

use crate::error::Result;
use crate::util::{from_wide, unix_now};

fn fmt(st: windows::Win32::Foundation::SYSTEMTIME) -> String {
    format!(
        "{:04}-{:02}-{:02}T{:02}:{:02}:{:02}.{:03}",
        st.wYear, st.wMonth, st.wDay, st.wHour, st.wMinute, st.wSecond, st.wMilliseconds
    )
}

fn timezone() -> TIME_ZONE_INFORMATION {
    let mut tz = TIME_ZONE_INFORMATION::default();
    unsafe { GetTimeZoneInformation(&mut tz) };
    tz
}

fn offset_string(bias_minutes: i32) -> String {
    // Win32 stores UTC = local + bias, so the display offset is the negation.
    let offset = -bias_minutes;
    let sign = if offset < 0 { '-' } else { '+' };
    let abs = offset.abs();
    format!("{sign}{:02}:{:02}", abs / 60, abs % 60)
}

pub fn get() -> Result<Value> {
    let local = unsafe { GetLocalTime() };
    let utc = unsafe { GetSystemTime() };
    let tz = timezone();

    Ok(json!({
        "local": fmt(local),
        "utc": fmt(utc),
        "epoch_seconds": unix_now(),
        "utc_offset": offset_string(tz.Bias),
        "timezone": from_wide(&tz.StandardName),
    }))
}

pub fn tz() -> Result<Value> {
    let tz = timezone();
    let standard = from_wide(&tz.StandardName);
    let daylight = from_wide(&tz.DaylightName);

    Ok(json!({
        "standard_name": standard,
        "daylight_name": daylight,
        "bias_minutes": tz.Bias,
        "utc_offset": offset_string(tz.Bias),
        "uses_daylight_saving": !daylight.is_empty() && tz.DaylightBias != 0,
        "standard_bias_minutes": tz.StandardBias,
        "daylight_bias_minutes": tz.DaylightBias,
    }))
}

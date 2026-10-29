//! Master output volume through Core Audio.
//!
//! `IAudioEndpointVolume` is the only interface that changes the same slider the
//! user sees in the tray, so it is worth the COM ceremony.

use serde_json::{Value, json};
use windows::Win32::Devices::FunctionDiscovery::PKEY_Device_FriendlyName;
use windows::Win32::Media::Audio::Endpoints::IAudioEndpointVolume;
use windows::Win32::Media::Audio::{
    DEVICE_STATE_ACTIVE, IMMDevice, IMMDeviceEnumerator, MMDeviceEnumerator, eConsole, eRender,
};
use windows::Win32::System::Com::{
    CLSCTX_ALL, COINIT_APARTMENTTHREADED, CoCreateInstance, CoInitializeEx, CoUninitialize,
    STGM_READ,
};
use windows::Win32::UI::Shell::PropertiesSystem::IPropertyStore;

use crate::error::{Result, WinError};
use crate::util::win32_err;

struct ComGuard(bool);

impl Drop for ComGuard {
    fn drop(&mut self) {
        if self.0 {
            unsafe { CoUninitialize() };
        }
    }
}

fn com() -> ComGuard {
    let hr = unsafe { CoInitializeEx(None, COINIT_APARTMENTTHREADED) };
    ComGuard(hr.is_ok())
}

fn default_device() -> Result<IMMDevice> {
    let enumerator: IMMDeviceEnumerator =
        unsafe { CoCreateInstance(&MMDeviceEnumerator, None, CLSCTX_ALL) }
            .map_err(|e| win32_err("CoCreateInstance(MMDeviceEnumerator)", &e))?;
    unsafe { enumerator.GetDefaultAudioEndpoint(eRender, eConsole) }
        .map_err(|_| WinError::NotFound("default audio render device".into()))
}

fn endpoint(device: &IMMDevice) -> Result<IAudioEndpointVolume> {
    unsafe { device.Activate::<IAudioEndpointVolume>(CLSCTX_ALL, None) }
        .map_err(|e| win32_err("IMMDevice::Activate(IAudioEndpointVolume)", &e))
}

fn device_id(device: &IMMDevice) -> String {
    match unsafe { device.GetId() } {
        Ok(pwstr) => {
            let s = unsafe { pwstr.to_string() }.unwrap_or_default();
            unsafe { windows::Win32::System::Com::CoTaskMemFree(Some(pwstr.0 as *const _)) };
            s
        }
        Err(_) => String::new(),
    }
}

/// The name the user sees in the tray. A device list of bare endpoint ids is
/// unusable: nobody recognises `{0.0.0.00000000}.{3c2f...}` well enough to pick
/// a speaker, and an agent has nothing to match a user's words against.
fn friendly_name(device: &IMMDevice) -> String {
    let store: IPropertyStore = match unsafe { device.OpenPropertyStore(STGM_READ) } {
        Ok(store) => store,
        Err(_) => return String::new(),
    };
    match unsafe { store.GetValue(&PKEY_Device_FriendlyName) } {
        Ok(value) => value.to_string(),
        Err(_) => String::new(),
    }
}

fn level_percent(volume: &IAudioEndpointVolume) -> Result<u8> {
    let scalar = unsafe { volume.GetMasterVolumeLevelScalar() }
        .map_err(|e| win32_err("GetMasterVolumeLevelScalar", &e))?;
    Ok((scalar * 100.0).round().clamp(0.0, 100.0) as u8)
}

fn muted(volume: &IAudioEndpointVolume) -> Result<bool> {
    unsafe { volume.GetMute() }
        .map(|b| b.as_bool())
        .map_err(|e| win32_err("GetMute", &e))
}

pub fn get() -> Result<Value> {
    let _com = com();
    let device = default_device()?;
    let volume = endpoint(&device)?;

    Ok(json!({
        "level": level_percent(&volume)?,
        "muted": muted(&volume)?,
        "device_id": device_id(&device),
    }))
}

pub fn set(level: u8) -> Result<Value> {
    if level > 100 {
        return Err(WinError::InvalidInput(
            "level must be between 0 and 100".into(),
        ));
    }
    let _com = com();
    let device = default_device()?;
    let volume = endpoint(&device)?;

    let previous = level_percent(&volume)?;
    unsafe { volume.SetMasterVolumeLevelScalar(level as f32 / 100.0, std::ptr::null()) }
        .map_err(|e| win32_err("SetMasterVolumeLevelScalar", &e))?;

    Ok(json!({
        "level": level,
        "previous": previous,
    }))
}

pub fn mute(state: Option<bool>) -> Result<Value> {
    let _com = com();
    let device = default_device()?;
    let volume = endpoint(&device)?;

    let target = match state {
        Some(v) => v,
        None => !muted(&volume)?,
    };
    unsafe { volume.SetMute(target, std::ptr::null()) }.map_err(|e| win32_err("SetMute", &e))?;

    Ok(json!({
        "muted": target,
        "level": level_percent(&volume)?,
    }))
}

pub fn devices() -> Result<Value> {
    let _com = com();
    let enumerator: IMMDeviceEnumerator =
        unsafe { CoCreateInstance(&MMDeviceEnumerator, None, CLSCTX_ALL) }
            .map_err(|e| win32_err("CoCreateInstance(MMDeviceEnumerator)", &e))?;

    let collection = unsafe { enumerator.EnumAudioEndpoints(eRender, DEVICE_STATE_ACTIVE) }
        .map_err(|e| win32_err("EnumAudioEndpoints", &e))?;

    let count = unsafe { collection.GetCount() }.unwrap_or(0);
    let default_id = default_device().map(|d| device_id(&d)).unwrap_or_default();

    let mut items = Vec::new();
    for index in 0..count {
        if let Ok(device) = unsafe { collection.Item(index) } {
            let id = device_id(&device);
            items.push(json!({
                "index": index,
                "name": friendly_name(&device),
                "id": id,
                "default": !default_id.is_empty() && id == default_id,
            }));
        }
    }

    Ok(json!({ "count": count, "devices": items }))
}

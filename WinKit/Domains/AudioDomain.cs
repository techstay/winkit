using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using WinKit.Core;

namespace WinKit.Domains;

/// <summary>
/// Master output volume and active render devices via Core Audio COM (MMDeviceEnumerator + IAudioEndpointVolume).
/// </summary>
internal static class AudioDomain
{
    private static readonly Guid CLSID_MMDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    private static readonly Guid IID_IMMDeviceEnumerator = new("A95664D2-9614-4F35-A746-DE8DB63617E6");
    private static readonly Guid IID_IAudioEndpointVolume = new("5CDF2C82-841E-4546-9722-0CF74078229A");
    private static readonly PropertyKey PKEY_Device_FriendlyName = new(new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 14);

    private const int eRender = 0;
    private const int eConsole = 0;
    private const uint DEVICE_STATE_ACTIVE = 0x0000_0001;
    private const uint STGM_READ = 0x0000_0000;

    [ComImport]
    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig]
        int EnumAudioEndpoints(int dataFlow, uint dwStateMask, out IMMDeviceCollection? ppDevices);

        [PreserveSig]
        int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice? ppEndpoint);

        [PreserveSig]
        int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string pwstrId, out IMMDevice? ppDevice);

        [PreserveSig]
        int RegisterEndpointNotificationCallback(nint pClient);

        [PreserveSig]
        int UnregisterEndpointNotificationCallback(nint pClient);
    }

    [ComImport]
    [Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection
    {
        [PreserveSig]
        int GetCount(out uint pcDevices);

        [PreserveSig]
        int Item(uint nDevice, out IMMDevice? ppDevice);
    }

    [ComImport]
    [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig]
        int Activate(in Guid iid, uint dwClsCtx, nint pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object? ppInterface);

        [PreserveSig]
        int OpenPropertyStore(uint stgmAccess, out IPropertyStore? ppProperties);

        [PreserveSig]
        int GetId(out nint ppstrId);

        [PreserveSig]
        int GetState(out uint pdwState);
    }

    [ComImport]
    [Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig]
        int GetCount(out uint cProps);

        [PreserveSig]
        int GetAt(uint iProp, out PropertyKey pkey);

        [PreserveSig]
        int GetValue(in PropertyKey key, out PropVariant pv);

        [PreserveSig]
        int SetValue(in PropertyKey key, in PropVariant propvar);

        [PreserveSig]
        int Commit();
    }

    [ComImport]
    [Guid("5CDF2C82-841E-4546-9722-0CF74078229A")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(nint pNotify);
        [PreserveSig] int UnregisterControlChangeNotify(nint pNotify);
        [PreserveSig] int GetChannelCount(out uint pnChannelCount);
        [PreserveSig] int SetMasterVolumeLevel(float fLevelDB, nint pguidEventContext);
        [PreserveSig] int SetMasterVolumeLevelScalar(float fLevel, nint pguidEventContext);
        [PreserveSig] int GetMasterVolumeLevel(out float pfLevelDB);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float pfLevel);
        [PreserveSig] int SetChannelVolumeLevel(uint nChannel, float fLevelDB, nint pguidEventContext);
        [PreserveSig] int SetChannelVolumeLevelScalar(uint nChannel, float fLevel, nint pguidEventContext);
        [PreserveSig] int GetChannelVolumeLevel(uint nChannel, out float pfLevelDB);
        [PreserveSig] int GetChannelVolumeLevelScalar(uint nChannel, out float pfLevel);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, nint pguidEventContext);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool pbMute);
        [PreserveSig] int GetVolumeStepInfo(out uint pnStep, out uint pnStepCount);
        [PreserveSig] int VolumeStepUp(nint pguidEventContext);
        [PreserveSig] int VolumeStepDown(nint pguidEventContext);
        [PreserveSig] int QueryHardwareSupport(out uint pdwHardwareSupportMask);
        [PreserveSig] int GetVolumeRange(out float pflVolumeMindB, out float pflVolumeMaxdB, out float pflVolumeIncrementdB);
    }

    private static IMMDeviceEnumerator CreateEnumerator()
    {
        int hr = ComHelper.CoCreateInstance(
            in CLSID_MMDeviceEnumerator,
            0,
            ComHelper.CLSCTX_ALL,
            in IID_IMMDeviceEnumerator,
            out object? obj);
        if (hr < 0 || obj is not IMMDeviceEnumerator enumerator)
        {
            throw new WinException(WinUtil.Win32FromHResult("CoCreateInstance(MMDeviceEnumerator)", hr));
        }
        return enumerator;
    }

    private static IMMDevice DefaultDevice(IMMDeviceEnumerator enumerator)
    {
        int hr = enumerator.GetDefaultAudioEndpoint(eRender, eConsole, out IMMDevice? device);
        if (hr < 0 || device is null)
        {
            throw WinException.NotFound("default audio render device");
        }
        return device;
    }

    private static IAudioEndpointVolume ActivateVolume(IMMDevice device)
    {
        int hr = device.Activate(in IID_IAudioEndpointVolume, ComHelper.CLSCTX_ALL, 0, out object? obj);
        if (hr < 0 || obj is not IAudioEndpointVolume volume)
        {
            throw new WinException(WinUtil.Win32FromHResult("IMMDevice::Activate(IAudioEndpointVolume)", hr));
        }
        return volume;
    }

    private static string DeviceId(IMMDevice device)
    {
        int hr = device.GetId(out nint ptr);
        if (hr < 0 || ptr == 0)
        {
            return string.Empty;
        }
        try
        {
            return Marshal.PtrToStringUni(ptr) ?? string.Empty;
        }
        finally
        {
            Marshal.FreeCoTaskMem(ptr);
        }
    }

    private static string FriendlyName(IMMDevice device)
    {
        int hr = device.OpenPropertyStore(STGM_READ, out IPropertyStore? store);
        if (hr < 0 || store is null)
        {
            return string.Empty;
        }
        try
        {
            int ghr = store.GetValue(in PKEY_Device_FriendlyName, out PropVariant pv);
            if (ghr < 0)
            {
                return string.Empty;
            }
            try
            {
                return pv.AsString() ?? string.Empty;
            }
            finally
            {
                _ = ComHelper.PropVariantClear(ref pv);
            }
        }
        finally
        {
            ComHelper.SafeRelease(store);
        }
    }

    private static byte LevelPercent(IAudioEndpointVolume volume)
    {
        int hr = volume.GetMasterVolumeLevelScalar(out float scalar);
        if (hr < 0)
        {
            throw new WinException(WinUtil.Win32FromHResult("GetMasterVolumeLevelScalar", hr));
        }
        double pct = Math.Clamp(Math.Round(scalar * 100.0, MidpointRounding.AwayFromZero), 0.0, 100.0);
        return (byte)pct;
    }

    private static bool IsMuted(IAudioEndpointVolume volume)
    {
        int hr = volume.GetMute(out bool muted);
        if (hr < 0)
        {
            throw new WinException(WinUtil.Win32FromHResult("GetMute", hr));
        }
        return muted;
    }

    public static JsonNode Get() => ComHelper.RunOnSta<JsonNode>(() =>
    {
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? device = null;
        IAudioEndpointVolume? volume = null;
        try
        {
            enumerator = CreateEnumerator();
            device = DefaultDevice(enumerator);
            volume = ActivateVolume(device);

            return new JsonObject
            {
                ["level"] = LevelPercent(volume),
                ["muted"] = IsMuted(volume),
                ["device_id"] = DeviceId(device),
            };
        }
        finally
        {
            ComHelper.SafeRelease(volume);
            ComHelper.SafeRelease(device);
            ComHelper.SafeRelease(enumerator);
        }
    });

    public static JsonNode Set(byte level)
    {
        if (level > 100)
        {
            throw WinException.InvalidInput("level must be between 0 and 100");
        }

        return ComHelper.RunOnSta<JsonNode>(() =>
        {
            IMMDeviceEnumerator? enumerator = null;
            IMMDevice? device = null;
            IAudioEndpointVolume? volume = null;
            try
            {
                enumerator = CreateEnumerator();
                device = DefaultDevice(enumerator);
                volume = ActivateVolume(device);

                byte previous = LevelPercent(volume);
                int hr = volume.SetMasterVolumeLevelScalar(level / 100.0f, 0);
                if (hr < 0)
                {
                    throw new WinException(WinUtil.Win32FromHResult("SetMasterVolumeLevelScalar", hr));
                }

                return new JsonObject
                {
                    ["level"] = level,
                    ["previous"] = previous,
                };
            }
            finally
            {
                ComHelper.SafeRelease(volume);
                ComHelper.SafeRelease(device);
                ComHelper.SafeRelease(enumerator);
            }
        });
    }

    public static JsonNode Mute(bool? state) => ComHelper.RunOnSta<JsonNode>(() =>
    {
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? device = null;
        IAudioEndpointVolume? volume = null;
        try
        {
            enumerator = CreateEnumerator();
            device = DefaultDevice(enumerator);
            volume = ActivateVolume(device);

            bool target = state ?? !IsMuted(volume);
            int hr = volume.SetMute(target, 0);
            if (hr < 0)
            {
                throw new WinException(WinUtil.Win32FromHResult("SetMute", hr));
            }

            return new JsonObject
            {
                ["muted"] = target,
                ["level"] = LevelPercent(volume),
            };
        }
        finally
        {
            ComHelper.SafeRelease(volume);
            ComHelper.SafeRelease(device);
            ComHelper.SafeRelease(enumerator);
        }
    });

    public static JsonNode Devices() => ComHelper.RunOnSta<JsonNode>(() =>
    {
        IMMDeviceEnumerator? enumerator = null;
        IMMDeviceCollection? collection = null;
        try
        {
            enumerator = CreateEnumerator();
            int hr = enumerator.EnumAudioEndpoints(eRender, DEVICE_STATE_ACTIVE, out collection);
            if (hr < 0 || collection is null)
            {
                throw new WinException(WinUtil.Win32FromHResult("EnumAudioEndpoints", hr));
            }

            uint count = collection.GetCount(out uint c) >= 0 ? c : 0;
            string defaultId = string.Empty;
            try
            {
                IMMDevice defDev = DefaultDevice(enumerator);
                try
                {
                    defaultId = DeviceId(defDev);
                }
                finally
                {
                    ComHelper.SafeRelease(defDev);
                }
            }
            catch
            {
                // No default device available.
            }

            var items = new JsonArray();
            for (uint index = 0; index < count; index++)
            {
                if (collection.Item(index, out IMMDevice? dev) >= 0 && dev is not null)
                {
                    try
                    {
                        string id = DeviceId(dev);
                        items.Add(new JsonObject
                        {
                            ["index"] = index,
                            ["name"] = FriendlyName(dev),
                            ["id"] = id,
                            ["default"] = defaultId.Length > 0 && id == defaultId,
                        });
                    }
                    finally
                    {
                        ComHelper.SafeRelease(dev);
                    }
                }
            }

            return new JsonObject
            {
                ["count"] = items.Count,
                ["devices"] = items,
            };
        }
        finally
        {
            ComHelper.SafeRelease(collection);
            ComHelper.SafeRelease(enumerator);
        }
    });
}

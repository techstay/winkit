using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;

namespace WinKit.Core;

internal static class ComHelper
{
    public const uint CLSCTX_ALL = 0x17;
    private const uint COINIT_APARTMENTTHREADED = 0x2;
    private const int S_OK = 0;
    private const int S_FALSE = 1;

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int CoInitializeEx(nint pvReserved, uint dwCoInit);

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern void CoUninitialize();

    [DllImport("ole32.dll", ExactSpelling = true)]
    public static extern int CoCreateInstance(
        in Guid rclsid,
        nint pUnkOuter,
        uint dwClsContext,
        in Guid riid,
        [MarshalAs(UnmanagedType.IUnknown)] out object? ppv);

    [DllImport("ole32.dll", ExactSpelling = true)]
    public static extern int PropVariantClear(ref PropVariant pvar);

    /// <summary>
    /// Runs <paramref name="action"/> on an STA thread with COM initialized and balanced.
    /// If the caller is already on an STA thread, runs inline; otherwise dispatches to a
    /// dedicated STA worker thread so clipboard and shell COM calls work reliably from tests.
    /// </summary>
    public static T RunOnSta<T>(Func<T> action)
    {
        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
        {
            return RunWithComInit(action);
        }

        T result = default!;
        ExceptionDispatchInfo? captured = null;
        var thread = new Thread(() =>
        {
            try
            {
                result = RunWithComInit(action);
            }
            catch (Exception ex)
            {
                captured = ExceptionDispatchInfo.Capture(ex);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        thread.Join();

        captured?.Throw();
        return result;
    }

    private static T RunWithComInit<T>(Func<T> action)
    {
        int hr = CoInitializeEx(0, COINIT_APARTMENTTHREADED);
        bool initialized = hr is S_OK or S_FALSE;
        if (hr < 0 && hr != unchecked((int)0x80010106)) // RPC_E_CHANGED_MODE
        {
            throw new WinException(WinUtil.Win32FromHResult("CoInitializeEx", hr));
        }

        try
        {
            return action();
        }
        finally
        {
            if (initialized)
            {
                CoUninitialize();
            }
        }
    }

    public static void SafeRelease(object? comObject)
    {
        if (comObject is not null && Marshal.IsComObject(comObject))
        {
            Marshal.FinalReleaseComObject(comObject);
        }
    }
}

[StructLayout(LayoutKind.Sequential)]
internal struct PropertyKey
{
    public Guid FormatId;
    public uint PropertyId;

    public PropertyKey(Guid formatId, uint propertyId)
    {
        FormatId = formatId;
        PropertyId = propertyId;
    }
}

[StructLayout(LayoutKind.Sequential)]
internal struct PropVariant
{
    public ushort Vt;
    public ushort Reserved1;
    public ushort Reserved2;
    public ushort Reserved3;
    public nint Data1;
    public nint Data2;

    public const ushort VT_LPWSTR = 31;
    public const ushort VT_BSTR = 8;

    public string? AsString()
    {
        if (Vt == VT_LPWSTR && Data1 != 0)
        {
            return Marshal.PtrToStringUni(Data1);
        }
        if (Vt == VT_BSTR && Data1 != 0)
        {
            return Marshal.PtrToStringBSTR(Data1);
        }
        return null;
    }
}

/// <summary>
/// Minimal Win32 VARIANT layout matching VT_I4 for IShellWindows::FindWindowSW.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct ComVariant
{
    public ushort Vt;
    public ushort Reserved1;
    public ushort Reserved2;
    public ushort Reserved3;
    public nint Data1;
    public nint Data2;

    public const ushort VT_I4 = 3;

    public static ComVariant FromInt32(int value) => new()
    {
        Vt = VT_I4,
        Data1 = value,
    };
}

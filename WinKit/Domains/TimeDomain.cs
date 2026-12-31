using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using WinKit.Core;

namespace WinKit.Domains;

internal static class TimeDomain
{
    private const uint TIME_ZONE_ID_STANDARD = 1;
    private const uint TIME_ZONE_ID_DAYLIGHT = 2;

    [StructLayout(LayoutKind.Sequential)]
    internal struct SystemTime
    {
        public ushort Year;
        public ushort Month;
        public ushort DayOfWeek;
        public ushort Day;
        public ushort Hour;
        public ushort Minute;
        public ushort Second;
        public ushort Milliseconds;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal unsafe struct TimeZoneInformation
    {
        public int Bias;
        public fixed char StandardName[32];
        public SystemTime StandardDate;
        public int StandardBias;
        public fixed char DaylightName[32];
        public SystemTime DaylightDate;
        public int DaylightBias;
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern void GetLocalTime(out SystemTime lpSystemTime);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern void GetSystemTime(out SystemTime lpSystemTime);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    internal static extern uint GetTimeZoneInformation(out TimeZoneInformation lpTimeZoneInformation);

    private static string FormatSystemTime(in SystemTime st)
        => string.Create(
            CultureInfo.InvariantCulture,
            $"{st.Year:D4}-{st.Month:D2}-{st.Day:D2}T{st.Hour:D2}:{st.Minute:D2}:{st.Second:D2}.{st.Milliseconds:D3}");

    private static unsafe (int EffectiveBias, string Name, bool DaylightActive) ActiveZone(
        uint state,
        ref TimeZoneInformation tz)
    {
        string stdName;
        string dstName;
        fixed (TimeZoneInformation* pTz = &tz)
        {
            stdName = WinUtil.FromWide(new ReadOnlySpan<char>(pTz->StandardName, 32));
            dstName = WinUtil.FromWide(new ReadOnlySpan<char>(pTz->DaylightName, 32));
        }

        return state switch
        {
            TIME_ZONE_ID_DAYLIGHT => (tz.Bias + tz.DaylightBias, dstName, true),
            TIME_ZONE_ID_STANDARD => (tz.Bias + tz.StandardBias, stdName, false),
            _ => (tz.Bias, stdName, false),
        };
    }

    internal static string OffsetString(int biasMinutes)
    {
        // Win32 stores UTC = local + bias, so the display offset is the negation.
        int offset = -biasMinutes;
        char sign = offset < 0 ? '-' : '+';
        int abs = Math.Abs(offset);
        return string.Create(CultureInfo.InvariantCulture, $"{sign}{abs / 60:D2}:{abs % 60:D2}");
    }

    public static JsonNode Get()
    {
        GetLocalTime(out SystemTime local);
        GetSystemTime(out SystemTime utc);
        uint state = GetTimeZoneInformation(out TimeZoneInformation tz);
        var (effectiveBias, name, _) = ActiveZone(state, ref tz);

        return new JsonObject
        {
            ["local"] = FormatSystemTime(in local),
            ["utc"] = FormatSystemTime(in utc),
            ["epoch_seconds"] = WinUtil.UnixNow(),
            ["utc_offset"] = OffsetString(effectiveBias),
            ["timezone"] = name,
        };
    }

    public static unsafe JsonNode Tz()
    {
        uint state = GetTimeZoneInformation(out TimeZoneInformation tz);
        var (effectiveBias, _, daylightActive) = ActiveZone(state, ref tz);

        string standard = WinUtil.FromWide(new ReadOnlySpan<char>(tz.StandardName, 32));
        string daylight = WinUtil.FromWide(new ReadOnlySpan<char>(tz.DaylightName, 32));

        return new JsonObject
        {
            ["standard_name"] = standard,
            ["daylight_name"] = daylight,
            ["bias_minutes"] = tz.Bias,
            ["utc_offset"] = OffsetString(effectiveBias),
            ["daylight_active"] = daylightActive,
            ["uses_daylight_saving"] = daylight.Length > 0 && tz.DaylightBias != 0,
            ["standard_bias_minutes"] = tz.StandardBias,
            ["daylight_bias_minutes"] = tz.DaylightBias,
        };
    }
}

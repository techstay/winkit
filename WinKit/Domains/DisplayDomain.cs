using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using WinKit.Core;

namespace WinKit.Domains;

internal static class DisplayDomain
{
    private const uint WM_SYSCOMMAND = 0x0112;
    private const nuint SC_MONITORPOWER = 0xF170;
    private const nint MONITOR_OFF = 2;
    private const nint MONITOR_ON = -1;
    private const uint SMTO_ABORTIFHUNG = 0x0002;
    private static readonly nint HWND_BROADCAST = new(0xFFFF);

    private const uint SRCCOPY = 0x00CC_0020;
    private const uint BI_RGB = 0;
    private const uint DIB_RGB_COLORS = 0;
    private const long MaxCaptureBytes = 256L * 1024 * 1024;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 1)]
    private unsafe struct PhysicalMonitor
    {
        public nint hPhysicalMonitor;
        public fixed char szPhysicalMonitorDescription[128];
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        public BitmapInfoHeader bmiHeader;
        public uint bmiColors;
    }

    private delegate bool MonitorEnumProc(nint hMonitor, nint hdcMonitor, nint lprcMonitor, nint dwData);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayMonitors(nint hdc, nint lprcClip, MonitorEnumProc lpfnEnum, nint dwData);

    [DllImport("dxva2.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(nint hMonitor, out uint pdwNumberOfPhysicalMonitors);

    [DllImport("dxva2.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetPhysicalMonitorsFromHMONITOR(
        nint hMonitor,
        uint dwPhysicalMonitorArraySize,
        [Out] PhysicalMonitor[] pPhysicalMonitorArray);

    [DllImport("dxva2.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyPhysicalMonitor(nint hMonitor);

    [DllImport("dxva2.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorBrightness(
        nint hMonitor,
        out uint pdwMinimumBrightness,
        out uint pdwCurrentBrightness,
        out uint pdwMaximumBrightness);

    [DllImport("dxva2.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetMonitorBrightness(nint hMonitor, uint dwNewBrightness);

    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern nint SendMessageTimeoutW(
        nint hWnd,
        uint msg,
        nuint wParam,
        nint lParam,
        uint fuFlags,
        uint uTimeout,
        out nuint lpdwResult);

    [DllImport("gdi32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateDCW(string? pwszDriver, string? pwszDevice, string? pszPort, nint pdm);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern nint GetWindowDC(nint hWnd);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int ReleaseDC(nint hWnd, nint hDC);

    [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern nint CreateCompatibleDC(nint hdc);

    [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern nint CreateCompatibleBitmap(nint hdc, int cx, int cy);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    private static extern nint SelectObject(nint hdc, nint h);

    [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BitBlt(nint hdc, int x, int y, int cx, int cy, nint hdcSrc, int x1, int y1, uint rop);

    [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern unsafe int GetDIBits(
        nint hdc,
        nint hbm,
        uint start,
        uint cLines,
        void* lpvBits,
        ref BitmapInfo lpbmi,
        uint usage);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteDC(nint hdc);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(nint ho);

    private static List<nint> Monitors()
    {
        var list = new List<nint>();
        MonitorEnumProc cb = (mon, _, _, _) =>
        {
            list.Add(mon);
            return true;
        };
        _ = EnumDisplayMonitors(0, 0, cb, 0);
        GC.KeepAlive(cb);
        return list;
    }

    private static PhysicalMonitor[] PhysicalMonitors(nint hmonitor)
    {
        if (!GetNumberOfPhysicalMonitorsFromHMONITOR(hmonitor, out uint count) || count == 0)
        {
            return [];
        }
        var buffer = new PhysicalMonitor[count];
        if (!GetPhysicalMonitorsFromHMONITOR(hmonitor, count, buffer))
        {
            return [];
        }
        return buffer;
    }

    public static JsonNode Off()
    {
        BroadcastPower(MONITOR_OFF);
        return new JsonObject { ["monitors"] = "off" };
    }

    public static JsonNode On()
    {
        BroadcastPower(MONITOR_ON);
        return new JsonObject { ["monitors"] = "on" };
    }

    private static void BroadcastPower(nint state)
    {
        _ = SendMessageTimeoutW(HWND_BROADCAST, WM_SYSCOMMAND, SC_MONITORPOWER, state, SMTO_ABORTIFHUNG, 1000, out _);
    }

    private static unsafe void EachPanel(Func<int, int, string, nint, bool> visit)
    {
        int flat = 0;
        List<nint> mons = Monitors();
        for (int hmonitor = 0; hmonitor < mons.Count; hmonitor++)
        {
            PhysicalMonitor[] phys = PhysicalMonitors(mons[hmonitor]);
            for (int i = 0; i < phys.Length; i++)
            {
                nint handle = phys[i].hPhysicalMonitor;
                string description;
                fixed (PhysicalMonitor* pMon = &phys[i])
                {
                    description = WinUtil.FromWide(new ReadOnlySpan<char>(pMon->szPhysicalMonitorDescription, 128));
                }

                bool keepGoing;
                try
                {
                    keepGoing = visit(flat, hmonitor, description, handle);
                }
                finally
                {
                    _ = DestroyPhysicalMonitor(handle);
                }
                flat++;
                if (!keepGoing)
                {
                    // Destroy remaining handles from this HMONITOR before returning.
                    for (int rem = i + 1; rem < phys.Length; rem++)
                    {
                        _ = DestroyPhysicalMonitor(phys[rem].hPhysicalMonitor);
                    }
                    return;
                }
            }
        }
    }

    private static (uint Min, uint Current, uint Max)? ProbeBrightness(nint handle)
    {
        return GetMonitorBrightness(handle, out uint min, out uint cur, out uint max)
            ? (min, cur, max)
            : null;
    }

    internal static uint AsPercent(uint min, uint current, uint max)
    {
        if (max <= min)
        {
            return 0;
        }
        uint diff = current >= min ? current - min : 0;
        return (uint)Math.Round((double)diff / (max - min) * 100.0, MidpointRounding.AwayFromZero);
    }

    public static JsonNode List()
    {
        var items = new JsonArray();
        int hmonitors = 0;

        EachPanel((index, hmonitor, description, handle) =>
        {
            hmonitors = Math.Max(hmonitors, hmonitor + 1);
            var reading = ProbeBrightness(handle);
            items.Add(new JsonObject
            {
                ["index"] = index,
                ["hmonitor"] = hmonitor,
                ["description"] = description,
                ["brightness_controllable"] = reading.HasValue,
                ["brightness"] = reading is { } r ? JsonValue.Create(AsPercent(r.Min, r.Current, r.Max)) : null,
                ["brightness_range"] = reading is { } r2
                    ? new JsonObject { ["min"] = r2.Min, ["max"] = r2.Max }
                    : null,
            });
            return true;
        });

        return new JsonObject
        {
            ["count"] = items.Count,
            ["hmonitors"] = hmonitors,
            ["monitors"] = items,
        };
    }

    public static JsonNode Brightness(byte? level, int? only)
    {
        if (level is > 100)
        {
            throw WinException.InvalidInput("brightness must be between 0 and 100");
        }

        JsonNode? result = null;
        WinException? failure = null;

        EachPanel((index, _, _, handle) =>
        {
            if (only.HasValue && only.Value != index)
            {
                return true;
            }
            var reading = ProbeBrightness(handle);
            if (reading is null)
            {
                return true;
            }

            var (min, current, max) = reading.Value;
            if (!level.HasValue)
            {
                result = new JsonObject
                {
                    ["index"] = index,
                    ["brightness"] = AsPercent(min, current, max),
                    ["raw"] = current,
                    ["range"] = new JsonObject { ["min"] = min, ["max"] = max },
                };
            }
            else
            {
                uint scaled = min + (uint)Math.Round((max - min) * (double)level.Value / 100.0, MidpointRounding.AwayFromZero);
                if (!SetMonitorBrightness(handle, scaled))
                {
                    failure = new WinException(WinUtil.Win32LastError("SetMonitorBrightness"));
                }
                else
                {
                    result = new JsonObject
                    {
                        ["index"] = index,
                        ["brightness"] = level.Value,
                        ["raw"] = scaled,
                        ["previous_raw"] = current,
                        ["range"] = new JsonObject { ["min"] = min, ["max"] = max },
                    };
                }
            }
            return false;
        });

        if (failure is not null)
        {
            throw failure;
        }
        if (result is not null)
        {
            return result;
        }

        throw WinException.Unsupported(only.HasValue
            ? $"monitor {only.Value} does not expose DDC/CI brightness control"
            : "no attached monitor exposes DDC/CI brightness control");
    }

    internal static (int X, int Y, int Width, int Height) ParseRegion(string raw)
    {
        string[] parts = raw.Split(',');
        if (parts.Length != 4)
        {
            throw WinException.InvalidInput($"`{raw}` needs exactly four numbers: X,Y,WIDTH,HEIGHT");
        }
        int[] nums = new int[4];
        for (int i = 0; i < 4; i++)
        {
            if (!int.TryParse(parts[i].Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out nums[i]))
            {
                throw WinException.InvalidInput($"`{raw}` is not X,Y,WIDTH,HEIGHT");
            }
        }
        if (nums[2] <= 0 || nums[3] <= 0)
        {
            throw WinException.InvalidInput("region width and height must be positive");
        }
        return (nums[0], nums[1], nums[2], nums[3]);
    }

    internal static int CheckedPixelBytes(int width, int height)
    {
        if (width <= 0 || height <= 0)
        {
            throw WinException.InvalidInput("nothing to capture: the requested area is empty");
        }
        long bytes;
        try
        {
            bytes = checked((long)width * height * 4L);
        }
        catch (OverflowException)
        {
            throw WinException.InvalidInput("requested capture area overflows size");
        }
        if (bytes > MaxCaptureBytes)
        {
            throw WinException.InvalidInput(
                $"requested capture area ({width}x{height}) exceeds the {MaxCaptureBytes / (1024 * 1024)} MiB limit");
        }
        return (int)bytes;
    }

    internal static bool IsBlank(ReadOnlySpan<byte> rgba)
    {
        for (int i = 0; i + 3 < rgba.Length; i += 4)
        {
            if (rgba[i] != 0 || rgba[i + 1] != 0 || rgba[i + 2] != 0)
            {
                return false;
            }
        }
        return true;
    }

    private static unsafe (uint Width, uint Height, byte[] Pixels) Grab(nint sourceDc, int x, int y, int width, int height)
    {
        int pixelBytes = CheckedPixelBytes(width, height);

        nint mem = CreateCompatibleDC(sourceDc);
        if (mem == 0)
        {
            throw new WinException(WinUtil.Win32LastError("CreateCompatibleDC"));
        }

        nint bitmap = 0;
        nint previous = 0;
        try
        {
            bitmap = CreateCompatibleBitmap(sourceDc, width, height);
            if (bitmap == 0)
            {
                throw new WinException(WinUtil.Win32LastError("CreateCompatibleBitmap"));
            }

            previous = SelectObject(mem, bitmap);
            if (!BitBlt(mem, 0, 0, width, height, sourceDc, x, y, SRCCOPY))
            {
                throw new WinException(WinUtil.Win32LastError("BitBlt"));
            }

            var info = new BitmapInfo
            {
                bmiHeader = new BitmapInfoHeader
                {
                    biSize = (uint)Marshal.SizeOf<BitmapInfoHeader>(),
                    biWidth = width,
                    biHeight = -height, // Top-down DIB matches PNG row order.
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = BI_RGB,
                },
            };

            byte[] pixels = new byte[pixelBytes];
            int lines;
            fixed (byte* pPixels = pixels)
            {
                lines = GetDIBits(mem, bitmap, 0, (uint)height, pPixels, ref info, DIB_RGB_COLORS);
            }
            if (lines == 0)
            {
                throw new WinException(WinUtil.Win32LastError("GetDIBits"));
            }

            // GDI produces BGRA; convert to RGBA with opaque alpha for PNG.
            for (int i = 0; i + 3 < pixels.Length; i += 4)
            {
                (pixels[i], pixels[i + 2]) = (pixels[i + 2], pixels[i]);
                pixels[i + 3] = 255;
            }

            return ((uint)width, (uint)height, pixels);
        }
        finally
        {
            if (previous != 0)
            {
                _ = SelectObject(mem, previous);
            }
            if (bitmap != 0)
            {
                _ = DeleteObject(bitmap);
            }
            _ = DeleteDC(mem);
        }
    }

    private static string DefaultShotPath()
    {
        string name = $"shot-{WinUtil.UnixNow()}-{Environment.ProcessId}.png";
        return Path.Combine(Path.GetTempPath(), "winkit", name);
    }

    internal static string ResolveScreenshotTarget(string? path)
    {
        string target = path ?? DefaultShotPath();
        try { _ = Path.GetFullPath(target); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw WinException.InvalidInput("invalid screenshot output path");
        }
        if (Directory.Exists(target)) throw WinException.InvalidInput("screenshot output is a directory");
        return target;
    }

    private sealed record CapturePlan(int Width, int Height, int X, int Y, string Source, JsonObject Origin, nint Window);

    private static CapturePlan PlanCapture(string? region, string? window)
    {
        if (region is not null && window is not null)
            throw WinException.InvalidInput("choose either --region or --window");
        if (window is not null)
        {
            LocatedWindow located = WinDomain.Locate(window);
            if (located.Cloaked)
                throw WinException.Unsupported($"\u0060{located.Title}\u0060 is cloaked by the compositor; switch to that desktop");
            if (!located.OnScreen)
                throw WinException.Unsupported($"\u0060{located.Title}\u0060 is off the virtual desktop");
            WinRect rect = located.Rect;
            int w = rect.Right - rect.Left, h = rect.Bottom - rect.Top;
            if (w < 16 || h < 16)
                throw WinException.Unsupported($"\u0060{located.Title}\u0060 reports a degenerate size of {w}x{h}");
            _ = CheckedPixelBytes(w, h);
            return new(w, h, 0, 0, $"window:{located.Title}",
                new JsonObject { ["left"] = rect.Left, ["top"] = rect.Top }, located.Hwnd);
        }

        var (vx, vy, vw, vh) = WinUtil.VirtualScreen();
        if (region is not null)
        {
            var (rx, ry, rw, rh) = ParseRegion(region);
            long x = (long)rx - vx, y = (long)ry - vy;
            if (x < 0 || y < 0 || x + rw > vw || y + rh > vh)
                throw WinException.InvalidInput("region must be inside the virtual desktop");
            _ = CheckedPixelBytes(rw, rh);
            return new(rw, rh, (int)x, (int)y, "region",
                new JsonObject { ["left"] = rx, ["top"] = ry }, 0);
        }

        _ = CheckedPixelBytes(vw, vh);
        return new(vw, vh, 0, 0, "desktop",
            new JsonObject { ["left"] = vx, ["top"] = vy }, 0);
    }

    public static JsonNode Screenshot(string? path, string? region, string? window, bool dryRun, bool overwriteAuthorized = false)
    {
        string target = ResolveScreenshotTarget(path);
        bool overwrites = File.Exists(target);
        CapturePlan plan = PlanCapture(region, window);
        if (dryRun)
        {
            // Geometry only. Do not obtain a device context, allocate a bitmap,
            // read any pixels, create directories, or write the output.
            return new JsonObject
            {
                ["path"] = target, ["width"] = plan.Width, ["height"] = plan.Height,
                ["source"] = plan.Source, ["origin"] = plan.Origin,
                ["blank"] = null, ["capture_performed"] = false,
                ["overwrites"] = overwrites, ["dry_run"] = true,
            };
        }
        if (overwrites && !overwriteAuthorized)
            throw WinException.InvalidInput("refusing to overwrite an existing screenshot without --yes");
        nint dc = plan.Window != 0 ? GetWindowDC(plan.Window) : CreateDCW("DISPLAY", null, null, 0);
        if (dc == 0)
            throw new WinException(WinUtil.Win32LastError(plan.Window != 0 ? "GetWindowDC" : "CreateDCW"));
        uint width, height;
        byte[] pixels;
        try { (width, height, pixels) = Grab(dc, plan.X, plan.Y, plan.Width, plan.Height); }
        finally
        {
            if (plan.Window != 0) _ = ReleaseDC(plan.Window, dc);
            else _ = DeleteDC(dc);
        }
        bool blank = IsBlank(pixels);
        string absolute = Path.GetFullPath(target);
        string parent = Path.GetDirectoryName(absolute)!;
        Directory.CreateDirectory(parent);
        // Save to a fresh file and honor the overwrite decision at commit time.
        string temporary = Path.Combine(parent, $".winkit-shot-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                PngEncoder.WriteRgbaPng(stream, width, height, pixels);
            File.Move(temporary, absolute, overwriteAuthorized);
        }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        ulong bytes = 0;
        try { bytes = (ulong)new FileInfo(absolute).Length; } catch { }
        return new JsonObject
        {
            ["path"] = target, ["width"] = width, ["height"] = height,
            ["bytes"] = bytes, ["bytes_human"] = WinUtil.BytesHuman(bytes),
            ["source"] = plan.Source, ["origin"] = plan.Origin, ["blank"] = blank,
            ["capture_performed"] = true,
        };
    }

}

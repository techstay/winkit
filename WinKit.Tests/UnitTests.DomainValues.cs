using System.Buffers.Binary;
using System.IO.Compression;
using System.Text.Json.Nodes;
using Microsoft.Win32;
using WinKit.App;
using WinKit.Cli;
using WinKit.Core;
using WinKit.Domains;
using WinKit.Output;

namespace WinKit.Tests;

internal static partial class UnitTests
{
    private static void RegParseValueAndSplitRoundTrip()
    {
        Assert.Equal(30u, ((RegValue.Dword)RegDomain.ParseValue("dword", "30")).Value);
        Assert.Equal(30u, ((RegValue.Dword)RegDomain.ParseValue("dword", "0x1E")).Value);
        Assert.Equal(30u, ((RegValue.Dword)RegDomain.ParseValue("dword", " 0X1e ")).Value);
        Assert.Equal("INVALID_INPUT", Assert.Throws<WinException>(() => RegDomain.ParseValue("dword", "4294967296")).Error.Code);
        Assert.Equal("INVALID_INPUT", Assert.Throws<WinException>(() => RegDomain.ParseValue("dword", "-1")).Error.Code);

        var bin = (RegValue.Binary)RegDomain.ParseValue("binary", "00 ff");
        Assert.Equal("00FF", bin.AsString());
        Assert.Equal("INVALID_INPUT", Assert.Throws<WinException>(() => RegDomain.ParseValue("binary", "ABC")).Error.Code);
        Assert.Equal("INVALID_INPUT", Assert.Throws<WinException>(() => RegDomain.ParseValue("binary", "ZZ")).Error.Code);
        Assert.Equal("INVALID_INPUT", Assert.Throws<WinException>(() => RegDomain.ParseValue("binary", "你好")).Error.Code);

        Assert.Equal(0x1_0000_0000UL, ((RegValue.Qword)RegDomain.ParseValue("qword", " 0x100000000 ")).Value);
        Assert.Equal("a;b;c", RegDomain.ParseValue("multi", "a; b ;c").AsString());
        Assert.Equal("INVALID_INPUT", Assert.Throws<WinException>(() => RegDomain.ParseValue("reg_whatever", "1")).Error.Code);

        var (hive, sub) = RegDomain.Split(@"HKLM\SOFTWARE\Microsoft");
        Assert.Equal(RegistryHive.LocalMachine, hive);
        Assert.Equal(@"SOFTWARE\Microsoft", sub);
        Assert.Equal("INVALID_INPUT", Assert.Throws<WinException>(() => RegDomain.Split(@"HKXX\Foo")).Error.Code);
    }

    private static void FsParseTimeAndIconLocation()
    {
        var z = FsDomain.ParseTime("2024-01-01T12:00:00Z");
        var plus8 = FsDomain.ParseTime("2024-01-01T20:00:00+08:00");
        var frac = FsDomain.ParseTime("2024-01-01T12:00:00.500Z");
        Assert.Equal(1_704_110_400UL, FsDomain.FileTimeToUnix(z));
        Assert.Equal(1_704_110_400UL, FsDomain.FileTimeToUnix(plus8));
        Assert.Equal(1_704_110_400UL, FsDomain.FileTimeToUnix(frac));

        foreach (string bad in new[] { "2024-01-01T12:00:abc", "2024-01-01T12:00:00.xyzZ", "2024-02-30T00:00:00Z", "99999999999999999999" })
        {
            Assert.Equal("INVALID_INPUT", Assert.Throws<WinException>(() => FsDomain.ParseTime(bad)).Error.Code);
        }

        Assert.Equal(0UL, FsDomain.FileTimeToUnix(new ProcDomain.FileTime()));
        Assert.Equal(("shell32.dll", 3), FsDomain.ParseIconLocation("shell32.dll,3"));
        Assert.Equal(("shell32.dll", 0), FsDomain.ParseIconLocation("shell32.dll"));
        Assert.Equal("INVALID_INPUT", Assert.Throws<WinException>(() => FsDomain.ParseIconLocation("shell32.dll,abc")).Error.Code);
    }

    private static void DisplayRegionPixelLimitBlankAndPercent()
    {
        Assert.Equal((100, 100, 400, 300), DisplayDomain.ParseRegion("100,100,400,300"));
        Assert.Equal((-1920, 0, 1920, 1080), DisplayDomain.ParseRegion("-1920,0,1920,1080"));
        Assert.Equal((1, 2, 3, 4), DisplayDomain.ParseRegion(" 1 , 2 , 3 , 4 "));
        foreach (string bad in new[] { "1,2,0,300", "1,2,300,0", "1,2,3", "a,b,c,d", "" })
        {
            Assert.Equal("INVALID_INPUT", Assert.Throws<WinException>(() => DisplayDomain.ParseRegion(bad)).Error.Code);
        }

        Assert.Equal("INVALID_INPUT", Assert.Throws<WinException>(() => DisplayDomain.CheckedPixelBytes(100_000, 100_000)).Error.Code);
        Assert.Equal(800, DisplayDomain.CheckedPixelBytes(10, 20));
        Assert.True(DisplayDomain.IsBlank([0, 0, 0, 255, 0, 0, 0, 255]));
        Assert.False(DisplayDomain.IsBlank([0, 0, 0, 255, 1, 0, 0, 255]));
        Assert.Equal(50u, DisplayDomain.AsPercent(0, 50, 100));
        Assert.Equal(0u, DisplayDomain.AsPercent(50, 50, 50));
        Assert.Equal(5u, DisplayDomain.AsPercent(10, 15, 110));
    }

    private static void PngEncoderProducesValidRgbaPng()
    {
        byte[] pixels =
        [
            255, 0, 0, 255,   0, 255, 0, 255,
            0, 0, 255, 255,   255, 255, 255, 255,
        ];
        using var ms = new MemoryStream();
        PngEncoder.WriteRgbaPng(ms, 2, 2, pixels);
        byte[] png = ms.ToArray();

        // Signature
        Assert.Equal((byte)0x89, png[0]);
        Assert.Equal((byte)'P', png[1]);
        Assert.Equal((byte)'N', png[2]);
        Assert.Equal((byte)'G', png[3]);

        // IHDR chunk length & dimensions
        Assert.Equal(13u, BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(8, 4)));
        Assert.Equal(2u, BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(16, 4)));
        Assert.Equal(2u, BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(20, 4)));
        Assert.Equal((byte)8, png[24]);
        Assert.Equal((byte)6, png[25]);

        // Verify IHDR CRC
        uint expectedCrc = PngEncoder.ComputeCrc32(png.AsSpan(12, 17));
        uint actualCrc = BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(29, 4));
        Assert.Equal(expectedCrc, actualCrc);

        // Verify IDAT decompresses back to 2 scanlines of 1 + 8 bytes
        uint idatLen = BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(33, 4));
        using var compMs = new MemoryStream(png, 41, (int)idatLen);
        using var zlib = new ZLibStream(compMs, CompressionMode.Decompress);
        using var rawOut = new MemoryStream();
        zlib.CopyTo(rawOut);
        byte[] raw = rawOut.ToArray();
        Assert.Equal(18, raw.Length);
        Assert.Equal((byte)0, raw[0]);
        Assert.Equal((byte)255, raw[1]);
    }

}

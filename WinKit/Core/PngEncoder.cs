using System.Buffers.Binary;
using System.IO.Compression;

namespace WinKit.Core;

/// <summary>
/// Pure-C# 8-bit RGBA PNG encoder built on BCL <see cref="ZLibStream"/>.
/// Avoids GDI+/System.Drawing/NuGet dependencies while producing standards-compliant PNGs.
/// </summary>
internal static class PngEncoder
{
    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private static readonly uint[] CrcTable = BuildCrcTable();

    public static void WriteRgbaPng(string path, uint width, uint height, ReadOnlySpan<byte> rgba)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
            WriteRgbaPng(fs, width, height, rgba);
        }
        catch (WinException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw WinException.Io($"png write: {ex.Message}");
        }
    }

    public static void WriteRgbaPng(Stream output, uint width, uint height, ReadOnlySpan<byte> rgba)
    {
        long expected = (long)width * height * 4L;
        if (width == 0 || height == 0 || rgba.Length != expected)
        {
            throw WinException.InvalidInput($"invalid RGBA buffer length {rgba.Length} for {width}x{height}");
        }

        output.Write(PngSignature);

        Span<byte> ihdr = stackalloc byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(ihdr[0..4], width);
        BinaryPrimitives.WriteUInt32BigEndian(ihdr[4..8], height);
        ihdr[8] = 8; // bit depth
        ihdr[9] = 6; // color type: Truecolour with alpha (RGBA)
        ihdr[10] = 0; // compression method: deflate
        ihdr[11] = 0; // filter method: adaptive
        ihdr[12] = 0; // interlace: none
        WriteChunk(output, "IHDR"u8, ihdr);

        byte[] compressed;
        using (var ms = new MemoryStream())
        {
            using (var zlib = new ZLibStream(ms, CompressionLevel.Fastest, leaveOpen: true))
            {
                int stride = checked((int)width * 4);
                byte[] scanline = new byte[stride + 1];
                scanline[0] = 0; // Filter type 0 (None)
                for (int y = 0; y < height; y++)
                {
                    rgba.Slice(y * stride, stride).CopyTo(scanline.AsSpan(1));
                    zlib.Write(scanline, 0, scanline.Length);
                }
            }
            compressed = ms.ToArray();
        }

        WriteChunk(output, "IDAT"u8, compressed);
        WriteChunk(output, "IEND"u8, ReadOnlySpan<byte>.Empty);
    }

    private static void WriteChunk(Stream output, ReadOnlySpan<byte> chunkType, ReadOnlySpan<byte> data)
    {
        Span<byte> lenBytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(lenBytes, (uint)data.Length);
        output.Write(lenBytes);
        output.Write(chunkType);
        if (!data.IsEmpty)
        {
            output.Write(data);
        }

        uint crc = 0xFFFF_FFFFu;
        crc = UpdateCrc(crc, chunkType);
        crc = UpdateCrc(crc, data);
        crc ^= 0xFFFF_FFFFu;

        Span<byte> crcBytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crcBytes, crc);
        output.Write(crcBytes);
    }

    internal static uint ComputeCrc32(ReadOnlySpan<byte> data)
        => UpdateCrc(0xFFFF_FFFFu, data) ^ 0xFFFF_FFFFu;

    private static uint UpdateCrc(uint crc, ReadOnlySpan<byte> data)
    {
        foreach (byte b in data)
        {
            crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        }
        return crc;
    }

    private static uint[] BuildCrcTable()
    {
        uint[] table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++)
            {
                c = (c & 1) != 0 ? 0xEDB8_8320u ^ (c >> 1) : c >> 1;
            }
            table[n] = c;
        }
        return table;
    }
}

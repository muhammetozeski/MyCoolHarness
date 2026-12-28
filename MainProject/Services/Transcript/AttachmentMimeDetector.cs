using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using System.Text;
using MyCoolHarness.MainProject.DataModels;

namespace MyCoolHarness.MainProject.Services.Transcript;

/// <summary>
/// Detects attachment MIME types and image dimensions from binary magic signatures and transcodes BMP images losslessly to PNG.
/// </summary>
public static class AttachmentMimeDetector
{
    const bool IsLogEnabled = true;
    const string DefaultFallbackMime = "application/octet-stream";
    const string PngMime = "image/png";
    const string JpegMime = "image/jpeg";
    const string WebpMime = "image/webp";
    const string GifMime = "image/gif";
    const string PdfMime = "application/pdf";
    const string BmpMime = "image/bmp";
    const int MaxTranscodeDimension = 16_384;
    const int TextProbeByteLimit = 4096;
    const uint Crc32Polynomial = 0xEDB88320u;

    static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    static readonly byte[] PdfSignature = [0x25, 0x50, 0x44, 0x46, 0x2D];
    static readonly uint[] Crc32Table = BuildCrc32Table();

    /// <summary>
    /// Inspects <paramref name="rawBytes"/> magic headers to resolve the canonical MIME type and dimensions,
    /// converting 24-bit and 32-bit BMP payloads into lossless PNG bytes.
    /// </summary>
    /// <param name="fileName">Original attachment filename.</param>
    /// <param name="rawBytes">Raw attachment byte content.</param>
    /// <param name="hintedMimeType">Optional browser- or caller-supplied MIME hint used only when no binary signature matches.</param>
    /// <returns>Detected MIME metadata, normalized filename, dimensions, and normalized byte payload.</returns>
    public static AttachmentMimeResult DetectAndNormalize(string fileName, byte[] rawBytes, string? hintedMimeType = null)
    {
        ArgumentNullException.ThrowIfNull(rawBytes);
        string safeName = string.IsNullOrWhiteSpace(fileName) ? "attachment" : Path.GetFileName(fileName.Trim());
        ReadOnlySpan<byte> span = rawBytes;

        if (span.StartsWith(PngSignature))
        {
            (int width, int height) = ReadPngDimensions(span);
            return new AttachmentMimeResult(PngMime, true, rawBytes, EnsureExtension(safeName, ".png"), width, height);
        }

        if (span.Length >= 3 && span[0] == 0xFF && span[1] == 0xD8 && span[2] == 0xFF)
        {
            (int width, int height) = ReadJpegDimensions(span);
            return new AttachmentMimeResult(JpegMime, true, rawBytes, EnsureExtension(safeName, ".jpg"), width, height);
        }

        if (span.Length >= 12 &&
            span[0] == 0x52 && span[1] == 0x49 && span[2] == 0x46 && span[3] == 0x46 &&
            span[8] == 0x57 && span[9] == 0x45 && span[10] == 0x42 && span[11] == 0x50)
        {
            (int width, int height) = ReadWebpDimensions(span);
            return new AttachmentMimeResult(WebpMime, true, rawBytes, EnsureExtension(safeName, ".webp"), width, height);
        }

        if (span.Length >= 6 &&
            span[0] == 0x47 && span[1] == 0x49 && span[2] == 0x46 && span[3] == 0x38 &&
            (span[4] == (byte)'7' || span[4] == (byte)'9') && span[5] == (byte)'a')
        {
            int width = span.Length >= 10 ? BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(6, 2)) : 0;
            int height = span.Length >= 10 ? BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(8, 2)) : 0;
            return new AttachmentMimeResult(GifMime, true, rawBytes, EnsureExtension(safeName, ".gif"), width, height);
        }

        if (span.Length >= 2 && span[0] == 0x42 && span[1] == 0x4D)
        {
            if (TryTranscodeBmpToPng(span, out byte[] pngBytes, out int width, out int height))
            {
                string pngName = Path.ChangeExtension(safeName, ".png");
                return new AttachmentMimeResult(PngMime, true, pngBytes, pngName, width, height);
            }

            return new AttachmentMimeResult(BmpMime, false, rawBytes, EnsureExtension(safeName, ".bmp"), 0, 0);
        }

        if (span.StartsWith(PdfSignature))
        {
            return new AttachmentMimeResult(PdfMime, false, rawBytes, EnsureExtension(safeName, ".pdf"), 0, 0);
        }

        string fallbackMime = ResolveFallbackMime(safeName, span, hintedMimeType);
        bool isVisual = fallbackMime is PngMime or JpegMime or WebpMime or GifMime;
        return new AttachmentMimeResult(fallbackMime, isVisual, rawBytes, safeName, 0, 0);
    }

    static string ResolveFallbackMime(string fileName, ReadOnlySpan<byte> data, string? hintedMimeType)
    {
        string extMime = Path.GetExtension(fileName).ToLowerInvariant() switch
        {
            ".png" => PngMime,
            ".jpg" or ".jpeg" => JpegMime,
            ".webp" => WebpMime,
            ".gif" => GifMime,
            ".pdf" => PdfMime,
            ".cs" or ".razor" or ".csproj" or ".slnx" or ".props" or ".targets" or
            ".ps1" or ".psm1" or ".bat" or ".cmd" or ".sh" or ".py" or ".ts" or
            ".tsx" or ".jsx" or ".cpp" or ".c" or ".h" or ".hpp" or ".rs" or
            ".go" or ".java" or ".kt" or ".sql" or ".ini" or ".cfg" or ".toml" or
            ".yaml" or ".yml" or ".log" or ".txt" => "text/plain",
            ".md" or ".markdown" => "text/markdown",
            ".json" => "application/json",
            ".xml" or ".xaml" => "application/xml",
            ".html" or ".htm" => "text/html",
            ".css" => "text/css",
            ".js" or ".mjs" => "text/javascript",
            ".svg" => "image/svg+xml",
            ".csv" => "text/csv",
            _ => string.Empty
        };

        if (extMime.Length > 0)
        {
            return extMime;
        }

        if (!string.IsNullOrWhiteSpace(hintedMimeType) &&
            !string.Equals(hintedMimeType.Trim(), DefaultFallbackMime, StringComparison.OrdinalIgnoreCase))
        {
            return hintedMimeType.Trim();
        }

        return LooksLikeUtf8Text(data) ? "text/plain" : DefaultFallbackMime;
    }

    static bool LooksLikeUtf8Text(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
        {
            return false;
        }

        ReadOnlySpan<byte> sample = data.Length > TextProbeByteLimit ? data[..TextProbeByteLimit] : data;
        if (sample.IndexOf((byte)0) >= 0)
        {
            return false;
        }

        try
        {
            _ = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(sample);
            return true;
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }

    static (int Width, int Height) ReadPngDimensions(ReadOnlySpan<byte> data)
    {
        if (data.Length < 24 || data[12] != 'I' || data[13] != 'H' || data[14] != 'D' || data[15] != 'R')
        {
            return (0, 0);
        }

        int width = BinaryPrimitives.ReadInt32BigEndian(data.Slice(16, 4));
        int height = BinaryPrimitives.ReadInt32BigEndian(data.Slice(20, 4));
        return width > 0 && height > 0 ? (width, height) : (0, 0);
    }

    static (int Width, int Height) ReadJpegDimensions(ReadOnlySpan<byte> data)
    {
        int offset = 2;
        while (offset < data.Length)
        {
            if (data[offset] != 0xFF)
            {
                offset++;
                continue;
            }

            while (offset < data.Length && data[offset] == 0xFF)
            {
                offset++;
            }

            if (offset >= data.Length)
            {
                break;
            }

            byte marker = data[offset++];
            if (marker is 0xD9 or 0xDA)
            {
                break;
            }

            if (marker is 0x01 or (>= 0xD0 and <= 0xD8))
            {
                continue;
            }

            if (offset + 2 > data.Length)
            {
                break;
            }

            int segmentLength = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(offset, 2));
            if (segmentLength < 2 || offset + segmentLength > data.Length)
            {
                break;
            }

            if (IsJpegStartOfFrame(marker) && segmentLength >= 7)
            {
                int height = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(offset + 3, 2));
                int width = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(offset + 5, 2));
                return (width, height);
            }

            offset += segmentLength;
        }

        return (0, 0);
    }

    static bool IsJpegStartOfFrame(byte marker) =>
        marker is 0xC0 or 0xC1 or 0xC2 or 0xC3 or 0xC5 or 0xC6 or 0xC7 or 0xC9 or 0xCA or 0xCB or 0xCD or 0xCE or 0xCF;

    static (int Width, int Height) ReadWebpDimensions(ReadOnlySpan<byte> data)
    {
        if (data.Length < 20)
        {
            return (0, 0);
        }

        ReadOnlySpan<byte> chunkType = data.Slice(12, 4);
        if (chunkType.SequenceEqual("VP8X"u8) && data.Length >= 30)
        {
            int width = 1 + (data[24] | (data[25] << 8) | (data[26] << 16));
            int height = 1 + (data[27] | (data[28] << 8) | (data[29] << 16));
            return (width, height);
        }

        if (chunkType.SequenceEqual("VP8L"u8) && data.Length >= 25 && data[20] == 0x2F)
        {
            uint packed = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(21, 4));
            int width = 1 + (int)(packed & 0x3FFF);
            int height = 1 + (int)((packed >> 14) & 0x3FFF);
            return (width, height);
        }

        if (chunkType.SequenceEqual("VP8 "u8) && data.Length >= 30 &&
            data[23] == 0x9D && data[24] == 0x01 && data[25] == 0x2A)
        {
            int width = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(26, 2)) & 0x3FFF;
            int height = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(28, 2)) & 0x3FFF;
            return (width, height);
        }

        return (0, 0);
    }

    static bool TryTranscodeBmpToPng(ReadOnlySpan<byte> bmp, out byte[] pngBytes, out int width, out int height)
    {
        pngBytes = [];
        width = 0;
        height = 0;

        if (bmp.Length < 54)
        {
            return false;
        }

        int pixelOffset = BinaryPrimitives.ReadInt32LittleEndian(bmp.Slice(10, 4));
        int dibHeaderSize = BinaryPrimitives.ReadInt32LittleEndian(bmp.Slice(14, 4));
        int rawWidth = BinaryPrimitives.ReadInt32LittleEndian(bmp.Slice(18, 4));
        int rawHeight = BinaryPrimitives.ReadInt32LittleEndian(bmp.Slice(22, 4));
        ushort bitsPerPixel = BinaryPrimitives.ReadUInt16LittleEndian(bmp.Slice(28, 2));
        int compression = BinaryPrimitives.ReadInt32LittleEndian(bmp.Slice(30, 4));

        bool isSupportedFormat = dibHeaderSize >= 40 &&
                                 rawWidth is > 0 and <= MaxTranscodeDimension &&
                                 Math.Abs((long)rawHeight) is > 0 and <= MaxTranscodeDimension &&
                                 ((bitsPerPixel == 24 && compression == 0) ||
                                  (bitsPerPixel == 32 && compression is 0 or 3));
        if (!isSupportedFormat)
        {
            Log($"[WARN] Unsupported BMP format skipped during PNG transcode (dib={dibHeaderSize}, bpp={bitsPerPixel}, comp={compression}).", isRun: IsLogEnabled);
            return false;
        }

        width = rawWidth;
        height = Math.Abs(rawHeight);
        bool topDown = rawHeight < 0;
        int bytesPerPixel = bitsPerPixel / 8;
        int sourceStride = ((width * bytesPerPixel) + 3) & ~3;
        long requiredBytes = (long)pixelOffset + ((long)sourceStride * height);
        if (pixelOffset < 54 || requiredBytes > bmp.Length)
        {
            return false;
        }

        bool useRgba = bitsPerPixel == 32;
        BmpBitfieldMasks? masks = useRgba && compression == 3 ? ReadBitfieldMasks(bmp, pixelOffset) : null;
        byte[] scanlines = BuildPngScanlines(bmp, pixelOffset, sourceStride, width, height, bytesPerPixel, compression, topDown, useRgba, masks);
        pngBytes = EncodePng(width, height, colorType: useRgba ? (byte)6 : (byte)2, scanlines);
        return true;
    }

    static BmpBitfieldMasks? ReadBitfieldMasks(ReadOnlySpan<byte> bmp, int pixelOffset)
    {
        const int maskOffset = 54;
        if (maskOffset + 12 > bmp.Length || maskOffset + 12 > pixelOffset)
        {
            return null;
        }

        uint rMask = BinaryPrimitives.ReadUInt32LittleEndian(bmp.Slice(maskOffset, 4));
        uint gMask = BinaryPrimitives.ReadUInt32LittleEndian(bmp.Slice(maskOffset + 4, 4));
        uint bMask = BinaryPrimitives.ReadUInt32LittleEndian(bmp.Slice(maskOffset + 8, 4));
        uint aMask = (maskOffset + 16 <= bmp.Length && maskOffset + 16 <= pixelOffset)
            ? BinaryPrimitives.ReadUInt32LittleEndian(bmp.Slice(maskOffset + 12, 4))
            : 0u;
        return rMask != 0 && gMask != 0 && bMask != 0 ? new BmpBitfieldMasks(rMask, gMask, bMask, aMask) : null;
    }

    static byte ExtractMaskedChannel(uint pixel, uint mask)
    {
        if (mask == 0)
        {
            return 255;
        }

        int shift = BitOperations.TrailingZeroCount(mask);
        uint maxValue = mask >> shift;
        uint value = (pixel & mask) >> shift;
        return maxValue == 255 ? (byte)value : (byte)((value * 255u) / maxValue);
    }

    static byte[] BuildPngScanlines(
        ReadOnlySpan<byte> bmp,
        int pixelOffset,
        int sourceStride,
        int width,
        int height,
        int bytesPerPixel,
        int compression,
        bool topDown,
        bool useRgba,
        BmpBitfieldMasks? masks)
    {
        int destChannels = useRgba ? 4 : 3;
        int destRowLength = 1 + (width * destChannels);
        byte[] scanlines = new byte[destRowLength * height];
        bool hasNonZeroAlpha = false;

        for (int y = 0; y < height; y++)
        {
            int srcY = topDown ? y : height - 1 - y;
            int srcRow = pixelOffset + (srcY * sourceStride);
            int dstRow = y * destRowLength;
            scanlines[dstRow] = 0;

            for (int x = 0; x < width; x++)
            {
                int src = srcRow + (x * bytesPerPixel);
                int dst = dstRow + 1 + (x * destChannels);
                if (masks is not null)
                {
                    uint pixel = BinaryPrimitives.ReadUInt32LittleEndian(bmp.Slice(src, 4));
                    scanlines[dst] = ExtractMaskedChannel(pixel, masks.Red);
                    scanlines[dst + 1] = ExtractMaskedChannel(pixel, masks.Green);
                    scanlines[dst + 2] = ExtractMaskedChannel(pixel, masks.Blue);
                    byte alpha = masks.Alpha == 0 ? (byte)255 : ExtractMaskedChannel(pixel, masks.Alpha);
                    scanlines[dst + 3] = alpha;
                    if (alpha != 0)
                    {
                        hasNonZeroAlpha = true;
                    }

                    continue;
                }

                scanlines[dst] = bmp[src + 2];
                scanlines[dst + 1] = bmp[src + 1];
                scanlines[dst + 2] = bmp[src];
                if (useRgba)
                {
                    byte alpha = bmp[src + 3];
                    scanlines[dst + 3] = alpha;
                    if (alpha != 0)
                    {
                        hasNonZeroAlpha = true;
                    }
                }
            }
        }

        // GDI 32-bit BI_RGB BMPs leave the reserved alpha byte zeroed for opaque frames.
        if (useRgba && compression == 0 && !hasNonZeroAlpha)
        {
            for (int y = 0; y < height; y++)
            {
                int dstRow = y * destRowLength;
                for (int x = 0; x < width; x++)
                {
                    scanlines[dstRow + 4 + (x * 4)] = 255;
                }
            }
        }

        return scanlines;
    }

    sealed record BmpBitfieldMasks(uint Red, uint Green, uint Blue, uint Alpha);

    static byte[] EncodePng(int width, int height, byte colorType, byte[] rawScanlines)
    {
        byte[] compressedData;
        using (MemoryStream deflateStream = new())
        {
            using (ZLibStream zlib = new(deflateStream, CompressionLevel.Optimal, leaveOpen: true))
            {
                zlib.Write(rawScanlines, 0, rawScanlines.Length);
            }

            compressedData = deflateStream.ToArray();
        }

        byte[] ihdrData = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdrData.AsSpan(0, 4), width);
        BinaryPrimitives.WriteInt32BigEndian(ihdrData.AsSpan(4, 4), height);
        ihdrData[8] = 8;
        ihdrData[9] = colorType;

        using MemoryStream output = new(PngSignature.Length + 25 + compressedData.Length + 24);
        output.Write(PngSignature, 0, PngSignature.Length);
        WritePngChunk(output, "IHDR"u8, ihdrData);
        WritePngChunk(output, "IDAT"u8, compressedData);
        WritePngChunk(output, "IEND"u8, []);
        return output.ToArray();
    }

    static void WritePngChunk(Stream destination, ReadOnlySpan<byte> chunkType, ReadOnlySpan<byte> data)
    {
        Span<byte> header = stackalloc byte[8];
        BinaryPrimitives.WriteInt32BigEndian(header[..4], data.Length);
        chunkType.CopyTo(header[4..8]);
        destination.Write(header);
        if (!data.IsEmpty)
        {
            destination.Write(data);
        }

        uint crc = ComputeCrc32(chunkType, data);
        Span<byte> crcBytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crcBytes, crc);
        destination.Write(crcBytes);
    }

    static uint ComputeCrc32(ReadOnlySpan<byte> chunkType, ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFFFFFFu;
        foreach (byte value in chunkType)
        {
            crc = Crc32Table[(crc ^ value) & 0xFF] ^ (crc >> 8);
        }

        foreach (byte value in data)
        {
            crc = Crc32Table[(crc ^ value) & 0xFF] ^ (crc >> 8);
        }

        return ~crc;
    }

    static uint[] BuildCrc32Table()
    {
        uint[] table = new uint[256];
        for (uint i = 0; i < table.Length; i++)
        {
            uint crc = i;
            for (int bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1) != 0 ? Crc32Polynomial ^ (crc >> 1) : crc >> 1;
            }

            table[i] = crc;
        }

        return table;
    }

    static string EnsureExtension(string fileName, string extension) =>
        string.IsNullOrEmpty(Path.GetExtension(fileName)) ? fileName + extension : fileName;
}

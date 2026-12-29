using System.Buffers.Binary;
using System.IO.Compression;
using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Application.Images;

/// <summary>
///     Accepts the bounded RGB/RGBA PNG produced by canvas, and rebuilds it without metadata.
///     PNG structure: https://www.w3.org/TR/png/ . Other encodings are normalized in the browser.
/// </summary>
public static class PublicPhotoPng
{
    public const int MaxBytes = 160 * 1024;

    /// <summary>Avatar and equipment photographs: any orientation up to 640 × 640.</summary>
    public static PublicPhotoSpec Square { get; } =
        new(
            MaxBytes,
            (width, height) => width is >= 1 and <= 640 && height is >= 1 and <= 640,
            "A fotografia preparada não é um PNG válido até 640 × 640 e 160 KiB. Escolha a imagem novamente."
        );

    /// <summary>Homepage cover: exact 16:9, width a multiple of 16 between 16 and 1200 (max 1200 × 675).</summary>
    public static PublicPhotoSpec Cover { get; } =
        new(
            MaxBytes,
            (width, height) => width is >= 16 and <= 1200 && width % 16 == 0 && height == width / 16 * 9,
            "A imagem de capa preparada não é um PNG 16:9 válido até 1200 × 675 e 160 KiB. Escolha a imagem novamente.",
            true
        );

    private static ReadOnlySpan<byte> Signature => [137, 80, 78, 71, 13, 10, 26, 10];

    public static byte[] Normalize(string base64)
    {
        return Normalize(base64, Square);
    }

    public static byte[] Normalize(string base64, PublicPhotoSpec spec)
    {
        var bytes = DecodeBase64(base64, spec);
        using var compressed = new MemoryStream();
        var header = ReadChunks(bytes, compressed, spec);
        var zlib = compressed.GetBuffer().AsSpan(0, (int)compressed.Length);
        RequireZlibHeader(zlib, spec);
        var pixels = Inflate(compressed, header, spec);
        RequireAdlerChecksum(pixels, zlib, spec);
        return Rebuild(header, pixels, spec);
    }

    private static byte[] DecodeBase64(string base64, PublicPhotoSpec spec)
    {
        if (base64.Length > (spec.MaxBytes + 2) / 3 * 4)
        {
            throw Invalid(spec);
        }

        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(base64);
        }
        catch (FormatException)
        {
            throw Invalid(spec);
        }

        if (bytes.Length > spec.MaxBytes || !bytes.AsSpan().StartsWith(Signature))
        {
            throw Invalid(spec);
        }

        return bytes;
    }

    /// <summary>Walks the chunks, collecting IDAT payloads into <paramref name="compressed" /> and returning IHDR.</summary>
    private static byte[] ReadChunks(byte[] bytes, MemoryStream compressed, PublicPhotoSpec spec)
    {
        byte[]? header = null;
        var offset = 8;
        var ended = false;
        var seenIdat = false;
        var dataEnded = false;
        while (offset < bytes.Length)
        {
            var length = ReadChunkFrame(bytes, offset, spec);
            var type = bytes.AsSpan(offset + 4, 4);
            var data = bytes.AsSpan(offset + 8, length);
            if (type.SequenceEqual("IHDR"u8))
            {
                if (header is not null)
                {
                    throw Invalid(spec);
                }

                header = ReadHeader(data, spec);
            }
            else if (type.SequenceEqual("IDAT"u8))
            {
                // IDAT chunks must be consecutive; an empty one still counts as image data.
                if (dataEnded)
                {
                    throw Invalid(spec);
                }

                seenIdat = true;
                compressed.Write(data);
            }
            else if (type.SequenceEqual("IEND"u8))
            {
                RequireFinalIend(length, compressed.Length, offset + 12 == bytes.Length, spec);
                ended = true;
            }
            else
            {
                // Discard ancillary chunks, including EXIF, text, colour profiles and animations.
                if ((type[0] & 32) == 0)
                {
                    throw Invalid(spec);
                }

                dataEnded |= seenIdat;
            }

            offset += length + 12;
        }

        if (!ended || header is null)
        {
            throw Invalid(spec);
        }

        return header;
    }

    /// <summary>Checks the chunk envelope (size, type name, CRC, IHDR first) and returns its data length.</summary>
    private static int ReadChunkFrame(byte[] bytes, int offset, PublicPhotoSpec spec)
    {
        if (bytes.Length - offset < 12)
        {
            throw Invalid(spec);
        }

        var count = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(offset, 4));
        if (count > bytes.Length - offset - 12)
        {
            throw Invalid(spec);
        }

        var length = (int)count;
        var type = bytes.AsSpan(offset + 4, 4);
        if (spec.StrictChunkTypeNames && !IsChunkTypeName(type))
        {
            throw Invalid(spec);
        }

        var storedCrc = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(offset + 8 + length, 4));
        if (Crc(bytes.AsSpan(offset + 4, length + 4)) != storedCrc)
        {
            throw Invalid(spec);
        }

        if (offset == 8 && !type.SequenceEqual("IHDR"u8))
        {
            throw Invalid(spec);
        }

        return length;
    }

    private static void RequireFinalIend(int length, long imageBytes, bool isLast, PublicPhotoSpec spec)
    {
        if (length != 0 || imageBytes == 0 || !isLast)
        {
            throw Invalid(spec);
        }
    }

    private static byte[] ReadHeader(ReadOnlySpan<byte> data, PublicPhotoSpec spec)
    {
        if (data.Length != 13)
        {
            throw Invalid(spec);
        }

        var header = data.ToArray();
        var width = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(0, 4));
        var height = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(4, 4));
        if (
            !spec.ValidDimensions(width, height)
            || header[8] != 8
            || header[9] is not (2 or 6)
            || header[10] != 0
            || header[11] != 0
            || header[12] != 0
        )
        {
            throw Invalid(spec);
        }

        return header;
    }

    private static void RequireZlibHeader(ReadOnlySpan<byte> zlib, PublicPhotoSpec spec)
    {
        if (
            zlib.Length < 6
            || (zlib[0] & 15) != 8
            || zlib[0] >> 4 > 7
            || ((zlib[0] << 8) + zlib[1]) % 31 != 0
            || (zlib[1] & 32) != 0
        )
        {
            throw Invalid(spec);
        }
    }

    private static byte[] Inflate(MemoryStream compressed, byte[] header, PublicPhotoSpec spec)
    {
        var stride = checked(
            (int)BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(0, 4)) * (header[9] == 6 ? 4 : 3) + 1
        );
        var expected = checked(stride * (int)BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(4, 4)));
        var pixels = new byte[expected];
        compressed.Position = 0;
        try
        {
            using var inflate = new ZLibStream(compressed, CompressionMode.Decompress, true);
            inflate.ReadExactly(pixels);
            if (inflate.ReadByte() != -1)
            {
                throw Invalid(spec);
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or IOException)
        {
            throw Invalid(spec);
        }

        for (var row = 0; row < expected; row += stride)
        {
            if (pixels[row] > 4)
            {
                throw Invalid(spec);
            }
        }

        return pixels;
    }

    // ZLibStream can return all scanlines from a truncated stream without rejecting its missing trailer.
    private static void RequireAdlerChecksum(byte[] pixels, ReadOnlySpan<byte> zlib, PublicPhotoSpec spec)
    {
        uint adlerA = 1,
            adlerB = 0;
        foreach (var pixel in pixels)
        {
            adlerA = (adlerA + pixel) % 65521;
            adlerB = (adlerB + adlerA) % 65521;
        }

        if (BinaryPrimitives.ReadUInt32BigEndian(zlib[^4..]) != (adlerB << 16) + adlerA)
        {
            throw Invalid(spec);
        }
    }

    private static byte[] Rebuild(byte[] header, byte[] pixels, PublicPhotoSpec spec)
    {
        using var cleanData = new MemoryStream();
        using (var deflate = new ZLibStream(cleanData, CompressionLevel.Optimal, true))
        {
            deflate.Write(pixels);
        }

        using var clean = new MemoryStream();
        clean.Write(Signature);
        WriteChunk(clean, "IHDR"u8, header);
        WriteChunk(clean, "IDAT"u8, cleanData.ToArray());
        WriteChunk(clean, "IEND"u8, []);
        if (clean.Length > spec.MaxBytes)
        {
            throw Invalid(spec);
        }

        return clean.ToArray();
    }

    // PNG chunk type names are always four ASCII letters; the ancillary-bit check alone would
    // accept punctuation with bit 5 set.
    private static bool IsChunkTypeName(ReadOnlySpan<byte> type)
    {
        foreach (var value in type)
        {
            if (!((value >= 'A' && value <= 'Z') || (value >= 'a' && value <= 'z')))
            {
                return false;
            }
        }

        return true;
    }

    private static void WriteChunk(Stream stream, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> number = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(number, data.Length);
        stream.Write(number);
        stream.Write(type);
        stream.Write(data);
        var crcData = new byte[data.Length + 4];
        type.CopyTo(crcData);
        data.CopyTo(crcData.AsSpan(4));
        BinaryPrimitives.WriteUInt32BigEndian(number, Crc(crcData));
        stream.Write(number);
    }

    private static uint Crc(ReadOnlySpan<byte> bytes)
    {
        var crc = uint.MaxValue;
        foreach (var value in bytes)
        {
            crc ^= value;
            for (var bit = 0; bit < 8; bit++)
            {
                crc = (crc >> 1) ^ ((crc & 1) == 1 ? 0xedb88320u : 0);
            }
        }

        return ~crc;
    }

    private static DomainException Invalid(PublicPhotoSpec spec)
    {
        return new DomainException(spec.InvalidMessage);
    }
}

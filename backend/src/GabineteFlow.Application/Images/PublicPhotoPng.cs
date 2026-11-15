using System.Buffers.Binary;
using System.IO.Compression;
using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Application.Images;

/// <summary>Accepts the bounded RGB/RGBA PNG produced by canvas, and rebuilds it without metadata.
/// PNG structure: https://www.w3.org/TR/png/ . Other encodings are normalized in the browser.</summary>
public static class PublicPhotoPng
{
    public const int MaxBytes = 160 * 1024;
    private static ReadOnlySpan<byte> Signature => [137, 80, 78, 71, 13, 10, 26, 10];

    public static byte[] Normalize(string base64)
    {
        if (base64.Length > (MaxBytes + 2) / 3 * 4)
            throw Invalid();
        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(base64);
        }
        catch (FormatException)
        {
            throw Invalid();
        }
        if (bytes.Length > MaxBytes || !bytes.AsSpan().StartsWith(Signature))
            throw Invalid();
        byte[]? header = null;
        using var compressed = new MemoryStream();
        var offset = 8;
        var ended = false;
        var dataEnded = false;
        while (offset < bytes.Length)
        {
            if (bytes.Length - offset < 12)
                throw Invalid();
            var count = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(offset, 4));
            if (count > bytes.Length - offset - 12)
                throw Invalid();
            var length = (int)count;
            var type = bytes.AsSpan(offset + 4, 4);
            var data = bytes.AsSpan(offset + 8, length);
            if (
                Crc(bytes.AsSpan(offset + 4, length + 4))
                != BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(offset + 8 + length, 4))
            )
                throw Invalid();
            if (offset == 8 && !type.SequenceEqual("IHDR"u8))
                throw Invalid();
            if (type.SequenceEqual("IHDR"u8))
            {
                if (header is not null || length != 13)
                    throw Invalid();
                header = data.ToArray();
                var width = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(0, 4));
                var height = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(4, 4));
                if (
                    width is < 1 or > 640
                    || height is < 1 or > 640
                    || header[8] != 8
                    || header[9] is not (2 or 6)
                    || header[10] != 0
                    || header[11] != 0
                    || header[12] != 0
                )
                    throw Invalid();
            }
            else if (type.SequenceEqual("IDAT"u8))
            {
                if (dataEnded)
                    throw Invalid();
                compressed.Write(data);
            }
            else if (type.SequenceEqual("IEND"u8))
            {
                if (length != 0 || compressed.Length == 0 || offset + 12 != bytes.Length)
                    throw Invalid();
                ended = true;
            }
            else
            {
                // Discard ancillary chunks, including EXIF, text, colour profiles and animations.
                if ((type[0] & 32) == 0)
                    throw Invalid();
                if (compressed.Length > 0)
                    dataEnded = true;
            }
            offset += length + 12;
        }
        if (!ended || header is null)
            throw Invalid();
        var zlib = compressed.GetBuffer().AsSpan(0, (int)compressed.Length);
        if (
            zlib.Length < 6
            || (zlib[0] & 15) != 8
            || (zlib[0] >> 4) > 7
            || ((zlib[0] << 8) + zlib[1]) % 31 != 0
            || (zlib[1] & 32) != 0
        )
            throw Invalid();
        var stride = checked(
            (int)BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(0, 4)) * (header[9] == 6 ? 4 : 3) + 1
        );
        var expected = checked(stride * (int)BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(4, 4)));
        var pixels = new byte[expected];
        compressed.Position = 0;
        try
        {
            using var inflate = new ZLibStream(compressed, CompressionMode.Decompress, leaveOpen: true);
            inflate.ReadExactly(pixels);
            if (inflate.ReadByte() != -1)
                throw Invalid();
        }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or IOException)
        {
            throw Invalid();
        }
        for (var row = 0; row < expected; row += stride)
            if (pixels[row] > 4)
                throw Invalid();
        // ZLibStream can return all scanlines from a truncated stream without rejecting its missing trailer.
        uint adlerA = 1,
            adlerB = 0;
        foreach (var pixel in pixels)
        {
            adlerA = (adlerA + pixel) % 65521;
            adlerB = (adlerB + adlerA) % 65521;
        }
        if (BinaryPrimitives.ReadUInt32BigEndian(zlib[^4..]) != (adlerB << 16) + adlerA)
            throw Invalid();
        using var cleanData = new MemoryStream();
        using (var deflate = new ZLibStream(cleanData, CompressionLevel.Optimal, leaveOpen: true))
            deflate.Write(pixels);
        using var clean = new MemoryStream();
        clean.Write(Signature);
        WriteChunk(clean, "IHDR"u8, header);
        WriteChunk(clean, "IDAT"u8, cleanData.ToArray());
        WriteChunk(clean, "IEND"u8, []);
        if (clean.Length > MaxBytes)
            throw Invalid();
        return clean.ToArray();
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
                crc = (crc >> 1) ^ ((crc & 1) == 1 ? 0xedb88320u : 0);
        }
        return ~crc;
    }

    private static DomainException Invalid() =>
        new(
            "A fotografia preparada não é um PNG válido até 640 × 640 e 160 KiB. Escolha a imagem novamente."
        );
}

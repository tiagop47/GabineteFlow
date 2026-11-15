using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using GabineteFlow.Application.Images;
using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Application.Tests.Unitarios;

public sealed class PublicPhotoPngTests
{
    [Fact]
    public void Accepts_real_browser_canvas_output_with_multiple_idat_chunks()
    {
        const string canvas =
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR4AWJiYGD4DwAAAP//cGajQwAAAAZJREFUAwABDgEC81VxbAAAAABJRU5ErkJggg==";
        var clean = PublicPhotoPng.Normalize(canvas);
        Assert.NotEmpty(clean);
        Assert.Equal(clean, PublicPhotoPng.Normalize(Convert.ToBase64String(clean)));
    }

    [Fact]
    public void Rebuilds_image_without_text_exif_or_animation_metadata()
    {
        var input = Image(extra: "nome-ficticio@example.invalid");
        var output = PublicPhotoPng.Normalize(Convert.ToBase64String(input));
        Assert.DoesNotContain("nome-ficticio", Encoding.ASCII.GetString(output));
        Assert.DoesNotContain("tEXt", Encoding.ASCII.GetString(output));
        Assert.Equal(output, PublicPhotoPng.Normalize(Convert.ToBase64String(output)));
    }

    [Fact]
    public void Rejects_signature_only_corrupt_crc_trailing_payload_and_oversized_input()
    {
        var crc = Image();
        crc[29] ^= 1;
        foreach (
            var bytes in new[]
            {
                Image()[..8],
                crc,
                Image().Concat("<script>"u8.ToArray()).ToArray(),
                new byte[PublicPhotoPng.MaxBytes + 1],
            }
        )
            Assert.Throws<DomainException>(() => PublicPhotoPng.Normalize(Convert.ToBase64String(bytes)));
        Assert.Throws<DomainException>(() => PublicPhotoPng.Normalize("not base64"));
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(641, 1)]
    [InlineData(1, 641)]
    [InlineData(uint.MaxValue, uint.MaxValue)]
    public void Rejects_invalid_or_excessive_dimensions_before_inflation(uint width, uint height) =>
        Assert.Throws<DomainException>(() =>
            PublicPhotoPng.Normalize(Convert.ToBase64String(Image(width, height)))
        );

    [Fact]
    public void Rejects_invalid_scanlines_and_decompression_bombs()
    {
        foreach (var pixels in new[] { new byte[] { 5, 0, 0, 0, 0 }, new byte[4], new byte[1024 * 1024] })
            Assert.Throws<DomainException>(() =>
                PublicPhotoPng.Normalize(Convert.ToBase64String(Image(pixels: pixels)))
            );
    }

    [Fact]
    public void Rejects_truncated_zlib_even_if_the_scanline_can_be_decoded() =>
        Assert.Throws<DomainException>(() =>
            PublicPhotoPng.Normalize(Convert.ToBase64String(Image(truncate: true)))
        );

    internal static byte[] Image(
        uint width = 1,
        uint height = 1,
        byte[]? pixels = null,
        string? extra = null,
        bool truncate = false
    )
    {
        using var output = new MemoryStream();
        output.Write([137, 80, 78, 71, 13, 10, 26, 10]);
        var ihdr = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(ihdr, width);
        BinaryPrimitives.WriteUInt32BigEndian(ihdr.AsSpan(4), height);
        ihdr[8] = 8;
        ihdr[9] = 6;
        Chunk(output, "IHDR", ihdr);
        if (extra is not null)
            Chunk(output, "tEXt", Encoding.UTF8.GetBytes("Comment\0" + extra));
        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.SmallestSize, true))
            zlib.Write(pixels ?? [0, 255, 0, 0, 255]);
        Chunk(output, "IDAT", truncate ? compressed.ToArray()[..^4] : compressed.ToArray());
        Chunk(output, "IEND", []);
        return output.ToArray();
    }

    private static void Chunk(Stream output, string type, byte[] bytes)
    {
        Span<byte> number = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(number, bytes.Length);
        output.Write(number);
        var payload = Encoding.ASCII.GetBytes(type).Concat(bytes).ToArray();
        output.Write(payload);
        uint checksum = 0xffffffff;
        foreach (var value in payload)
        {
            checksum ^= value;
            for (var i = 0; i < 8; i++)
                checksum = (checksum & 1) != 0 ? 0xedb88320 ^ (checksum >> 1) : checksum >> 1;
        }
        BinaryPrimitives.WriteUInt32BigEndian(number, ~checksum);
        output.Write(number);
    }
}

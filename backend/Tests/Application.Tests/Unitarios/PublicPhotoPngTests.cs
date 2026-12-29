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
        {
            Assert.Throws<DomainException>(() => PublicPhotoPng.Normalize(Convert.ToBase64String(bytes)));
        }

        Assert.Throws<DomainException>(() => PublicPhotoPng.Normalize("not base64"));
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(641, 1)]
    [InlineData(1, 641)]
    [InlineData(uint.MaxValue, uint.MaxValue)]
    public void Rejects_invalid_or_excessive_dimensions_before_inflation(uint width, uint height)
    {
        Assert.Throws<DomainException>(() =>
            PublicPhotoPng.Normalize(Convert.ToBase64String(Image(width, height)))
        );
    }

    [Fact]
    public void Rejects_invalid_scanlines_and_decompression_bombs()
    {
        foreach (var pixels in new[] { new byte[] { 5, 0, 0, 0, 0 }, new byte[4], new byte[1024 * 1024] })
        {
            Assert.Throws<DomainException>(() =>
                PublicPhotoPng.Normalize(Convert.ToBase64String(Image(pixels: pixels)))
            );
        }
    }

    [Fact]
    public void Rejects_truncated_zlib_even_if_the_scanline_can_be_decoded()
    {
        Assert.Throws<DomainException>(() =>
            PublicPhotoPng.Normalize(Convert.ToBase64String(Image(truncate: true)))
        );
    }

    [Fact]
    public void Cover_accepts_exact_16x9_dimensions_up_to_1200_pixels()
    {
        foreach (var (width, height) in new[] { (16u, 9u), (64u, 36u), (320u, 180u), (1200u, 675u) })
        {
            var input = Image(width, height, Scanlines(width, height));
            var clean = PublicPhotoPng.Normalize(Convert.ToBase64String(input), PublicPhotoPng.Cover);
            Assert.Equal(
                clean,
                PublicPhotoPng.Normalize(Convert.ToBase64String(clean), PublicPhotoPng.Cover)
            );
        }
    }

    [Theory]
    [InlineData(64u, 64u)] // square: valid for avatars, not 16:9
    [InlineData(50u, 28u)] // not a multiple of 16
    [InlineData(16u, 8u)] // multiple of 16 but wrong ratio
    [InlineData(32u, 20u)] // close but not exact 16:9
    [InlineData(1216u, 684u)] // above the 1200 px width limit
    [InlineData(1200u, 676u)] // exact width, wrong height
    public void Cover_rejects_dimensions_outside_the_16x9_contract(uint width, uint height)
    {
        Assert.Throws<DomainException>(() =>
            PublicPhotoPng.Normalize(
                Convert.ToBase64String(Image(width, height, Scanlines(width, height))),
                PublicPhotoPng.Cover
            )
        );
    }

    [Fact]
    public void Cover_rejects_chunk_types_that_are_not_ascii_letters()
    {
        // "!AAA" has the ancillary bit set but is not a valid chunk type name.
        var png = ImageWithAncillaryChunk([0x21, (byte)'A', (byte)'A', (byte)'A']);
        Assert.Throws<DomainException>(() =>
            PublicPhotoPng.Normalize(Convert.ToBase64String(png), PublicPhotoPng.Cover)
        );
        // Avatars and equipment keep the previous contract: unknown ancillary chunks are discarded.
        Assert.NotEmpty(PublicPhotoPng.Normalize(Convert.ToBase64String(png)));
    }

    [Fact]
    public void Cover_keeps_the_shared_byte_limit_and_square_keeps_its_own_dimensions()
    {
        Assert.Throws<DomainException>(() =>
            PublicPhotoPng.Normalize(
                Convert.ToBase64String(new byte[PublicPhotoPng.MaxBytes + 1]),
                PublicPhotoPng.Cover
            )
        );
        // The default spec is unchanged: non-square images up to 640 × 640 are still accepted.
        var clean = PublicPhotoPng.Normalize(Convert.ToBase64String(Image(64, 36, Scanlines(64, 36))));
        Assert.NotEmpty(clean);
    }

    [Fact]
    public void Rejects_image_data_split_by_an_ancillary_chunk_after_an_empty_idat()
    {
        using var output = new MemoryStream();
        output.Write([137, 80, 78, 71, 13, 10, 26, 10]);
        var ihdr = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(ihdr, 1u);
        BinaryPrimitives.WriteUInt32BigEndian(ihdr.AsSpan(4), 1u);
        ihdr[8] = 8;
        ihdr[9] = 6;
        Chunk(output, "IHDR", ihdr);
        Chunk(output, "IDAT", []);
        Chunk(output, "tEXt", Encoding.UTF8.GetBytes("Comment\0fict"));
        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.SmallestSize, true))
        {
            zlib.Write([0, 255, 0, 0, 255]);
        }

        Chunk(output, "IDAT", compressed.ToArray());
        Chunk(output, "IEND", []);

        Assert.Throws<DomainException>(() =>
            PublicPhotoPng.Normalize(Convert.ToBase64String(output.ToArray()))
        );
    }

    private static byte[] Scanlines(uint width, uint height)
    {
        var stride = checked((int)width * 4 + 1);
        // Every scanline starts with filter byte 0 and RGBA zeros: a valid, fully transparent image.
        return new byte[stride * (int)height];
    }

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
        {
            Chunk(output, "tEXt", Encoding.UTF8.GetBytes("Comment\0" + extra));
        }

        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.SmallestSize, true))
        {
            zlib.Write(pixels ?? [0, 255, 0, 0, 255]);
        }

        Chunk(output, "IDAT", truncate ? compressed.ToArray()[..^4] : compressed.ToArray());
        Chunk(output, "IEND", []);
        return output.ToArray();
    }

    private static byte[] ImageWithAncillaryChunk(byte[] type)
    {
        using var output = new MemoryStream();
        output.Write([137, 80, 78, 71, 13, 10, 26, 10]);
        var ihdr = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(ihdr, 16u);
        BinaryPrimitives.WriteUInt32BigEndian(ihdr.AsSpan(4), 9u);
        ihdr[8] = 8;
        ihdr[9] = 6;
        Chunk(output, "IHDR", ihdr);
        Chunk(output, type, [1, 2, 3]);
        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.SmallestSize, true))
        {
            zlib.Write(Scanlines(16, 9));
        }

        Chunk(output, "IDAT", compressed.ToArray());
        Chunk(output, "IEND", []);
        return output.ToArray();
    }

    private static void Chunk(Stream output, string type, byte[] bytes)
    {
        Chunk(output, Encoding.ASCII.GetBytes(type), bytes);
    }

    private static void Chunk(Stream output, byte[] type, byte[] bytes)
    {
        Span<byte> number = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(number, bytes.Length);
        output.Write(number);
        var payload = type.Concat(bytes).ToArray();
        output.Write(payload);
        var checksum = 0xffffffff;
        foreach (var value in payload)
        {
            checksum ^= value;
            for (var i = 0; i < 8; i++)
            {
                checksum = (checksum & 1) != 0 ? 0xedb88320 ^ (checksum >> 1) : checksum >> 1;
            }
        }

        BinaryPrimitives.WriteUInt32BigEndian(number, ~checksum);
        output.Write(number);
    }
}

using System.Buffers.Binary;
using System.Buffers.Text;
using System.Security.Cryptography;

namespace GabineteFlow.Domain.Security;

public readonly record struct WaitlistOfferTokenPayload(
    Guid ClinicId,
    Guid OfferId,
    long StartsAtUnixSeconds,
    DateTimeOffset ExpiresAt
);

public static class WaitlistOfferToken
{
    private const byte Version = 1;
    private const int PayloadSize = 1 + 16 + 16 + 8 + 8;
    private const int TokenSize = PayloadSize + HMACSHA256.HashSizeInBytes;
    private const int EncodedSize = (TokenSize * 4 + 2) / 3;

    public static byte[] DeriveKey(ReadOnlySpan<byte> baseKey)
    {
        if (baseKey.IsEmpty)
            throw new ArgumentException("É necessária uma chave de assinatura.", nameof(baseKey));

        return HMACSHA256.HashData(baseKey, "gabineteflow:waitlist-offer:v1:"u8);
    }

    public static string Create(
        Guid clinicId,
        Guid offerId,
        DateTimeOffset startsAt,
        DateTimeOffset expiresAt,
        ReadOnlySpan<byte> key
    )
    {
        if (key.IsEmpty)
            throw new ArgumentException("É necessária uma chave de assinatura.", nameof(key));

        Span<byte> bytes = stackalloc byte[TokenSize];
        bytes[0] = Version;
        clinicId.TryWriteBytes(bytes[1..17]);
        offerId.TryWriteBytes(bytes[17..33]);
        BinaryPrimitives.WriteInt64BigEndian(bytes[33..41], startsAt.ToUnixTimeSeconds());
        BinaryPrimitives.WriteInt64BigEndian(bytes[41..PayloadSize], expiresAt.ToUnixTimeSeconds());
        HMACSHA256.HashData(key, bytes[..PayloadSize], bytes[PayloadSize..]);
        return Base64Url.EncodeToString(bytes);
    }

    // Validate authenticity independently of expiry so the API can distinguish a stale link from a forgery.
    public static bool TryValidate(
        string token,
        ReadOnlySpan<byte> key,
        out WaitlistOfferTokenPayload payload
    )
    {
        payload = default;
        Span<byte> bytes = stackalloc byte[TokenSize];
        if (
            key.IsEmpty
            || token is not { Length: EncodedSize }
            || !token.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')
            || !Base64Url.TryDecodeFromChars(token, bytes, out var written)
            || written != TokenSize
            || bytes[0] != Version
        )
            return false;

        Span<byte> tag = stackalloc byte[HMACSHA256.HashSizeInBytes];
        HMACSHA256.HashData(key, bytes[..PayloadSize], tag);
        if (!CryptographicOperations.FixedTimeEquals(tag, bytes[PayloadSize..]))
            return false;

        var expires = BinaryPrimitives.ReadInt64BigEndian(bytes[41..PayloadSize]);
        if (
            expires < DateTimeOffset.MinValue.ToUnixTimeSeconds()
            || expires > DateTimeOffset.MaxValue.ToUnixTimeSeconds()
        )
            return false;

        payload = new(
            new Guid(bytes[1..17]),
            new Guid(bytes[17..33]),
            BinaryPrimitives.ReadInt64BigEndian(bytes[33..41]),
            DateTimeOffset.FromUnixTimeSeconds(expires)
        );
        return true;
    }
}

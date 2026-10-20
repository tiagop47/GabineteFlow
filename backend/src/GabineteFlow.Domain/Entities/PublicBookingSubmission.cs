namespace GabineteFlow.Domain.Entities;

/// <summary>Stable public receipt, independent of later availability and approval.</summary>
public sealed class PublicBookingSubmission : ClinicEntity
{
    private PublicBookingSubmission() { }

    public PublicBookingSubmission(
        Guid clinicId,
        string key,
        string requestHash,
        string receiptJson,
        DateTimeOffset now
    )
        : base(clinicId)
    {
        Key = key;
        RequestHash = requestHash;
        ReceiptJson = receiptJson;
        CreatedAt = now;
    }

    public string Key { get; private set; } = "";
    public string RequestHash { get; private set; } = "";
    public string ReceiptJson { get; private set; } = "";
    public DateTimeOffset CreatedAt { get; private set; }
}

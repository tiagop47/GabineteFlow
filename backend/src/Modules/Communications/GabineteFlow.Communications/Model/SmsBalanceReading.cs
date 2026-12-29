namespace GabineteFlow.Communications;

/// <summary>The last balance read from the provider. A failed reading keeps the last known value.</summary>
internal sealed class SmsBalanceReading
{
    private SmsBalanceReading() { }

    public SmsBalanceReading(Guid organizationId)
    {
        OrganizationId = organizationId;
    }

    public Guid OrganizationId { get; private set; }
    public string? AccountRevision { get; private set; }
    public DateTimeOffset? InFlightUntil { get; private set; }
    public Guid? AttemptId { get; private set; }
    public int? Credits { get; private set; }
    public DateTimeOffset? ReadAt { get; private set; }
    public DateTimeOffset CheckedAt { get; private set; }
    public string? LastError { get; private set; }

    public void Record(int credits, DateTimeOffset at)
    {
        Credits = credits;
        ReadAt = at;
        CheckedAt = at;
        LastError = null;
    }

    public void RecordFailure(string error, DateTimeOffset at)
    {
        CheckedAt = at;
        LastError = error.Length > 200 ? error[..200] : error;
    }
}

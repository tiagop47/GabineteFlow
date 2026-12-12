namespace GabineteFlow.Communications;

/// <summary>Host port for read-only XD birth dates. The current connection must match the patient's link.</summary>
public interface IBirthdaySource
{
    Task<BirthdaySourceSnapshot> ReadAsync(
        Guid clinicId,
        IReadOnlyCollection<string> customerKeys,
        CancellationToken ct
    );
}

public sealed record CustomerBirthday(string CustomerKey, DateOnly? BirthDate, int CustomerId = 0);

public sealed record BirthdaySourceSnapshot(Guid ConnectionId, IReadOnlyList<CustomerBirthday> Customers);

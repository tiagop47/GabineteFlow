using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using GabineteFlow.Admin.Core.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace GabineteFlow.Admin.Core.Safety;

/// <summary>Reserves permission to attempt once; never sends or retries anything.</summary>
public sealed class CommunicationRecipientGuard(DbContextOptions<AdminDbContext> options, IConfiguration configuration)
{
    public const int MinimumIntervalSeconds = 60;

    // Inputs must come from authorized server-side business records, never trusted request identity fields.
    public async Task<bool> TryReserveAsync(Guid organizationId, string channel, string recipient,
        string businessEventId, string? clientId, CancellationToken ct)
    {
        if (organizationId == Guid.Empty || string.IsNullOrWhiteSpace(businessEventId)
                                         || businessEventId.Length > 200 || clientId is not null &&
                                         (string.IsNullOrWhiteSpace(clientId) || clientId.Length > 200))
            throw new ArgumentException("Empresa, cliente ou evento de negócio inválido.");
        var secret = configuration["Communications:RecipientHashKey"];
        if (secret is null || secret.Length < 32)
            throw new InvalidOperationException(
                "Configure Communications:RecipientHashKey com um segredo estável de pelo menos 32 caracteres.");
        channel = channel.Trim()
            .ToLowerInvariant();
        var contact = NormalizeRecipient(channel, recipient);

        string Hash(string scope, string value) => Convert.ToHexString(HMACSHA256.HashData(
            Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes($"{organizationId:N}:{scope}:{value}")));

        var recipientKey = Hash(channel, contact);
        var eventKey = Hash("event", businessEventId.Trim());
        var clientKey = clientId is null ? null : Hash("client", clientId.Trim());
        var id = Guid.NewGuid();

        // An independent autocommit statement survives caller rollback/crash. Database time and
        // exclusion constraints arbitrate concurrent processes; no read-then-write race or memory lock.
        await using var db = new AdminDbContext(options);
        var affected = await db.Database.ExecuteSqlInterpolatedAsync($"""
                                                                      WITH instant AS MATERIALIZED (SELECT clock_timestamp() AS now)
                                                                      INSERT INTO admin.communication_reservations
                                                                          ("Id", "OrganizationId", "Channel", "RecipientKey", "ClientKey", "EventKey", "ReservedAt", "BlockedUntil")
                                                                      SELECT {id}, {organizationId}, {channel}, {recipientKey}, {clientKey}, {eventKey},
                                                                          now, now + {MinimumIntervalSeconds} * interval '1 second' FROM instant
                                                                      ON CONFLICT DO NOTHING
                                                                      """, ct);
        return affected == 1;
    }

    public static string NormalizeRecipient(string channel, string recipient)
    {
        var value = recipient?.Trim() ?? "";
        if (channel == "sms")
        {
            value = string.Concat(value.Where(c => !char.IsWhiteSpace(c) && c is not ('-' or '(' or ')')));
            if (value.StartsWith("00", StringComparison.Ordinal)) value = "+" + value[2..];
            if (value.Length is < 9 or > 16 || value[0] != '+' || value[1] is < '1' or > '9'
                || value[1..]
                    .Any(c => c is < '0' or > '9'))
                throw new ArgumentException("Indique um número SMS internacional explícito.");
            return value;
        }

        if (channel == "email" && value.Length <= 254 && MailAddress.TryCreate(value, out var address)
            && address.Address == value && !value.Any(char.IsWhiteSpace))
            return value.ToLowerInvariant();
        throw new ArgumentException("Canal ou destinatário inválido.");
    }
}

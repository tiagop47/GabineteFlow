using System.Globalization;
using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Admin.Core.Services;
using GabineteFlow.Admin.Domain.Enums;
using GabineteFlow.Communications;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Infrastructure.Integrations;

public sealed class StoredSmsAccountSource(
    AdminDbContext database,
    IntegrationSecretProtection? secretProtection = null
) : ISmsAccountSource
{
    private const string ProductionEndpoint = "https://api.usendit.pt/v2/remoteusendit.asmx";
    private const string SandboxEndpoint = "https://apitest.usendit.pt/v2/remoteusendit.asmx";

    public async Task<IReadOnlyDictionary<string, string?>?> LoadAsync(
        Guid organizationId,
        CancellationToken ct
    )
    {
        if (organizationId == Guid.Empty)
            return null;

        var raw = await database
            .IntegrationConnections.AsNoTracking()
            .Where(x =>
                x.OrganizationId == organizationId
                && x.Provider == IntegrationProvider.USendit
                && x.Status != "Archived"
            )
            .OrderByDescending(x => x.CreatedAt)
            .ThenByDescending(x => x.Id)
            .Select(x => x.EncryptedConfiguration)
            .FirstOrDefaultAsync(ct);
        var account = IntegrationConfigSerializer.DeserializeUSendit(
            raw ?? "",
            organizationId,
            secretProtection
        );
        if (
            account is null
            || string.IsNullOrWhiteSpace(account.Username)
            || string.IsNullOrWhiteSpace(account.Password)
            || string.IsNullOrWhiteSpace(account.SenderName)
            || !PositiveWholeCredits(account.PricePerSegmentPortugal)
            || !PositiveWholeCredits(account.PricePerSegmentInternational)
            || account.DailyLimitOrg <= 0
            || account.DailyLimitPlatform <= 0
        )
            return null;

        var mode = account.Mode?.Trim();
        var endpoint = string.IsNullOrWhiteSpace(account.Endpoint)
            ? string.Equals(mode, "Live", StringComparison.OrdinalIgnoreCase)
                ? ProductionEndpoint
                : SandboxEndpoint
            : account.Endpoint.Trim();
        var expectedEndpoint = string.Equals(mode, "Live", StringComparison.OrdinalIgnoreCase)
            ? ProductionEndpoint
            : SandboxEndpoint;
        if (
            !new[] { "Off", "Sandbox", "Live" }.Contains(mode, StringComparer.OrdinalIgnoreCase)
            || !string.Equals(endpoint, expectedEndpoint, StringComparison.OrdinalIgnoreCase)
        )
            return null;

        return new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["USendit:Username"] = account.Username,
            ["USendit:Password"] = account.Password,
            ["USendit:Sender"] = account.SenderName,
            ["USendit:Endpoint"] = endpoint,
            ["USendit:CreditsPerSegmentPortugal"] = account.PricePerSegmentPortugal.ToString(
                "0",
                CultureInfo.InvariantCulture
            ),
            ["USendit:CreditsPerSegmentInternational"] = account.PricePerSegmentInternational.ToString(
                "0",
                CultureInfo.InvariantCulture
            ),
            ["Communications:Delivery:Mode"] = mode,
            ["Communications:Limits:SmsCreditsPerOrganizationPerDay"] = account.DailyLimitOrg.ToString(
                CultureInfo.InvariantCulture
            ),
            ["Communications:Limits:SmsCreditsPlatformPerDay"] = account.DailyLimitPlatform.ToString(
                CultureInfo.InvariantCulture
            ),
        };
    }

    private static bool PositiveWholeCredits(decimal value) =>
        value > 0 && value <= int.MaxValue && decimal.Truncate(value) == value;
}

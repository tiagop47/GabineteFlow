using GabineteFlow.Infrastructure;

namespace GabineteFlow.Application.Tests.Unitarios;

public sealed class PortalMailboxTests
{
    [Fact]
    public void Account_names_preserve_the_verified_local_part_and_establishment()
    {
        var clinic = Guid.NewGuid();
        var key = Guid.NewGuid().ToString("N");
        var account = PatientPortalIdentity.AccountName(clinic, "Ana@example.invalid", key);
        Assert.Equal(account, PatientPortalIdentity.AccountName(clinic, "Ana@EXAMPLE.INVALID", key));
        Assert.NotEqual(account, PatientPortalIdentity.AccountName(clinic, "ana@example.invalid", key));
        Assert.NotEqual(
            account,
            PatientPortalIdentity.AccountName(Guid.NewGuid(), "Ana@example.invalid", key)
        );
    }
}

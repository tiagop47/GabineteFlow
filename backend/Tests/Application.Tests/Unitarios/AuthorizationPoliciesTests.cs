using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Security;
using GabineteFlow.Application.Signing;

namespace GabineteFlow.Application.Tests.Unitarios;

public sealed class AuthorizationPoliciesTests
{
    private static EstablishmentExecutionContext Context(
        string userRole,
        string organizationRole = "Member",
        string userId = "user-1"
    )
    {
        return new EstablishmentExecutionContext(
            Guid.NewGuid(),
            Guid.NewGuid(),
            userId,
            userRole,
            new HashSet<string>(["Core"]),
            organizationRole
        );
    }

    [Fact]
    public void SigningPolicy_RequireLeader_allows_leader_and_rejects_non_leader()
    {
        SigningPolicy.RequireLeader(Context("Admin", "Leader"));

        Assert.Throws<UnauthorizedAccessException>(() => SigningPolicy.RequireLeader(Context("Admin")));
        Assert.Throws<UnauthorizedAccessException>(() => SigningPolicy.RequireLeader(Context("Reception")));
    }

    [Fact]
    public void SigningPolicy_RequireIssuer_allows_admin_reception_or_leader_and_rejects_practitioner()
    {
        SigningPolicy.RequireIssuer(Context("Admin"));
        SigningPolicy.RequireIssuer(Context("Reception"));
        SigningPolicy.RequireIssuer(Context("Practitioner", "Leader"));

        Assert.Throws<UnauthorizedAccessException>(() =>
            SigningPolicy.RequireIssuer(Context("Practitioner"))
        );
    }

    [Fact]
    public void SigningPolicy_CanUsePin_and_RequirePinManager_enforce_organization_rules()
    {
        Assert.True(SigningPolicy.CanUsePin(Context("Admin")));
        Assert.True(SigningPolicy.CanUsePin(Context("Reception")));
        Assert.True(SigningPolicy.CanUsePin(Context("Practitioner", "Leader")));
        Assert.False(SigningPolicy.CanUsePin(Context("Practitioner")));

        SigningPolicy.RequirePinManager(Context("Admin", "Leader", "leader-1"), "other-user");
        SigningPolicy.RequirePinManager(Context("Reception", "Member", "self-1"), "self-1");

        Assert.Throws<UnauthorizedAccessException>(() =>
            SigningPolicy.RequirePinManager(Context("Admin", "Member", "admin-1"), "other-user")
        );
    }

    [Fact]
    public void TeamAuthorizationPolicy_RequireOrganizationLeader_allows_leader_and_rejects_others()
    {
        var leader = Context("Admin", "Leader");
        Assert.Same(leader, TeamAuthorizationPolicy.RequireOrganizationLeader(leader));

        Assert.Throws<UnauthorizedAccessException>(() =>
            TeamAuthorizationPolicy.RequireOrganizationLeader(null)
        );
        Assert.Throws<UnauthorizedAccessException>(() =>
            TeamAuthorizationPolicy.RequireOrganizationLeader(Context("Admin"))
        );
    }
}

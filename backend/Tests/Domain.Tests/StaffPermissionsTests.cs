using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Domain.Tests;

public sealed class StaffPermissionsTests
{
    private static StaffMember Member()
    {
        return new StaffMember(Guid.NewGuid(), "user-1", "Marta Lopes");
    }

    [Fact]
    public void New_member_has_no_grants_so_only_their_own_agenda()
    {
        var member = Member();
        Assert.Empty(member.Permissions);
        Assert.False(member.Has(StaffPermissions.TeamAgenda));
    }

    [Fact]
    public void Grants_are_deduplicated_and_bump_the_version()
    {
        var member = Member();
        var version = member.Version;
        member.SetPermissions([StaffPermissions.TeamAgenda, StaffPermissions.TeamAgenda]);
        Assert.Equal([StaffPermissions.TeamAgenda], member.Permissions);
        Assert.True(member.Has(StaffPermissions.TeamAgenda));
        Assert.Equal(version + 1, member.Version);
    }

    [Fact]
    public void Empty_or_null_revokes_everything()
    {
        var member = Member();
        member.SetPermissions([StaffPermissions.TeamAgenda]);
        member.SetPermissions(null);
        Assert.Empty(member.Permissions);
    }

    [Fact]
    public void Billed_team_agenda_is_grantable_alone_or_with_the_full_team_agenda()
    {
        var member = Member();
        member.SetPermissions([StaffPermissions.TeamAgendaBilled]);
        Assert.True(member.Has(StaffPermissions.TeamAgendaBilled));
        Assert.False(member.Has(StaffPermissions.TeamAgenda));
        member.SetPermissions([StaffPermissions.TeamAgendaBilled, StaffPermissions.TeamAgenda]);
        Assert.Equal([StaffPermissions.TeamAgenda, StaffPermissions.TeamAgendaBilled], member.Permissions);
    }

    [Theory]
    [InlineData("Finance.Everything")]
    [InlineData("agenda.team")]
    [InlineData("")]
    public void Unknown_permission_is_rejected_and_nothing_changes(string permission)
    {
        var member = Member();
        member.SetPermissions([StaffPermissions.TeamAgenda]);
        var version = member.Version;
        Assert.Throws<DomainException>(() => member.SetPermissions([permission]));
        Assert.Equal([StaffPermissions.TeamAgenda], member.Permissions);
        Assert.Equal(version, member.Version);
    }
}

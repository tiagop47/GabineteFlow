using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GabineteFlow.Application.Dtos;

namespace GabineteFlow.Api.Integration.Tests;

public sealed partial class SigningTests
{
    [PostgresFact]
    public async Task Leader_cannot_set_an_exit_pin_for_a_practitioner()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var practitioner = await Employee(world, leader, "Practitioner");

        using var denied = await Send(
            leader,
            HttpMethod.Put,
            $"/api/team/members/{practitioner.Id}/pin",
            new { pin = "2468" }
        );
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        var problem = await denied.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains("receção", problem.GetProperty("title").GetString());
    }

    [PostgresFact]
    public async Task Auth_me_omits_pin_status_after_the_member_loses_the_reception_role()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var reception = await Employee(world, leader, "Reception");
        var pinPath = $"/api/team/members/{reception.Id}/pin";
        using var set = await Send(leader, HttpMethod.Put, pinPath, new { pin = "2468" });
        Assert.Equal(HttpStatusCode.NoContent, set.StatusCode);

        using var employee = await Login(world, reception.Username);
        var before = await employee.GetFromJsonAsync<JsonElement>("/api/auth/me");
        Assert.True(before.GetProperty("hasSigningPin").GetBoolean());

        var members = await leader.GetFromJsonAsync<PagedResult<TeamMemberView>>("/api/team/members");
        var member = members!.Items.Single(m => m.Id == reception.Id);
        var version = Assert.Single(member.Assignments).Version;
        using var changed = await Send(
            leader,
            HttpMethod.Put,
            $"/api/team/members/{reception.Id}/assignments/{world.Clinic}",
            new AssignTeamMember("Practitioner", Version: version, CreateNewProfile: true)
        );
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);

        var after = await employee.GetFromJsonAsync<JsonElement>("/api/auth/me");
        Assert.Equal("Practitioner", Assert.Single(after.GetProperty("roles").EnumerateArray()).GetString());
        Assert.False(after.TryGetProperty("hasSigningPin", out _));

        using var removed = await Send(leader, HttpMethod.Delete, pinPath);
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
    }

    [PostgresFact]
    public async Task Team_members_report_who_can_hold_a_signing_pin()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var leaderMember = await LeaderMember(leader);
        var reception = await Employee(world, leader, "Reception");
        var practitioner = await Employee(world, leader, "Practitioner");

        var members = await leader.GetFromJsonAsync<PagedResult<TeamMemberView>>("/api/team/members");
        Assert.True(members!.Items.Single(m => m.Id == leaderMember).CanHoldSigningPin);
        Assert.True(members.Items.Single(m => m.Id == reception.Id).CanHoldSigningPin);
        Assert.False(members.Items.Single(m => m.Id == practitioner.Id).CanHoldSigningPin);

        // Deactivating the member clears the flag on the single-member view too.
        var receptionMember = members.Items.Single(m => m.Id == reception.Id);
        using var disabled = await Send(
            leader,
            HttpMethod.Put,
            $"/api/team/members/{reception.Id}",
            new UpdateTeamMember(
                receptionMember.Name,
                false,
                receptionMember.TransferBufferMinutes,
                receptionMember.Version
            )
        );
        Assert.Equal(HttpStatusCode.OK, disabled.StatusCode);
        var view = await disabled.Content.ReadFromJsonAsync<TeamMemberView>();
        Assert.False(view!.Active);
        Assert.False(view.CanHoldSigningPin);
    }
}

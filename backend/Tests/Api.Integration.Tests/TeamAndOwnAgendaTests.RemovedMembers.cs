using System.Net;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Infrastructure;
using GabineteFlow.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace GabineteFlow.Api.Integration.Tests;

public sealed partial class TeamAndOwnAgendaTests
{
    [PostgresFact]
    public async Task Removed_member_rejects_all_team_changes_after_audit_retention()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var (member, _, _) = await Employee(world, leader);
        var endpoint = $"/api/team/members/{member.Id}";
        var assignment = $"{endpoint}/assignments/{world.Clinic}";
        using var removed = await Send(leader, HttpMethod.Delete, endpoint);
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);

        var services = fixture.Factory.Services;
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var removalAudit = db.AuditEntries.Where(x =>
            x.ClinicId == world.Clinic && x.ResourceId == member.Id && x.Action == "Team.MemberDeleted"
        );
        var expiredAt = DateTimeOffset.UtcNow.AddDays(-2);
        Assert.Equal(1, await removalAudit.ExecuteUpdateAsync(x => x.SetProperty(a => a.At, expiredAt)));
        using var retention = new DataRetentionService(
            services.GetRequiredService<IServiceScopeFactory>(),
            new ConfigurationBuilder()
                .AddInMemoryCollection([new KeyValuePair<string, string?>("Retention:AuditDays", "1")])
                .Build(),
            TimeProvider.System,
            NullLogger<DataRetentionService>.Instance
        );
        await retention.RunOnceAsync(default);
        Assert.False(await removalAudit.AnyAsync());

        var version = member.Version + 1;
        var assignmentVersion = Assert.Single(member.Assignments).Version + 1;
        using var reactivated = await Send(
            leader,
            HttpMethod.Put,
            endpoint,
            new UpdateTeamMember(member.Name, true, 0, version)
        );
        using var renamed = await Send(
            leader,
            HttpMethod.Put,
            endpoint,
            new UpdateTeamMember("Outro nome", false, 0, version)
        );
        using var permissions = await Send(
            leader,
            HttpMethod.Put,
            $"{endpoint}/permissions",
            new SetTeamMemberPermissions([StaffPermissions.TeamAgenda], version)
        );
        using var reassigned = await Send(
            leader,
            HttpMethod.Put,
            assignment,
            new AssignTeamMember("Reception", Version: assignmentVersion)
        );
        using var revoked = await Send(
            leader,
            HttpMethod.Delete,
            $"{assignment}?version={assignmentVersion}"
        );
        Assert.All(
            new[] { reactivated, renamed, permissions, reassigned, revoked },
            response => Assert.Equal(HttpStatusCode.Conflict, response.StatusCode)
        );

        var stored = await db.StaffMembers.SingleAsync(x =>
            x.OrganizationId == world.Organization && x.Id == member.Id
        );
        Assert.False(stored.Active);
        Assert.NotNull(stored.RemovedAtUtc);
        Assert.Equal(member.Name, stored.Name);
        Assert.Empty(stored.Permissions);
        Assert.Equal(version, stored.Version);
    }
}

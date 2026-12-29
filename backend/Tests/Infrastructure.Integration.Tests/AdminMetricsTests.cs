using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GabineteFlow.Infrastructure.Integration.Tests;

// Admin metrics read the real clinic tables (same database); nothing is synthesized.
public sealed class AdminMetricsTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [PostgresFact]
    public async Task Daily_series_and_organization_activity_count_only_real_rows_in_the_window()
    {
        Guid organization;
        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            organization = await db
                .ClinicOrganizations.Where(x => x.ClinicId == fixture.ClinicId)
                .Select(x => x.OrganizationId)
                .SingleAsync();
        }

        await using var admin = new AdminDbContext(
            new DbContextOptionsBuilder<AdminDbContext>().UseNpgsql(fixture.Connection).Options
        );
        var repository = new AdminRepository(admin);
        var now = DateTimeOffset.UtcNow;
        var before = await repository.GetRealDailyTelemetryPointsAsync(organization, 30, default);
        var activityBefore = (await repository.GetOrganizationActivityAsync(now, default)).GetValueOrDefault(
            organization
        );

        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            foreach (var daysAgo in new[] { 0, 0, 0, 10, 10, 40 })
            {
                db.AuditEntries.Add(
                    new AuditEntry(
                        fixture.ClinicId,
                        "metrics-test",
                        "Metrics.Probe",
                        Guid.NewGuid(),
                        now.AddDays(-daysAgo)
                    )
                );
            }

            await db.SaveChangesAsync();
        }

        var after = await repository.GetRealDailyTelemetryPointsAsync(organization, 30, default);
        Assert.Equal(30, after.Count);
        Assert.Equal(DateOnly.FromDateTime(now.UtcDateTime), after[^1].Date);
        Assert.Equal(3, after[^1].AuditActionsCount - before[^1].AuditActionsCount);
        Assert.Equal(2, after[^11].AuditActionsCount - before[^11].AuditActionsCount);
        // The entry 40 days ago is outside the window.
        Assert.Equal(5, after.Sum(p => p.AuditActionsCount) - before.Sum(p => p.AuditActionsCount));
        Assert.Equal(
            after.Select(p => p.AuditActionsCount),
            (await repository.GetRealDailyTelemetryPointsAsync(null, 30, default)).Select(p =>
                p.AuditActionsCount
            )
        );

        var activity = (await repository.GetOrganizationActivityAsync(now, default))[organization];
        Assert.Equal(3, activity.ActionsLast7Days - (activityBefore?.ActionsLast7Days ?? 0));
        Assert.True(activity.ActiveDaysLast30 >= 2);
        Assert.True(activity.LastActivityAt >= now.AddSeconds(-1));

        var (size, connections) = await repository.GetPostgresOperationalMetricsAsync(default);
        Assert.True(size > 0 && connections > 0);
    }
}

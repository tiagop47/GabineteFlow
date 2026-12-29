using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Admin.Domain.Enums;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Security;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Persistence.Postgres;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace GabineteFlow.Infrastructure.Services;

/// <summary>
///     Shared transactional scope for organization-leader team and establishment operations spanning
///     operational and admin schemas on the same database connection.
/// </summary>
internal sealed class TeamAdminScope(
    ApplicationDbContext db,
    ICallerContextAccessor caller,
    TimeProvider clock
)
{
    public EstablishmentExecutionContext Workspace =>
        TeamAuthorizationPolicy.RequireOrganizationLeader(caller.CurrentTenant);

    public async Task<AdminDbContext> AdminAsync(CancellationToken ct)
    {
        var admin = new AdminDbContext(
            new DbContextOptionsBuilder<AdminDbContext>().UseNpgsql(db.Database.GetDbConnection()).Options
        );
        try
        {
            if (db.Database.CurrentTransaction is { } transaction)
            {
                await admin.Database.UseTransactionAsync(transaction.GetDbTransaction(), ct);
            }

            var tenant = Workspace;
            if (
                !await admin.OrganizationLeaders.AnyAsync(
                    x => x.OrganizationId == tenant.OrganizationId && x.UserId == tenant.UserId && x.Active,
                    ct
                )
                || !await admin.Organizations.AnyAsync(
                    x => x.Id == tenant.OrganizationId && x.Status == OrganizationStatus.Active,
                    ct
                )
            )
            {
                throw new UnauthorizedAccessException("A liderança da organização já não está ativa.");
            }

            return admin;
        }
        catch
        {
            await admin.DisposeAsync();
            throw;
        }
    }

    public async Task<Subscription> LockOrganizationAsync(AdminDbContext admin, CancellationToken ct)
    {
        var organizationId = Workspace.OrganizationId;
        var sub =
            await admin
                .Subscriptions.Where(x => x.OrganizationId == organizationId)
                .ForUpdate()
                .SingleOrDefaultAsync(ct)
            ?? throw new UnauthorizedAccessException("A organização não tem subscrição.");
        if (!sub.IsOperational(clock.GetUtcNow()))
        {
            throw new UnauthorizedAccessException("A subscrição não permite esta operação.");
        }

        return sub;
    }

    public void Audit(string action, Guid id)
    {
        db.AuditEntries.Add(
            new AuditEntry(Workspace.EstablishmentId, Workspace.UserId, action, id, clock.GetUtcNow())
        );
    }
}

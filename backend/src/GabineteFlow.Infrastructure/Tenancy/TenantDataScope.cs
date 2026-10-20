using GabineteFlow.Application.Dtos;
using Microsoft.AspNetCore.Http;

namespace GabineteFlow.Infrastructure.Tenancy;

/// <summary>Organization resolved for a single-clinic (Tenancy:Enabled=false) request.</summary>
public sealed record LegacyTenantScope(Guid OrganizationId);

/// <summary>Decides which organization's rows an <see cref="ApplicationDbContext"/> may read or write.
/// Requests are fail-closed: an HTTP request without a resolved tenant sees no tenant rows.
/// Code outside a request (CLI, startup, tests) runs as system unless it opts into an organization.</summary>
public sealed class TenantDataScope(IHttpContextAccessor http)
    : GabineteFlow.Communications.ICommunicationsTenantScope
{
    private Override? current;

    /// <summary>null = unrestricted system access; <see cref="Guid.Empty"/> = no tenant (matches no rows).</summary>
    public Guid? OrganizationId
    {
        get
        {
            if (current is not null)
                return current.OrganizationId;
            var context = http.HttpContext;
            if (context is null)
                return null;
            return context.Features.Get<TenantExecutionContext>()?.OrganizationId
                ?? context.Features.Get<LegacyTenantScope>()?.OrganizationId
                ?? Guid.Empty;
        }
    }

    /// <summary>Unrestricted access for operations that legitimately cross tenants
    /// (anonymous account recovery, provisioning). Keep the block as small as possible.</summary>
    public IDisposable BeginSystem() => Push(null);

    /// <summary>Restricts work without an HTTP tenant (future workers) to one organization.</summary>
    public IDisposable BeginOrganization(Guid organizationId) =>
        Push(
            organizationId == Guid.Empty
                ? throw new ArgumentException("Organização inválida.", nameof(organizationId))
                : organizationId
        );

    private Override Push(Guid? organizationId) => current = new(this, current, organizationId);

    private sealed class Override(TenantDataScope owner, Override? previous, Guid? organizationId)
        : IDisposable
    {
        public Guid? OrganizationId { get; } = organizationId;

        public void Dispose()
        {
            if (owner.current == this)
                owner.current = previous;
        }
    }
}

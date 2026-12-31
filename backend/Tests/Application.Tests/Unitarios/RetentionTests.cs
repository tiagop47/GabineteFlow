using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Application.Tests.Unitarios;

public sealed class RetentionTests
{
    [Theory]
    [InlineData(nameof(Clinic))]
    [InlineData(nameof(Patient))]
    [InlineData(nameof(StaffMember))]
    [InlineData(nameof(AppUser))]
    [InlineData(nameof(AuditEntry))]
    public async Task Physical_deletion_is_blocked_in_all_save_overloads(string recordType)
    {
        var organization = Guid.NewGuid();
        object record = recordType switch
        {
            nameof(Clinic) => new Clinic(Guid.NewGuid(), "Clinic"),
            nameof(Patient) => new Patient(organization, "Patient", DateTimeOffset.UtcNow),
            nameof(StaffMember) => new StaffMember(organization, "employee", "Employee"),
            nameof(AppUser) => new AppUser
            {
                Id = "employee",
                UserName = "employee",
                ClinicId = Guid.NewGuid(),
            },
            nameof(AuditEntry) => new AuditEntry(
                Guid.NewGuid(),
                "operator",
                "Created",
                Guid.NewGuid(),
                DateTimeOffset.UtcNow
            ),
            _ => throw new ArgumentOutOfRangeException(nameof(recordType)),
        };
        await using var db = new ApplicationDbContext(
            new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseNpgsql("Host=unused;Database=unused;Username=unused")
                .Options
        );
        db.Attach(record);
        db.Remove(record);
        Assert.Throws<DomainException>(() => db.SaveChanges());
        Assert.Throws<DomainException>(() => db.SaveChanges(false));
        await Assert.ThrowsAsync<DomainException>(() => db.SaveChangesAsync());
        await Assert.ThrowsAsync<DomainException>(() => db.SaveChangesAsync(false));
    }

    [Fact]
    public async Task Audit_cannot_be_rewritten()
    {
        await using var db = new ApplicationDbContext(
            new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseNpgsql("Host=unused;Database=unused;Username=unused")
                .Options
        );
        var entry = new AuditEntry(
            Guid.NewGuid(),
            "operator",
            "Created",
            Guid.NewGuid(),
            DateTimeOffset.UtcNow
        );
        db.Attach(entry);
        db.Entry(entry).Property(x => x.ActorId).CurrentValue = "someone-else";
        Assert.Throws<DomainException>(() => db.SaveChanges());
        await Assert.ThrowsAsync<DomainException>(() => db.SaveChangesAsync());
    }
}

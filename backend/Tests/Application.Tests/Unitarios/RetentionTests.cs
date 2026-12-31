using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Application.Tests.Unitarios;

public sealed class RetentionTests
{
    public static TheoryData<object> Records()
    {
        var organization = Guid.NewGuid();
        return new TheoryData<object>
        {
            new Clinic(Guid.NewGuid(), "Clinic"),
            new Patient(organization, "Patient", DateTimeOffset.UtcNow),
            new StaffMember(organization, "employee", "Employee"),
            new AppUser
            {
                Id = "employee",
                UserName = "employee",
                ClinicId = Guid.NewGuid(),
            },
            new AuditEntry(Guid.NewGuid(), "operator", "Created", Guid.NewGuid(), DateTimeOffset.UtcNow),
        };
    }

    [Theory]
    [MemberData(nameof(Records))]
    public async Task Physical_deletion_is_blocked_in_all_save_overloads(object record)
    {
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

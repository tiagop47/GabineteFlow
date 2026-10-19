using GabineteFlow.Admin.Core.Persistence;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Admin.Tests.Services;

public sealed class AdminModelTests
{
    [Fact]
    public void Administrative_model_has_no_unmigrated_schema_changes()
    {
        using var db = new AdminDbContext(
            new DbContextOptionsBuilder<AdminDbContext>()
                .UseNpgsql("Host=localhost;Database=model_validation;Username=unused")
                .Options
        );
        Assert.False(db.Database.HasPendingModelChanges());
    }
}

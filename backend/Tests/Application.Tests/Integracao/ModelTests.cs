using GabineteFlow.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Application.Tests.Integracao;

public sealed class ModelTests
{
    [Fact]
    public void Refactored_model_matches_existing_migrations_without_schema_changes()
    {
        using var db = new ApplicationDbContext(
            new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseNpgsql("Host=localhost;Database=model_validation;Username=unused")
                .Options
        );
        Assert.False(db.Database.HasPendingModelChanges());
        Assert.Contains(db.Database.GetMigrations(), name => name.EndsWith("_EditableCatalogs"));
    }
}

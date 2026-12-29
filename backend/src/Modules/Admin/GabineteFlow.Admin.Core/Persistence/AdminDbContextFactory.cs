using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace GabineteFlow.Admin.Core.Persistence;

// Migration generation needs only a provider and model, never production credentials.
public sealed class AdminDbContextFactory : IDesignTimeDbContextFactory<AdminDbContext>
{
    public AdminDbContext CreateDbContext(string[] args)
    {
        return new AdminDbContext(
            new DbContextOptionsBuilder<AdminDbContext>()
                .UseNpgsql(
                    Environment.GetEnvironmentVariable("ConnectionStrings__Admin")
                        ?? "Host=localhost;Database=gabineteflow_design;Username=unused"
                )
                .Options
        );
    }
}

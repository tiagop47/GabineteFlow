using GabineteFlow.Admin.Core.Persistence;

namespace GabineteFlow.Admin.Api;

public static class AdminDevelopmentStartup
{
    // Never merge tenants, mutate ownership, delete access, change commercial plans
    // or disable integrity constraints during startup. Provisioning is explicit.
    public static Task SyncAndSeedAsync(AdminDbContext adminDb)
    {
        return Task.CompletedTask;
    }
}

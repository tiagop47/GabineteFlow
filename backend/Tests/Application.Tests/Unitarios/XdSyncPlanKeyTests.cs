using GabineteFlow.Infrastructure.Security;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;

namespace GabineteFlow.Application.Tests.Unitarios;

public sealed class XdSyncPlanKeyTests
{
    [Fact]
    public void PersistedPlanKeySurvivesAcrossProviderInstances()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"gf-xd-plan-key-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var protection = DataProtectionProvider.Create(new DirectoryInfo(tempDir));
            var config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["DataProtection:Path"] = tempDir })
                .Build();

            var first = new PersistedXdSyncPlanKeyProvider(protection, config, tempDir).GetKey();
            var second = new PersistedXdSyncPlanKeyProvider(protection, config, tempDir).GetKey();

            Assert.Equal(32, first.Length);
            Assert.Equal(first, second);
            Assert.True(File.Exists(Path.Combine(tempDir, "xd-sync-plan.key")));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void ConfiguredPlanKeyOverridesFileStorage()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"gf-xd-plan-cfg-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var protection = DataProtectionProvider.Create(new DirectoryInfo(tempDir));
            var config = new ConfigurationBuilder()
                .AddInMemoryCollection(
                    new Dictionary<string, string?>
                    {
                        ["DataProtection:Path"] = tempDir,
                        ["XdSync:PlanKey"] = "shared-secret-key-for-multi-instance-xd-sync",
                    }
                )
                .Build();

            var first = new PersistedXdSyncPlanKeyProvider(protection, config, tempDir).GetKey();
            var second = new PersistedXdSyncPlanKeyProvider(protection, config, tempDir).GetKey();

            Assert.Equal(32, first.Length);
            Assert.Equal(first, second);
            Assert.False(File.Exists(Path.Combine(tempDir, "xd-sync-plan.key")));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }
}

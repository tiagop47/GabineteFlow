using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Admin.Core.Services;
using GabineteFlow.Admin.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Npgsql;

namespace GabineteFlow.Admin.Tests.Services;

public sealed class PlatformErrorRetentionTests
{
    [AdminPostgresFact]
    public async Task Purge_uses_configured_age_in_batches_for_resolved_and_unresolved_errors()
    {
        var database = "gabineteflow_test_err_ret_" + Guid.NewGuid().ToString("N");
        var server = TestPostgres.ConnectionString!;
        var connection = new NpgsqlConnectionStringBuilder(server) { Database = database, Pooling = false };
        var options = new DbContextOptionsBuilder<AdminDbContext>()
            .UseNpgsql(connection.ConnectionString)
            .Options;
        try
        {
            await using var services = new ServiceCollection()
                .AddDbContext<AdminDbContext>(options => options.UseNpgsql(connection.ConnectionString))
                .BuildServiceProvider();
            var now = new DateTimeOffset(2031, 1, 1, 12, 0, 0, TimeSpan.Zero);
            var clock = new Mock<TimeProvider>();
            clock.Setup(x => x.GetUtcNow()).Returns(now);
            var config = new ConfigurationBuilder()
                .AddInMemoryCollection(
                    new Dictionary<string, string?> { ["Retention:PlatformErrorDays"] = "15" }
                )
                .Build();
            var service = new PlatformErrorRetentionService(
                services.GetRequiredService<IServiceScopeFactory>(),
                config,
                clock.Object,
                NullLogger<PlatformErrorRetentionService>.Instance
            );
            await using var scope = services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AdminDbContext>();
            await db.Database.MigrateAsync();
            var old = Enumerable
                .Range(0, 5001)
                .Select(i =>
                {
                    var error = new PlatformError("Fixture", "Exception", null, "/fixture", "GET");
                    if (i % 2 == 0)
                    {
                        error.MarkAsResolved("fixture", null);
                    }

                    db.Add(error);
                    db.Entry(error).Property(x => x.CreatedAt).CurrentValue = now.AddDays(-16);
                    return error;
                })
                .ToArray();
            var boundary = new PlatformError("Boundary", "Exception", null, "/fixture", "GET");
            var recent = new PlatformError("Recent", "Exception", null, "/fixture", "GET");
            db.AddRange(boundary, recent);
            db.Entry(boundary).Property(x => x.CreatedAt).CurrentValue = now.AddDays(-15);
            db.Entry(recent).Property(x => x.CreatedAt).CurrentValue = now.AddDays(-14);
            await db.SaveChangesAsync();

            Assert.Equal(old.Length, await service.RunOnceAsync(default));
            Assert.Equal(0, await service.RunOnceAsync(default));
            var remaining = await db.PlatformErrors.AsNoTracking().Select(x => x.Id).ToListAsync();
            Assert.Equal(2, remaining.Count);
            Assert.Contains(boundary.Id, remaining);
            Assert.Contains(recent.Id, remaining);
            config["Retention:PlatformErrorDays"] = "0";
            Assert.Equal(90, service.RetentionDays);
        }
        finally
        {
            await using var cleanup = new AdminDbContext(options);
            await cleanup.Database.EnsureDeletedAsync();
        }
    }
}

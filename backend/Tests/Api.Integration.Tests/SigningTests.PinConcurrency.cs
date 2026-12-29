using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GabineteFlow.Infrastructure;
using GabineteFlow.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GabineteFlow.Api.Integration.Tests;

public sealed partial class SigningTests
{
    [PostgresFact]
    public async Task Removing_a_pin_after_a_queued_reset_leaves_no_pin()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var member = await LeaderMember(leader);
        var me = await leader.GetFromJsonAsync<JsonElement>("/api/auth/me");
        var pinPath = $"/api/team/members/{member}/pin";

        await using var scope = world.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync();
        await StaffConcurrency.LockAsync(db, me.GetProperty("organizationId").GetGuid(), member, default);

        var reset = Send(leader, HttpMethod.Put, pinPath, new { pin = "2468" });
        await WaitForPinOperationAsync(db, reset, 1);
        var remove = Send(leader, HttpMethod.Delete, pinPath);
        await WaitForPinOperationAsync(db, remove, 2);
        await transaction.CommitAsync();

        using var set = await reset;
        using var removed = await remove;
        Assert.Equal(HttpStatusCode.NoContent, set.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        me = await leader.GetFromJsonAsync<JsonElement>("/api/auth/me");
        Assert.False(me.GetProperty("hasSigningPin").GetBoolean());
    }

    [PostgresFact]
    public async Task Unlock_after_a_queued_pin_reset_refuses_the_previous_pin()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var member = await LeaderMember(leader);
        var me = await leader.GetFromJsonAsync<JsonElement>("/api/auth/me");
        var pinPath = $"/api/team/members/{member}/pin";
        using var initialPin = await Send(leader, HttpMethod.Put, pinPath, new { pin = "135790" });
        Assert.Equal(HttpStatusCode.NoContent, initialPin.StatusCode);
        var patient = await Patient(leader);
        var (id, secret) = await CreateRequest(leader, patient);
        using var tablet = await OpenedTablet(world, id, secret);

        await using var scope = world.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync();
        await StaffConcurrency.LockAsync(db, me.GetProperty("organizationId").GetGuid(), member, default);

        var reset = Send(leader, HttpMethod.Put, pinPath, new { pin = "2468" });
        await WaitForPinOperationAsync(db, reset, 1);
        var unlock = SendSigning(tablet, "/api/signing/session/unlock", new { pin = "135790" });
        await WaitForPinOperationAsync(db, unlock, 2);
        await transaction.CommitAsync();

        using var set = await reset;
        using var refused = await unlock;
        Assert.Equal(HttpStatusCode.NoContent, set.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        using var unlocked = await SendSigning(tablet, "/api/signing/session/unlock", new { pin = "2468" });
        Assert.Equal(HttpStatusCode.NoContent, unlocked.StatusCode);
    }

    [PostgresFact]
    public async Task Malformed_pin_is_rejected_while_a_pin_change_holds_the_staff_lock()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var member = await LeaderMember(leader);
        var me = await leader.GetFromJsonAsync<JsonElement>("/api/auth/me");
        await using var scope = world.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync();
        await StaffConcurrency.LockAsync(db, me.GetProperty("organizationId").GetGuid(), member, default);

        var attempt = Send(leader, HttpMethod.Put, $"/api/team/members/{member}/pin", new { pin = "12" });
        await WaitForPinOperationAsync(db, attempt, 1);
        var rejectedWithoutWaiting = attempt.IsCompletedSuccessfully;
        await transaction.CommitAsync();

        using var response = await attempt;
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.True(rejectedWithoutWaiting);
    }

    // Queue two HTTP requests behind an open transaction without depending on thread timing.
    private static async Task WaitForPinOperationAsync(ApplicationDbContext db, Task response, int waiters)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (
            !response.IsCompleted
            && await db
                .Database.SqlQueryRaw<int>(
                    """
                    SELECT count(*)::int AS "Value"
                    FROM pg_locks held
                    JOIN pg_locks waiter USING (locktype, database, classid, objid, objsubid)
                    WHERE held.pid = pg_backend_pid() AND held.locktype = 'advisory'
                      AND held.granted AND NOT waiter.granted
                    """
                )
                .SingleAsync(timeout.Token) < waiters
        )
        {
            await Task.Delay(20, timeout.Token);
        }
    }
}

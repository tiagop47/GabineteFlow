using GabineteFlow.Api.Middleware;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace GabineteFlow.Application.Tests.Unitarios;

// A transient database failure must never look like a scheduling conflict to the user, and an unexpected
// write error must stay visible as a server error instead of hiding behind 409.
public sealed class ExcecoesMiddlewareTests
{
    [Theory]
    [InlineData("40P01", 503)] // deadlock detected
    [InlineData("40001", 503)] // serialization failure
    [InlineData("23P01", 409)] // exclusion constraint: overlapping booking
    [InlineData("23505", 409)] // unique violation: e.g. idempotency key
    [InlineData("22001", 500)] // string too long: a bug, not a conflict
    public async Task Database_write_failures_are_classified_by_sql_state(string sqlState, int expected)
    {
        var failure = new DbUpdateException(
            "save failed",
            new PostgresException("failure", "ERROR", "ERROR", sqlState)
        );
        var context = await Run(failure);
        Assert.Equal(expected, context.Response.StatusCode);
        Assert.Equal(expected == 503 ? "1" : "", context.Response.Headers.RetryAfter.ToString());
    }

    [Fact]
    public async Task Deadlock_while_waiting_for_a_lock_outside_save_changes_is_transient()
    {
        var context = await Run(new PostgresException("deadlock detected", "ERROR", "ERROR", "40P01"));
        Assert.Equal(503, context.Response.StatusCode);
    }

    private static async Task<DefaultHttpContext> Run(Exception failure)
    {
        var context = new DefaultHttpContext
        {
            RequestServices = new ServiceCollection().AddLogging().BuildServiceProvider(),
        };
        context.Response.Body = new MemoryStream();
        var middleware = new ExcecoesMiddleware(_ => throw failure, NullLogger<ExcecoesMiddleware>.Instance);
        await middleware.InvokeAsync(context);
        return context;
    }
}

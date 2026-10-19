using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using GabineteFlow.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GabineteFlow.Application.Tests.Integracao;

public sealed class PasswordRecoveryTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private const string NewPassword = "New-Password-123!";

    private async Task<(string Id, string Username, string Token)> Account(bool confirmed = true)
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var username = "recovery-" + Guid.NewGuid().ToString("N");
        var user = new AppUser
        {
            UserName = username,
            ClinicId = fixture.ClinicId,
            Email = username + "@example.invalid",
            EmailConfirmed = confirmed,
        };
        Assert.True((await users.CreateAsync(user, fixture.Password)).Succeeded);
        Assert.True((await users.AddToRoleAsync(user, "Admin")).Succeeded);
        return (
            user.Id,
            username,
            WebEncoders.Base64UrlEncode(
                Encoding.UTF8.GetBytes(await users.GeneratePasswordResetTokenAsync(user))
            )
        );
    }

    private static async Task<HttpResponseMessage> Send(HttpClient client, string path, object body)
    {
        var csrf = await client.GetFromJsonAsync<JsonElement>("/api/auth/csrf");
        using var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = JsonContent.Create(body),
        };
        request.Headers.Add("X-CSRF-TOKEN", csrf.GetProperty("token").GetString());
        return await client.SendAsync(request);
    }

    private static object Reset(
        (string Id, string Username, string Token) account,
        string password = NewPassword
    ) =>
        new
        {
            userId = account.Id,
            token = account.Token,
            newPassword = password,
        };

    [PostgresFact]
    public async Task Disabled_requests_are_uniform_require_csrf_and_have_rate_limit_without_writes()
    {
        var account = await Account();
        using var client = fixture.Client();
        using var noCsrf = await client.PostAsJsonAsync(
            "/api/auth/forgot-password",
            new { email = "unknown@example.invalid" }
        );
        Assert.Equal(HttpStatusCode.BadRequest, noCsrf.StatusCode);
        // A rejected CSRF request also consumes one rate-limit attempt.
        using var first = await Send(
            client,
            "/api/auth/forgot-password",
            new { email = account.Username + "@example.invalid" }
        );
        using var unknown = await Send(
            client,
            "/api/auth/forgot-password",
            new { email = "unknown@example.invalid" }
        );
        Assert.Equal(HttpStatusCode.ServiceUnavailable, first.StatusCode);
        Assert.Equal(await first.Content.ReadAsStringAsync(), await unknown.Content.ReadAsStringAsync());
        Assert.Equal(
            "password_recovery_unavailable",
            (await first.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString()
        );
        Assert.True(first.Headers.CacheControl!.NoStore);
        Assert.Equal("no-referrer", Assert.Single(first.Headers.GetValues("Referrer-Policy")));
        for (var i = 0; i < 2; i++)
        {
            using var attempt = await Send(
                client,
                "/api/auth/forgot-password",
                new { email = "unknown@example.invalid" }
            );
        }
        using var limited = await Send(
            client,
            "/api/auth/forgot-password",
            new { email = "unknown@example.invalid" }
        );
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.NotNull(limited.Headers.RetryAfter);
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.False(
            await db.AuditEntries.AnyAsync(x =>
                x.ActorId == account.Id && x.Action == "Account.PasswordReset"
            )
        );
        Assert.False(await db.UserTokens.AnyAsync(x => x.UserId == account.Id));
    }

    [PostgresFact]
    public async Task Valid_reset_is_single_use_binds_account_and_revokes_previous_session()
    {
        var account = await Account();
        var other = await Account();
        using var oldSession = fixture.Client();
        using var login = await Send(
            oldSession,
            "/api/auth/login",
            new { username = account.Username, password = fixture.Password }
        );
        Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await oldSession.GetAsync("/api/auth/me")).StatusCode);
        using var anonymous = fixture.Client();
        using var wrongAccount = await Send(
            anonymous,
            "/api/auth/reset-password",
            new
            {
                userId = other.Id,
                token = account.Token,
                newPassword = NewPassword,
            }
        );
        Assert.Equal(HttpStatusCode.BadRequest, wrongAccount.StatusCode);
        using var success = await Send(anonymous, "/api/auth/reset-password", Reset(account));
        Assert.Equal(HttpStatusCode.NoContent, success.StatusCode);
        using var replay = await Send(
            anonymous,
            "/api/auth/reset-password",
            Reset(account, "Other-Password-123!")
        );
        Assert.Equal(HttpStatusCode.BadRequest, replay.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await oldSession.GetAsync("/api/auth/me")).StatusCode);
        using var newSession = fixture.Client();
        using var relogin = await Send(
            newSession,
            "/api/auth/login",
            new { username = account.Username, password = NewPassword }
        );
        Assert.Equal(HttpStatusCode.NoContent, relogin.StatusCode);
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var audit = Assert.Single(
            await db
                .AuditEntries.Where(x => x.ActorId == account.Id && x.Action == "Account.PasswordReset")
                .ToListAsync()
        );
        Assert.DoesNotContain(account.Token, JsonSerializer.Serialize(audit));
        Assert.DoesNotContain(NewPassword, JsonSerializer.Serialize(audit));
    }

    [PostgresFact]
    public async Task Concurrent_token_use_has_exactly_one_winner_and_one_audit()
    {
        var account = await Account();
        using var client = fixture.Client();
        await client.GetAsync("/api/auth/csrf");
        var responses = await Task.WhenAll(
            Send(client, "/api/auth/reset-password", Reset(account)),
            Send(client, "/api/auth/reset-password", Reset(account, "Different-Password-123!"))
        );
        Assert.Single(responses, x => x.StatusCode == HttpStatusCode.NoContent);
        Assert.Single(responses, x => x.StatusCode == HttpStatusCode.BadRequest);
        foreach (var response in responses)
            response.Dispose();
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Equal(
            1,
            await db.AuditEntries.CountAsync(x =>
                x.ActorId == account.Id && x.Action == "Account.PasswordReset"
            )
        );
    }

    [PostgresFact]
    public async Task Unconfirmed_email_is_rejected_and_weak_password_does_not_consume_link()
    {
        var unconfirmed = await Account(false);
        using var client = fixture.Client();
        using var denied = await Send(client, "/api/auth/reset-password", Reset(unconfirmed));
        Assert.Equal(HttpStatusCode.BadRequest, denied.StatusCode);
        var confirmed = await Account();
        using var weak = await Send(client, "/api/auth/reset-password", Reset(confirmed, "abcdefghijklmnop"));
        Assert.Equal(HttpStatusCode.BadRequest, weak.StatusCode);
        using var valid = await Send(client, "/api/auth/reset-password", Reset(confirmed));
        Assert.Equal(HttpStatusCode.NoContent, valid.StatusCode);
    }

    [PostgresFact]
    public async Task Expired_and_malformed_tokens_are_rejected()
    {
        var account = await Account();
        using var expiredHost = fixture.Factory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
                services.PostConfigure<DataProtectionTokenProviderOptions>(o =>
                    o.TokenLifespan = TimeSpan.FromSeconds(-1)
                )
            )
        );
        using var expiredClient = expiredHost.CreateClient(new() { BaseAddress = new("https://localhost") });
        using var expired = await Send(expiredClient, "/api/auth/reset-password", Reset(account));
        Assert.Equal(HttpStatusCode.BadRequest, expired.StatusCode);
        using var malformed = await Send(
            expiredClient,
            "/api/auth/reset-password",
            new
            {
                userId = account.Id,
                token = "not-valid-%%%",
                newPassword = NewPassword,
            }
        );
        Assert.Equal(HttpStatusCode.BadRequest, malformed.StatusCode);
    }
}

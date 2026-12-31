using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using GabineteFlow.Admin.Api.Controllers;
using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Admin.Core.Services;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Admin.Domain.Exceptions;
using GabineteFlow.Admin.Tests.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GabineteFlow.Admin.Tests.Services;

public sealed class BackupRulesTests
{
    // Values produced by the real tools (age-keygen, ssh-keygen -lf) in the backup agent image.
    private const string Recipient = "age1c3dduq6qdzj39ewjg9se303nw2uuf9n0k9y5tvpzqkgjlvxsxpmq732347";

    private const string HostKey =
        "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIOMqqnkVzrm0SdG6UOoqKLsabgH5C9okWi0dh2l9GKJl";

    private static BackupDestination Destination(
        string host = "203.0.113.10",
        int port = 22,
        string user = "backup",
        string dir = "/backups/gabineteflow",
        string? key = null
    )
    {
        return new BackupDestination(
            Guid.NewGuid(),
            "NAS",
            host,
            port,
            user,
            dir,
            key,
            DateTimeOffset.UtcNow
        );
    }

    [Theory]
    [InlineData("203.0.113.10", "203.0.113.10")]
    [InlineData("2001:DB8::1", "2001:db8::1")]
    [InlineData("NAS.Exemplo.pt", "nas.exemplo.pt")]
    public void Accepts_ip_addresses_and_host_names(string host, string expected)
    {
        Assert.Equal(expected, Destination(host).Host);
    }

    [Theory]
    [InlineData("-oProxyCommand=sh")]
    [InlineData("backup@203.0.113.10")]
    [InlineData("203.0.113.10:22")]
    [InlineData("sftp://nas")]
    [InlineData("nas exemplo")]
    [InlineData("")]
    public void Rejects_hosts_that_could_change_the_ssh_command(string host)
    {
        Assert.Throws<AdminDomainException>(() => Destination(host));
    }

    [Theory]
    [InlineData("-o", "/backups")]
    [InlineData("Backup", "/backups")]
    [InlineData("backup", "backups")]
    [InlineData("backup", "/backups/../etc")]
    [InlineData("backup", "/backups/\"x\"")]
    [InlineData("backup", "/backups;rm")]
    public void Rejects_unsafe_users_and_directories(string user, string dir)
    {
        Assert.Throws<AdminDomainException>(() => Destination(user: user, dir: dir));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(65536)]
    public void Rejects_invalid_ports(int port)
    {
        Assert.Throws<AdminDomainException>(() => Destination(port: port));
    }

    [Theory]
    [InlineData(HostKey)]
    [InlineData("203.0.113.10 " + HostKey)]
    [InlineData("[203.0.113.10]:2222 " + HostKey)]
    [InlineData(HostKey + " root@nas")]
    public void Host_key_accepts_keyscan_known_hosts_and_pub_file_lines(string line)
    {
        Assert.Equal(HostKey, Destination(key: line).HostKey);
    }

    [Fact]
    public void Host_key_rejects_garbage_and_fingerprint_matches_ssh_keygen()
    {
        Assert.Throws<AdminDomainException>(() =>
            Destination(key: "SHA256:+DiY3wvvV6TuJJhbpZisF/zLDA0zPMSvHdkr4UvCOqU")
        );
        Assert.Equal(
            "SHA256:+DiY3wvvV6TuJJhbpZisF/zLDA0zPMSvHdkr4UvCOqU",
            BackupDestination.Fingerprint(HostKey)
        );
    }

    [Fact]
    public void Trusting_requires_a_key_observed_by_the_agent_and_changing_host_forgets_it()
    {
        var destination = Destination();
        Assert.Throws<AdminDomainException>(destination.TrustObservedHostKey);
        Assert.Null(destination.HostKey);
    }

    [Fact]
    public void Policy_accepts_age_public_keys_only()
    {
        var policy = new BackupPolicy(DateTimeOffset.UtcNow);
        policy.Update(
            true,
            new TimeOnly(2, 30),
            "Europe/Lisbon",
            30,
            90,
            7,
            Recipient + "\r\n" + Recipient,
            "owner",
            DateTimeOffset.UtcNow
        );
        Assert.Equal([Recipient], policy.Recipients);
        Assert.Throws<AdminDomainException>(() =>
            policy.Update(
                true,
                new TimeOnly(2, 30),
                "Europe/Lisbon",
                30,
                90,
                7,
                "AGE-SECRET-KEY-1QQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQQ",
                "owner",
                DateTimeOffset.UtcNow
            )
        );
        Assert.Throws<AdminDomainException>(() =>
            policy.Update(
                true,
                new TimeOnly(2, 30),
                "Europe/Lisbon",
                0,
                90,
                7,
                null,
                "owner",
                DateTimeOffset.UtcNow
            )
        );
        Assert.Throws<AdminDomainException>(() =>
            policy.Update(
                true,
                new TimeOnly(2, 30),
                "Marte/Base",
                30,
                90,
                7,
                null,
                "owner",
                DateTimeOffset.UtcNow
            )
        );
    }
}

public sealed partial class BackupAdministrationTests(AdminApiFixture factory)
    : IClassFixture<AdminApiFixture>
{
    private const string Recipient = "age1c3dduq6qdzj39ewjg9se303nw2uuf9n0k9y5tvpzqkgjlvxsxpmq732347";

    private const string HostKey =
        "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIOMqqnkVzrm0SdG6UOoqKLsabgH5C9okWi0dh2l9GKJl";

    [Fact]
    public async Task Destination_lifecycle_pins_only_the_key_observed_by_the_agent_and_is_audited()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<BackupAdministrationService>();
        var db = scope.ServiceProvider.GetRequiredService<AdminDbContext>();
        var id = await service.AddDestinationAsync(
            "owner",
            new SaveBackupDestination("NAS", "203.0.113.20", 2222, "backup", "/srv/backup", null),
            default
        );
        var created = await db.BackupDestinations.AsNoTracking().SingleAsync(x => x.Id == id);
        Assert.NotNull(created.TestRequestedAt);
        Assert.Null(created.HostKey);
        await Assert.ThrowsAsync<AdminDomainException>(() =>
            service.TrustObservedHostKeyAsync("owner", id, default)
        );

        // What the agent writes after a test (deploy/vps/backup/agente.sh).
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE admin.backup_destinations SET observed_host_key = {HostKey}, last_test_at = now() WHERE id = {id}"
        );
        db.ChangeTracker.Clear();
        await service.TrustObservedHostKeyAsync("owner", id, default);
        var trusted = await db.BackupDestinations.AsNoTracking().SingleAsync(x => x.Id == id);
        Assert.Equal(HostKey, trusted.HostKey);
        Assert.True(trusted.TestRequestedAt > trusted.LastTestAt);

        await service.SetDestinationActiveAsync("owner", id, false, default);
        await Assert.ThrowsAsync<AdminDomainException>(() => service.RequestTestAsync(id, default));
        var actions = await db
            .CommercialAuditEntries.AsNoTracking()
            .Where(x => x.TargetId == id)
            .Select(x => x.Action)
            .ToListAsync();
        Assert.Equal(
            ["Backup.DestinationCreated", "Backup.DestinationDeactivated", "Backup.HostKeyTrusted"],
            actions.Order()
        );
    }

    [Fact]
    public async Task Policy_uses_optimistic_concurrency_and_only_one_run_can_wait_for_the_agent()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<BackupAdministrationService>();
        var current = (await service.GetAsync(default)).Policy;
        var request = new SaveBackupPolicy(
            true,
            new TimeOnly(1, 15),
            "Europe/Lisbon",
            14,
            60,
            3,
            Recipient,
            current.Version
        );
        await service.SavePolicyAsync("owner", request, default);
        await Assert.ThrowsAsync<AdminDomainException>(() =>
            service.SavePolicyAsync("owner", request, default)
        );
        var saved = (await service.GetAsync(default)).Policy;
        Assert.Equal(
            (new TimeOnly(1, 15), 14, 60, 3),
            (
                saved.DailyAt,
                saved.LocalRetentionDays,
                saved.RemoteRetentionDays,
                saved.RestoreTestIntervalDays
            )
        );

        var db = scope.ServiceProvider.GetRequiredService<AdminDbContext>();
        await db.Database.ExecuteSqlRawAsync(
            "UPDATE admin.backup_runs SET status = 'Failed' WHERE status = 'Requested'"
        );
        await service.RequestRunAsync("owner", default);
        await Assert.ThrowsAsync<AdminDomainException>(() => service.RequestRunAsync("owner", default));
        Assert.False((await service.GetAsync(default)).AgentOnline);
    }

    [Fact]
    public async Task Restore_failure_survives_the_30_run_window_until_a_later_verified_run()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<BackupAdministrationService>();
        var db = scope.ServiceProvider.GetRequiredService<AdminDbContext>();
        // A verified run, then a failed one, then enough untested runs to push the failure out of
        // the 30-run overview window: the alert must still see the latest non-null verdict.
        await db.Database.ExecuteSqlRawAsync(
            """
            INSERT INTO admin.backup_runs
                (id, trigger, requested_by, status, requested_at, started_at, finished_at, encrypted, restore_verified)
            VALUES
                (gen_random_uuid(), 'Schedule', 'backup-agent', 'Succeeded', now() - interval '10 days', now() - interval '10 days', now() - interval '10 days', false, true),
                (gen_random_uuid(), 'Schedule', 'backup-agent', 'PartiallySucceeded', now() - interval '3 days', now() - interval '3 days', now() - interval '3 days', false, false)
            """
        );
        for (var i = 0; i < 35; i++)
        {
            await db.Database.ExecuteSqlRawAsync(
                """
                INSERT INTO admin.backup_runs (id, trigger, requested_by, status, requested_at, started_at, finished_at, encrypted)
                VALUES (gen_random_uuid(), 'Schedule', 'backup-agent', 'Succeeded', now() - interval '2 days', now() - interval '2 days', now() - interval '2 days', false)
                """
            );
        }

        var overview = await service.GetAsync(default);
        Assert.Equal(30, overview.Runs.Count);
        Assert.DoesNotContain(overview.Runs, x => x.RestoreVerified == false);
        Assert.NotNull(overview.RestoreTestFailureAt);

        // Untested runs never clear the alert; only a later verified run does.
        await db.Database.ExecuteSqlRawAsync(
            """
            INSERT INTO admin.backup_runs (id, trigger, requested_by, status, requested_at, started_at, finished_at, encrypted)
            VALUES (gen_random_uuid(), 'Schedule', 'backup-agent', 'Succeeded', now(), now(), now(), false)
            """
        );
        Assert.NotNull((await service.GetAsync(default)).RestoreTestFailureAt);
        await db.Database.ExecuteSqlRawAsync(
            """
            INSERT INTO admin.backup_runs
                (id, trigger, requested_by, status, requested_at, started_at, finished_at, encrypted, restore_verified)
            VALUES (gen_random_uuid(), 'Schedule', 'backup-agent', 'Succeeded', now(), now(), now(), false, true)
            """
        );
        Assert.Null((await service.GetAsync(default)).RestoreTestFailureAt);
    }

    [Fact]
    public async Task Backups_page_requires_login_and_saves_a_destination_through_the_form()
    {
        using var anonymous = factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                AllowAutoRedirect = false,
            }
        );
        var denied = await anonymous.GetAsync("/admin/backups");
        Assert.True(
            denied.StatusCode is HttpStatusCode.Redirect or HttpStatusCode.Unauthorized,
            denied.StatusCode.ToString()
        );
        Assert.DoesNotContain("Novo destino SFTP", await denied.Content.ReadAsStringAsync());

        using var client = factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                AllowAutoRedirect = false,
                HandleCookies = true,
            }
        );
        await Login(client);
        var page = await client.GetStringAsync("/admin/backups");
        Assert.Contains("Novo destino SFTP", page);
        var token = AntiforgeryTokenRegex().Match(page).Groups[1].Value;
        Assert.NotEmpty(token);
        using var post = await client.PostAsync(
            "/admin/backups?handler=Destination",
            new FormUrlEncodedContent(
                new Dictionary<string, string>
                {
                    ["__RequestVerificationToken"] = token,
                    ["DestinationName"] = "Servidor do escritório",
                    ["Host"] = "198.51.100.7",
                    ["Port"] = "22",
                    ["Username"] = "gfbackup",
                    ["RemoteDirectory"] = "/data/gabineteflow",
                    ["HostKey"] = "",
                }
            )
        );
        Assert.Equal(HttpStatusCode.Redirect, post.StatusCode);
        var after = await client.GetStringAsync("/admin/backups");
        Assert.True(after.Contains("198.51.100.7"), FirstSpanRegex().Match(after).Groups[1].Value);

        using var forged = await client.PostAsync(
            "/admin/backups?handler=Run",
            new FormUrlEncodedContent([])
        );
        Assert.Equal(HttpStatusCode.BadRequest, forged.StatusCode);
    }

    private static async Task Login(HttpClient client)
    {
        var csrf = await client.GetFromJsonAsync<JsonElement>("/admin/api/auth/csrf");
        using var login = new HttpRequestMessage(HttpMethod.Post, "/admin/api/auth/login")
        {
            Content = JsonContent.Create(
                new AuthController.LoginRequest(AdminApiFixture.TestUsername, AdminApiFixture.TestPassword)
            ),
        };
        login.Headers.Add("X-CSRF-TOKEN", csrf.GetProperty("token").GetString());
        Assert.Equal(HttpStatusCode.NoContent, (await client.SendAsync(login)).StatusCode);
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"")]
    private static partial Regex AntiforgeryTokenRegex();

    [GeneratedRegex(@"<span>([^<]*)</span>\s*</div>")]
    private static partial Regex FirstSpanRegex();
}

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using GabineteFlow.Admin.Api;
using GabineteFlow.Admin.Api.Controllers;
using GabineteFlow.Admin.Core.Abstractions;
using GabineteFlow.Admin.Core.Dtos;
using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Admin.Core.Security;
using GabineteFlow.Admin.Core.Services;
using GabineteFlow.Admin.Tests.Fakes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace GabineteFlow.Admin.Tests.Http;

public sealed class AdminApiFixture : WebApplicationFactory<AdminApiMarker>
{
    public const string TestUsername = "admin@gabineteflow.com";
    public const string TestPassword = "CorrectHorseBatteryStaple123!";
    public InMemoryAdminRepository Repository { get; } = new();

    private readonly string server =
        TestPostgres.ConnectionString
        ?? throw new InvalidOperationException(
            "Configure GABINETEFLOW_TEST_POSTGRES or POSTGRES_PASSWORD in the repository .env for isolated authentication tests."
        );

    private readonly string database = "gabineteflow_test_admin_auth_" + Guid.NewGuid().ToString("N");

    private bool created;
    private bool dropped;

    public string DatabaseConnection =>
        new NpgsqlConnectionStringBuilder(server) { Database = database, Pooling = false }.ConnectionString;

    public AdminApiFixture()
        : this(true) { }

    internal AdminApiFixture(bool seed)
    {
        using var root = new NpgsqlConnection(server);
        root.Open();
        using var command = new NpgsqlCommand($"CREATE DATABASE \"{database}\"", root);
        command.ExecuteNonQuery();
        created = true;
        using var db = new AdminDbContext(
            new DbContextOptionsBuilder<AdminDbContext>().UseNpgsql(DatabaseConnection).Options
        );
        db.Database.Migrate();
        if (seed)
        {
            db.PlatformAdministrators.Add(
                new PlatformAdministrator
                {
                    Username = TestUsername,
                    NormalizedUsername = TestUsername.ToUpperInvariant(),
                    PasswordHash = new PasswordHasher<string>().HashPassword(
                        PlatformOwnerCredentials.OwnerId,
                        TestPassword
                    ),
                }
            );
            db.SaveChanges();
        }

        ClientOptions.BaseAddress = new Uri("https://localhost");
        ClientOptions.HandleCookies = true;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        var passwordHash = new PasswordHasher<string>().HashPassword(
            PlatformOwnerCredentials.OwnerId,
            TestPassword
        );

        builder.UseEnvironment("Development");
        builder.ConfigureLogging(logging => logging.ClearProviders());
        builder.ConfigureAppConfiguration(
            (_, config) =>
            {
                config.AddInMemoryCollection(
                    new Dictionary<string, string?>
                    {
                        ["PlatformOwner:Username"] = TestUsername,
                        ["PlatformOwner:PasswordHash"] = passwordHash,
                        ["ConnectionStrings:Admin"] = DatabaseConnection,
                        ["Setup:InitializeOnStart"] = "false",
                    }
                );
            }
        );

        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<AdminDbContext>();
            services.RemoveAll<DbContextOptions<AdminDbContext>>();
            services.AddDbContext<AdminDbContext>(options => options.UseNpgsql(DatabaseConnection));
            // Replace repository with in-memory fake to avoid requiring live PostgreSQL
            services.RemoveAll<IAdminRepository>();
            services.AddSingleton<IAdminRepository>(Repository);

            // Keep production service registrations so HTTP tests also exercise facade/service DI.
        });
    }

    public HttpClient CreateHttpsClient()
    {
        return CreateClient(
            new WebApplicationFactoryClientOptions
            {
                HandleCookies = true,
                BaseAddress = new Uri("https://localhost"),
            }
        );
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (
            !disposing
            || dropped
            || !created
            || !database.StartsWith("gabineteflow_test_", StringComparison.Ordinal)
        )
        {
            return;
        }

        dropped = true;
        using var root = new NpgsqlConnection(server);
        root.Open();
        using var command = new NpgsqlCommand($"DROP DATABASE \"{database}\" WITH (FORCE)", root);
        command.ExecuteNonQuery();
    }
}

public sealed partial class AdminApiSecurityTests : IClassFixture<AdminApiFixture>
{
    private readonly AdminApiFixture _factory;

    public AdminApiSecurityTests(AdminApiFixture factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Health_live_allows_anonymous()
    {
        using var client = _factory.CreateHttpsClient();
        var response = await client.GetAsync("/health/live");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("alive", json.GetProperty("status").GetString());
    }

    [Theory]
    [InlineData("/admin/api/organizations")]
    [InlineData("/admin/api/auth/me")]
    [InlineData("/admin/api/audit")]
    public async Task Protected_endpoints_reject_anonymous_requests_with_401(string url)
    {
        using var client = _factory.CreateHttpsClient();
        var response = await client.GetAsync(url);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Csrf_endpoint_returns_token_and_cookie()
    {
        using var client = _factory.CreateHttpsClient();
        var response = await client.GetAsync("/admin/api/auth/csrf");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(json.TryGetProperty("token", out var tokenProp));
        Assert.False(string.IsNullOrWhiteSpace(tokenProp.GetString()));

        // Antiforgery cookie should be set in response headers
        Assert.True(response.Headers.Contains("Set-Cookie"));
        var cookies = response.Headers.GetValues("Set-Cookie");
        Assert.Contains(cookies, c => c.Contains("__Host-GabineteFlow-Admin-CSRF"));
    }

    [Fact]
    public async Task Login_with_invalid_credentials_returns_401()
    {
        using var client = _factory.CreateHttpsClient();

        // Obtain CSRF token
        var csrfResponse = await client.GetAsync("/admin/api/auth/csrf");
        var csrfJson = await csrfResponse.Content.ReadFromJsonAsync<JsonElement>();
        var csrfToken = csrfJson.GetProperty("token").GetString()!;

        var loginMsg = new HttpRequestMessage(HttpMethod.Post, "/admin/api/auth/login")
        {
            Content = JsonContent.Create(
                new AuthController.LoginRequest(AdminApiFixture.TestUsername, "WrongPassword123!")
            ),
        };
        loginMsg.Headers.Add("X-CSRF-TOKEN", csrfToken);

        var response = await client.SendAsync(loginMsg);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Complete_authentication_csrf_and_mutation_lifecycle()
    {
        using var client = _factory.CreateHttpsClient();

        // 1. Fetch CSRF token and establish CSRF cookie
        var csrfResponse = await client.GetAsync("/admin/api/auth/csrf");
        Assert.Equal(HttpStatusCode.OK, csrfResponse.StatusCode);
        var csrfJson = await csrfResponse.Content.ReadFromJsonAsync<JsonElement>();
        var csrfToken = csrfJson.GetProperty("token").GetString()!;

        // 2. Login with owner credentials + CSRF token
        var loginMsg = new HttpRequestMessage(HttpMethod.Post, "/admin/api/auth/login")
        {
            Content = JsonContent.Create(
                new AuthController.LoginRequest(AdminApiFixture.TestUsername, AdminApiFixture.TestPassword)
            ),
        };
        loginMsg.Headers.Add("X-CSRF-TOKEN", csrfToken);

        var loginResponse = await client.SendAsync(loginMsg);
        Assert.Equal(HttpStatusCode.NoContent, loginResponse.StatusCode);

        // 3. Authenticated GET /admin/api/auth/me works
        var meResponse = await client.GetAsync("/admin/api/auth/me");
        Assert.Equal(HttpStatusCode.OK, meResponse.StatusCode);
        var meJson = await meResponse.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(Guid.TryParse(meJson.GetProperty("id").GetString(), out _));
        Assert.Equal(AdminApiFixture.TestUsername, meJson.GetProperty("name").GetString());

        // 4. Mutating request WITHOUT CSRF token fails with 400 Bad Request
        var unauthenticatedMutation = new HttpRequestMessage(HttpMethod.Post, "/admin/api/organizations")
        {
            Content = JsonContent.Create(
                new CreateOrganizationRequest(
                    "Clínica Exemplo Lda",
                    "Clínica Exemplo",
                    "501234567",
                    "Sede",
                    "Europe/Lisbon",
                    5
                )
            ),
        };
        var noCsrfResponse = await client.SendAsync(unauthenticatedMutation);
        Assert.Equal(HttpStatusCode.BadRequest, noCsrfResponse.StatusCode);

        // Fetch session-bound CSRF token for the authenticated user
        var authCsrfResponse = await client.GetAsync("/admin/api/auth/csrf");
        Assert.Equal(HttpStatusCode.OK, authCsrfResponse.StatusCode);
        var authCsrfJson = await authCsrfResponse.Content.ReadFromJsonAsync<JsonElement>();
        var authCsrfToken = authCsrfJson.GetProperty("token").GetString()!;

        // 5. Mutating request WITH authenticated CSRF token succeeds with 201 Created
        var authenticatedMutation = new HttpRequestMessage(HttpMethod.Post, "/admin/api/organizations")
        {
            Content = JsonContent.Create(
                new CreateOrganizationRequest(
                    "Clínica Exemplo Lda",
                    "Clínica Exemplo",
                    "501234567",
                    "Sede",
                    "Europe/Lisbon",
                    5
                )
            ),
        };
        authenticatedMutation.Headers.Add("X-CSRF-TOKEN", authCsrfToken);
        var successResponse = await client.SendAsync(authenticatedMutation);
        Assert.Equal(HttpStatusCode.Created, successResponse.StatusCode);

        // 6. Logout terminates session
        var logoutRequest = new HttpRequestMessage(HttpMethod.Post, "/admin/api/auth/logout");
        logoutRequest.Headers.Add("X-CSRF-TOKEN", authCsrfToken);
        var logoutResponse = await client.SendAsync(logoutRequest);
        Assert.Equal(HttpStatusCode.NoContent, logoutResponse.StatusCode);

        // 7. Subsequent request to /admin/api/auth/me fails with 401
        var afterLogout = await client.GetAsync("/admin/api/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, afterLogout.StatusCode);
    }

    [Fact]
    public async Task Post_admin_logout_page_signs_out_and_redirects_to_login()
    {
        using var client = _factory.CreateHttpsClient();

        var csrfResponse = await client.GetAsync("/admin/api/auth/csrf");
        var csrfJson = await csrfResponse.Content.ReadFromJsonAsync<JsonElement>();
        var csrfToken = csrfJson.GetProperty("token").GetString()!;

        var loginMsg = new HttpRequestMessage(HttpMethod.Post, "/admin/api/auth/login")
        {
            Content = JsonContent.Create(
                new AuthController.LoginRequest(AdminApiFixture.TestUsername, AdminApiFixture.TestPassword)
            ),
        };
        loginMsg.Headers.Add("X-CSRF-TOKEN", csrfToken);
        var loginResponse = await client.SendAsync(loginMsg);
        Assert.Equal(HttpStatusCode.NoContent, loginResponse.StatusCode);

        var page = await client.GetStringAsync("/admin/organizations");
        var antiforgeryToken = AntiforgeryTokenRegex().Match(page).Groups[1].Value;
        Assert.False(string.IsNullOrWhiteSpace(antiforgeryToken));

        using var logoutResponse = await client.PostAsync(
            "/admin/logout",
            new FormUrlEncodedContent(
                new Dictionary<string, string> { ["__RequestVerificationToken"] = antiforgeryToken }
            )
        );
        Assert.True(
            logoutResponse.IsSuccessStatusCode || logoutResponse.StatusCode == HttpStatusCode.Redirect
        );

        var afterLogout = await client.GetAsync("/admin/api/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, afterLogout.StatusCode);
    }

    [Fact]
    public async Task Post_admin_logout_page_without_antiforgery_token_is_rejected()
    {
        using var client = _factory.CreateHttpsClient();

        var csrfResponse = await client.GetAsync("/admin/api/auth/csrf");
        var csrfJson = await csrfResponse.Content.ReadFromJsonAsync<JsonElement>();
        var csrfToken = csrfJson.GetProperty("token").GetString()!;

        var loginMsg = new HttpRequestMessage(HttpMethod.Post, "/admin/api/auth/login")
        {
            Content = JsonContent.Create(
                new AuthController.LoginRequest(AdminApiFixture.TestUsername, AdminApiFixture.TestPassword)
            ),
        };
        loginMsg.Headers.Add("X-CSRF-TOKEN", csrfToken);
        var loginResponse = await client.SendAsync(loginMsg);
        Assert.Equal(HttpStatusCode.NoContent, loginResponse.StatusCode);

        using var logoutResponse = await client.PostAsync("/admin/logout", new FormUrlEncodedContent([]));
        Assert.Equal(HttpStatusCode.BadRequest, logoutResponse.StatusCode);

        var afterLogout = await client.GetAsync("/admin/api/auth/me");
        Assert.Equal(HttpStatusCode.OK, afterLogout.StatusCode);
    }

    [Fact]
    public async Task Get_admin_logout_page_does_not_sign_out()
    {
        using var client = _factory.CreateHttpsClient();

        var csrfResponse = await client.GetAsync("/admin/api/auth/csrf");
        var csrfJson = await csrfResponse.Content.ReadFromJsonAsync<JsonElement>();
        var csrfToken = csrfJson.GetProperty("token").GetString()!;

        var loginMsg = new HttpRequestMessage(HttpMethod.Post, "/admin/api/auth/login")
        {
            Content = JsonContent.Create(
                new AuthController.LoginRequest(AdminApiFixture.TestUsername, AdminApiFixture.TestPassword)
            ),
        };
        loginMsg.Headers.Add("X-CSRF-TOKEN", csrfToken);
        var loginResponse = await client.SendAsync(loginMsg);
        Assert.Equal(HttpStatusCode.NoContent, loginResponse.StatusCode);

        var getResponse = await client.GetAsync("/admin/logout");
        Assert.Equal(HttpStatusCode.OK, getResponse.StatusCode);

        var afterGet = await client.GetAsync("/admin/api/auth/me");
        Assert.Equal(HttpStatusCode.OK, afterGet.StatusCode);
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"")]
    private static partial Regex AntiforgeryTokenRegex();
}

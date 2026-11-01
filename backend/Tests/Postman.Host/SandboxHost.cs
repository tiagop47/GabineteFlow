using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Admin.Domain.Enums;
using GabineteFlow.Api;
using GabineteFlow.Domain.Commercial;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Infrastructure;
using GabineteFlow.Tests;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace GabineteFlow.Postman;

// Test-only executable: owns a newly created database and never exposes a provisioning endpoint.
public static class SandboxHost
{
    public static async Task Main(string[] args)
    {
        if (args.Length != 1)
            throw new ArgumentException("Supply an output directory for the disposable Postman environment.");
        var rootConnection =
            TestPostgres.ConnectionString
            ?? throw new InvalidOperationException(
                "Configure GABINETEFLOW_TEST_POSTGRES for PostgreSQL with CREATE DATABASE permission."
            );
        var output = Path.GetFullPath(args[0]);
        Directory.CreateDirectory(output);
        var database = "gabineteflow_postman_" + Guid.NewGuid().ToString("N");
        await using var root = new NpgsqlConnection(rootConnection);
        await root.OpenAsync();
        await using (var create = new NpgsqlCommand($"CREATE DATABASE \"{database}\"", root))
            await create.ExecuteNonQueryAsync();
        var connection = new NpgsqlConnectionStringBuilder(rootConnection)
        {
            Database = database,
        }.ConnectionString;
        try
        {
            using var rsa = RSA.Create(2048);
            var request = new CertificateRequest(
                "CN=localhost",
                rsa,
                HashAlgorithmName.SHA256,
                RSASignaturePadding.Pkcs1
            );
            var names = new SubjectAlternativeNameBuilder();
            names.AddDnsName("localhost");
            names.AddIpAddress(IPAddress.Loopback);
            request.CertificateExtensions.Add(names.Build());
            using var generatedCertificate = request.CreateSelfSigned(
                DateTimeOffset.UtcNow.AddMinutes(-5),
                DateTimeOffset.UtcNow.AddDays(1)
            );
            // Re-import the private key so Windows Schannel can use the certificate for server TLS.
            using var certificate = X509CertificateLoader.LoadPkcs12(
                generatedCertificate.Export(X509ContentType.Pfx),
                null
            );
            var builder = WebApplication.CreateBuilder(
                new WebApplicationOptions { EnvironmentName = "Development" }
            );
            builder.Configuration.Sources.Clear();
            builder.Configuration.AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["Tenancy:Enabled"] = "true",
                    ["Setup:InitializeOnStart"] = "false",
                    ["ConnectionStrings:Clinic"] = connection,
                    ["ConnectionStrings:Admin"] = connection,
                    ["ConnectionStrings:Entitlements"] = connection,
                    ["DataProtection:Path"] = Path.Combine(output, "keys"),
                    ["Communications:Delivery:Mode"] = "Off",
                }
            );
            builder.WebHost.ConfigureKestrel(o =>
                o.Listen(IPAddress.Loopback, 0, listen => listen.UseHttps(certificate))
            );
            builder.AddApiDependencies();
            builder
                .Services.AddControllers()
                .AddApplicationPart(typeof(GabineteFlow.Api.Controllers.AppointmentsController).Assembly);
            await using var app = builder.Build();
            var values = await Seed(app.Services, connection);
            app.UseApiPipeline();
            await app.StartAsync();
            values["baseUrl"] = app.Urls.Single();
            var environment = new
            {
                name = "GabineteFlow disposable Postman sandbox",
                values = values.Select(v => new
                {
                    key = v.Key,
                    value = v.Value,
                    enabled = true,
                    type = v.Key.EndsWith("password", StringComparison.OrdinalIgnoreCase)
                        ? "secret"
                        : "default",
                }),
                _postman_variable_scope = "environment",
            };
            await File.WriteAllTextAsync(
                Path.Combine(output, "environment.json"),
                JsonSerializer.Serialize(environment, new JsonSerializerOptions { WriteIndented = true })
            );
            Console.WriteLine("POSTMAN_SANDBOX_READY");
            // The runner closes stdin in its finally block, including when Newman fails.
            await Console.In.ReadLineAsync();
            await app.StopAsync();
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            await using var drop = new NpgsqlCommand(
                $"DROP DATABASE IF EXISTS \"{database}\" WITH (FORCE)",
                root
            );
            await drop.ExecuteNonQueryAsync();
        }
    }

    private static async Task<Dictionary<string, string>> Seed(IServiceProvider services, string connection)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await db.Database.MigrateAsync();
        await using var admin = new AdminDbContext(
            new DbContextOptionsBuilder<AdminDbContext>().UseNpgsql(connection).Options
        );
        await admin.Database.MigrateAsync();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        foreach (var role in new[] { "Admin", "Reception", "Practitioner" })
            Ensure(await roles.CreateAsync(new(role)));
        var now = DateTimeOffset.UtcNow;
        var organization = Guid.NewGuid();
        var clinic = Guid.NewGuid();
        var foreign = Guid.NewGuid();
        var coreOnly = Guid.NewGuid();
        // Browser runs need the real one-company installation; the API collection tests cross-company access.
        var singleCompany = Environment.GetEnvironmentVariable("GF_SANDBOX_SINGLE_COMPANY") == "1";
        var values = new Dictionary<string, string>
        {
            ["establishmentId"] = clinic.ToString(),
            ["foreignEstablishmentId"] = foreign.ToString(),
            ["coreOnlyEstablishmentId"] = coreOnly.ToString(),
        };
        foreach (
            var (org, unit, full) in new[]
            {
                (organization, clinic, true),
                (Guid.NewGuid(), foreign, true),
                (Guid.NewGuid(), coreOnly, false),
            }.Take(singleCompany ? 1 : 3)
        )
        {
            db.AddRange(new Clinic(unit, "Postman sandbox"), new ClinicOrganization(unit, org));
            var subscription = new Subscription(
                Guid.NewGuid(),
                org,
                SubscriptionStatus.Active,
                now.AddDays(-1),
                now.AddDays(60),
                100
            );
            admin.AddRange(
                new Organization(org, "Postman sandbox", null, null, now),
                new Establishment(unit, org, "Postman sandbox", "Europe/Lisbon", now),
                subscription
            );
            foreach (var module in ModuleCatalog.All.Where(m => full || m.Code == "Core"))
                admin.Add(
                    new SubscriptionModule(
                        Guid.NewGuid(),
                        subscription.Id,
                        module.Code,
                        ModuleScope.Organization,
                        null,
                        now
                    )
                );
        }
        await db.SaveChangesAsync();
        await admin.SaveChangesAsync();
        foreach (
            var (name, role) in new[]
            {
                ("admin", "Admin"),
                ("employee", "Practitioner"),
                ("reception", "Reception"),
            }
        )
        {
            var password = "Gf!" + Guid.NewGuid().ToString("N") + "9a";
            var user = new AppUser
            {
                UserName = "postman-" + name,
                ClinicId = clinic,
                LockoutEnabled = true,
            };
            Ensure(await users.CreateAsync(user, password));
            Ensure(await users.AddToRoleAsync(user, role));
            values[name == "admin" ? "username" : name + "Username"] = user.UserName;
            values[name == "admin" ? "password" : name + "Password"] = password;
            admin.Add(
                new EstablishmentAccess(
                    Guid.NewGuid(),
                    organization,
                    clinic,
                    user.Id,
                    Enum.Parse<EstablishmentRole>(role),
                    now
                )
            );
            if (name == "admin")
                admin.Add(new OrganizationLeader(organization, user.Id));
            if (name == "admin" && !singleCompany)
            {
                // A second organization without optional modules tests licensing independently of access denial.
                var coreOrg = await admin
                    .Establishments.Where(x => x.Id == coreOnly)
                    .Select(x => x.OrganizationId)
                    .SingleAsync();
                admin.Add(
                    new EstablishmentAccess(
                        Guid.NewGuid(),
                        coreOrg,
                        coreOnly,
                        user.Id,
                        EstablishmentRole.Admin,
                        now
                    )
                );
            }
            if (name == "employee")
            {
                var staff = new StaffMember(organization, user.Id, "Postman employee");
                var practitioner = new Practitioner(clinic, "Postman employee");
                db.AddRange(
                    staff,
                    practitioner,
                    new PractitionerStaffLink(clinic, practitioner.Id, organization, staff.Id)
                );
                values["employeePractitionerId"] = practitioner.Id.ToString();
            }
        }
        if (singleCompany)
        {
            await db.SaveChangesAsync();
            await admin.SaveChangesAsync();
            return values;
        }
        var foreignOrg = await admin
            .Establishments.Where(x => x.Id == foreign)
            .Select(x => x.OrganizationId)
            .SingleAsync();
        var foreignPatient = new Patient(foreignOrg, "Foreign patient", now);
        db.Add(foreignPatient);
        values["foreignPatientId"] = foreignPatient.Id.ToString();
        await db.SaveChangesAsync();
        await admin.SaveChangesAsync();
        return values;
    }

    private static void Ensure(IdentityResult result)
    {
        if (!result.Succeeded)
            throw new InvalidOperationException(string.Join(", ", result.Errors.Select(x => x.Code)));
    }
}

using System.Text.Json;
using GabineteFlow.Admin.Core.Dtos;
using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Admin.Core.Security;
using GabineteFlow.Admin.Core.Services;
using GabineteFlow.Api.Establishments;
using GabineteFlow.Infrastructure;
using GabineteFlow.Infrastructure.Integrations;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

if (Environment.GetEnvironmentVariable("GF_DEPLOYMENT_TEST") != "1")
    throw new InvalidOperationException("Disposable deployment tests only.");
if (args.Length != 2 || args[0] is not ("schema" or "seed" or "verify"))
    throw new ArgumentException("Usage: Deployment.Probe schema directory | seed|verify manifest.json");

var builder = WebApplication.CreateBuilder([]);
var connection = builder.Configuration["ConnectionStrings:Admin"] ?? "Host=localhost;Database=unused";
await using var db = new AdminDbContext(
    new DbContextOptionsBuilder<AdminDbContext>().UseNpgsql(connection).Options
);
if (args[0] == "schema")
{
    await using var operational = new ApplicationDbContext(
        new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(connection).Options
    );
    await File.WriteAllTextAsync(
        Path.Combine(args[1], "operational.sql"),
        operational.GetService<IMigrator>().GenerateScript(options: MigrationsSqlGenerationOptions.Idempotent)
    );
    await File.WriteAllTextAsync(
        Path.Combine(args[1], "admin.sql"),
        db.GetService<IMigrator>().GenerateScript(options: MigrationsSqlGenerationOptions.Idempotent)
    );
    return;
}
var repository = new AdminRepository(db);
var protection = IntegrationSecretRegistration.Create(builder.Configuration, builder.Environment);
var integrations = new IntegrationAdminService(
    repository,
    repository,
    repository,
    repository,
    repository,
    TimeProvider.System,
    secretProtection: protection
);
var accounts = new ClinicAccountService(db, TimeProvider.System);
var administrators = new PlatformOwnerCredentials(db, TimeProvider.System);
const string ownerPassword = "DisposableAdmin123!";
const string actor = "deployment-test";

if (args[0] == "seed")
{
    if (await db.Organizations.AnyAsync())
        throw new InvalidOperationException("Refusing to seed a nonempty database.");
    var application = new AdminApplicationService(repository, TimeProvider.System);
    var manifest = new List<Company>();
    for (var index = 0; index < 1; index++)
    {
        var organization = await application.CreateOrganizationAsync(
            actor,
            new CreateOrganizationRequest($"Empresa teste {index}", null, null, "Sede", "Europe/Lisbon", 3),
            CancellationToken.None
        );
        var leader = await accounts.ProvisionLeaderAsync(
            actor,
            organization.Id,
            $"leader-{index}",
            CancellationToken.None
        );
        var secret = Guid.NewGuid().ToString("N");
        var integration = await integrations.ConfigureUSenditIntegrationAsync(
            actor,
            organization.Id,
            null,
            new ConfigureUSenditIntegrationRequest(
                "Conta de teste",
                $"fake-account-{index}",
                secret,
                "Teste",
                "Sandbox",
                1,
                4,
                10,
                20
            ),
            CancellationToken.None
        );
        manifest.Add(new(organization.Id, integration.Id, leader.UserName, leader.TemporaryPassword, secret));
    }
    await administrators.ProvisionAsync(
        "backup-admin",
        new PasswordHasher<string>().HashPassword(PlatformOwnerCredentials.OwnerId, ownerPassword)
    );
    // Make the scheduled backup due regardless of the wall-clock time of this test.
    var backups = new BackupAdministrationService(db, TimeProvider.System);
    var policy = (await backups.GetAsync(CancellationToken.None)).Policy;
    await backups.SavePolicyAsync(
        actor,
        new SaveBackupPolicy(true, TimeOnly.MinValue, "UTC", 30, 90, 7, null, policy.Version),
        CancellationToken.None
    );
    await File.WriteAllTextAsync(args[1], JsonSerializer.Serialize(manifest));
    Console.WriteLine("Seed: one customer organization, leader, encrypted integration and administrator.");
    return;
}

var companies = JsonSerializer.Deserialize<List<Company>>(await File.ReadAllTextAsync(args[1]))!;
if (await db.Organizations.CountAsync() != companies.Count)
    throw new InvalidOperationException("Organizations were not restored.");
foreach (var company in companies)
{
    var establishments = await repository.ListEstablishmentsAsync(
        company.OrganizationId,
        CancellationToken.None
    );
    if (establishments.Count != 1)
        throw new InvalidOperationException("Establishment missing.");
    var clinicId = establishments[0].Id;
    var linked = await db
        .Database.SqlQuery<int>(
            $"SELECT count(*)::int AS \"Value\" FROM public.\"ClinicOrganizations\" WHERE \"ClinicId\" = {clinicId} AND \"OrganizationId\" = {company.OrganizationId}"
        )
        .SingleAsync();
    if (linked != 1)
        throw new InvalidOperationException("Operational clinic mapping missing.");
    var leader = (await accounts.ListAsync(company.OrganizationId, CancellationToken.None)).Single();
    var storedHash = await db
        .Database.SqlQuery<string>(
            $"SELECT \"PasswordHash\" AS \"Value\" FROM public.\"AspNetUsers\" WHERE \"Id\" = {leader.UserId}"
        )
        .SingleAsync();
    if (
        !leader.IsLeader
        || leader.UserName != company.UserName
        || new PasswordHasher<string>().VerifyHashedPassword(leader.UserId, storedHash, company.Password)
            == PasswordVerificationResult.Failed
    )
        throw new InvalidOperationException("Leader credentials were not restored.");
    var integration = (await repository.GetIntegrationAsync(company.IntegrationId, CancellationToken.None))!;
    var configuration = IntegrationConfigSerializer.DeserializeUSendit(
        integration.EncryptedConfiguration,
        company.OrganizationId,
        protection
    );
    if (
        !integration.EncryptedConfiguration.StartsWith(
            IntegrationSecretProtection.Prefix,
            StringComparison.Ordinal
        )
        || configuration?.Password != company.Secret
        || protection.Read(Guid.NewGuid(), integration.EncryptedConfiguration) is not null
    )
        throw new InvalidOperationException(
            "Restored keys cannot read the organization's credentials safely."
        );
    var source = new StoredSmsAccountSource(db, protection);
    var loaded = await source.LoadAsync(company.OrganizationId, CancellationToken.None);
    if (
        loaded?["USendit:Password"] != company.Secret
        || await source.LoadAsync(Guid.NewGuid(), CancellationToken.None) is not null
    )
        throw new InvalidOperationException("API account source cannot read restored credentials safely.");
}
if (await administrators.AuthenticateAsync("backup-admin", ownerPassword) is null)
    throw new InvalidOperationException("Administrator login failed after restore.");
Console.WriteLine(
    "Restore: companies, clinic mappings, leader passwords, administrator login and encrypted integrations verified."
);

internal sealed record Company(
    Guid OrganizationId,
    Guid IntegrationId,
    string UserName,
    string Password,
    string Secret
);

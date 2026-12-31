using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Infrastructure;
using GabineteFlow.Scheduling.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace GabineteFlow.Infrastructure.Integration.Tests;

// The whole path against PostgreSQL, with only the XD itself replaced.
public sealed class XdContactSyncTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private static int nextCustomer = 70000;

    private sealed class World : IAsyncDisposable
    {
        public required AsyncServiceScope Scope { get; init; }
        public required ClinicContext Context { get; init; }
        public required Mock<IXdIntegrationService> Xd { get; init; }
        public required ClinicApplication App { get; init; }
        public required ApplicationDbContext Db { get; init; }
        public required Guid Connection { get; init; }
        public List<XdCustomer> Customers { get; } = [];

        public ValueTask DisposeAsync()
        {
            return Scope.DisposeAsync();
        }
    }

    private async Task<World> WorldAsync(bool writing = false)
    {
        var scope = fixture.Factory.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var connection = Guid.NewGuid();
        var xd = new Mock<IXdIntegrationService>();
        xd.SetupGet(x => x.ConnectionId).Returns(connection);
        xd.SetupGet(x => x.Capabilities).Returns(new XdCapabilities(true, true, writing));
        var workspace = services.GetRequiredService<IWorkspaceCatalogRepository>();
        var xdLinks = services.GetRequiredService<IXdCustomerLinkRepository>();
        var world = new World
        {
            Scope = scope,
            Context = new ClinicContext(fixture.ClinicId, "xd-contact-test"),
            Xd = xd,
            App = new ClinicApplication(
                workspace,
                services.GetRequiredService<IPatientRepository>(),
                services.GetRequiredService<IAppointmentRepository>(),
                services.GetRequiredService<ICashRegisterRepository>(),
                xdLinks,
                xd.Object,
                TimeProvider.System,
                modules: null,
                services.GetRequiredService<IAppointmentApplication>(),
                new CashRegisterApplicationService(
                    services.GetRequiredService<ICashRegisterRepository>(),
                    workspace,
                    services.GetRequiredService<IReportsRepository>(),
                    xd.Object,
                    TimeProvider.System
                ),
                services.GetRequiredService<ClinicalRecordsApplicationService>(),
                new XdCustomerSyncApplicationService(workspace, xdLinks, xd.Object, TimeProvider.System),
                services.GetRequiredService<ClinicCatalogApplicationService>()
            ),
            Db = services.GetRequiredService<ApplicationDbContext>(),
            Connection = connection,
        };
        xd.Setup(x => x.GetAllCustomersAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => world.Customers.ToArray());
        await Task.CompletedTask;
        return world;
    }

    private static async Task<(Guid Patient, int Customer)> LinkedAsync(World world, string phone)
    {
        var customer = Interlocked.Increment(ref nextCustomer);
        var key = $"K{customer}";
        var created = new XdCustomer(customer, key, "Cliente XD", null, null, phone, false, "s0");
        world.Customers.Add(created);
        world
            .Xd.Setup(x => x.GetCustomerAsync(customer, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => world.Customers.Single(x => x.Id == customer));
        var patient = await world.App.ImportPatientAsync(world.Context, customer, default);
        return (patient.Id, customer);
    }

    private static void XdHolds(World world, int customer, string? phone, string stamp)
    {
        var index = world.Customers.FindIndex(x => x.Id == customer);
        world.Customers[index] = world.Customers[index] with { Phone = phone, SyncStamp = stamp };
    }

    private static async Task<string?> PhoneAsync(World world, Guid patient)
    {
        return await world
            .Db.Patients.AsNoTracking()
            .Where(x => x.Id == patient)
            .Select(x => x.Phone)
            .SingleAsync();
    }

    [PostgresFact]
    public async Task A_number_changed_in_the_xd_updates_the_record_and_leaves_an_audit_without_the_value()
    {
        await using var world = await WorldAsync();
        var (patient, customer) = await LinkedAsync(world, "912100001");
        await world.App.SyncAllXdCustomersAsync(world.Context, default);

        XdHolds(world, customer, "912100002", "s1");
        var result = await world.App.SyncAllXdCustomersAsync(world.Context, default);

        Assert.Equal(1, result.ContactsUpdated);
        Assert.Equal("912100002", await PhoneAsync(world, patient));
        var audit = await world
            .Db.AuditEntries.AsNoTracking()
            .SingleAsync(x => x.Action == "Patient.ContactFromXd" && x.ResourceId == patient);
        Assert.DoesNotContain("912100002", audit.Action);

        // Nothing new on the next pass.
        Assert.Equal(0, (await world.App.SyncAllXdCustomersAsync(world.Context, default)).ContactsUpdated);
    }

    [PostgresFact]
    public async Task A_change_on_both_sides_waits_for_reception_and_its_choice_is_kept()
    {
        await using var world = await WorldAsync();
        var (patient, customer) = await LinkedAsync(world, "912100011");
        await world.App.SyncAllXdCustomersAsync(world.Context, default);
        var tracked = await world.Db.Patients.SingleAsync(x => x.Id == patient);
        tracked.Update(tracked.Name, tracked.Email, "912100012", tracked.TaxNumber);
        await world.Db.SaveChangesAsync();
        world.Db.ChangeTracker.Clear();
        XdHolds(world, customer, "912100013", "s1");

        var result = await world.App.SyncAllXdCustomersAsync(world.Context, default);

        Assert.True(result.ContactIssues >= 1);
        Assert.Equal("912100012", await PhoneAsync(world, patient));
        var issue = (await world.App.XdContactIssuesAsync(fixture.ClinicId, default)).Single(x =>
            x.PatientId == patient
        );
        Assert.Equal(
            (XdContactField.Phone, XdContactIssue.Conflict, "912100012", "912100013"),
            (issue.Field, issue.Issue, issue.AppValue, issue.XdValue)
        );

        await world.App.ResolveXdContactIssueAsync(world.Context, issue.Id, true, default);

        world.Db.ChangeTracker.Clear();
        Assert.Equal("912100013", await PhoneAsync(world, patient));
        Assert.DoesNotContain(
            await world.App.XdContactIssuesAsync(fixture.ClinicId, default),
            x => x.PatientId == patient
        );
    }

    [PostgresFact]
    public async Task A_write_lost_to_an_open_record_in_the_xd_is_reported_and_not_retried()
    {
        await using var world = await WorldAsync(true);
        var (patient, customer) = await LinkedAsync(world, "912100021");
        await world.App.SyncAllXdCustomersAsync(world.Context, default);
        var tracked = await world.Db.Patients.SingleAsync(x => x.Id == patient);
        tracked.Update(tracked.Name, tracked.Email, "912100022", tracked.TaxNumber);
        await world.Db.SaveChangesAsync();
        world.Db.ChangeTracker.Clear();
        world
            .Xd.Setup(x =>
                x.WriteCustomerContactAsync(
                    customer,
                    It.IsAny<string>(),
                    XdContactField.Phone,
                    "912100021",
                    "912100022",
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(new XdContactWriteResult(XdContactWriteOutcome.Written, "s1"));

        Assert.Equal(1, (await world.App.SyncAllXdCustomersAsync(world.Context, default)).ContactsWritten);

        // The XD saved the record that was open: old number, newer stamp.
        XdHolds(world, customer, "912100021", "s2");
        var second = await world.App.SyncAllXdCustomersAsync(world.Context, default);

        Assert.Equal(0, second.ContactsWritten);
        Assert.Equal("912100022", await PhoneAsync(world, patient));
        var issue = (await world.App.XdContactIssuesAsync(fixture.ClinicId, default)).Single(x =>
            x.PatientId == patient
        );
        Assert.Equal(XdContactIssue.WriteLost, issue.Issue);
        world.Xd.Verify(
            x =>
                x.WriteCustomerContactAsync(
                    customer,
                    It.IsAny<string>(),
                    It.IsAny<XdContactField>(),
                    It.IsAny<string?>(),
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
    }

    [PostgresFact]
    public async Task The_gdpr_export_includes_the_contact_values_kept_for_comparison()
    {
        await using var world = await WorldAsync();
        var (patient, _) = await LinkedAsync(world, "912100032");
        await world.App.SyncAllXdCustomersAsync(world.Context, default);

        var exported = await world
            .Scope.ServiceProvider.GetRequiredService<IPatientPrivacyRepository>()
            .XdContactsAsync([world.Context.ClinicId], patient, default);

        Assert.Contains(exported, x => x.LastSynced == "912100032");
        Assert.Empty(
            await world
                .Scope.ServiceProvider.GetRequiredService<IPatientPrivacyRepository>()
                .XdContactsAsync([Guid.NewGuid()], patient, default)
        );
    }

    [PostgresFact]
    public async Task Anonymizing_erases_the_contact_values_kept_for_comparison()
    {
        await using var world = await WorldAsync();
        var (patient, _) = await LinkedAsync(world, "912100031");
        await world.App.SyncAllXdCustomersAsync(world.Context, default);
        Assert.True(await world.Db.XdContactStates.AnyAsync(x => x.Reference.PatientId == patient));
        var references = await world
            .Db.CustomerReferences.Where(x => x.PatientId == patient)
            .Select(x => x.Id)
            .ToListAsync();
        var record = await world.Db.Patients.AsNoTracking().SingleAsync(x => x.Id == patient);

        await world
            .Scope.ServiceProvider.GetRequiredService<IPatientPrivacyRepository>()
            .AnonymizeAsync(world.Context, record.OrganizationId, patient, record.Version, default);

        world.Db.ChangeTracker.Clear();
        Assert.False(await world.Db.XdContactStates.AnyAsync(x => references.Contains(x.ReferenceId)));
    }

    [PostgresFact]
    public async Task The_preview_writes_nothing_and_records_only_in_the_app_are_listed()
    {
        await using var world = await WorldAsync();
        var local = await world.App.CreatePatientAsync(
            world.Context,
            new CreatePatient("Só na aplicação", Phone: "912100041"),
            default
        );
        world.Customers.Add(
            new XdCustomer(
                Interlocked.Increment(ref nextCustomer),
                "NOVO",
                "Só no XD",
                null,
                null,
                null,
                false
            )
        );
        var patients = await world.Db.Patients.CountAsync();

        var preview = await world.App.PreviewXdSyncAsync(world.Context, default);

        Assert.Equal(1, preview.ToImport);
        Assert.True(preview.AppOnly >= 1);
        Assert.Equal(1, preview.WithoutMobile);
        Assert.Equal(patients, await world.Db.Patients.CountAsync());
        var listed = await world.App.PatientsNotInXdAsync(world.Context, 1, 100, default);
        Assert.Contains(listed.Items, x => x.Id == local.Id);
    }

    [PostgresFact]
    public async Task Key_collisions_are_rejected_on_manual_import_and_link_and_skipped_in_batch_sync()
    {
        await using var world = await WorldAsync();
        var firstId = Interlocked.Increment(ref nextCustomer);
        var collidingId = Interlocked.Increment(ref nextCustomer);
        var sharedA = Interlocked.Increment(ref nextCustomer);
        var sharedB = Interlocked.Increment(ref nextCustomer);
        world.Customers.AddRange([
            new XdCustomer(firstId, "KEY-COLLIDE", "Primeiro Cliente", null, null, null, false),
            new XdCustomer(collidingId, "key-collide", "Segundo Mesmo Key", null, null, null, false),
            new XdCustomer(sharedA, "SHARED-BATCH", "Partilhado A", null, null, null, false),
            new XdCustomer(sharedB, "shared-batch", "Partilhado B", null, null, null, false),
        ]);
        world
            .Xd.Setup(x => x.GetCustomerAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((int id, CancellationToken _) => world.Customers.SingleOrDefault(x => x.Id == id));

        var imported = await world.App.ImportPatientAsync(world.Context, firstId, default);
        await Assert.ThrowsAsync<ConflictException>(() =>
            world.App.ImportPatientAsync(world.Context, collidingId, default)
        );

        var otherLocal = await world.App.CreatePatientAsync(
            world.Context,
            new CreatePatient("Ficha Local"),
            default
        );
        await Assert.ThrowsAsync<ConflictException>(() =>
            world.App.LinkPatientAsync(world.Context, otherLocal.Id, collidingId, default)
        );
        // Repeating the exact same link on the already-linked patient is idempotent.
        await world.App.LinkPatientAsync(world.Context, imported.Id, firstId, default);

        var sync = await world.App.SyncAllXdCustomersAsync(world.Context, default);
        Assert.Equal(0, sync.Imported);
        Assert.Equal(3, sync.NeedsReview);
        Assert.Equal(
            1,
            await world.Db.CustomerReferences.CountAsync(x =>
                x.ClinicId == world.Context.ClinicId
                && (
                    x.CustomerId == firstId
                    || x.CustomerId == collidingId
                    || x.CustomerId == sharedA
                    || x.CustomerId == sharedB
                )
            )
        );
    }
}

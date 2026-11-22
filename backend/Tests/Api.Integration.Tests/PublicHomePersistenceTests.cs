using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Infrastructure;
using GabineteFlow.Infrastructure.Repositories;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace GabineteFlow.Api.Integration.Tests;

public sealed class PublicHomeEquipmentPersistenceTests(PostgresFixture fixture)
    : IClassFixture<PostgresFixture>
{
    [PostgresFact]
    public async Task Home_exposes_equipment_details_and_published_photos_while_booking_is_paused()
    {
        const string slug = "home-equipment";
        var clinic = fixture.ClinicId;
        var published = new Equipment(clinic, "Laser", published: true, inMaintenance: true);
        var draft = new Equipment(clinic, "Ecógrafo", published: true);
        var noPhoto = new Equipment(clinic, "Bicicleta", published: true);
        var service = new Service(clinic, "Consulta", 30, 20, equipmentId: published.Id);
        var settings = new OnlineBookingSettings(clinic, slug);
        settings.Update(false, slug, 12, 30, [service.Id], null);
        var profile = new PublicProfile(clinic);
        profile.Update(null, null, null, null, null, null, null, null, [], true, true, true, true, true);
        var png = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jP1sAAAAASUVORK5CYII="
        );
        var publishedPhoto = new OnlineBookingPhoto(clinic, published.Id);
        publishedPhoto.Update(png, published: true);
        var draftPhoto = new OnlineBookingPhoto(clinic, draft.Id);
        draftPhoto.Update(png, published: false);
        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.AddRange(published, draft, noPhoto, service, settings, profile, publishedPhoto, draftPhoto);
            await db.SaveChangesAsync();
        }

        using var client = fixture.Client();
        var home = await client.GetFromJsonAsync<JsonElement>($"/api/public/booking/{slug}/home");
        Assert.True(home.GetProperty("bookingPaused").GetBoolean());
        Assert.Equal(
            published.Id,
            Assert.Single(home.GetProperty("services").EnumerateArray()).GetProperty("equipmentId").GetGuid()
        );
        var cards = home.GetProperty("equipment")
            .EnumerateArray()
            .ToDictionary(x => x.GetProperty("id").GetGuid());
        Assert.Equal(3, cards.Count);
        var photoUrl = cards[published.Id].GetProperty("imageUrl").GetString();
        Assert.Equal($"/api/public/booking/{slug}/images/{published.Id}", photoUrl);
        Assert.True(cards[published.Id].GetProperty("inMaintenance").GetBoolean());
        foreach (var machine in new[] { draft, noPhoto })
        {
            Assert.Equal(JsonValueKind.Null, cards[machine.Id].GetProperty("imageUrl").ValueKind);
            Assert.False(cards[machine.Id].GetProperty("inMaintenance").GetBoolean());
        }

        using var photo = await client.GetAsync(photoUrl);
        Assert.Equal(HttpStatusCode.OK, photo.StatusCode);
        Assert.Equal("image/png", photo.Content.Headers.ContentType?.MediaType);
        Assert.Equal(png, await photo.Content.ReadAsByteArrayAsync());
        using var unpublished = await client.GetAsync($"/api/public/booking/{slug}/images/{draft.Id}");
        Assert.Equal(HttpStatusCode.NotFound, unpublished.StatusCode);
    }
}

public sealed class PublicHomePersistenceTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(15);
    private ClinicContext Context => new(fixture.ClinicId, "actor");

    [PostgresFact]
    public async Task Concurrent_first_profile_saves_return_one_success_and_write_one_audit_row()
    {
        var gate = new SaveGate<PublicProfile>(EntityState.Added, expectedContexts: 2);
        using var factory = fixture.Factory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
                services.ConfigureDbContext<ApplicationDbContext>(options => options.AddInterceptors(gate))
            )
        );
        using var first = factory.CreateClient(new() { BaseAddress = new("https://localhost") });
        using var second = factory.CreateClient(new() { BaseAddress = new("https://localhost") });
        foreach (var client in new[] { first, second })
        {
            using var login = await OnlineBookingTests.Send(
                client,
                HttpMethod.Post,
                "/api/auth/login",
                new { username = "admin", password = fixture.Password }
            );
            Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);
        }

        var profile = new SavePublicProfile(
            "Primeiro",
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            [],
            true,
            true,
            false,
            true,
            0
        );
        var firstSave = OnlineBookingTests.Send(
            first,
            HttpMethod.Put,
            "/api/online-booking/profile",
            profile
        );
        var secondSave = OnlineBookingTests.Send(
            second,
            HttpMethod.Put,
            "/api/online-booking/profile",
            profile with
            {
                Tagline = "Segundo",
            }
        );
        try
        {
            // Both requests have read absence, accepted version zero and staged an INSERT in separate contexts.
            await gate.Ready.WaitAsync(WaitLimit);
        }
        finally
        {
            gate.Release();
        }
        using var firstResponse = await firstSave.WaitAsync(WaitLimit);
        using var secondResponse = await secondSave.WaitAsync(WaitLimit);
        var responses = new[] { firstResponse, secondResponse };
        var success = Assert.Single(responses, response => response.StatusCode == HttpStatusCode.OK);
        Assert.Single(responses, response => response.StatusCode == HttpStatusCode.PreconditionFailed);
        var saved = (await success.Content.ReadFromJsonAsync<PublicProfileView>())!;
        Assert.Equal(1, saved.Version);

        await using var db = OpenContext();
        var persisted = await db.PublicProfiles.SingleAsync(x => x.ClinicId == fixture.ClinicId);
        Assert.Equal(saved.Tagline, persisted.Tagline);
        Assert.Equal(saved.Version, persisted.Version);
        var audit = await db.AuditEntries.SingleAsync(x =>
            x.ClinicId == fixture.ClinicId && x.Action == "OnlineBooking.ProfileUpdated"
        );
        Assert.Equal(fixture.ClinicId, audit.ResourceId);
    }

    [PostgresTheory]
    [InlineData("Service", true)]
    [InlineData("Service", false)]
    [InlineData("Practitioner", true)]
    [InlineData("Practitioner", false)]
    public async Task New_catalog_assignments_wait_for_archive_and_recheck_activity(
        string kind,
        bool creating
    )
    {
        var type = new CatalogType(fixture.ClinicId, kind, $"Arquivo {Guid.NewGuid():N}");
        var service = new Service(fixture.ClinicId, "Consulta", 30, 20);
        var person = new Practitioner(fixture.ClinicId, "Ana");
        await using var seed = OpenContext();
        seed.AddRange(type, service, person);
        await seed.SaveChangesAsync();

        var gate = new SaveGate<CatalogType>(EntityState.Modified);
        await using var archiveDb = OpenContext(gate);
        await using var assignmentDb = OpenContext();
        await archiveDb.Database.OpenConnectionAsync();
        await assignmentDb.Database.OpenConnectionAsync();
        var archive = new ClinicRepository(archiveDb, TimeProvider.System).SetCatalogTypeActiveAsync(
            Context,
            type.Id,
            new ChangeActive(false, type.Version),
            default
        );
        var repository = new ClinicRepository(assignmentDb, TimeProvider.System);
        var newService = new Service(fixture.ClinicId, "Nova consulta", 30, 20, type.Id);
        var newPerson = new Practitioner(fixture.ClinicId, "Outra pessoa", type.Id);

        Task assignment;
        try
        {
            await gate.Ready.WaitAsync(WaitLimit);
            assignment = (kind, creating) switch
            {
                ("Service", true) => repository.AddServiceAsync(newService, Context.ActorId, default),
                ("Service", false) => repository.UpdateServiceAsync(
                    Context,
                    service.Id,
                    new UpdateService(service.Name, 30, 20, type.Id, service.Version),
                    default
                ),
                ("Practitioner", true) => repository.AddPractitionerAsync(
                    newPerson,
                    Context.ActorId,
                    default
                ),
                _ => repository.UpdatePractitionerAsync(
                    Context,
                    person.Id,
                    new UpdatePractitioner(person.Name, type.Id, person.Version),
                    default
                ),
            };
            await AssertBlockedByAsync(assignmentDb, archiveDb, assignment);
        }
        finally
        {
            gate.Release();
        }

        Assert.False((await archive.WaitAsync(WaitLimit)).Active);
        await Assert.ThrowsAsync<DomainException>(() => assignment.WaitAsync(WaitLimit));
        Assert.False(
            await seed.Services.AnyAsync(x => x.ClinicId == fixture.ClinicId && x.TypeId == type.Id)
        );
        Assert.False(
            await seed.Practitioners.AnyAsync(x => x.ClinicId == fixture.ClinicId && x.TypeId == type.Id)
        );
    }

    [PostgresFact]
    public async Task Catalog_validation_does_not_resolve_types_for_a_service_outside_the_clinic()
    {
        await using var db = OpenContext();
        var foreignClinic = new Clinic(Guid.NewGuid(), "Outro gabinete");
        var foreignService = new Service(foreignClinic.Id, "Consulta", 30, 20);
        db.AddRange(foreignClinic, foreignService);
        await db.SaveChangesAsync();

        var repository = new ClinicRepository(db, TimeProvider.System);
        await Assert.ThrowsAsync<NotFoundException>(() =>
            repository.UpdateServiceAsync(
                Context,
                foreignService.Id,
                new UpdateService("Consulta", 30, 20, Guid.NewGuid(), 1),
                default
            )
        );
    }

    [PostgresFact]
    public async Task Service_reactivation_waits_for_equipment_deactivation_and_rechecks_activity()
    {
        await using var seed = OpenContext();
        var machine = new Equipment(fixture.ClinicId, "Laser");
        var service = new Service(fixture.ClinicId, "Consulta com laser", 30, 20, equipmentId: machine.Id);
        service.Deactivate();
        seed.AddRange(machine, service);
        await seed.SaveChangesAsync();

        var gate = new SaveGate<Equipment>(EntityState.Modified);
        await using var equipmentDb = OpenContext(gate);
        await using var serviceDb = OpenContext();
        await equipmentDb.Database.OpenConnectionAsync();
        await serviceDb.Database.OpenConnectionAsync();
        var deactivate = new EquipmentRepository(equipmentDb, TimeProvider.System).UpdateAsync(
            Context,
            machine.Id,
            new UpdateEquipment(machine.Name, false, machine.Version),
            default
        );

        Task<Service> reactivate;
        try
        {
            await gate.Ready.WaitAsync(WaitLimit);
            reactivate = new ClinicRepository(serviceDb, TimeProvider.System).SetServiceActiveAsync(
                Context,
                service.Id,
                new ChangeActive(true, service.Version),
                default
            );
            await AssertBlockedByAsync(serviceDb, equipmentDb, reactivate);
        }
        finally
        {
            gate.Release();
        }

        Assert.False((await deactivate.WaitAsync(WaitLimit)).Active);
        await Assert.ThrowsAsync<DomainException>(() => reactivate.WaitAsync(WaitLimit));
        var persisted = await seed
            .Services.AsNoTracking()
            .SingleAsync(x => x.ClinicId == fixture.ClinicId && x.Id == service.Id);
        Assert.False(persisted.Active);
        Assert.Equal(service.Version, persisted.Version);
        Assert.False(
            await seed.AuditEntries.AnyAsync(x =>
                x.ClinicId == fixture.ClinicId && x.ResourceId == service.Id
            )
        );
    }

    private ApplicationDbContext OpenContext(params IInterceptor[] interceptors) =>
        new(
            new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseNpgsql(fixture.Connection)
                .AddInterceptors(interceptors)
                .Options
        );

    private async Task AssertBlockedByAsync(
        ApplicationDbContext waiter,
        ApplicationDbContext holder,
        Task operation
    )
    {
        var waitingPid = ((NpgsqlConnection)waiter.Database.GetDbConnection()).ProcessID;
        var holdingPid = ((NpgsqlConnection)holder.Database.GetDbConnection()).ProcessID;
        await using var observer = OpenContext();
        using var timeout = new CancellationTokenSource(WaitLimit);
        while (!operation.IsCompleted)
        {
            var blocked = await observer
                .Database.SqlQuery<bool>(
                    $"SELECT {holdingPid} = ANY(pg_blocking_pids({waitingPid})) AS \"Value\""
                )
                .SingleAsync(timeout.Token);
            if (blocked)
                return;
            await Task.Delay(20, timeout.Token);
        }
        Assert.Fail("The write completed before the transaction holding the shared lock could commit.");
    }

    private sealed class SaveGate<TEntity>(EntityState state, int expectedContexts = 1)
        : SaveChangesInterceptor
        where TEntity : class
    {
        private readonly ConcurrentDictionary<Guid, byte> contexts = new();
        private readonly TaskCompletionSource reached = new(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        private readonly TaskCompletionSource release = new(
            TaskCreationOptions.RunContinuationsAsynchronously
        );

        public Task Ready => reached.Task;

        public void Release() => release.TrySetResult();

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default
        )
        {
            var db = eventData.Context!;
            if (db.ChangeTracker.Entries<TEntity>().Any(x => x.State == state))
            {
                if (contexts.TryAdd(db.ContextId.InstanceId, 0) && contexts.Count == expectedContexts)
                    reached.TrySetResult();
                await release.Task.WaitAsync(WaitLimit + WaitLimit, cancellationToken);
            }
            return result;
        }
    }
}

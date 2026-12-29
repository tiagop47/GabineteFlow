using System.Collections.Concurrent;
using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Infrastructure;
using GabineteFlow.Infrastructure.Repositories;
using GabineteFlow.Scheduling.Abstractions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace GabineteFlow.Api.Integration.Tests;

public sealed partial class BusinessRuleSecurityTests
{
    [PostgresFact]
    public async Task A_deactivated_employee_can_return_but_a_removed_employee_cannot()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var employee = await Employee(world, leader);
        var path = $"/api/team/members/{employee.Member.Id}";
        using var deactivated = await Send(
            leader,
            HttpMethod.Put,
            path,
            new UpdateTeamMember("Employee", false, 0, employee.Member.Version)
        );
        Assert.Equal(HttpStatusCode.OK, deactivated.StatusCode);
        var inactive = (await deactivated.Content.ReadFromJsonAsync<TeamMemberView>())!;
        using var reactivated = await Send(
            leader,
            HttpMethod.Put,
            path,
            new UpdateTeamMember("Employee", true, 0, inactive.Version)
        );
        Assert.Equal(HttpStatusCode.OK, reactivated.StatusCode);
        var active = (await reactivated.Content.ReadFromJsonAsync<TeamMemberView>())!;
        Assert.True(active.Active);

        using var removed = await Send(leader, HttpMethod.Delete, path);
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        var members = await leader.GetFromJsonAsync<PagedResult<TeamMemberView>>(
            "/api/team/members?active=false"
        );
        var historical = Assert.Single(members!.Items, x => x.Id == employee.Member.Id);
        Assert.False(historical.Active);
        using var rejected = await Send(
            leader,
            HttpMethod.Put,
            path,
            new UpdateTeamMember("Employee", true, 0, historical.Version)
        );
        Assert.Equal(HttpStatusCode.Conflict, rejected.StatusCode);
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.False(
            await db.StaffMembers.Where(x => x.Id == historical.Id).Select(x => x.Active).SingleAsync()
        );
    }

    [PostgresFact]
    public async Task Travel_changes_ignore_machine_only_bookings_and_pending_requests_but_check_accepted_visits()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var employee = await Employee(world, leader);
        using var assignment = await Send(
            leader,
            HttpMethod.Put,
            $"/api/team/members/{employee.Member.Id}/assignments/{world.SecondClinic}",
            new AssignTeamMember("Practitioner")
        );
        Assert.Equal(HttpStatusCode.OK, assignment.StatusCode);
        var member = (await assignment.Content.ReadFromJsonAsync<TeamMemberView>())!;
        var secondProfile = Assert
            .Single(member.Assignments, x => x.EstablishmentId == world.SecondClinic)
            .PractitionerId!.Value;
        var start = DateTimeOffset.UtcNow.AddDays(2);
        await SeedTeamBooking(world.Clinic, employee.Practitioner, start, member.Id);
        await SeedTeamBooking(
            world.SecondClinic,
            secondProfile,
            start.AddMinutes(10),
            member.Id,
            machineOnly: true
        );
        await SeedTeamBooking(world.SecondClinic, secondProfile, start.AddMinutes(20), member.Id, true);

        var path = $"/api/team/members/{member.Id}";
        using var changed = await Send(
            leader,
            HttpMethod.Put,
            path,
            new UpdateTeamMember("Employee", true, 20, member.Version)
        );
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        var updated = (await changed.Content.ReadFromJsonAsync<TeamMemberView>())!;
        Assert.Equal(20, updated.TransferBufferMinutes);

        await SeedTeamBooking(world.SecondClinic, secondProfile, start.AddMinutes(70), member.Id);
        using var conflict = await Send(
            leader,
            HttpMethod.Put,
            path,
            new UpdateTeamMember("Employee", true, 30, updated.Version)
        );
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
    }

    [PostgresFact]
    public async Task Historical_appointment_can_be_updated_but_cannot_be_moved_to_an_inactive_employee()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var employee = await Employee(world, leader);
        var booking = await SeedTeamBooking(
            world.Clinic,
            employee.Practitioner,
            DateTimeOffset.UtcNow.AddDays(-1),
            employee.Member.Id
        );
        using var deactivated = await Send(
            leader,
            HttpMethod.Put,
            $"/api/team/members/{employee.Member.Id}",
            new UpdateTeamMember("Employee", false, 0, employee.Member.Version)
        );
        Assert.Equal(HttpStatusCode.OK, deactivated.StatusCode);

        var path = $"/api/appointments/{booking.Id}";
        using var arrived = await Send(leader, HttpMethod.Post, $"{path}/arrival", version: booking.Version);
        Assert.Equal(HttpStatusCode.OK, arrived.StatusCode);
        Assert.Equal(
            "Arrived",
            (await arrived.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("attendance").GetString()
        );
        using var confirmed = await Send(
            leader,
            HttpMethod.Post,
            $"{path}/confirm",
            version: booking.Version + 1
        );
        Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);
        using var settled = await Send(
            leader,
            HttpMethod.Post,
            $"{path}/settle-free",
            version: booking.Version + 2
        );
        Assert.Equal(HttpStatusCode.OK, settled.StatusCode);
        Assert.True(
            (await settled.Content.ReadFromJsonAsync<JsonElement>())
                .GetProperty("paymentRecorded")
                .GetBoolean()
        );
        using var moved = await Send(
            leader,
            HttpMethod.Post,
            $"{path}/reschedule",
            new { startsAt = DateTimeOffset.UtcNow.AddDays(1), durationMinutes = 45 },
            version: booking.Version + 3
        );
        Assert.Equal(HttpStatusCode.Conflict, moved.StatusCode);
    }

    [PostgresFact]
    public async Task A_pending_online_request_can_follow_a_new_agenda_assignment_despite_overlapping_a_visit()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var employee = await Employee(world, leader);
        var start = DateTimeOffset.UtcNow.AddDays(2);
        await SeedTeamBooking(world.Clinic, employee.Practitioner, start, employee.Member.Id);
        var pending = await SeedTeamBooking(world.SecondClinic, null, start, null, true);

        using var assigned = await Send(
            leader,
            HttpMethod.Put,
            $"/api/team/members/{employee.Member.Id}/assignments/{world.SecondClinic}",
            new AssignTeamMember("Practitioner", pending.PractitionerId)
        );
        Assert.Equal(HttpStatusCode.OK, assigned.StatusCode);
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var persisted = await db.Appointments.SingleAsync(x => x.Id == pending.Id);
        Assert.Equal(employee.Member.Id, persisted.StaffMemberId);
        Assert.True(persisted.PendingApproval);
    }

    [PostgresFact]
    public async Task First_slots_apply_travel_and_machine_cleanup_independently()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var employee = await Employee(world, leader, 15);
        using var assignment = await Send(
            leader,
            HttpMethod.Put,
            $"/api/team/members/{employee.Member.Id}/assignments/{world.SecondClinic}",
            new AssignTeamMember("Practitioner")
        );
        Assert.Equal(HttpStatusCode.OK, assignment.StatusCode);
        var member = (await assignment.Content.ReadFromJsonAsync<TeamMemberView>())!;
        var other = member.Assignments.Single(x => x.EstablishmentId == world.SecondClinic).PractitionerId;
        var start = new DateTimeOffset(2032, 4, 5, 9, 0, 0, TimeSpan.Zero);
        await SeedTeamBooking(world.SecondClinic, other!.Value, start, member.Id);
        var booked = await SeedTeamBooking(
            world.Clinic,
            null,
            start.AddMinutes(20),
            null,
            machineOnly: true,
            cleanup: 5
        );
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var free = new Equipment(world.Clinic, "Livre");
        var attended = new Service(world.Clinic, "Assistido", 20, 10, equipmentId: free.Id);
        var unattended = new Service(
            world.Clinic,
            "Autónomo",
            20,
            10,
            equipmentId: free.Id,
            occupiesPractitioner: false
        );
        var cleaning = new Service(
            world.Clinic,
            "Limpeza",
            20,
            10,
            equipmentId: booked.EquipmentId,
            occupiesPractitioner: false
        );
        db.AddRange(free, attended, unattended, cleaning);
        await db.SaveChangesAsync();

        var slots = await new SlotRepository(db, new AgendaAccessContext()).FirstByServiceAsync(
            world.Clinic,
            [employee.Practitioner],
            [attended.Id, unattended.Id, cleaning.Id],
            start,
            start.AddHours(2),
            5,
            default
        );
        Assert.Equal(start.AddMinutes(60), slots[attended.Id].StartsAt);
        Assert.Equal(start, slots[unattended.Id].StartsAt);
        // A 20-minute gap cannot fit 20 minutes plus cleanup. The existing session ends at 10:05.
        Assert.Equal(start.AddMinutes(70), slots[cleaning.Id].StartsAt);
    }

    private sealed class StaffConflictQueryCounter : DbCommandInterceptor
    {
        private int count;
        private readonly ConcurrentQueue<string> texts = new();

        public int StaffConflictQueries => Volatile.Read(ref count);

        public IReadOnlyCollection<string> Texts => texts;

        public void Reset()
        {
            Interlocked.Exchange(ref count, 0);
            while (texts.TryDequeue(out _)) { }
        }

        private void Count(DbCommand command)
        {
            if (IsStaffConflictQuery(command))
            {
                Interlocked.Increment(ref count);
                texts.Enqueue(command.CommandText);
            }
        }

        private static bool IsStaffConflictQuery(DbCommand command)
        {
            // EF consumes batched writes through a reader as well, and full-entity appointment
            // loads list StaffMemberId as a column; only the conflict SELECT filters on it.
            var sql = command.CommandText.TrimStart();
            if (!sql.StartsWith("SELECT", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            sql = sql.Replace(" ", "", StringComparison.Ordinal);
            return sql.Contains("\"Appointments\"", StringComparison.Ordinal)
                && sql.Contains("\"StaffMemberId\"=@", StringComparison.Ordinal);
        }

        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result
        )
        {
            Count(command);
            return base.ReaderExecuting(command, eventData, result);
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default
        )
        {
            Count(command);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }

        public override InterceptionResult<object> ScalarExecuting(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<object> result
        )
        {
            Count(command);
            return base.ScalarExecuting(command, eventData, result);
        }

        public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<object> result,
            CancellationToken cancellationToken = default
        )
        {
            Count(command);
            return base.ScalarExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    [PostgresFact]
    public async Task Agenda_assignment_checks_all_future_bookings_with_one_staff_conflict_query()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var employee = await Employee(world, leader);
        var start = DateTimeOffset.UtcNow.AddDays(2);
        var profile = await SeedTeamBooking(world.SecondClinic, null, start, null);
        var profileId = profile.PractitionerId;
        for (var i = 1; i < 10; i++)
        {
            await SeedTeamBooking(world.SecondClinic, profileId, start.AddHours(2 * i), null);
        }

        await SeedTeamBooking(world.SecondClinic, profileId, start.AddHours(20), null, true);
        await SeedTeamBooking(world.SecondClinic, profileId, start.AddHours(22), null, machineOnly: true);

        var counter = new StaffConflictQueryCounter();
        using var observed = world.Factory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
                services.ConfigureDbContext<ApplicationDbContext>(options => options.AddInterceptors(counter))
            )
        );
        using var client = observed.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                AllowAutoRedirect = false,
            }
        );
        client.DefaultRequestHeaders.Add("X-Establishment-Id", world.Clinic.ToString());
        using var login = await Send(
            client,
            HttpMethod.Post,
            "/api/auth/login",
            new { username = "admin", password = fixture.Password }
        );
        Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);

        counter.Reset();
        using var assigned = await Send(
            client,
            HttpMethod.Put,
            $"/api/team/members/{employee.Member.Id}/assignments/{world.SecondClinic}",
            new AssignTeamMember("Practitioner", profileId)
        );
        Assert.True(assigned.StatusCode == HttpStatusCode.OK, await assigned.Content.ReadAsStringAsync());
        Assert.True(
            counter.StaffConflictQueries == 1,
            $"expected 1 staff conflict query, got {counter.StaffConflictQueries}:\n"
                + string.Join("\n---\n", counter.Texts)
        );

        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var moved = await db
            .Appointments.Where(x => x.ClinicId == world.SecondClinic && x.PractitionerId == profileId)
            .ToListAsync();
        Assert.Equal(12, moved.Count);
        Assert.All(moved, x => Assert.Equal(employee.Member.Id, x.StaffMemberId));
    }

    [PostgresFact]
    public async Task Agenda_assignment_enforces_cross_clinic_travel_buffer_and_rolls_back_conflicts()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var employee = await Employee(world, leader, 30);
        var start = DateTimeOffset.UtcNow.AddDays(2);
        await SeedTeamBooking(world.Clinic, employee.Practitioner, start, employee.Member.Id);

        // 1 minute inside the 30-minute travel buffer after the clinic-A booking ends at start+45.
        var conflicting = await SeedTeamBooking(world.SecondClinic, null, start.AddMinutes(74), null);
        using var rejected = await Send(
            leader,
            HttpMethod.Put,
            $"/api/team/members/{employee.Member.Id}/assignments/{world.SecondClinic}",
            new AssignTeamMember("Practitioner", conflicting.PractitionerId)
        );
        Assert.Equal(HttpStatusCode.Conflict, rejected.StatusCode);

        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            Assert.Null((await db.Appointments.SingleAsync(x => x.Id == conflicting.Id)).StaffMemberId);
            Assert.False(
                await db.PractitionerStaffLinks.AnyAsync(x =>
                    x.ClinicId == world.SecondClinic
                    && x.PractitionerId == conflicting.PractitionerId
                    && x.StaffMemberId == employee.Member.Id
                )
            );
        }

        // Strictly outside the half-open buffer: start - 30min is past the clinic-A booking end.
        var clear = await SeedTeamBooking(world.SecondClinic, null, start.AddMinutes(76), null);
        using var assigned = await Send(
            leader,
            HttpMethod.Put,
            $"/api/team/members/{employee.Member.Id}/assignments/{world.SecondClinic}",
            new AssignTeamMember("Practitioner", clear.PractitionerId)
        );
        Assert.True(assigned.StatusCode == HttpStatusCode.OK, await assigned.Content.ReadAsStringAsync());
        await using var check = fixture.Factory.Services.CreateAsyncScope();
        var persisted = await check
            .ServiceProvider.GetRequiredService<ApplicationDbContext>()
            .Appointments.SingleAsync(x => x.Id == clear.Id);
        Assert.Equal(employee.Member.Id, persisted.StaffMemberId);
    }

    [PostgresFact]
    public async Task Batch_assignment_rolls_back_every_booking_when_only_one_conflicts()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var employee = await Employee(world, leader, 30);
        var start = DateTimeOffset.UtcNow.AddDays(2);
        await SeedTeamBooking(world.Clinic, employee.Practitioner, start, employee.Member.Id);

        // Three future bookings on one SecondClinic profile: two clear of the travel buffer
        // and, last by start time, one inside it, so the batch must fail as a whole.
        var first = await SeedTeamBooking(world.SecondClinic, null, start.AddHours(-3), null);
        var profile = first.PractitionerId;
        var second = await SeedTeamBooking(world.SecondClinic, profile, start.AddHours(-2), null);
        var conflicting = await SeedTeamBooking(world.SecondClinic, profile, start.AddMinutes(74), null);

        using var rejected = await Send(
            leader,
            HttpMethod.Put,
            $"/api/team/members/{employee.Member.Id}/assignments/{world.SecondClinic}",
            new AssignTeamMember("Practitioner", profile)
        );
        Assert.Equal(HttpStatusCode.Conflict, rejected.StatusCode);

        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        foreach (var booking in new[] { first, second, conflicting })
        {
            Assert.Null((await db.Appointments.SingleAsync(x => x.Id == booking.Id)).StaffMemberId);
        }

        Assert.False(
            await db.PractitionerStaffLinks.AnyAsync(x =>
                x.ClinicId == world.SecondClinic
                && x.PractitionerId == profile
                && x.StaffMemberId == employee.Member.Id
            )
        );
    }

    [PostgresFact]
    public async Task Travel_buffer_boundary_succeeds_at_exactly_thirty_minutes()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var employee = await Employee(world, leader, 30);
        var start = DateTimeOffset.UtcNow.AddDays(2);
        // 45-minute clinic-A booking ends at start+45; a SecondClinic booking at start+75 leaves
        // exactly the 30-minute buffer, and the half-open check must accept it.
        await SeedTeamBooking(world.Clinic, employee.Practitioner, start, employee.Member.Id);
        var clear = await SeedTeamBooking(world.SecondClinic, null, start.AddMinutes(75), null);

        using var assigned = await Send(
            leader,
            HttpMethod.Put,
            $"/api/team/members/{employee.Member.Id}/assignments/{world.SecondClinic}",
            new AssignTeamMember("Practitioner", clear.PractitionerId)
        );
        Assert.True(assigned.StatusCode == HttpStatusCode.OK, await assigned.Content.ReadAsStringAsync());
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var persisted = await db.Appointments.SingleAsync(x => x.Id == clear.Id);
        Assert.Equal(employee.Member.Id, persisted.StaffMemberId);
    }

    [PostgresFact]
    public async Task Batch_staff_check_rejects_inactive_staff_before_querying()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        var employee = await Employee(world, leader);
        var booking = await SeedTeamBooking(
            world.Clinic,
            employee.Practitioner,
            DateTimeOffset.UtcNow.AddDays(2),
            employee.Member.Id
        );
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var staff = await db.StaffMembers.SingleAsync(x => x.Id == employee.Member.Id);
        staff.Change("Employee", false, 0);
        var persisted = await db.Appointments.SingleAsync(x => x.Id == booking.Id);
        var error = await Assert.ThrowsAsync<ConflictException>(() =>
            StaffConcurrency.EnsureAvailableBatchAsync(db, [persisted], staff, default)
        );
        Assert.Equal("O colaborador está inativo.", error.Message);
    }

    [PostgresFact]
    public async Task Batch_staff_check_advances_past_early_expiring_candidates_and_honours_boundaries()
    {
        await using var world = await CreateWorld();
        using var leader = await Login(world);
        // The 30-minute buffer widens the batched candidate window without changing the
        // same-clinic overlap bounds, so the exact-boundary candidate is loaded and the
        // half-open comparison itself decides.
        var employee = await Employee(world, leader, 30);
        // Whole-second start: PostgreSQL keeps microseconds, so sub-second ticks would make
        // the in-memory booking ends differ from the DB-truncated candidate starts.
        var now = DateTimeOffset.UtcNow.AddDays(2);
        var start = new DateTimeOffset(now.Ticks - now.Ticks % TimeSpan.TicksPerSecond, TimeSpan.Zero);

        // Two existing staff bookings on the same clinic: the first ends inside the batch
        // window but before the later incoming booking, so the sorted sweep must skip it via
        // head advancement instead of rescanning it; the second overlaps the later booking.
        await SeedTeamBooking(world.Clinic, null, start.AddHours(2).AddMinutes(50), employee.Member.Id);
        await SeedTeamBooking(world.Clinic, null, start.AddHours(5), employee.Member.Id);

        // Incoming bookings are passed deliberately unordered: the later one is listed first.
        var later = await SeedTeamBooking(world.Clinic, null, start.AddHours(5).AddMinutes(15), null);
        var earlier = await SeedTeamBooking(world.Clinic, null, start.AddHours(2), null);
        var exactBoundary = await SeedTeamBooking(world.Clinic, null, start.AddHours(4).AddMinutes(15), null);

        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var staff = await db.StaffMembers.SingleAsync(x => x.Id == employee.Member.Id);
        var error = await Assert.ThrowsAsync<ConflictException>(() =>
            StaffConcurrency.EnsureAvailableBatchAsync(db, [later, earlier], staff, default)
        );
        Assert.Equal(
            "O colaborador tem outra marcação ou não dispõe do tempo de deslocação entre gabinetes.",
            error.Message
        );

        // The exact-boundary booking ends precisely when the second staff appointment starts;
        // the half-open overlap check must let it through.
        await StaffConcurrency.EnsureAvailableBatchAsync(db, [exactBoundary], staff, default);
    }

    private async Task<Appointment> SeedTeamBooking(
        Guid clinic,
        Guid? profileId,
        DateTimeOffset start,
        Guid? staffId,
        bool pending = false,
        bool machineOnly = false,
        int cleanup = 0
    )
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var organization = await db
            .ClinicOrganizations.Where(x => x.ClinicId == clinic)
            .Select(x => x.OrganizationId)
            .SingleAsync();
        var patient = new Patient(organization, "Synthetic patient", DateTimeOffset.UtcNow);
        var practitioner = profileId is Guid id
            ? await db.Practitioners.SingleAsync(x => x.ClinicId == clinic && x.Id == id)
            : db.Practitioners.Add(new Practitioner(clinic, "Available profile")).Entity;
        var equipmentId = machineOnly
            ? db.Equipment.Add(new Equipment(clinic, "Synthetic machine", cleanupMinutes: cleanup)).Entity.Id
            : (Guid?)null;
        var service = new Service(
            clinic,
            "Synthetic service",
            45,
            0,
            equipmentId: equipmentId,
            occupiesPractitioner: !machineOnly
        );
        var appointment = Appointment.Schedule(
            clinic,
            patient,
            service,
            practitioner,
            start,
            null,
            null,
            null
        );
        if (machineOnly)
        {
            appointment.SetEquipmentCleanup(cleanup);
        }

        if (staffId is Guid member)
        {
            appointment.AssignStaff(organization, member);
        }

        if (pending)
        {
            appointment.MarkOnlineRequest();
        }

        db.AddRange(patient, service, appointment);
        await db.SaveChangesAsync();
        return appointment;
    }
}

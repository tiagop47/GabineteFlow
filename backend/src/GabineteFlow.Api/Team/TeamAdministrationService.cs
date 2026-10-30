using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Admin.Domain.Enums;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Security;
using GabineteFlow.Domain;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Infrastructure;
using GabineteFlow.Infrastructure.Repositories;
using GabineteFlow.Infrastructure.Tenancy;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace GabineteFlow.Api.Team;

public sealed record CreateTeamMember(
    string Name,
    string? Username = null,
    string? Password = null,
    string? ExistingUserId = null,
    int TransferBufferMinutes = 0,
    Guid? EstablishmentId = null,
    string? Email = null
);

public sealed record UpdateTeamMember(string Name, bool Active, int TransferBufferMinutes, int Version);

public sealed record SetTeamMemberPermissions(IReadOnlyList<string>? Permissions, int Version);

public sealed record AssignTeamMember(string Role, Guid? PractitionerId = null, int Version = 0);

public sealed record CreateOrganizationEstablishment(string Name, string? TimeZone = null);

public sealed record UpdateOrganizationEstablishment(
    string Name,
    string TimeZone,
    bool Active,
    string PreviousName,
    string PreviousTimeZone,
    bool PreviousActive
);

public sealed record TeamAssignmentView(
    Guid EstablishmentId,
    string EstablishmentName,
    string Role,
    bool Active,
    Guid? PractitionerId,
    int Version
);

public sealed record AgendaProfileView(
    Guid Id,
    string Name,
    bool Active,
    Guid? StaffMemberId,
    string? StaffMemberName,
    int Appointments,
    int UpcomingAppointments
);

public sealed record TeamMemberView(
    Guid Id,
    string UserId,
    string Name,
    string? Username,
    bool Active,
    int TransferBufferMinutes,
    int Version,
    IReadOnlyList<TeamAssignmentView> Assignments,
    string? Email = null,
    bool EmailConfirmed = false,
    IReadOnlyList<string>? Permissions = null
);

// Team changes span operational identity and administrative memberships. Both contexts use
// the SAME connection/transaction; an identity is never committed without its staff record.
public sealed class TeamAdministrationService(
    ApplicationDbContext db,
    UserManager<AppUser> users,
    IHttpContextAccessor http,
    TimeProvider clock,
    TenantDataScope dataScope
)
{
    private TenantExecutionContext Tenant =>
        http.HttpContext?.Features.Get<TenantExecutionContext>() is { OrganizationRole: "Leader" } tenant
            ? tenant
            : throw new UnauthorizedAccessException("Só o líder da organização pode gerir a equipa.");

    private async Task<AdminDbContext> AdminAsync(CancellationToken ct)
    {
        var admin = new AdminDbContext(
            new DbContextOptionsBuilder<AdminDbContext>().UseNpgsql(db.Database.GetDbConnection()).Options
        );
        try
        {
            if (db.Database.CurrentTransaction is { } transaction)
                await admin.Database.UseTransactionAsync(transaction.GetDbTransaction(), ct);
            var tenant = Tenant;
            if (
                !await admin.OrganizationLeaders.AnyAsync(
                    x => x.OrganizationId == tenant.OrganizationId && x.UserId == tenant.UserId && x.Active,
                    ct
                )
                || !await admin.Organizations.AnyAsync(
                    x => x.Id == tenant.OrganizationId && x.Status == OrganizationStatus.Active,
                    ct
                )
            )
                throw new UnauthorizedAccessException("A liderança da organização já não está ativa.");
            return admin;
        }
        catch
        {
            await admin.DisposeAsync();
            throw;
        }
    }

    private async Task<Subscription> LockOrganizationAsync(AdminDbContext admin, CancellationToken ct)
    {
        var organizationId = Tenant.OrganizationId;
        var sub =
            await admin
                .Subscriptions.FromSqlInterpolated(
                    $"SELECT * FROM admin.subscriptions WHERE \"OrganizationId\" = {organizationId} FOR UPDATE"
                )
                .SingleOrDefaultAsync(ct)
            ?? throw new UnauthorizedAccessException("A organização não tem subscrição.");
        if (!sub.IsOperational(clock.GetUtcNow()))
            throw new UnauthorizedAccessException("A subscrição não permite esta operação.");
        return sub;
    }

    private async Task<HashSet<string>> ActiveUsersAsync(AdminDbContext admin, CancellationToken ct)
    {
        var org = Tenant.OrganizationId;
        var members = await admin
            .EstablishmentAccesses.Where(x => x.OrganizationId == org && x.Active)
            .Select(x => x.UserId)
            .Union(
                admin
                    .OrganizationLeaders.Where(x => x.OrganizationId == org && x.Active)
                    .Select(x => x.UserId)
            )
            .ToListAsync(ct);
        var staff = await db
            .StaffMembers.Where(x => x.OrganizationId == org && x.Active)
            .Select(x => x.UserId)
            .ToListAsync(ct);
        return members.Concat(staff).ToHashSet(StringComparer.Ordinal);
    }

    public async Task<GabineteFlow.Admin.Core.Dtos.EstablishmentView> CreateEstablishmentAsync(
        CreateOrganizationEstablishment request,
        CancellationToken ct
    )
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await using var admin = await AdminAsync(ct);
        await LockOrganizationAsync(admin, ct);
        var tenant = Tenant;
        var now = clock.GetUtcNow();
        var establishment = new Establishment(
            Guid.NewGuid(),
            tenant.OrganizationId,
            request.Name,
            request.TimeZone ?? "Europe/Lisbon",
            now
        );

        // Both ownership records and the operational workspace commit together.
        // Organization leadership already grants access; no extra user seat is created.
        admin.Establishments.Add(establishment);
        db.Clinics.Add(new Clinic(establishment.Id, establishment.Name, establishment.TimeZone));
        db.ClinicOrganizations.Add(new ClinicOrganization(establishment.Id, tenant.OrganizationId));
        admin.CommercialAuditEntries.Add(
            new(
                Guid.NewGuid(),
                tenant.UserId,
                "Establishment.Created",
                "Establishment",
                establishment.Id,
                $"Name={establishment.Name}",
                now
            )
        );
        Audit("Establishment.Created", establishment.Id);
        await admin.SaveChangesAsync(ct);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new(
            establishment.Id,
            establishment.OrganizationId,
            establishment.Name,
            establishment.TimeZone,
            establishment.Active,
            establishment.CreatedAt
        );
    }

    public async Task<IReadOnlyList<GabineteFlow.Admin.Core.Dtos.EstablishmentView>> ListEstablishmentsAsync(
        CancellationToken ct
    )
    {
        await using var admin = await AdminAsync(ct);
        return await admin
            .Establishments.AsNoTracking()
            .Where(x => x.OrganizationId == Tenant.OrganizationId)
            .OrderBy(x => x.Name)
            .Select(x => new GabineteFlow.Admin.Core.Dtos.EstablishmentView(
                x.Id,
                x.OrganizationId,
                x.Name,
                x.TimeZone,
                x.Active,
                x.CreatedAt
            ))
            .ToListAsync(ct);
    }

    public async Task<GabineteFlow.Admin.Core.Dtos.EstablishmentView> UpdateEstablishmentAsync(
        Guid id,
        UpdateOrganizationEstablishment request,
        CancellationToken ct
    )
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await using var admin = await AdminAsync(ct);
        await LockOrganizationAsync(admin, ct);
        var establishment =
            await admin
                .Establishments.FromSqlInterpolated(
                    $"SELECT * FROM admin.establishments WHERE \"Id\" = {id} AND \"OrganizationId\" = {Tenant.OrganizationId} FOR UPDATE"
                )
                .SingleOrDefaultAsync(ct)
            ?? throw new NotFoundException();
        if (
            establishment.Name != request.PreviousName
            || establishment.TimeZone != request.PreviousTimeZone
            || establishment.Active != request.PreviousActive
        )
            throw new StaleVersionException();
        if (!request.Active && id == Tenant.EstablishmentId)
            throw new ConflictException(
                "Selecione outro gabinete ativo antes de suspender o gabinete em uso. Deve manter um gabinete ativo para gerir a organização."
            );
        if (
            !await db.ClinicOrganizations.AnyAsync(
                x => x.ClinicId == id && x.OrganizationId == Tenant.OrganizationId,
                ct
            )
        )
            throw new ConflictException("A associação operacional do gabinete à empresa não é válida.");
        var clinic =
            await db.Clinics.SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException();
        establishment.UpdateDetails(request.Name, request.TimeZone);
        if (request.Active)
            establishment.Activate();
        else
            establishment.Deactivate();
        clinic.Update(establishment.Name, establishment.TimeZone);
        admin.CommercialAuditEntries.Add(
            new(
                Guid.NewGuid(),
                Tenant.UserId,
                "Establishment.Updated",
                "Establishment",
                id,
                $"Active={establishment.Active}",
                clock.GetUtcNow()
            )
        );
        Audit("Establishment.Updated", id);
        await admin.SaveChangesAsync(ct);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new(
            establishment.Id,
            establishment.OrganizationId,
            establishment.Name,
            establishment.TimeZone,
            establishment.Active,
            establishment.CreatedAt
        );
    }

    public async Task<PagedResult<TeamMemberView>> ListAsync(
        string? query,
        int page,
        int pageSize,
        CancellationToken ct,
        bool? active = null
    )
    {
        if (query?.Length > 100 || page is < 1 or > 10000 || pageSize is < 1 or > 100)
            throw new DomainException("Pesquisa ou paginação inválida.");
        await using var admin = await AdminAsync(ct);
        var org = Tenant.OrganizationId;
        var term = query?.Trim() ?? "";
        var filtered = db
            .StaffMembers.AsNoTracking()
            .Where(x =>
                x.OrganizationId == org
                && (active == null || x.Active == active.Value)
                && (term == "" || EF.Functions.ILike(x.Name, $"%{term}%"))
            );
        var count = await filtered.CountAsync(ct);
        page = Math.Min(page, Math.Max(1, (int)Math.Ceiling(count / (double)pageSize)));
        var rows = await filtered
            .OrderBy(x => x.Name)
            .ThenBy(x => x.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(ct);
        var staffIds = rows.Select(x => x.Id).ToArray();
        var userIds = rows.Select(x => x.UserId).ToArray();
        var accesses = await (
            from access in admin.EstablishmentAccesses.AsNoTracking()
            join est in admin.Establishments
                on new { access.OrganizationId, Id = access.EstablishmentId } equals new
                {
                    est.OrganizationId,
                    est.Id,
                }
            where access.OrganizationId == org && userIds.Contains(access.UserId)
            orderby est.Name
            select new
            {
                access.UserId,
                access.EstablishmentId,
                est.Name,
                access.Role,
                access.Active,
                access.Version,
            }
        ).ToListAsync(ct);
        var links = await db
            .PractitionerStaffLinks.AsNoTracking()
            .Where(x => x.OrganizationId == org && staffIds.Contains(x.StaffMemberId))
            .ToListAsync(ct);
        var names = await db.Users.Where(x => userIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);
        var result = rows.Select(member => new TeamMemberView(
                member.Id,
                member.UserId,
                member.Name,
                names[member.UserId].UserName,
                member.Active,
                member.TransferBufferMinutes,
                member.Version,
                accesses
                    .Where(x => x.UserId == member.UserId)
                    .Select(x => new TeamAssignmentView(
                        x.EstablishmentId,
                        x.Name,
                        x.Role.ToString(),
                        x.Active,
                        links
                            .FirstOrDefault(l =>
                                l.StaffMemberId == member.Id && l.ClinicId == x.EstablishmentId
                            )
                            ?.PractitionerId,
                        x.Version
                    ))
                    .ToArray(),
                names[member.UserId].Email,
                names[member.UserId].EmailConfirmed,
                member.Permissions
            ))
            .ToArray();
        return new(result, page, pageSize, count);
    }

    private async Task<TeamMemberView> ViewAsync(
        AdminDbContext admin,
        StaffMember staff,
        CancellationToken ct
    )
    {
        var accesses = await (
            from access in admin.EstablishmentAccesses.AsNoTracking()
            join est in admin.Establishments
                on new { access.OrganizationId, Id = access.EstablishmentId } equals new
                {
                    est.OrganizationId,
                    est.Id,
                }
            where access.OrganizationId == staff.OrganizationId && access.UserId == staff.UserId
            orderby est.Name
            select new
            {
                access.EstablishmentId,
                est.Name,
                access.Role,
                access.Active,
                access.Version,
            }
        ).ToListAsync(ct);
        var links = await db
            .PractitionerStaffLinks.AsNoTracking()
            .Where(x => x.OrganizationId == staff.OrganizationId && x.StaffMemberId == staff.Id)
            .ToListAsync(ct);
        var user = await db.Users.SingleAsync(x => x.Id == staff.UserId, ct);
        return new(
            staff.Id,
            staff.UserId,
            staff.Name,
            user.UserName,
            staff.Active,
            staff.TransferBufferMinutes,
            staff.Version,
            accesses
                .Select(x => new TeamAssignmentView(
                    x.EstablishmentId,
                    x.Name,
                    x.Role.ToString(),
                    x.Active,
                    links.FirstOrDefault(l => l.ClinicId == x.EstablishmentId)?.PractitionerId,
                    x.Version
                ))
                .ToArray(),
            user.Email,
            user.EmailConfirmed,
            staff.Permissions
        );
    }

    public async Task<TeamMemberView> CreateAsync(CreateTeamMember request, CancellationToken ct)
    {
        var name = Rules.Text(request.Name, 100, "Colaborador");
        var email = string.IsNullOrWhiteSpace(request.Email) ? null : request.Email.Trim();
        if (
            email is not null
            && (
                email.Length > 254
                || !System.Net.Mail.MailAddress.TryCreate(email, out var address)
                || address.Address != email
            )
        )
            throw new DomainException("Indique um endereço de email válido.");
        if (request.TransferBufferMinutes is < 0 or > 180)
            throw new DomainException("A deslocação deve estar entre 0 e 180 minutos.");
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await using var admin = await AdminAsync(ct);
        var subscription = await LockOrganizationAsync(admin, ct);
        var active = await ActiveUsersAsync(admin, ct);
        if (
            request.EstablishmentId.HasValue
            && !await admin.Establishments.AnyAsync(
                x => x.Id == request.EstablishmentId && x.OrganizationId == Tenant.OrganizationId && x.Active,
                ct
            )
        )
            throw new NotFoundException();
        AppUser user;
        if (!string.IsNullOrWhiteSpace(request.ExistingUserId))
        {
            if (email is not null)
                throw new DomainException("Não altere o email ao associar uma conta existente.");
            if (!string.IsNullOrEmpty(request.Password))
                throw new DomainException("Não indique password ao associar uma conta existente.");
            var authorized =
                await admin.EstablishmentAccesses.AnyAsync(
                    x =>
                        x.OrganizationId == Tenant.OrganizationId
                        && x.UserId == request.ExistingUserId
                        && x.Active,
                    ct
                )
                || await admin.OrganizationLeaders.AnyAsync(
                    x =>
                        x.OrganizationId == Tenant.OrganizationId
                        && x.UserId == request.ExistingUserId
                        && x.Active,
                    ct
                );
            if (!authorized)
                throw new NotFoundException();
            user = await users.FindByIdAsync(request.ExistingUserId) ?? throw new NotFoundException();
        }
        else
        {
            if (string.IsNullOrWhiteSpace(request.Username) || string.IsNullOrWhiteSpace(request.Password))
                throw new DomainException(
                    "Indique o nome de acesso e uma password segura para a nova conta."
                );
            if (active.Count >= subscription.MaxActiveUsers)
                throw new ConflictException("Foi atingido o limite de utilizadores ativos da organização.");
            if (email is not null)
            {
                var normalized = users.NormalizeEmail(email);
                var emailLock = "RecoveryEmail:" + normalized;
                await db.Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT pg_advisory_xact_lock(hashtextextended({emailLock}, 0))",
                    ct
                );
                if (await db.Users.AnyAsync(x => x.NormalizedEmail == normalized, ct))
                    throw new ConflictException("O email não está disponível para esta conta.");
            }

            user = new AppUser
            {
                ClinicId = Tenant.EstablishmentId,
                UserName = Rules.Text(request.Username, 100, "Nome de acesso"),
                Email = email,
                EmailConfirmed = false,
                LockoutEnabled = true,
            };
            var created = await users.CreateAsync(user, request.Password);
            if (!created.Succeeded)
                throw new DomainException(
                    "Não foi possível criar a conta. Verifique a disponibilidade do nome de acesso e a robustez da password."
                );
        }

        if (!active.Contains(user.Id) && active.Count >= subscription.MaxActiveUsers)
            throw new ConflictException("Foi atingido o limite de utilizadores ativos da organização.");
        if (
            await db.StaffMembers.AnyAsync(
                x => x.OrganizationId == Tenant.OrganizationId && x.UserId == user.Id,
                ct
            )
        )
            throw new ConflictException("A conta já está associada a um colaborador desta organização.");
        var member = new StaffMember(Tenant.OrganizationId, user.Id, name, request.TransferBufferMinutes);
        db.StaffMembers.Add(member);
        if (request.EstablishmentId is { } establishmentId)
        {
            if (
                !await db.ClinicOrganizations.AnyAsync(
                    x => x.ClinicId == establishmentId && x.OrganizationId == Tenant.OrganizationId,
                    ct
                )
            )
                throw new ConflictException("A associação operacional do gabinete à empresa não é válida.");
            var practitioner = new Practitioner(establishmentId, member.Name);
            db.Practitioners.Add(practitioner);
            db.PractitionerStaffLinks.Add(
                new(establishmentId, practitioner.Id, member.OrganizationId, member.Id)
            );
            admin.EstablishmentAccesses.Add(
                new(
                    Guid.NewGuid(),
                    member.OrganizationId,
                    establishmentId,
                    user.Id,
                    EstablishmentRole.Practitioner,
                    clock.GetUtcNow()
                )
            );
            await admin.SaveChangesAsync(ct);
        }

        Audit("Team.MemberCreated", member.Id);
        await db.SaveChangesAsync(ct);
        var view = await ViewAsync(admin, member, ct);
        await transaction.CommitAsync(ct);
        return view;
    }

    public async Task<TeamMemberView> EnsureLeaderMemberAsync(CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await using var admin = await AdminAsync(ct);
        await LockOrganizationAsync(admin, ct);
        var member = await db.StaffMembers.SingleOrDefaultAsync(
            x => x.OrganizationId == Tenant.OrganizationId && x.UserId == Tenant.UserId,
            ct
        );
        if (member is null)
        {
            var user = await users.FindByIdAsync(Tenant.UserId) ?? throw new NotFoundException();
            member = new StaffMember(
                Tenant.OrganizationId,
                user.Id,
                Rules.Text(user.UserName, 100, "Nome do líder")
            );
            db.StaffMembers.Add(member);
            Audit("Team.LeaderMemberCreated", member.Id);
            await db.SaveChangesAsync(ct);
        }

        var view = await ViewAsync(admin, member, ct);
        await transaction.CommitAsync(ct);
        return view;
    }

    public async Task<TeamMemberView> UpdateAsync(Guid id, UpdateTeamMember request, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await using var admin = await AdminAsync(ct);
        var subscription = await LockOrganizationAsync(admin, ct);
        await StaffConcurrency.LockAsync(db, Tenant.OrganizationId, id, ct);
        var member =
            await db.StaffMembers.SingleOrDefaultAsync(
                x => x.Id == id && x.OrganizationId == Tenant.OrganizationId,
                ct
            ) ?? throw new NotFoundException();
        if (member.Version != request.Version)
            throw new StaleVersionException();
        if (
            !request.Active
            && await admin.OrganizationLeaders.AnyAsync(
                x => x.OrganizationId == Tenant.OrganizationId && x.UserId == member.UserId && x.Active,
                ct
            )
        )
            throw new ConflictException(
                "A liderança tem de ser revogada na administração da plataforma antes de desativar este colaborador."
            );
        if (!member.Active && request.Active)
        {
            var active = await ActiveUsersAsync(admin, ct);
            if (!active.Contains(member.UserId) && active.Count >= subscription.MaxActiveUsers)
                throw new ConflictException("Foi atingido o limite de utilizadores ativos da organização.");
        }

        var bookings = await db
            .Appointments.AsNoTracking()
            .Where(x =>
                x.StaffOrganizationId == Tenant.OrganizationId
                && x.StaffMemberId == id
                && x.EndsAt > clock.GetUtcNow()
                && x.StartsAt > clock.GetUtcNow().AddMinutes(-GabineteFlow.Domain.Rules.MaxDurationMinutes)
                && (x.Status == AppointmentStatus.Scheduled || x.Status == AppointmentStatus.Confirmed)
            )
            .OrderBy(x => x.StartsAt)
            .ToListAsync(ct);
        if (!request.Active && bookings.Count > 0)
            throw new ConflictException(
                "Existem consultas futuras deste colaborador. Resolva-as antes de desativar; pode revogar os acessos de imediato."
            );
        for (var index = 1; index < bookings.Count; index++)
            if (
                bookings[index - 1].ClinicId != bookings[index].ClinicId
                && bookings[index - 1].EndsAt.AddMinutes(request.TransferBufferMinutes)
                    > bookings[index].StartsAt
            )
                throw new ConflictException("O tempo de deslocação colide com marcações existentes.");
        var wasActive = member.Active;
        member.Change(request.Name, request.Active, request.TransferBufferMinutes);
        var linkedIds = await db
            .PractitionerStaffLinks.Where(x =>
                x.OrganizationId == Tenant.OrganizationId && x.StaffMemberId == id
            )
            .Select(x => x.PractitionerId)
            .ToListAsync(ct);
        foreach (
            var practitioner in await db.Practitioners.Where(x => linkedIds.Contains(x.Id)).ToListAsync(ct)
        )
            if (practitioner.Name != member.Name)
                practitioner.Update(member.Name, practitioner.TypeId);
        if (!request.Active)
        {
            foreach (
                var access in await admin
                    .EstablishmentAccesses.Where(x =>
                        x.OrganizationId == Tenant.OrganizationId && x.UserId == member.UserId && x.Active
                    )
                    .ToListAsync(ct)
            )
            {
                access.Revoke();
                Audit("Team.AssignmentRevoked", access.Id);
            }

            await admin.SaveChangesAsync(ct);
        }

        Audit(
            wasActive == request.Active ? "Team.MemberUpdated"
                : request.Active ? "Team.MemberReactivated"
                : "Team.MemberDeactivated",
            id
        );
        await db.SaveChangesAsync(ct);
        var view = await ViewAsync(admin, member, ct);
        await transaction.CommitAsync(ct);
        return view;
    }

    public async Task<TeamMemberView> AssignAsync(
        Guid id,
        Guid establishmentId,
        AssignTeamMember request,
        CancellationToken ct
    )
    {
        if (!Enum.TryParse<EstablishmentRole>(request.Role, out var role) || !Enum.IsDefined(role))
            throw new DomainException("Papel inválido.");
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await using var admin = await AdminAsync(ct);
        var subscription = await LockOrganizationAsync(admin, ct);
        var member =
            await db.StaffMembers.SingleOrDefaultAsync(
                x => x.Id == id && x.OrganizationId == Tenant.OrganizationId && x.Active,
                ct
            ) ?? throw new NotFoundException();
        if (
            !await admin.Establishments.AnyAsync(
                x => x.Id == establishmentId && x.OrganizationId == Tenant.OrganizationId && x.Active,
                ct
            )
        )
            throw new NotFoundException();
        var ownership = await db.ClinicOrganizations.SingleOrDefaultAsync(
            x => x.ClinicId == establishmentId,
            ct
        );
        if (ownership is not null && ownership.OrganizationId != Tenant.OrganizationId)
            throw new ConflictException("O gabinete já pertence a outra organização operacional.");
        if (ownership is null)
            db.ClinicOrganizations.Add(new(establishmentId, Tenant.OrganizationId));
        var access = await admin.EstablishmentAccesses.SingleOrDefaultAsync(
            x =>
                x.EstablishmentId == establishmentId
                && x.UserId == member.UserId
                && x.OrganizationId == Tenant.OrganizationId,
            ct
        );
        if ((access?.Version ?? 0) != request.Version)
            throw new StaleVersionException();
        var active = await ActiveUsersAsync(admin, ct);
        if (!active.Contains(member.UserId) && active.Count >= subscription.MaxActiveUsers)
            throw new ConflictException("Foi atingido o limite de utilizadores ativos da organização.");

        if (role == EstablishmentRole.Practitioner || request.PractitionerId.HasValue)
        {
            var prior = await db.PractitionerStaffLinks.SingleOrDefaultAsync(
                x =>
                    x.ClinicId == establishmentId
                    && x.OrganizationId == member.OrganizationId
                    && x.StaffMemberId == id,
                ct
            );
            var profileId = request.PractitionerId ?? prior?.PractitionerId;
            var practitioner = profileId.HasValue
                ? await db.Practitioners.SingleOrDefaultAsync(
                    x => x.ClinicId == establishmentId && x.Id == profileId && x.Active,
                    ct
                ) ?? throw new NotFoundException()
                : new Practitioner(establishmentId, member.Name);
            if (!profileId.HasValue)
                db.Practitioners.Add(practitioner);
            await AvailabilityRepository.LockAsync(db, establishmentId, practitioner.Id, ct);
            var old = await db.PractitionerStaffLinks.SingleOrDefaultAsync(
                x => x.ClinicId == establishmentId && x.PractitionerId == practitioner.Id,
                ct
            );
            if (old is not null && old.StaffMemberId != member.Id)
                throw new ConflictException("O profissional já está associado a outro colaborador.");
            if (prior is not null && prior.PractitionerId != practitioner.Id)
            {
                // Swapping the agenda profile is allowed only while the current one was never used: no
                // appointment, clinical record or schedule refers to it, so the link carries no history.
                if (await ProfileUsedAsync(establishmentId, prior.PractitionerId, ct))
                    throw new ConflictException(
                        "O colaborador já tem um perfil de agenda com histórico neste gabinete. Use esse perfil."
                    );
                // Links are protected from deletion in SaveChanges (traceability); this one has nothing to trace.
                await db
                    .PractitionerStaffLinks.Where(x =>
                        x.ClinicId == establishmentId && x.PractitionerId == prior.PractitionerId
                    )
                    .ExecuteDeleteAsync(ct);
                (
                    await db.Practitioners.SingleAsync(
                        x => x.ClinicId == establishmentId && x.Id == prior.PractitionerId,
                        ct
                    )
                ).Deactivate();
                Audit("Team.AgendaProfileReplaced", prior.PractitionerId);
                prior = null;
            }
            await StaffConcurrency.LockAsync(db, member.OrganizationId, id, ct);
            if (old is null)
                db.PractitionerStaffLinks.Add(
                    new(establishmentId, practitioner.Id, member.OrganizationId, id)
                );
            if (practitioner.Name != member.Name)
                practitioner.Update(member.Name, practitioner.TypeId);
            var future = await db
                .Appointments.Where(x =>
                    x.ClinicId == establishmentId
                    && x.PractitionerId == practitioner.Id
                    && x.EndsAt > clock.GetUtcNow()
                    && x.StartsAt
                        > clock.GetUtcNow().AddMinutes(-GabineteFlow.Domain.Rules.MaxDurationMinutes)
                    && (x.Status == AppointmentStatus.Scheduled || x.Status == AppointmentStatus.Confirmed)
                )
                .ToListAsync(ct);
            foreach (var booking in future)
            {
                booking.AssignStaff(member.OrganizationId, id);
                await StaffConcurrency.EnsureAvailableAsync(db, booking, member, ct);
            }
        }

        if (access is null)
        {
            access = new(
                Guid.NewGuid(),
                member.OrganizationId,
                establishmentId,
                member.UserId,
                role,
                clock.GetUtcNow()
            );
            admin.EstablishmentAccesses.Add(access);
        }
        else
            access.Restore(role);

        await admin.SaveChangesAsync(ct);
        Audit("Team.AssignmentUpdated", access.Id);
        await db.SaveChangesAsync(ct);
        var view = await ViewAsync(admin, member, ct);
        await transaction.CommitAsync(ct);
        return view;
    }

    public async Task RevokeAsync(Guid id, Guid establishmentId, int version, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await using var admin = await AdminAsync(ct);
        await LockOrganizationAsync(admin, ct);
        var member =
            await db.StaffMembers.SingleOrDefaultAsync(
                x => x.Id == id && x.OrganizationId == Tenant.OrganizationId,
                ct
            ) ?? throw new NotFoundException();
        var access =
            await admin.EstablishmentAccesses.SingleOrDefaultAsync(
                x =>
                    x.OrganizationId == member.OrganizationId
                    && x.EstablishmentId == establishmentId
                    && x.UserId == member.UserId,
                ct
            ) ?? throw new NotFoundException();
        if (access.Version != version)
            throw new StaleVersionException();
        access.Revoke();
        await admin.SaveChangesAsync(ct);
        Audit("Team.AssignmentRevoked", access.Id);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    /// <summary>
    /// The leader chooses what an employee may see beyond their own agenda. Applies to the person in every
    /// workspace of the organization and takes effect on their next request. Leaders always have full access.
    /// </summary>
    public async Task<TeamMemberView> SetPermissionsAsync(
        Guid id,
        SetTeamMemberPermissions request,
        CancellationToken ct
    )
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await using var admin = await AdminAsync(ct);
        await LockOrganizationAsync(admin, ct);
        await StaffConcurrency.LockAsync(db, Tenant.OrganizationId, id, ct);
        var member =
            await db.StaffMembers.SingleOrDefaultAsync(
                x => x.Id == id && x.OrganizationId == Tenant.OrganizationId,
                ct
            ) ?? throw new NotFoundException();
        if (member.Version != request.Version)
            throw new StaleVersionException();
        if (
            await admin.OrganizationLeaders.AnyAsync(
                x => x.OrganizationId == Tenant.OrganizationId && x.UserId == member.UserId && x.Active,
                ct
            )
        )
            throw new ConflictException("O líder da organização tem sempre acesso total.");
        member.SetPermissions(request.Permissions);
        Audit("Team.PermissionsChanged", member.Id);
        await db.SaveChangesAsync(ct);
        var view = await ViewAsync(admin, member, ct);
        await transaction.CommitAsync(ct);
        return view;
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await using var admin = await AdminAsync(ct);
        await LockOrganizationAsync(admin, ct);
        await StaffConcurrency.LockAsync(db, Tenant.OrganizationId, id, ct);
        var member =
            await db.StaffMembers.SingleOrDefaultAsync(
                x => x.Id == id && x.OrganizationId == Tenant.OrganizationId,
                ct
            ) ?? throw new NotFoundException();

        if (
            member.UserId == Tenant.UserId
            || await admin.OrganizationLeaders.AnyAsync(
                x => x.OrganizationId == Tenant.OrganizationId && x.UserId == member.UserId && x.Active,
                ct
            )
        )
            throw new ConflictException("Não é possível remover o líder da organização.");

        var hasFutureBookings = await db.Appointments.AnyAsync(
            x =>
                x.StaffOrganizationId == Tenant.OrganizationId
                && x.StaffMemberId == id
                && x.EndsAt > clock.GetUtcNow()
                && (x.Status == AppointmentStatus.Scheduled || x.Status == AppointmentStatus.Confirmed),
            ct
        );
        if (hasFutureBookings)
            throw new ConflictException(
                "Existem consultas futuras deste colaborador. Cancele ou transfira as marcações antes de remover o funcionário."
            );

        member.Change(member.Name, false, member.TransferBufferMinutes);

        var accesses = await admin
            .EstablishmentAccesses.Where(x =>
                x.OrganizationId == Tenant.OrganizationId && x.UserId == member.UserId && x.Active
            )
            .ToListAsync(ct);
        foreach (var access in accesses)
        {
            access.Revoke();
            Audit("Team.AssignmentRevoked", access.Id);
        }
        await admin.SaveChangesAsync(ct);

        var linkedIds = await db
            .PractitionerStaffLinks.Where(x =>
                x.OrganizationId == Tenant.OrganizationId && x.StaffMemberId == id
            )
            .Select(x => x.PractitionerId)
            .ToListAsync(ct);
        var practitioners = await db.Practitioners.Where(x => linkedIds.Contains(x.Id)).ToListAsync(ct);
        foreach (var practitioner in practitioners)
        {
            practitioner.Deactivate();
        }

        var user = await users.FindByIdAsync(member.UserId);
        if (user is not null && !await HasOtherOrganizationAsync(admin, user, ct))
        {
            await users.SetLockoutEnabledAsync(user, true);
            await users.SetLockoutEndDateAsync(user, DateTimeOffset.MaxValue);
            await users.UpdateSecurityStampAsync(user);
        }

        Audit("Team.MemberDeleted", id);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    /// <summary>
    /// The leader gives a colleague a new temporary password (shown once). The colleague must replace it at the next
    /// sign-in. Leaders, including the caller, are excluded: their access is restored by the platform administrator.
    /// </summary>
    public async Task<string> ResetPasswordAsync(Guid id, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await using var admin = await AdminAsync(ct);
        await StaffConcurrency.LockAsync(db, Tenant.OrganizationId, id, ct);
        var member =
            await db.StaffMembers.SingleOrDefaultAsync(
                x => x.Id == id && x.OrganizationId == Tenant.OrganizationId,
                ct
            ) ?? throw new NotFoundException();
        if (
            member.UserId == Tenant.UserId
            || await admin.OrganizationLeaders.AnyAsync(
                x => x.OrganizationId == Tenant.OrganizationId && x.UserId == member.UserId && x.Active,
                ct
            )
        )
            throw new ConflictException(
                "A password do líder não se repõe aqui. Altere a sua em «A minha conta» ou contacte o suporte da plataforma."
            );
        if (!member.Active)
            throw new ConflictException("O colaborador está inativo.");
        var user = await users.FindByIdAsync(member.UserId) ?? throw new NotFoundException();
        if (await HasOtherOrganizationAsync(admin, user, ct))
            throw new ConflictException(
                "Esta conta é partilhada ou pertence a outra organização. A recuperação da password deve ser feita pelo titular ou pelo suporte da plataforma."
            );
        var password = PasswordPolicy.GenerateTemporary();
        var reset = await users.ResetPasswordAsync(
            user,
            await users.GeneratePasswordResetTokenAsync(user),
            password
        );
        if (!reset.Succeeded)
            throw new DomainException("Não foi possível repor a password.");
        if (!(await users.GetClaimsAsync(user)).Any(x => x.Type == PasswordPolicy.MustChangeClaim))
            await users.AddClaimAsync(user, new(PasswordPolicy.MustChangeClaim, "1"));
        await users.SetLockoutEndDateAsync(user, null);
        await users.ResetAccessFailedCountAsync(user);
        Audit("Team.PasswordReset", id);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return password;
    }

    // Identity credentials are global. Include inactive associations: a local leader must not gain
    // control of a foreign identity merely because its other workspace was temporarily suspended.
    private async Task<bool> HasOtherOrganizationAsync(
        AdminDbContext admin,
        AppUser user,
        CancellationToken ct
    )
    {
        var organization = Tenant.OrganizationId;
        if (
            await admin.OrganizationLeaders.AnyAsync(
                x => x.UserId == user.Id && x.OrganizationId != organization,
                ct
            )
            || await admin.EstablishmentAccesses.AnyAsync(
                x => x.UserId == user.Id && x.OrganizationId != organization,
                ct
            )
        )
            return true;
        // The operational context normally cannot see foreign staff/ownership rows. Broaden only
        // these boolean identity checks; no foreign data is returned or modified.
        using (dataScope.BeginSystem())
            return await db.StaffMembers.AnyAsync(
                    x => x.UserId == user.Id && x.OrganizationId != organization,
                    ct
                )
                || await db.ClinicOrganizations.AnyAsync(
                    x => x.ClinicId == user.ClinicId && x.OrganizationId != organization,
                    ct
                );
    }

    /// <summary>Agenda profiles of one workspace with their owner in the team and how much history they hold,
    /// so the leader can give an old profile (with its appointments) to the right person.</summary>
    public async Task<IReadOnlyList<AgendaProfileView>> ListAgendaProfilesAsync(
        Guid establishmentId,
        CancellationToken ct
    )
    {
        var organization = Tenant.OrganizationId;
        if (
            !await db.ClinicOrganizations.AnyAsync(
                x => x.ClinicId == establishmentId && x.OrganizationId == organization,
                ct
            )
        )
            throw new NotFoundException();
        var now = clock.GetUtcNow();
        return await db
            .Practitioners.AsNoTracking()
            .Where(p => p.ClinicId == establishmentId)
            .Select(p => new
            {
                p.Id,
                p.Name,
                p.Active,
                Owner = db
                    .PractitionerStaffLinks.Where(l =>
                        l.ClinicId == establishmentId && l.PractitionerId == p.Id
                    )
                    .Join(
                        db.StaffMembers,
                        l => new { l.OrganizationId, Id = l.StaffMemberId },
                        s => new { s.OrganizationId, s.Id },
                        (l, s) => new { s.Id, s.Name }
                    )
                    .FirstOrDefault(),
                Appointments = db.Appointments.Count(a =>
                    a.ClinicId == establishmentId && a.PractitionerId == p.Id
                ),
                Upcoming = db.Appointments.Count(a =>
                    a.ClinicId == establishmentId
                    && a.PractitionerId == p.Id
                    && a.StartsAt >= now
                    && (a.Status == AppointmentStatus.Scheduled || a.Status == AppointmentStatus.Confirmed)
                ),
            })
            .OrderBy(x => x.Owner != null)
            .ThenBy(x => x.Name)
            .ThenBy(x => x.Id)
            .Select(x => new AgendaProfileView(
                x.Id,
                x.Name,
                x.Active,
                x.Owner == null ? null : x.Owner.Id,
                x.Owner == null ? null : x.Owner.Name,
                x.Appointments,
                x.Upcoming
            ))
            .ToListAsync(ct);
    }

    private async Task<bool> ProfileUsedAsync(Guid clinic, Guid practitioner, CancellationToken ct) =>
        await db.Appointments.AnyAsync(x => x.ClinicId == clinic && x.PractitionerId == practitioner, ct)
        || await db.ClinicalRecords.AnyAsync(
            x => x.ClinicId == clinic && x.PractitionerId == practitioner,
            ct
        )
        || await db.PractitionerAvailability.AnyAsync(
            x => x.ClinicId == clinic && x.PractitionerId == practitioner,
            ct
        );

    private void Audit(string action, Guid id) =>
        db.AuditEntries.Add(new(Tenant.EstablishmentId, Tenant.UserId, action, id, clock.GetUtcNow()));
}

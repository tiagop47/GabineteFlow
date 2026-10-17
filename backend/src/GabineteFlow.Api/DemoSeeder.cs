using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Admin.Domain.Enums;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Api;

public static class DemoSeeder
{
    public static async Task SeedAsync(IServiceProvider services, IConfiguration config, Guid clinicId)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();

        var now = DateTimeOffset.UtcNow;
        var today = DateOnly.FromDateTime(DateTime.UtcNow);

        // 1. Garantir Roles e Utilizador Admin
        foreach (var role in new[] { "Admin", "Reception", "Practitioner" })
        {
            if (!await roleManager.RoleExistsAsync(role))
                await roleManager.CreateAsync(new(role));
        }

        var adminUser = await userManager.FindByNameAsync("admin");
        if (adminUser is null)
        {
            adminUser = new AppUser
            {
                UserName = "admin",
                Email = "admin@gabineteflow.com",
                ClinicId = clinicId,
                LockoutEnabled = true
            };
            await userManager.CreateAsync(adminUser, "tiago");
            await userManager.AddToRoleAsync(adminUser, "Admin");
        }

        // 2. Garantir Clínica
        var clinic = await db.Clinics.FindAsync(clinicId);
        if (clinic is null)
        {
            clinic = new Clinic(clinicId, "GabineteFlow Lisboa", "Europe/Lisbon");
            db.Clinics.Add(clinic);
            await db.SaveChangesAsync();
        }

        // 3. Profissionais
        if (!await db.Practitioners.AnyAsync(p => p.ClinicId == clinicId))
        {
            var p1 = new Practitioner(clinicId, "Dra. Sofia Martins");
            var p2 = new Practitioner(clinicId, "Dr. Tiago Ramos");
            var p3 = new Practitioner(clinicId, "Dra. Beatriz Costa");
            var p4 = new Practitioner(clinicId, "Pedro Silva (Terapeuta)");
            db.Practitioners.AddRange(p1, p2, p3, p4);
            await db.SaveChangesAsync();
        }

        var practitioners = await db.Practitioners.Where(p => p.ClinicId == clinicId).ToListAsync();

        // 4. Serviços
        if (!await db.Services.AnyAsync(s => s.ClinicId == clinicId))
        {
            var s1 = new Service(clinicId, "Consulta de Medicina Geral", 30, 45.00m);
            var s2 = new Service(clinicId, "Sessão de Fisioterapia Especializada", 50, 40.00m);
            var s3 = new Service(clinicId, "Higiene Oral & Destartarização", 45, 55.00m);
            var s4 = new Service(clinicId, "Massagem Terapêutica / Recuperação", 60, 50.00m);
            var s5 = new Service(clinicId, "Consulta de Nutrição Clínica", 45, 40.00m);
            db.Services.AddRange(s1, s2, s3, s4, s5);
            await db.SaveChangesAsync();
        }

        var servicesList = await db.Services.Where(s => s.ClinicId == clinicId).ToListAsync();

        // 5. Pacientes
        if (!await db.Patients.AnyAsync(p => p.ClinicId == clinicId))
        {
            var patients = new List<Patient>
            {
                new(clinicId, "Maria João Santos", now.AddDays(-30), "maria.santos@exemplo.pt", "912345678", "234567890"),
                new(clinicId, "António Manuel Ferreira", now.AddDays(-25), "antonio.ferreira@exemplo.pt", "923456789", "245678901"),
                new(clinicId, "Ana Catarina Rodrigues", now.AddDays(-20), "ana.rodrigues@exemplo.pt", "934567890", "256789012"),
                new(clinicId, "Carlos Alberto Vieira", now.AddDays(-15), "carlos.vieira@exemplo.pt", "965432109", "267890123"),
                new(clinicId, "Beatriz Inês Gomes", now.AddDays(-10), "beatriz.gomes@exemplo.pt", "918765432", "278901234"),
                new(clinicId, "Rui Pedro Oliveira", now.AddDays(-5), "rui.oliveira@exemplo.pt", "929876543", "289012345"),
            };
            db.Patients.AddRange(patients);
            await db.SaveChangesAsync();
        }

        var patientsList = await db.Patients.Where(p => p.ClinicId == clinicId).ToListAsync();

        // 6. Consultas para Hoje e Próximos Dias
        var baseDate = today.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        if (!await db.Appointments.AnyAsync(a => a.ClinicId == clinicId && a.StartsAt >= baseDate))
        {
            var app1 = Appointment.Schedule(
                clinicId,
                patientsList[0],
                servicesList[0],
                practitioners[0],
                new DateTimeOffset(today.Year, today.Month, today.Day, 9, 30, 0, TimeSpan.FromHours(1)),
                30,
                45.00m,
                "Primeira consulta de rotina. Paciente com queixas de tensão muscular."
            );

            var app2 = Appointment.Schedule(
                clinicId,
                patientsList[1],
                servicesList[1],
                practitioners[1],
                new DateTimeOffset(today.Year, today.Month, today.Day, 10, 30, 0, TimeSpan.FromHours(1)),
                50,
                40.00m,
                "Continuação do plano de reabilitação articular do ombro."
            );

            var app3 = Appointment.Schedule(
                clinicId,
                patientsList[2],
                servicesList[2],
                practitioners[2],
                new DateTimeOffset(today.Year, today.Month, today.Day, 14, 0, 0, TimeSpan.FromHours(1)),
                45,
                55.00m,
                "Revisão semestral. Prefere lembrete por SMS."
            );

            var app4 = Appointment.Schedule(
                clinicId,
                patientsList[3],
                servicesList[3],
                practitioners[3],
                new DateTimeOffset(today.Year, today.Month, today.Day, 15, 30, 0, TimeSpan.FromHours(1)),
                60,
                50.00m,
                "Sessão de alívio cervical."
            );

            var app5 = Appointment.Schedule(
                clinicId,
                patientsList[4],
                servicesList[0],
                practitioners[0],
                new DateTimeOffset(today.Year, today.Month, today.Day, 17, 0, 0, TimeSpan.FromHours(1)),
                30,
                45.00m,
                "Avaliação de exames complementares."
            );

            // Consultas para amanhã
            var tomorrow = today.AddDays(1);
            var app6 = Appointment.Schedule(
                clinicId,
                patientsList[5],
                servicesList[4],
                practitioners[0],
                new DateTimeOffset(tomorrow.Year, tomorrow.Month, tomorrow.Day, 11, 0, 0, TimeSpan.FromHours(1)),
                45,
                40.00m,
                "Plano nutricional desportivo."
            );

            db.Appointments.AddRange(app1, app2, app3, app4, app5, app6);
            await db.SaveChangesAsync();
        }

        // 7. Movimentos de Caixa de Hoje
        if (!await db.CashMovements.AnyAsync(c => c.ClinicId == clinicId && c.CreatedAt >= baseDate))
        {
            // Fundo de maneio (Abertura de Caixa)
            var opening = CashMovement.Create(
                clinicId,
                CashMovementType.Float,
                PaymentMethod.Cash,
                150.00m,
                "Fundo de maneio / Abertura de Caixa diário",
                "admin",
                now.AddHours(-4)
            );

            // Pagamento da consulta da manhã em dinheiro
            var payment1 = CashMovement.Create(
                clinicId,
                CashMovementType.Income,
                PaymentMethod.Cash,
                45.00m,
                "Consulta de Medicina Geral - Maria João Santos",
                "admin",
                now.AddHours(-2),
                patientId: patientsList[0].Id
            );

            // Pagamento da fisioterapia por Cartão / Multibanco
            var payment2 = CashMovement.Create(
                clinicId,
                CashMovementType.Income,
                PaymentMethod.Card,
                40.00m,
                "Sessão de Fisioterapia - António Manuel Ferreira",
                "admin",
                now.AddHours(-1),
                patientId: patientsList[1].Id
            );

            // Pagamento por MBWay
            var payment3 = CashMovement.Create(
                clinicId,
                CashMovementType.Income,
                PaymentMethod.MbWay,
                55.00m,
                "Higiene Oral & Destartarização - Ana Catarina Rodrigues",
                "admin",
                now.AddMinutes(-30),
                patientId: patientsList[2].Id
            );

            db.CashMovements.AddRange(opening, payment1, payment2, payment3);
            await db.SaveChangesAsync();
        }

        // 8. Se existir AdminDbContext configurado, popular dados da Plataforma
        var adminDb = scope.ServiceProvider.GetService<AdminDbContext>();
        if (adminDb is not null)
        {
            await SeedAdminAsync(adminDb, clinicId, now);
        }
    }

    public static async Task SeedAdminAsync(AdminDbContext adminDb, Guid clinicId, DateTimeOffset now)
    {
        if (await adminDb.Organizations.AnyAsync())
            return;

        // Organização 1: GabineteFlow Lisboa (Principal / Ativa com Core + Communications)
        var org1Id = Guid.NewGuid();
        var org1 = new Organization(org1Id, "GabineteFlow Saúde Lda", "GabineteFlow Lisboa", "509123456", now.AddDays(-60));
        var est1 = new Establishment(clinicId, org1.Id, "Sede Lisboa", "Europe/Lisbon", now.AddDays(-60));
        var sub1 = new Subscription(Guid.NewGuid(), org1.Id, SubscriptionStatus.Active, now.AddDays(-60), now.AddMonths(2), 5);
        var mod1Core = new SubscriptionModule(Guid.NewGuid(), sub1.Id, "Core", ModuleScope.Organization, null, now.AddDays(-60));
        var mod1Comms = new SubscriptionModule(Guid.NewGuid(), sub1.Id, "Communications", ModuleScope.Organization, null, now.AddDays(-30));
        var access1 = new EstablishmentAccess(Guid.NewGuid(), org1.Id, est1.Id, "admin", EstablishmentRole.Admin, now.AddDays(-60));

        // Organização 2: FisioCare Porto (Trial)
        var org2Id = Guid.NewGuid();
        var org2 = new Organization(org2Id, "FisioCare Porto Unipessoal Lda", "FisioCare Boavista", "510987654", now.AddDays(-10));
        var est2 = new Establishment(Guid.NewGuid(), org2.Id, "Unidade Boavista", "Europe/Lisbon", now.AddDays(-10));
        var sub2 = new Subscription(Guid.NewGuid(), org2.Id, SubscriptionStatus.Trial, now.AddDays(-10), now.AddDays(20), 3);
        var mod2Core = new SubscriptionModule(Guid.NewGuid(), sub2.Id, "Core", ModuleScope.Organization, null, now.AddDays(-10));

        // Organização 3: DermaEstética Algarve (Suspensa)
        var org3Id = Guid.NewGuid();
        var org3 = new Organization(org3Id, "DermaEstética Sul Lda", "DermaEstética Faro", "511234567", now.AddDays(-90));
        var est3 = new Establishment(Guid.NewGuid(), org3.Id, "Clínica Faro", "Europe/Lisbon", now.AddDays(-90));
        var sub3 = new Subscription(Guid.NewGuid(), org3.Id, SubscriptionStatus.Suspended, now.AddDays(-90), now.AddDays(-10), 2);
        sub3.Suspend("Subscrição pendente de regularização financeira", now.AddDays(-5));
        var mod3Core = new SubscriptionModule(Guid.NewGuid(), sub3.Id, "Core", ModuleScope.Organization, null, now.AddDays(-90));

        adminDb.Organizations.AddRange(org1, org2, org3);
        adminDb.Establishments.AddRange(est1, est2, est3);
        adminDb.Subscriptions.AddRange(sub1, sub2, sub3);
        adminDb.SubscriptionModules.AddRange(mod1Core, mod1Comms, mod2Core, mod3Core);
        adminDb.EstablishmentAccesses.Add(access1);

        adminDb.CommercialAuditEntries.AddRange(
            new CommercialAuditEntry(Guid.NewGuid(), "PlatformOwner", "Organization.Created", "Organization", org1.Id, "LegalName=GabineteFlow Saúde Lda", now.AddDays(-60)),
            new CommercialAuditEntry(Guid.NewGuid(), "PlatformOwner", "Subscription.Created", "Subscription", sub1.Id, "Status=Active,MaxUsers=5", now.AddDays(-60)),
            new CommercialAuditEntry(Guid.NewGuid(), "PlatformOwner", "Module.Assigned", "SubscriptionModule", sub1.Id, "ModuleCode=Communications", now.AddDays(-30)),
            new CommercialAuditEntry(Guid.NewGuid(), "PlatformOwner", "Subscription.Suspended", "Subscription", sub3.Id, "Reason=Subscrição pendente de regularização financeira", now.AddDays(-5))
        );

        await adminDb.SaveChangesAsync();
    }
}

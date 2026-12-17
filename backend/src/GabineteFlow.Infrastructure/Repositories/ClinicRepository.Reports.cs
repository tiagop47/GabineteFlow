using System.Globalization;
using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Mappers;
using GabineteFlow.Application.Services;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace GabineteFlow.Infrastructure.Repositories;

public sealed partial class ClinicRepository
{
    public async Task<ActivityReport> GetActivityReportAsync(
        Guid clinic,
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken ct
    )
    {
        // Both breakdowns and the totals describe one database snapshot; no agenda row limit applies.
        await using var transaction = await db.Database.BeginTransactionAsync(
            System.Data.IsolationLevel.RepeatableRead,
            ct
        );
        var appointments = db
            .Appointments.AsNoTracking()
            .Where(x =>
                x.ClinicId == clinic
                && !x.PendingApproval
                && (SessionOrganization == null || x.OrganizationId == SessionOrganization)
                && (access == null || !access.OwnAgendaOnly || x.PractitionerId == access.PractitionerId)
                && x.StartsAt < to
                && x.EndsAt > from
                && x.StartsAt > from.AddMinutes(-GabineteFlow.Domain.Rules.MaxDurationMinutes)
            );
        var byPractitioner = await (
            from a in appointments
            join p in db.Practitioners.AsNoTracking()
                on new { a.ClinicId, Id = a.PractitionerId } equals new { p.ClinicId, p.Id }
            group a by new { a.PractitionerId, p.Name } into g
            select new PractitionerActivity(
                g.Key.PractitionerId,
                g.Key.Name,
                g.Count(),
                g.Count(a => a.Status == GabineteFlow.Domain.Enums.AppointmentStatus.Completed),
                g.Count(a => a.Status == GabineteFlow.Domain.Enums.AppointmentStatus.Cancelled),
                g.Count(a => a.Status == GabineteFlow.Domain.Enums.AppointmentStatus.NoShow),
                g.Sum(a =>
                    a.Status == GabineteFlow.Domain.Enums.AppointmentStatus.Completed ? a.ExpectedPrice : 0m
                ),
                g.Sum(a =>
                    a.Status != GabineteFlow.Domain.Enums.AppointmentStatus.Cancelled ? a.ExpectedPrice : 0m
                )
            )
        ).ToListAsync(ct);
        var byService = await appointments
            .GroupBy(a => new { a.ServiceId, a.ServiceName })
            .Select(g => new ServiceActivity(
                g.Key.ServiceId,
                g.Key.ServiceName,
                g.Count(),
                g.Count(a => a.Status == GabineteFlow.Domain.Enums.AppointmentStatus.Completed),
                g.Sum(a =>
                    a.Status == GabineteFlow.Domain.Enums.AppointmentStatus.Completed ? a.ExpectedPrice : 0m
                ),
                g.Sum(a =>
                    a.Status != GabineteFlow.Domain.Enums.AppointmentStatus.Cancelled ? a.ExpectedPrice : 0m
                )
            ))
            .ToListAsync(ct);
        await transaction.CommitAsync(ct);
        var total = byPractitioner.Sum(x => x.TotalAppointments);
        var completed = byPractitioner.Sum(x => x.CompletedAppointments);
        return new(
            from.ToString("O"),
            to.ToString("O"),
            total,
            completed,
            byPractitioner.Sum(x => x.CancelledAppointments),
            byPractitioner.Sum(x => x.NoShowAppointments),
            byPractitioner.Sum(x => x.ExpectedRevenue),
            byPractitioner.Sum(x => x.CompletedRevenue),
            total == 0 ? 0 : Math.Round(100.0 * completed / total, 1),
            byPractitioner.OrderByDescending(x => x.CompletedRevenue).ThenBy(x => x.PractitionerId).ToList(),
            byService.OrderByDescending(x => x.CompletedRevenue).ThenBy(x => x.ServiceId).ToList()
        );
    }

    public async Task<DailySummarySnapshot> GetDailySummarySnapshotAsync(
        Guid clinic,
        DateOnly date,
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken ct
    )
    {
        // Movements, sales, appointments and the pack ledger describe one database snapshot.
        await using var transaction = await db.Database.BeginTransactionAsync(
            System.Data.IsolationLevel.RepeatableRead,
            ct
        );
        var movements = await LoadDailySummaryMovementsAsync(clinic, date, from, to, ct);
        var sales = await LoadDailySummarySalesAsync(clinic, movements, ct);
        var appointments = await LoadDailySummaryAppointmentsAsync(clinic, movements, ct);
        var netPackSessions = await SumNetPackSessionsAsync(clinic, from, to, ct);

        await transaction.CommitAsync(ct);
        return new DailySummarySnapshot(movements, sales, appointments, netPackSessions);
    }

    // Only movements that feed CashRegisterSummary.TotalIncome: incomes and sale refunds.
    private Task<List<DailySummaryMovementRow>> LoadDailySummaryMovementsAsync(
        Guid clinic,
        DateOnly date,
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken ct
    ) =>
        (
            from m in db.CashMovements.AsNoTracking()
            where
                m.ClinicId == clinic
                && (m.CashDate == date || (m.CashDate == null && m.CreatedAt >= @from && m.CreatedAt < to))
                && (
                    SessionOrganization == null
                    || EF.Property<Guid>(m, "OrganizationId") == SessionOrganization
                )
                && (
                    m.Type == GabineteFlow.Domain.Enums.CashMovementType.Income
                    || (m.Type == GabineteFlow.Domain.Enums.CashMovementType.Expense && m.SaleId != null)
                )
            orderby m.CreatedAt, m.Id
            join p in db.Patients.AsNoTracking()
                on new
                {
                    OrganizationId = EF.Property<Guid>(m, "OrganizationId"),
                    Id = m.PatientId,
                } equals new { p.OrganizationId, Id = (Guid?)p.Id }
                into pGroup
            from patient in pGroup.DefaultIfEmpty()
            select new DailySummaryMovementRow(
                m.Id,
                m.AppointmentId,
                m.PatientId,
                patient != null ? patient.Name : null,
                m.SaleId,
                m.Type,
                m.Amount,
                m.Description,
                m.CreatedAt
            )
        ).ToListAsync(ct);

    private async Task<List<DailySummarySale>> LoadDailySummarySalesAsync(
        Guid clinic,
        List<DailySummaryMovementRow> movements,
        CancellationToken ct
    )
    {
        var saleIds = movements
            .Where(m => m.SaleId is not null)
            .Select(m => m.SaleId!.Value)
            .Distinct()
            .ToList();
        if (saleIds.Count == 0)
            return [];

        var packLines = await db
            .PatientSessionPacks.AsNoTracking()
            .Where(x => x.ClinicId == clinic && saleIds.Contains(x.SaleId))
            .Select(x => new { x.SaleId, x.SaleLineId })
            .ToListAsync(ct);
        var packLineKeys = packLines.Select(x => (x.SaleId, x.SaleLineId)).ToHashSet();
        var rows = await db
            .Sales.AsNoTracking()
            .Where(s => s.ClinicId == clinic && saleIds.Contains(s.Id))
            .Select(s => new
            {
                s.Id,
                Lines = s
                    .Lines.OrderBy(l => l.Name)
                    .Select(l => new
                    {
                        l.Id,
                        l.Name,
                        l.Quantity,
                        l.LineTotal,
                    })
                    .ToList(),
            })
            .AsSplitQuery()
            .ToListAsync(ct);
        return rows.Select(s => new DailySummarySale(
                s.Id,
                s.Lines.Select(l => new DailySummarySaleLine(
                        l.Id,
                        l.Name,
                        l.Quantity,
                        l.LineTotal,
                        packLineKeys.Contains((s.Id, l.Id))
                    ))
                    .ToList()
            ))
            .ToList();
    }

    private async Task<List<DailySummaryAppointment>> LoadDailySummaryAppointmentsAsync(
        Guid clinic,
        List<DailySummaryMovementRow> movements,
        CancellationToken ct
    )
    {
        var appointmentIds = movements
            .Where(m => m.Type == GabineteFlow.Domain.Enums.CashMovementType.Income)
            .Select(m => m.AppointmentId)
            .OfType<Guid>()
            .Distinct()
            .ToList();
        if (appointmentIds.Count == 0)
            return [];

        return await (
            from a in db.Appointments.AsNoTracking()
            where a.ClinicId == clinic && appointmentIds.Contains(a.Id)
            join p in db.Patients.AsNoTracking()
                on new { OrganizationId = a.OrganizationId, Id = a.PatientId } equals new
                {
                    p.OrganizationId,
                    Id = p.Id,
                }
                into pGroup
            from patient in pGroup.DefaultIfEmpty()
            select new DailySummaryAppointment(
                a.Id,
                a.ServiceName,
                a.PatientId,
                patient != null ? patient.Name : null
            )
        ).ToListAsync(ct);
    }

    private Task<int> SumNetPackSessionsAsync(
        Guid clinic,
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken ct
    ) =>
        db
            .SessionPackLedgerEntries.AsNoTracking()
            .Where(x =>
                x.ClinicId == clinic
                && x.AppointmentId != null
                && x.OccurredAtUtc >= from
                && x.OccurredAtUtc < to
                && (x.Kind == SessionPackLedgerKind.Consume || x.Kind == SessionPackLedgerKind.Restore)
                && (
                    SessionOrganization == null
                    || EF.Property<Guid>(x, "OrganizationId") == SessionOrganization
                )
            )
            .SumAsync(x => -x.Delta, ct);
}

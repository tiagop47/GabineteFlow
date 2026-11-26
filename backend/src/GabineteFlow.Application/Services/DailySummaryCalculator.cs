using System.Globalization;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Enums;

namespace GabineteFlow.Application.Services;

/// <summary>
/// Pure assembly of the daily summary. Revenue uses the same cash-day base as
/// <see cref="CashRegisterCalculator.Summarize"/>: every income counts once and every sale refund
/// (Expense with SaleId) subtracts, so Revenue.Total always equals CashRegisterSummary.TotalIncome.
/// Pack sale lines count as session revenue; the rest of a sale counts as articles.
/// </summary>
public static class DailySummaryCalculator
{
    private const string AnonymousClient = "Sem cliente";

    public static DailySummaryReport Build(DailySummarySnapshot snapshot, DateOnly date)
    {
        var sales = snapshot.Sales.ToDictionary(x => x.Id);
        var appointments = snapshot.Appointments.ToDictionary(x => x.Id);
        decimal articles = 0m;
        decimal sessionsRevenue = 0m;
        decimal other = 0m;
        var individual = new HashSet<Guid>();
        var clients = new Dictionary<Guid, ClientBucket>();
        ClientBucket? anonymous = null;

        foreach (var m in snapshot.Movements)
        {
            var sign = m.Type == CashMovementType.Expense ? -1m : 1m;
            DailySummaryAppointment? appointment = null;
            if (m.AppointmentId is { } appointmentId)
                appointments.TryGetValue(appointmentId, out appointment);
            // Session payments record no patient on the movement; the appointment carries it.
            var patientId = m.PatientId ?? appointment?.PatientId;
            var patientName = m.PatientId is null ? appointment?.PatientName : m.PatientName;
            var bucket = Bucket(clients, ref anonymous, patientId, patientName);
            if (m.SaleId is { } saleId)
            {
                if (sales.TryGetValue(saleId, out var sale))
                {
                    var packPart = sale.Lines.Where(l => l.IsPackSession).Sum(l => l.LineTotal);
                    sessionsRevenue += sign * packPart;
                    articles += sign * (m.Amount - packPart);
                    if (sign > 0)
                    {
                        foreach (var line in sale.Lines)
                            bucket.AddLine(m, new DailySummaryLine(line.Name, line.Quantity, line.LineTotal));
                    }
                    else
                    {
                        bucket.AddLine(m, new DailySummaryLine(m.Description, 1, sign * m.Amount));
                    }
                }
                else
                {
                    // A movement always references its sale; this only guards corrupted reads.
                    other += sign * m.Amount;
                    bucket.AddLine(m, new DailySummaryLine(m.Description, 1, sign * m.Amount));
                }
            }
            else if (m.Type == CashMovementType.Income && m.AppointmentId is not null)
            {
                sessionsRevenue += m.Amount;
                individual.Add(m.AppointmentId.Value);
                var description = appointment?.ServiceName ?? m.Description;
                bucket.AddLine(m, new DailySummaryLine(description, 1, m.Amount));
            }
            else
            {
                other += sign * m.Amount;
                bucket.AddLine(m, new DailySummaryLine(m.Description, 1, sign * m.Amount));
            }
        }

        var all = clients
            .Select(kv => (Id: (Guid?)kv.Key, Bucket: kv.Value))
            .Append((Id: (Guid?)null, Bucket: anonymous!))
            .Where(x => x.Bucket is not null)
            .Select(x => new DailySummaryClient(
                x.Id,
                x.Bucket!.Name,
                x.Bucket.Lines.OrderBy(l => l.At)
                    .ThenBy(l => l.MovementId)
                    .ThenBy(l => l.Sequence)
                    .Select(l => l.Line)
                    .ToList(),
                x.Bucket.Lines.Sum(l => l.Line.Amount)
            ))
            .OrderBy(x => x.PatientId is null)
            .ThenBy(
                x => x.PatientName,
                StringComparer.Create(CultureInfo.GetCultureInfo("pt-PT"), ignoreCase: false)
            )
            .ThenBy(x => x.PatientId)
            .ToList();

        var total = articles + sessionsRevenue + other;
        return new DailySummaryReport(
            date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            new DailySummaryRevenue(articles, sessionsRevenue, other, total),
            new DailySummarySessions(
                individual.Count,
                snapshot.ConsumedPackSessions,
                individual.Count + snapshot.ConsumedPackSessions
            ),
            all
        );
    }

    private static ClientBucket Bucket(
        Dictionary<Guid, ClientBucket> clients,
        ref ClientBucket? anonymous,
        Guid? patientId,
        string? patientName
    )
    {
        if (patientId is not { } id)
        {
            anonymous ??= new ClientBucket(AnonymousClient);
            return anonymous;
        }
        if (!clients.TryGetValue(id, out var bucket))
        {
            bucket = new ClientBucket(patientName ?? AnonymousClient);
            clients[id] = bucket;
        }
        return bucket;
    }

    private sealed class ClientBucket(string name)
    {
        public string Name { get; } = name;
        public List<LineEvent> Lines { get; } = [];

        public void AddLine(DailySummaryMovementRow movement, DailySummaryLine line)
        {
            // Sequence keeps expanded sale lines in order inside the same movement.
            var sequence = Lines.Count(x => x.MovementId == movement.Id);
            Lines.Add(new LineEvent(movement.CreatedAt, movement.Id, sequence, line));
        }
    }

    private sealed record LineEvent(DateTimeOffset At, Guid MovementId, int Sequence, DailySummaryLine Line);
}

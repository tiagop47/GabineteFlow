using System.Globalization;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Application.Services;

/// <summary>
///     Pure daily cash-register calculations shared by read summaries and locked blind cash closures,
///     guaranteeing the closure's expected totals match the exact movements observed under CashDayLock.
/// </summary>
public static class CashRegisterCalculator
{
    public static DateOnly LocalDate(DateTimeOffset instant, TimeZoneInfo zone)
    {
        return DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, zone).DateTime);
    }

    public static DateOnly ParseOrToday(string? value, DateTimeOffset now, TimeZoneInfo zone)
    {
        if (value is null)
        {
            return LocalDate(now, zone);
        }

        if (
            !DateOnly.TryParseExact(
                value,
                "yyyy-MM-dd",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var date
            )
        )
        {
            throw new DomainException("Indique a data no formato AAAA-MM-DD.");
        }

        return date;
    }

    /// <summary>
    ///     Half-open UTC window [FromUtc, ToUtc) for a local calendar day, avoiding TimeOnly.MaxValue rounding in
    ///     PostgreSQL.
    /// </summary>
    public static (DateTimeOffset FromUtc, DateTimeOffset ToUtc) DayWindowUtc(
        DateOnly date,
        TimeZoneInfo zone
    )
    {
        return (Rules.LocalDayStartUtc(date, zone), Rules.LocalDayStartUtc(date.AddDays(1), zone));
    }

    public static string? NextCashDayNotice(
        DateOnly cashDate,
        DateTimeOffset createdAt,
        TimeZoneInfo zone,
        bool isAppointmentPayment
    )
    {
        if (cashDate <= LocalDate(createdAt, zone))
        {
            return null;
        }

        var what = isAppointmentPayment ? "pagamento" : "movimento";
        return $"Caixa de hoje já fechada: {what} registado na caixa de amanhã, {cashDate.ToString("dd/MM", CultureInfo.InvariantCulture)}.";
    }

    /// <summary>A closure may only cover the clinic's today or a past day; a future one would block that day's sales.</summary>
    public static void RejectFutureClosureDate(
        DateOnly closureDate,
        DateTimeOffset closedAt,
        TimeZoneInfo zone
    )
    {
        if (closureDate > LocalDate(closedAt, zone))
        {
            throw new DomainException("Não é possível fechar um dia futuro. Indique uma data até hoje.");
        }
    }

    public static void ValidateBlindCloseRequest(BlindCashCloseRequest request)
    {
        if (
            request.CountedCash < 0
            || request.CountedCard < -999999999.99m
            || request.CountedMbWay < -999999999.99m
            || request.CountedCash > 999999999.99m
            || request.CountedCard > 999999999.99m
            || request.CountedMbWay > 999999999.99m
            || request.Notes?.Length > 1000
        )
        {
            throw new DomainException(
                "Indique numerário não negativo, totais eletrónicos entre -999 999 999,99 e 999 999 999,99 e observações até 1000 caracteres."
            );
        }
    }

    public static CashRegisterSummary Summarize(DateOnly date, IReadOnlyList<CashMovementView> movements)
    {
        // A voided sale or voucher gives the money back by method, so card and MB Way totals must drop
        // too, not only the cash drawer: the blind close compares against these figures.
        static bool IsSaleVoid(CashMovementView m)
        {
            return m.Type == CashMovementType.Expense && (m.SaleId != null || m.GiftVoucherId != null);
        }

        decimal Received(PaymentMethod method)
        {
            return movements
                    .Where(m => m.Type == CashMovementType.Income && m.Method == method)
                    .Sum(m => m.Amount)
                - movements.Where(m => IsSaleVoid(m) && m.Method == method).Sum(m => m.Amount);
        }

        var cashIncome = Received(PaymentMethod.Cash);
        var cardIncome = Received(PaymentMethod.Card);
        var mbWayIncome = Received(PaymentMethod.MbWay);
        var transferIncome = Received(PaymentMethod.BankTransfer);
        var otherIncome = Received(PaymentMethod.Other);
        var totalIncome = cashIncome + cardIncome + mbWayIncome + transferIncome + otherIncome;

        var totalFloat = movements.Where(m => m.Type == CashMovementType.Float).Sum(m => m.Amount);
        var totalExpense = movements
            .Where(m => m.Type == CashMovementType.Expense && !IsSaleVoid(m))
            .Sum(m => m.Amount);
        var totalWithdrawal = movements.Where(m => m.Type == CashMovementType.Withdrawal).Sum(m => m.Amount);

        var cashFloat = movements
            .Where(m => m.Type == CashMovementType.Float && m.Method == PaymentMethod.Cash)
            .Sum(m => m.Amount);
        var cashExpense = movements
            .Where(m =>
                m.Type == CashMovementType.Expense && !IsSaleVoid(m) && m.Method == PaymentMethod.Cash
            )
            .Sum(m => m.Amount);
        var cashWithdrawal = movements
            .Where(m => m.Type == CashMovementType.Withdrawal && m.Method == PaymentMethod.Cash)
            .Sum(m => m.Amount);
        var expectedCashDrawer = cashFloat + cashIncome - cashExpense - cashWithdrawal;

        return new CashRegisterSummary(
            date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            cashIncome,
            cardIncome,
            mbWayIncome,
            transferIncome,
            otherIncome,
            totalIncome,
            totalFloat,
            totalExpense,
            totalWithdrawal,
            expectedCashDrawer,
            movements
        );
    }

    public static CashClosure BuildClosure(
        Guid clinicId,
        DateOnly closureDate,
        string closedBy,
        DateTimeOffset closedAt,
        BlindCashCloseRequest request,
        CashRegisterSummary summary
    )
    {
        var countedCash = decimal.Round(request.CountedCash, 2);
        var countedCard = decimal.Round(request.CountedCard, 2);
        var countedMbWay = decimal.Round(request.CountedMbWay, 2);

        var expectedCash = summary.ExpectedCashDrawer;
        var expectedCard = summary.TotalCardIncome;
        var expectedMbWay = summary.TotalMbWayIncome;

        var differences = new[]
        {
            countedCash - expectedCash,
            countedCard - expectedCard,
            countedMbWay - expectedMbWay,
        };
        string status;
        if (differences.All(d => d == 0))
        {
            status = "Exato";
        }
        else if (differences.Any(d => d < 0) && differences.Any(d => d > 0))
        {
            status = "Divergente";
        }
        else if (differences.Any(d => d < 0))
        {
            status = "Quebra";
        }
        else
        {
            status = "Sobra";
        }

        return new CashClosure(
            clinicId,
            closureDate,
            closedBy,
            closedAt,
            countedCash,
            countedCard,
            countedMbWay,
            expectedCash,
            expectedCard,
            expectedMbWay,
            status,
            string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim()
        );
    }
}

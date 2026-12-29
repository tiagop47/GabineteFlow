using GabineteFlow.Domain.Exceptions;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace GabineteFlow.Infrastructure.Repositories;

/// <summary>Saving with database constraint violations mapped to domain conflicts, shared by the repositories.</summary>
internal static class ClinicPersistence
{
    internal const string ClinicalRecordIdempotencyConflictMessage =
        "Idempotency-Key já usada com dados diferentes.";

    /// <summary>Saves and maps database constraint violations to domain conflicts.</summary>
    internal static async Task SaveAsync(ApplicationDbContext db, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new StaleVersionException();
        }
        catch (DbUpdateException ex)
            when (ex.InnerException
                    is PostgresException
                    {
                        SqlState: "23514",
                        ConstraintName: "customer_reference_not_erased"
                    }
            )
        {
            throw new ConflictException(XdCustomerReferenceGuard.ErasedXdCustomerMessage);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: "23505" })
        {
            throw new ConflictException(UniqueConstraintMessage(ex));
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: "23P01" })
        {
            throw new ConflictException(AppointmentConflictMessage(ex));
        }
    }

    internal static bool IsClinicalRecordSubmissionConflict(DbUpdateException exception)
    {
        return exception.InnerException
            is PostgresException { SqlState: "23505", ConstraintName: "PK_ClinicalRecordSubmissions" };
    }

    internal static string UniqueConstraintMessage(DbUpdateException exception)
    {
        return IsClinicalRecordSubmissionConflict(exception)
            ? ClinicalRecordIdempotencyConflictMessage
            : "Já existe uma associação para esta ficha ou cliente XD.";
    }

    internal static string AppointmentConflictMessage(DbUpdateException exception)
    {
        return (exception.InnerException as PostgresException)?.ConstraintName switch
        {
            "appointment_patient_overlap" =>
                "Este cliente já tem outra marcação neste horário na organização.",
            "appointment_practitioner_overlap" or "appointment_staff_overlap" =>
                "Este funcionário já tem outra marcação neste horário.",
            "appointment_equipment_overlap" => "A máquina deste serviço já está ocupada neste horário.",
            _ =>
                "Não foi possível guardar a marcação devido a um conflito. Atualize a agenda antes de tentar novamente.",
        };
    }
}

using GabineteFlow.Application.Abstractions;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace GabineteFlow.Admin.Core.Hosting;

public sealed class PersistenceFailureClassifier : IPersistenceFailureClassifier
{
    public PersistenceFailure Classify(Exception error)
    {
        for (var current = error; current is not null; current = current.InnerException)
        {
            if (
                current
                is PostgresException { SqlState: "40001" or "40P01" or "55P03" }
                    or NpgsqlException { IsTransient: true }
            )
            {
                return PersistenceFailure.Transient;
            }
        }

        return error switch
        {
            DbUpdateConcurrencyException => PersistenceFailure.Concurrency,
            DbUpdateException
            {
                InnerException: PostgresException { SqlState: "23505" or "23P01" or "23503" or "23514" }
            } => PersistenceFailure.Constraint,
            _ => PersistenceFailure.None,
        };
    }
}

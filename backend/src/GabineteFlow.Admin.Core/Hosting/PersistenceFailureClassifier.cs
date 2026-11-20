using GabineteFlow.Application.Abstractions;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace GabineteFlow.Admin.Core.Hosting;

public sealed class PersistenceFailureClassifier : IPersistenceFailureClassifier
{
    public PersistenceFailure Classify(Exception error)
    {
        if (
            (error as DbUpdateException)?.InnerException
                is PostgresException { SqlState: "40001" or "40P01" }
                    or NpgsqlException { IsTransient: true }
            || error
                is PostgresException { SqlState: "40001" or "40P01" }
                    or NpgsqlException { IsTransient: true }
            || error.InnerException is NpgsqlException { IsTransient: true }
        )
            return PersistenceFailure.Transient;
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

using GabineteFlow.Application.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Infrastructure;

public sealed class DatabaseReadiness(ApplicationDbContext db) : IDatabaseReadiness
{
    public Task<bool> CanConnectAsync(CancellationToken ct) => db.Database.CanConnectAsync(ct);
}

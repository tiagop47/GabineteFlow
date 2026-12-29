using System.Security.Cryptography;
using System.Text.Json;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace GabineteFlow.Communications;

/// <summary>Message templates of one clinic. Only the variables the sender can resolve are accepted.</summary>
internal sealed class TemplatesService(ICommunicationsDatabase database, TimeProvider clock)
    : IMessageTemplateService
{
    internal const string CreateRequestIndex = "IX_MessageTemplates_ClinicId_CreateRequestId";

    private DbContext Db => database.Context;

    public async Task<IReadOnlyList<MessageTemplateView>> ListAsync(Guid clinicId, CancellationToken ct)
    {
        return await Db.Set<MessageTemplate>()
            .AsNoTracking()
            .Where(x => x.ClinicId == clinicId)
            .OrderByDescending(x => x.Active)
            .ThenBy(x => x.Name)
            .Select(x => new MessageTemplateView(
                x.Id,
                x.Name,
                x.Channel,
                x.Subject,
                x.Body,
                x.Active,
                x.Version,
                x.UpdatedAt
            ))
            .ToListAsync(ct);
    }

    public async Task<MessageTemplateView> CreateAsync(
        Guid clinicId,
        string actorId,
        SaveMessageTemplate request,
        Guid? requestId,
        CancellationToken ct
    )
    {
        if (requestId == Guid.Empty)
        {
            throw new DomainException("Identificador de pedido inválido.");
        }

        Validate(request);
        var template = new MessageTemplate(
            clinicId,
            request.Name,
            request.Channel,
            request.Subject,
            request.Body,
            clock.GetUtcNow()
        );
        if (!request.Active)
        {
            template.SetActive(false);
        }

        if (requestId is { } key)
        {
            var hash = SHA256.HashData(
                JsonSerializer.SerializeToUtf8Bytes(
                    new
                    {
                        template.Name,
                        template.Channel,
                        template.Subject,
                        template.Body,
                        template.Active,
                    }
                )
            );
            var existing = await FindCreateRequestAsync(clinicId, key, ct);
            if (existing is not null)
            {
                return Replay(existing, hash);
            }

            template.RecordCreateRequest(key, hash);
        }

        Db.Set<MessageTemplate>().Add(template);
        var audit = new AuditEntry(
            clinicId,
            actorId,
            "MessageTemplate.Created",
            template.Id,
            clock.GetUtcNow()
        );
        Db.Set<AuditEntry>().Add(audit);
        try
        {
            await Db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex)
            when (requestId is not null
                && ex.InnerException
                    is PostgresException
                    {
                        SqlState: PostgresErrorCodes.UniqueViolation,
                        ConstraintName: CreateRequestIndex
                    }
            )
        {
            // The losing insert and its audit were rolled back together by SaveChanges.
            Db.Entry(template).State = EntityState.Detached;
            Db.Entry(audit).State = EntityState.Detached;
            var existing = await FindCreateRequestAsync(clinicId, requestId.Value, ct);
            if (existing is null)
            {
                throw;
            }

            return Replay(existing, template.CreateRequestHash!);
        }

        return View(template);
    }

    public async Task<MessageTemplateView> UpdateAsync(
        Guid clinicId,
        string actorId,
        Guid id,
        SaveMessageTemplate request,
        CancellationToken ct
    )
    {
        var template =
            await Db.Set<MessageTemplate>()
                .SingleOrDefaultAsync(x => x.ClinicId == clinicId && x.Id == id, ct)
            ?? throw new NotFoundException();
        if (template.Version != request.Version)
        {
            throw new StaleVersionException();
        }

        Validate(request);
        template.Change(request.Name, request.Channel, request.Subject, request.Body, clock.GetUtcNow());
        if (template.Active != request.Active)
        {
            template.SetActive(request.Active);
        }

        Db.Set<AuditEntry>()
            .Add(
                new AuditEntry(clinicId, actorId, "MessageTemplate.Updated", template.Id, clock.GetUtcNow())
            );
        try
        {
            await Db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new StaleVersionException();
        }

        return View(template);
    }

    private Task<MessageTemplate?> FindCreateRequestAsync(Guid clinicId, Guid key, CancellationToken ct)
    {
        return Db.Set<MessageTemplate>()
            .AsNoTracking()
            .SingleOrDefaultAsync(x => x.ClinicId == clinicId && x.CreateRequestId == key, ct);
    }

    private static MessageTemplateView Replay(MessageTemplate existing, byte[] hash)
    {
        if (existing.CreateRequestHash is not { } original || !original.AsSpan().SequenceEqual(hash))
        {
            throw new ConflictException("Este pedido já foi usado para criar outro modelo.");
        }

        return View(existing);
    }

    private static void Validate(SaveMessageTemplate request)
    {
        TemplateRenderer.Validate(request.Body);
        if (!string.IsNullOrWhiteSpace(request.Subject))
        {
            TemplateRenderer.Validate(request.Subject);
        }
    }

    private static MessageTemplateView View(MessageTemplate x)
    {
        return new MessageTemplateView(
            x.Id,
            x.Name,
            x.Channel,
            x.Subject,
            x.Body,
            x.Active,
            x.Version,
            x.UpdatedAt
        );
    }
}

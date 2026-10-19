using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Infrastructure.Repositories;

public sealed class MessageTemplateRepository(ApplicationDbContext db, TimeProvider clock)
    : IMessageTemplateRepository
{
    public async Task<IReadOnlyList<MessageTemplateView>> ListAsync(Guid clinic, CancellationToken ct) =>
        await db
            .MessageTemplates.AsNoTracking()
            .Where(x => x.ClinicId == clinic)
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

    public async Task<MessageTemplateView> CreateAsync(
        ClinicContext context,
        SaveMessageTemplate request,
        CancellationToken ct
    )
    {
        Validate(request);
        var template = new MessageTemplate(
            context.ClinicId,
            request.Name,
            request.Channel,
            request.Subject,
            request.Body,
            clock.GetUtcNow()
        );
        if (!request.Active)
            template.SetActive(false);
        db.MessageTemplates.Add(template);
        db.AuditEntries.Add(
            new(context.ClinicId, context.ActorId, "MessageTemplate.Created", template.Id, clock.GetUtcNow())
        );
        await db.SaveChangesAsync(ct);
        return View(template);
    }

    public async Task<MessageTemplateView> UpdateAsync(
        ClinicContext context,
        Guid id,
        SaveMessageTemplate request,
        CancellationToken ct
    )
    {
        var template =
            await db.MessageTemplates.SingleOrDefaultAsync(
                x => x.ClinicId == context.ClinicId && x.Id == id,
                ct
            ) ?? throw new NotFoundException();
        if (template.Version != request.Version)
            throw new StaleVersionException();
        Validate(request);
        template.Change(request.Name, request.Channel, request.Subject, request.Body, clock.GetUtcNow());
        if (template.Active != request.Active)
            template.SetActive(request.Active);
        db.AuditEntries.Add(
            new(context.ClinicId, context.ActorId, "MessageTemplate.Updated", template.Id, clock.GetUtcNow())
        );
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new StaleVersionException();
        }
        return View(template);
    }

    private static MessageTemplateView View(MessageTemplate x) =>
        new(x.Id, x.Name, x.Channel, x.Subject, x.Body, x.Active, x.Version, x.UpdatedAt);

    // Only the variables the sender can resolve (GabineteFlow.Communications.TemplateRenderer).
    private static void Validate(SaveMessageTemplate request)
    {
        GabineteFlow.Communications.TemplateRenderer.Validate(request.Body);
        if (!string.IsNullOrWhiteSpace(request.Subject))
            GabineteFlow.Communications.TemplateRenderer.Validate(request.Subject);
    }
}

using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Communications;

/// <summary>Message templates of one clinic. Only the variables the sender can resolve are accepted.</summary>
internal sealed class TemplatesService(ICommunicationsDatabase database, TimeProvider clock)
    : IMessageTemplateService
{
    private DbContext Db => database.Context;

    public async Task<IReadOnlyList<MessageTemplateView>> ListAsync(Guid clinicId, CancellationToken ct) =>
        await Db.Set<MessageTemplate>()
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

    public async Task<MessageTemplateView> CreateAsync(
        Guid clinicId,
        string actorId,
        SaveMessageTemplate request,
        CancellationToken ct
    )
    {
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
            template.SetActive(false);
        Db.Set<MessageTemplate>().Add(template);
        Db.Set<AuditEntry>()
            .Add(new(clinicId, actorId, "MessageTemplate.Created", template.Id, clock.GetUtcNow()));
        await Db.SaveChangesAsync(ct);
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
            throw new StaleVersionException();
        Validate(request);
        template.Change(request.Name, request.Channel, request.Subject, request.Body, clock.GetUtcNow());
        if (template.Active != request.Active)
            template.SetActive(request.Active);
        Db.Set<AuditEntry>()
            .Add(new(clinicId, actorId, "MessageTemplate.Updated", template.Id, clock.GetUtcNow()));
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

    private static void Validate(SaveMessageTemplate request)
    {
        TemplateRenderer.Validate(request.Body);
        if (!string.IsNullOrWhiteSpace(request.Subject))
            TemplateRenderer.Validate(request.Subject);
    }

    private static MessageTemplateView View(MessageTemplate x) =>
        new(x.Id, x.Name, x.Channel, x.Subject, x.Body, x.Active, x.Version, x.UpdatedAt);
}

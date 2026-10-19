using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Communications;
using GabineteFlow.Domain.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Infrastructure.Repositories;

public sealed class CommunicationSettingsRepository(ApplicationDbContext db, TimeProvider clock)
    : ICommunicationSettingsRepository
{
    public async Task<CommunicationSettingsView> GetAsync(Guid clinic, CancellationToken ct)
    {
        var settings = await db.CommunicationSettings.AsNoTracking().SingleOrDefaultAsync(x => x.ClinicId == clinic, ct);
        return settings is null ? View(new CommunicationSettings(clinic, clock.GetUtcNow()), saved: false, version: 0) : View(settings);
    }

    public async Task<CommunicationSettingsView> SaveAsync(
        ClinicContext context,
        SaveCommunicationSettings request,
        CancellationToken ct
    )
    {
        var settings = await db.CommunicationSettings.SingleOrDefaultAsync(x => x.ClinicId == context.ClinicId, ct);
        if (settings is null)
        {
            if (request.Version != 0)
                throw new StaleVersionException();
            settings = new CommunicationSettings(context.ClinicId, clock.GetUtcNow());
            db.CommunicationSettings.Add(settings);
        }
        else if (settings.Version != request.Version)
            throw new StaleVersionException();

        settings.Change(
            request.SmsEnabled,
            request.EmailEnabled,
            request.SmsSender,
            request.ConfirmationTemplateId,
            request.ReminderTemplateId,
            request.ReminderHoursBefore,
            request.RescheduleTemplateId,
            request.CancellationTemplateId,
            request.QuietHoursStart,
            request.QuietHoursEnd,
            clock.GetUtcNow()
        );
        await EnsureTemplatesUsableAsync(settings, ct);
        db.AuditEntries.Add(new(context.ClinicId, context.ActorId, "CommunicationSettings.Updated", settings.Id, clock.GetUtcNow()));
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new StaleVersionException();
        }
        catch (DbUpdateException) when (request.Version == 0)
        {
            // Two first saves at once: the unique clinic index keeps one; the other reloads.
            throw new StaleVersionException();
        }
        return View(settings);
    }

    // A chosen template must belong to this clinic, be active and use a channel that is switched on.
    private async Task EnsureTemplatesUsableAsync(CommunicationSettings settings, CancellationToken ct)
    {
        var ids = new[]
        {
            settings.ConfirmationTemplateId, settings.ReminderTemplateId,
            settings.RescheduleTemplateId, settings.CancellationTemplateId,
        }.Where(x => x.HasValue).Select(x => x!.Value).Distinct().ToArray();
        if (ids.Length == 0)
            return;
        var templates = await db.MessageTemplates.AsNoTracking()
            .Where(x => x.ClinicId == settings.ClinicId && ids.Contains(x.Id))
            .Select(x => new { x.Id, x.Name, x.Channel, x.Active })
            .ToListAsync(ct);
        foreach (var id in ids)
        {
            var template = templates.SingleOrDefault(x => x.Id == id) ?? throw new NotFoundException();
            if (!template.Active)
                throw new DomainException($"O modelo «{template.Name}» está inativo.");
            var channel = template.Channel == "sms" ? CommunicationChannel.Sms : CommunicationChannel.Email;
            if (!settings.ChannelEnabled(channel))
                throw new DomainException($"O modelo «{template.Name}» usa {(channel == CommunicationChannel.Sms ? "SMS" : "email")}, que está desligado.");
        }
    }

    private static CommunicationSettingsView View(CommunicationSettings x, bool saved = true, int? version = null) =>
        new(
            saved,
            x.SmsEnabled,
            x.EmailEnabled,
            x.SmsSender,
            x.ConfirmationTemplateId,
            x.ReminderTemplateId,
            x.ReminderHoursBefore,
            x.RescheduleTemplateId,
            x.CancellationTemplateId,
            x.QuietHoursStart,
            x.QuietHoursEnd,
            version ?? x.Version
        );
}

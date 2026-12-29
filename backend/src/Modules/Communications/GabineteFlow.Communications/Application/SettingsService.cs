using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace GabineteFlow.Communications;

/// <summary>Automatic sends of one clinic: channels, sender, template per event, reminder lead time, quiet hours.</summary>
internal sealed class SettingsService(ICommunicationsDatabase database, TimeProvider clock)
    : ICommunicationSettingsService
{
    private DbContext Db => database.Context;

    public async Task<CommunicationSettingsView> GetAsync(Guid clinicId, CancellationToken ct)
    {
        var settings = await Db.Set<CommunicationSettings>()
            .AsNoTracking()
            .SingleOrDefaultAsync(x => x.ClinicId == clinicId, ct);
        return settings is null
            ? View(new CommunicationSettings(clinicId, clock.GetUtcNow()), false, 0)
            : View(settings);
    }

    public async Task<CommunicationSettingsView> SaveAsync(
        Guid clinicId,
        string actorId,
        SaveCommunicationSettings request,
        CancellationToken ct
    )
    {
        var settings = await Db.Set<CommunicationSettings>()
            .SingleOrDefaultAsync(x => x.ClinicId == clinicId, ct);
        if (settings is null)
        {
            if (request.Version != 0)
            {
                throw new StaleVersionException();
            }

            settings = new CommunicationSettings(clinicId, clock.GetUtcNow());
            Db.Set<CommunicationSettings>().Add(settings);
        }
        else if (settings.Version != request.Version)
        {
            throw new StaleVersionException();
        }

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
            clock.GetUtcNow(),
            request.BirthdaySmsEnabled ?? settings.BirthdaySmsEnabled
        );
        await EnsureTemplatesUsableAsync(settings, ct);
        Db.Set<AuditEntry>()
            .Add(
                new AuditEntry(
                    clinicId,
                    actorId,
                    "CommunicationSettings.Updated",
                    settings.Id,
                    clock.GetUtcNow()
                )
            );
        try
        {
            await Db.SaveChangesAsync(ct);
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
            settings.ConfirmationTemplateId,
            settings.ReminderTemplateId,
            settings.RescheduleTemplateId,
            settings.CancellationTemplateId,
        }
            .Where(x => x.HasValue)
            .Select(x => x!.Value)
            .Distinct()
            .ToArray();
        if (ids.Length == 0)
        {
            return;
        }

        var templates = await Db.Set<MessageTemplate>()
            .AsNoTracking()
            .Where(x => x.ClinicId == settings.ClinicId && ids.Contains(x.Id))
            .Select(x => new
            {
                x.Id,
                x.Name,
                x.Channel,
                x.Active,
            })
            .ToListAsync(ct);
        foreach (var id in ids)
        {
            var template = templates.SingleOrDefault(x => x.Id == id) ?? throw new NotFoundException();
            if (!template.Active)
            {
                throw new DomainException($"O modelo «{template.Name}» está inativo.");
            }

            var channel = template.Channel == "sms" ? CommunicationChannel.Sms : CommunicationChannel.Email;
            if (!settings.ChannelEnabled(channel))
            {
                throw new DomainException(
                    $"O modelo «{template.Name}» usa {(channel == CommunicationChannel.Sms ? "SMS" : "email")}, que está desligado."
                );
            }
        }
    }

    private static CommunicationSettingsView View(
        CommunicationSettings x,
        bool saved = true,
        int? version = null
    )
    {
        return new CommunicationSettingsView(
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
            version ?? x.Version,
            x.BirthdaySmsEnabled,
            x.BirthdayCheckedAt,
            x.BirthdayLastResult
        );
    }
}

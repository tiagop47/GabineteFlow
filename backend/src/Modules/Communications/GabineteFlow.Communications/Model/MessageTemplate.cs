using GabineteFlow.Domain;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Communications;

/// <summary>Reusable SMS/email text of one clinic, with {{placeholders}} resolved at send time.
/// Stored in the database: the page never holds templates of its own.</summary>
internal sealed class MessageTemplate : ClinicEntity
{
    public static readonly string[] Channels = ["sms", "email"];

    private MessageTemplate() { }

    public MessageTemplate(
        Guid clinicId,
        string name,
        string channel,
        string? subject,
        string body,
        DateTimeOffset now
    )
        : base(clinicId)
    {
        Change(name, channel, subject, body, now);
        Version = 1;
    }

    public string Name { get; private set; } = "";
    public string Channel { get; private set; } = "sms";
    public string? Subject { get; private set; }
    public string Body { get; private set; } = "";
    public bool Active { get; private set; } = true;
    public DateTimeOffset UpdatedAt { get; private set; }
    public int Version { get; private set; } = 1;
    public Guid? CreateRequestId { get; private set; }
    public byte[]? CreateRequestHash { get; private set; }

    public void RecordCreateRequest(Guid id, byte[] hash)
    {
        CreateRequestId = id;
        CreateRequestHash = hash;
    }

    public void Change(string name, string channel, string? subject, string body, DateTimeOffset now)
    {
        var kind = channel?.Trim().ToLowerInvariant() ?? "";
        if (!Channels.Contains(kind))
        {
            throw new DomainException("Canal inválido: use sms ou email.");
        }

        Name = Rules.Text(name, 100, "Nome do modelo");
        Channel = kind;
        Subject = kind == "email" ? Rules.Text(subject, 150, "Assunto") : null;
        Body = Rules.Text(body, kind == "sms" ? 1000 : 5000, "Texto da mensagem");
        // uSendit only accepts GSM-7 or UCS-2: an emoji would make the message fail (or cost twice) when the
        // appointment is created, long after the clinic typed it. Refuse it here, where it can be corrected.
        if (kind == "sms")
        {
            SmsSegmentEstimator.Estimate(Body);
        }

        UpdatedAt = now.ToUniversalTime();
        Version++;
    }

    public void SetActive(bool active)
    {
        Active = active;
        Version++;
    }
}

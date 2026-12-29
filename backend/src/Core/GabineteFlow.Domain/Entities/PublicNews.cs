using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Domain.Entities;

/// <summary>Plain-text news item shown on a clinic's public homepage once published.</summary>
public sealed class PublicNews : ClinicEntity
{
    public const int TitleMaxLength = 120;
    public const int BodyMaxLength = 2000;

    private PublicNews() { }

    public PublicNews(Guid clinicId, string title, string body, DateTimeOffset now)
        : base(clinicId)
    {
        Title = ValidTitle(title);
        Body = ValidBody(body);
        Status = PublicNewsStatus.Draft;
        CreatedAt = now.ToUniversalTime();
    }

    public string Title { get; private set; } = "";
    public string Body { get; private set; } = "";
    public PublicNewsStatus Status { get; private set; } = PublicNewsStatus.Draft;
    public DateTimeOffset? PublishedAt { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public int Version { get; private set; } = 1;

    public void Update(string title, string body)
    {
        if (Status == PublicNewsStatus.Published)
        {
            throw new ConflictException("Retire a publicação antes de editar a novidade.");
        }

        Title = ValidTitle(title);
        Body = ValidBody(body);
        Version++;
    }

    public void Publish(DateTimeOffset now)
    {
        if (Status == PublicNewsStatus.Published)
        {
            throw new ConflictException("A novidade já está publicada.");
        }

        Status = PublicNewsStatus.Published;
        PublishedAt = now.ToUniversalTime();
        Version++;
    }

    public void Withdraw()
    {
        if (Status != PublicNewsStatus.Published)
        {
            throw new ConflictException("Apenas novidades publicadas podem ser retiradas.");
        }

        Status = PublicNewsStatus.Withdrawn;
        Version++;
    }

    private static string ValidTitle(string? title)
    {
        return Rules.PlainText(title, TitleMaxLength, "Título")
            ?? throw new DomainException($"Título: indique entre 1 e {TitleMaxLength} caracteres.");
    }

    private static string ValidBody(string? body)
    {
        return Rules.PlainText(body, BodyMaxLength, "Texto", true)
            ?? throw new DomainException($"Texto: indique entre 1 e {BodyMaxLength} caracteres.");
    }
}

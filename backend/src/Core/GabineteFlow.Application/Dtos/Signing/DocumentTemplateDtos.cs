using GabineteFlow.Domain.Entities;

namespace GabineteFlow.Application.Dtos;

public sealed record DocumentTemplateOption(string Key, string Label);

public sealed record DocumentTemplateView(
    Guid Id,
    string TemplateKey,
    DocumentKind Kind,
    int Revision,
    string Title,
    string BodyText,
    IReadOnlyList<DocumentTemplateOption> Options,
    DocumentTemplateStatus Status,
    DateTimeOffset PublishedAtUtc
);

public sealed record PublishDocumentTemplate(
    string? Title,
    string? BodyText,
    IReadOnlyList<DocumentTemplateOption>? Options
);

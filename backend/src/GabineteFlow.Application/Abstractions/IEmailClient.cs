namespace GabineteFlow.Application.Abstractions;

public sealed record EmailSendResult(bool Success, string? MessageId, string? Error);

public interface IEmailClient
{
    Task<EmailSendResult> SendEmailAsync(
        string to,
        string? toName,
        string subject,
        string body,
        string? fromEmail,
        string? fromName,
        CancellationToken ct
    );
}

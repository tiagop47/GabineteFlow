namespace GabineteFlow.Application.Abstractions;

public sealed record SmsSendResult(bool Success, string? MessageId, string? Error);

public interface ISmsClient
{
    Task<SmsSendResult> SendSmsAsync(string to, string message, string? senderName, CancellationToken ct);
}

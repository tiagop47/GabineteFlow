using GabineteFlow.Communications;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GabineteFlow.Api.Controllers;

// Provider webhooks are authenticated by the Svix HMAC signature, independent of browser cookies and CSRF tokens.
[ApiController]
[AllowAnonymous]
[Route("webhooks/communications")]
public sealed class CommunicationWebhooksController(IResendDeliveryReports reports) : ControllerBase
{
    // Svix signs the exact raw bytes: the body is read into a byte[] before any decoding or JSON
    // parsing, so a BOM or invalid UTF-8 can never change what the signature covers.
    // Outside /api on purpose: the antiforgery middleware guards every POST under /api,
    // while provider authentication here is the Svix HMAC signature alone.
    [HttpPost("resend")]
    [RequestSizeLimit(65536)]
    public async Task<IActionResult> Resend(
        [FromHeader(Name = "svix-id")] string[]? svixId,
        [FromHeader(Name = "svix-timestamp")] string[]? svixTimestamp,
        [FromHeader(Name = "svix-signature")] string[]? svixSignature,
        CancellationToken ct
    )
    {
        byte[] rawBody;
        using (var memory = new MemoryStream())
        {
            await Request.Body.CopyToAsync(memory, ct);
            rawBody = memory.ToArray();
        }

        return StatusCode(
            await reports.ReceiveAsync(
                JoinHeader(svixId),
                JoinHeader(svixTimestamp),
                JoinHeader(svixSignature),
                rawBody,
                ct
            )
        );
    }

    private static string? JoinHeader(string[]? values) =>
        values is { Length: > 0 } ? string.Join(",", values) : null;
}

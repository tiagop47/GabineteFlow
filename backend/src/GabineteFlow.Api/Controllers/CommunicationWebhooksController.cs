using System.Text.Json;
using GabineteFlow.Communications;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GabineteFlow.Api.Controllers;

// Outside /api: provider authentication is HMAC, independent of browser cookies and CSRF tokens.
[ApiController]
[AllowAnonymous]
[Route("webhooks/communications")]
public sealed class CommunicationWebhooksController(IMailgunDeliveryReports reports) : ControllerBase
{
    [HttpPost("mailgun")]
    [RequestSizeLimit(65536)]
    public async Task<IActionResult> Mailgun([FromBody] JsonElement payload, CancellationToken ct) =>
        StatusCode(await reports.ReceiveAsync(payload, ct));
}

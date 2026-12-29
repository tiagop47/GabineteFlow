using System.Globalization;
using System.Xml.Linq;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace GabineteFlow.Communications;

/// <summary>uSendit through the HTTPS POST binding of RemoteUsendit (API spec v2.3.2, 5.2 SendMessage and
/// 5.4 GetPartnerEvents; WSDL namespace http://api.usendit.pt/v2/). One platform account; credentials only from
/// configuration. Our message id is sent as partnerEventId/partnerMsgId so an unknown outcome can be reconciled.
/// The default endpoint is the sandbox, where nothing reaches the mobile operators (spec 4.2).</summary>
internal sealed class UsenditSmsGateway(
    IHttpClientFactory httpClientFactory,
    IConfiguration configuration,
    ILogger<UsenditSmsGateway> logger
) : ISmsGateway, ISmsBalanceReader
{
    public const string HttpClientName = "USendit";
    public const string SandboxEndpoint = "https://apitest.usendit.pt/v2/remoteusendit.asmx";

    public async Task<GatewayResult> SendAsync(SmsSubmission message, CancellationToken ct)
    {
        if (Credentials() is not { } account)
        {
            return new GatewayResult(DeliveryOutcome.NotAttempted, ErrorCode: "usendit_not_configured");
        }

        var msisdn = message.Recipient.TrimStart('+');
        var form = new Dictionary<string, string>
        {
            ["username"] = account.Username,
            ["password"] = account.Password,
            ["partnerEventId"] = message.MessageId.ToString("N"),
            ["timezone"] = "",
            ["partnerMsgId"] = message.MessageId.ToString("N"),
            ["sender"] = message.Sender,
            ["msisdn"] = msisdn,
            // -1: the gateway infers the operator (spec 5.2.3).
            ["mobileOperator"] = "-1",
            ["priority"] = "0",
            ["expirationDatetime"] = "",
            ["messageText"] = message.Content,
            ["scheduleDatetime"] = "",
            ["beginTime"] = "",
            ["endTime"] = "",
            ["workingDays"] = "false",
            ["isFlash"] = "false",
        };
        var (outcome, body) = await PostAsync("SendMessage", form, ct);
        if (outcome is not null)
        {
            return outcome;
        }

        return Interpret(ParseQueryStringResult(body!));
    }

    /// <summary>AuthenticateUser returns the credits of the account and sends nothing.</summary>
    public async Task<(int? Credits, string? Error)> ReadBalanceAsync(CancellationToken ct)
    {
        if (Credentials() is not { } account)
        {
            return (null, "usendit_not_configured");
        }

        var (outcome, body) = await PostAsync(
            "AuthenticateUser",
            new Dictionary<string, string>
            {
                ["username"] = account.Username,
                ["password"] = account.Password,
            },
            ct
        );
        if (outcome is not null)
        {
            return (null, outcome.ErrorCode ?? "usendit_unavailable");
        }

        try
        {
            var xml = XDocument.Parse(body!);
            var state = xml.Descendants()
                .SingleOrDefault(x => x.Name.LocalName == "AuthenticateResultStatus");
            if (state?.Value.Trim() is not ("0" or "SUCCESS"))
            {
                return (null, "usendit_authentication_refused");
            }

            var credits = xml.Descendants().SingleOrDefault(x => x.Name.LocalName == "UserCredits");
            return int.TryParse(
                credits?.Value,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var value
            )
                ? (value, null)
                : (null, "usendit_invalid_balance");
        }
        catch (Exception ex) when (ex is System.Xml.XmlException or InvalidOperationException)
        {
            return (null, "usendit_invalid_response");
        }
    }

    public async Task<GatewayResult> ReconcileAsync(Guid messageId, CancellationToken ct)
    {
        if (Credentials() is not { } account)
        {
            return new GatewayResult(DeliveryOutcome.Unknown, ErrorCode: "usendit_not_configured");
        }

        var (outcome, body) = await PostAsync(
            "GetPartnerEvents",
            new Dictionary<string, string>
            {
                ["username"] = account.Username,
                ["password"] = account.Password,
                ["partnerEventId"] = messageId.ToString("N"),
            },
            ct
        );
        // Reconciliation never sends: anything short of a clear answer stays unknown.
        if (outcome is not null)
        {
            return new GatewayResult(DeliveryOutcome.Unknown, ErrorCode: outcome.ErrorCode);
        }

        try
        {
            var root = XDocument.Parse(body!).Root!;
            var ns = root.Name.Namespace;
            var status = root.Element(ns + "PartnerEventsStatus")?.Value;
            if (status is not ("SUCCESS" or "SCHEDULE_OK" or "0"))
            {
                return new GatewayResult(DeliveryOutcome.Unknown, ErrorCode: "usendit_unknown_status");
            }

            var events = root.Descendants(ns + "PartnerEvent")
                .Where(x => x.Element(ns + "PartnerEventId")?.Value == messageId.ToString("N"))
                .Select(x => x.Element(ns + "EventId")?.Value)
                .ToList();
            // No event yet is not proof that nothing was scheduled: the spec (section 7) says a timed-out request
            // may still be processed and promises no immediate consistency of this search. It stays unknown,
            // with its credits reserved, until an event appears or someone reviews it.
            return events.Count > 0
                ? new GatewayResult(DeliveryOutcome.Accepted, "event:" + events[0])
                : new GatewayResult(DeliveryOutcome.Unknown, ErrorCode: "usendit_no_event_yet");
        }
        catch (System.Xml.XmlException)
        {
            return new GatewayResult(DeliveryOutcome.Unknown, ErrorCode: "usendit_unreadable_response");
        }
    }

    /// <summary>Maps the SendMessage result (spec tables 12–15; WSDL names or numeric values).</summary>
    public static GatewayResult Interpret(IReadOnlyDictionary<string, string> result)
    {
        var schedule = Code(result, "ScheduleStatus");
        var item = Code(result, "ScheduleMessageStatus");
        int? credits =
            result.TryGetValue("CreditsSpent", out var spent)
            && decimal.TryParse(spent, NumberStyles.Number, CultureInfo.InvariantCulture, out var value)
            && value is >= 0 and <= int.MaxValue
                ? (int)Math.Ceiling(value)
                : null;
        result.TryGetValue("MsgGuid", out var guid);
        return schedule switch
        {
            "SCHEDULE_OK" or "0" when item is "SCHEDULED" or "0" => new GatewayResult(
                DeliveryOutcome.Accepted,
                string.IsNullOrWhiteSpace(guid) ? null : guid,
                null,
                credits
            ),
            "SCHEDULE_OK"
            or "0"
            or "SCHEDULE_OK_WARNING"
            or "1"
                when item
                    is "MSISDN_INVALID"
                        or "SENDER_EXCEEDS_MAX_LENGTH"
                        or "8"
                        or "SENDER_NOT_ALLOWED"
                        or "9" => new GatewayResult(
                DeliveryOutcome.Rejected,
                ErrorCode: "usendit_" + item.ToLowerInvariant()
            ),
            "USER_UNKNOWN" or "2" or "USER_NOT_ALLOWED" or "4" or "INSUFFICIENT_CREDITS" or "5" =>
                new GatewayResult(
                    DeliveryOutcome.Rejected,
                    ErrorCode: "usendit_" + schedule.ToLowerInvariant()
                ),
            // The provider answered that the schedule failed internally; whether a partial schedule exists is
            // not stated, so it is reconciled before anything else.
            "INTERNAL_CONFIGURATION_ERROR"
            or "9"
            or "PROCESS_SCHEDULE_LIST_ERROR"
            or "10"
            or "SCHEDULE_ERROR"
            or "11"
            or null => new GatewayResult(
                DeliveryOutcome.Unknown,
                ErrorCode: "usendit_" + (schedule ?? "unreadable_response").ToLowerInvariant()
            ),
            _ => new GatewayResult(DeliveryOutcome.Unknown, ErrorCode: "usendit_unknown_status"),
        };
    }

    /// <summary>The HttpPost binding wraps the query-string result in &lt;string&gt;; accept it bare as well.</summary>
    public static IReadOnlyDictionary<string, string> ParseQueryStringResult(string body)
    {
        var text = body.Trim();
        if (text.StartsWith('<'))
        {
            try
            {
                text = XDocument.Parse(text).Root?.Value ?? "";
            }
            catch (System.Xml.XmlException)
            {
                return new Dictionary<string, string>();
            }
        }

        return QueryHelpers
            .ParseQuery(text.StartsWith('?') ? text : "?" + text)
            .ToDictionary(x => x.Key, x => x.Value.ToString(), StringComparer.OrdinalIgnoreCase);
    }

    private static string? Code(IReadOnlyDictionary<string, string> result, string key)
    {
        return result.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value)
            ? value.Trim().ToUpperInvariant()
            : null;
    }

    /// <summary>Returns a final outcome when the call did not produce a readable body; otherwise the body.</summary>
    private async Task<(GatewayResult? Outcome, string? Body)> PostAsync(
        string operation,
        Dictionary<string, string> form,
        CancellationToken ct
    )
    {
        var configured = configuration["USendit:Endpoint"];
        var endpoint = (string.IsNullOrWhiteSpace(configured) ? SandboxEndpoint : configured).TrimEnd('/');
        try
        {
            var client = httpClientFactory.CreateClient(HttpClientName);
            using var response = await client.PostAsync(
                $"{endpoint}/{operation}",
                new FormUrlEncodedContent(form),
                ct
            );
            var body = await response.Content.ReadAsStringAsync(ct);
            if (response.IsSuccessStatusCode)
            {
                return (null, body);
            }

            logger.LogWarning("uSendit {Operation}: HTTP {Status}.", operation, (int)response.StatusCode);
            return (
                new GatewayResult(
                    HttpOutcome((int)response.StatusCode),
                    ErrorCode: $"usendit_http_{(int)response.StatusCode}"
                ),
                null
            );
        }
        catch (HttpRequestException ex) when (TransportFailure.NothingLeft(ex))
        {
            logger.LogWarning(
                "uSendit {Operation}: ligação não estabelecida ({Error}).",
                operation,
                ex.HttpRequestError
            );
            return (new GatewayResult(DeliveryOutcome.NotAttempted, ErrorCode: "usendit_unreachable"), null);
        }
        catch (ExternalHttpSafety.BlockedRequestException)
        {
            // The HTTP safety handler (ExternalCommunicationSafety) refuses before any byte leaves.
            logger.LogWarning("uSendit {Operation}: pedido bloqueado antes do envio.", operation);
            return (
                new GatewayResult(DeliveryOutcome.NotAttempted, ErrorCode: "external_http_blocked"),
                null
            );
        }
        catch (Exception ex)
            when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException
                && !ct.IsCancellationRequested
            )
        {
            // Timeout or broken connection after the request may have arrived: never retried automatically.
            logger.LogWarning(
                "uSendit {Operation}: resultado desconhecido ({Type}).",
                operation,
                ex.GetType().Name
            );
            return (new GatewayResult(DeliveryOutcome.Unknown, ErrorCode: "usendit_timeout"), null);
        }
    }

    /// <summary>An HTTP error without a readable body. Throttling (429) and refused credentials (401/403) are
    /// answered before processing: nothing was scheduled and a later attempt may succeed, so a mandatory reminder
    /// is not lost to them. Other 4xx are final. A request timeout (408) or 5xx may have been processed (spec
    /// section 7): reconciled, never repeated.</summary>
    internal static DeliveryOutcome HttpOutcome(int status)
    {
        return status switch
        {
            401 or 403 or 429 => DeliveryOutcome.NotAttempted,
            408 => DeliveryOutcome.Unknown,
            >= 400 and < 500 => DeliveryOutcome.Rejected,
            _ => DeliveryOutcome.Unknown,
        };
    }

    private (string Username, string Password)? Credentials()
    {
        var username = configuration["USendit:Username"];
        var password = configuration["USendit:Password"];
        if (string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(password))
        {
            logger.LogWarning("uSendit não configurado (USendit:Username / USendit:Password).");
            return null;
        }

        return (username.Trim(), password);
    }
}

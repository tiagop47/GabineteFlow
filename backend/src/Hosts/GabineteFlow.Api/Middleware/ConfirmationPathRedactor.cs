using System.Text.RegularExpressions;
using Serilog.Core;
using Serilog.Events;

namespace GabineteFlow.Api.Middleware;

internal sealed partial class ConfirmationPathRedactor : ILogEventEnricher
{
    [GeneratedRegex(
        @"\A(/(?:api/public/appointments/confirm|api/public/waitlist-offers|vaga|confirmar)/)[^/?#]+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
    )]
    private static partial Regex TokenPath();

    internal static string Redact(string path) => TokenPath().Replace(path, "${1}[REDACTED]");

    public void Enrich(LogEvent logEvent, ILogEventPropertyFactory propertyFactory)
    {
        RedactProperty("RequestPath");
        RedactProperty("Path");

        void RedactProperty(string name)
        {
            if (
                logEvent.Properties.TryGetValue(name, out var property)
                && property is ScalarValue { Value: string path }
            )
            {
                var redacted = Redact(path);
                if (redacted != path)
                {
                    logEvent.AddOrUpdateProperty(propertyFactory.CreateProperty(name, redacted));
                }
            }
        }
    }
}

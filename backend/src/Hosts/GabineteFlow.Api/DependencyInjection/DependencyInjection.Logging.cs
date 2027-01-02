using GabineteFlow.Api.Middleware;
using Serilog;
using Serilog.Events;
using Serilog.Formatting.Json;

namespace GabineteFlow.Api;

public static partial class DependencyInjection
{
    public static void ConfigureLogging(this WebApplicationBuilder builder)
    {
        builder.Host.UseSerilog(
            (_, logger) =>
                logger
                    .MinimumLevel.Information()
                    .MinimumLevel.Override("Microsoft.AspNetCore", LogEventLevel.Warning)
                    .MinimumLevel.Override("Microsoft.EntityFrameworkCore", LogEventLevel.Fatal)
                    .Enrich.FromLogContext()
                    .Enrich.With(new ConfirmationPathRedactor())
                    .WriteTo.Console(new JsonFormatter())
        );
    }
}

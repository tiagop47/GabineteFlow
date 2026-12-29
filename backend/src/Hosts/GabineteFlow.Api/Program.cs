using GabineteFlow.Api;
using GabineteFlow.Communications;

var builder = WebApplication.CreateBuilder(args);

// Offline diagnostics run before development migrations, database composition or hosted services.
if (args.Any(x => x is "--check-communications" or "--check-sms" or "--check-email"))
{
    var channel =
        args.Contains("--check-sms") ? "sms"
        : args.Contains("--check-email") ? "email"
        : null;
    Environment.ExitCode = CommunicationsModule.CheckDeliveryConfiguration(
        builder.Configuration,
        Console.Out,
        channel
    );
    return;
}

await DevelopmentStartup.ConfigureAsync(builder);
builder.AddApiDependencies();

var app = builder.Build();

if (await app.ExecuteCliCommandsAsync(args))
{
    return;
}

app.UseApiPipeline();
app.Run();

public partial class Program { }

using GabineteFlow.Admin.Api;
using GabineteFlow.Admin.Api.Security;

if (args.Contains("--hash-admin-password"))
{
    Environment.ExitCode = PlatformOwnerCredentials.WritePasswordHash();
    return;
}

var builder = WebApplication.CreateBuilder(args);
builder.AddAdminDependencies();

var app = builder.Build();

if (await app.ExecuteAdminStartupAsync(args))
    return;

app.UseAdminPipeline();
app.Run();

// Required for WebApplicationFactory in integration tests
public partial class AdminApiMarker { }

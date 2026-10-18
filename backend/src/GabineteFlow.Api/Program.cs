using GabineteFlow.Api;

var builder = WebApplication.CreateBuilder(args);

await DevelopmentStartup.ConfigureAsync(builder);
builder.AddApiDependencies();

var app = builder.Build();

if (await app.ExecuteCliCommandsAsync(args))
    return;

app.UseApiPipeline();
app.Run();

public partial class Program
{
}

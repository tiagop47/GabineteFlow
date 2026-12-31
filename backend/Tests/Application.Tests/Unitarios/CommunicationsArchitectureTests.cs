using System.Net.Http.Json;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using GabineteFlow.Communications;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace GabineteFlow.Application.Tests.Unitarios;

// The communications module (email, SMS, marketing) is one bounded context: it depends only on the shared domain,
// exposes a small public surface and nothing about sending lives anywhere else.
public sealed partial class CommunicationsArchitectureTests
{
    private static readonly Assembly Module = typeof(CommunicationsModule).Assembly;

    // Change deliberately: every public type is a contract other modules may bind to.
    private static readonly string[] PublicSurface =
    [
        nameof(IBirthdaySource),
        // Lets the API report whether a cancel/reschedule notified the client (UX-AGENDA-1).
        nameof(AppointmentNotificationOutcome),
        nameof(PlannedNoticeOutcome),
        nameof(CustomerBirthday),
        nameof(BirthdaySourceSnapshot),
        nameof(DeliveryChannelStatus),
        nameof(EmailAccount),
        nameof(ExternalHttpSafety),
        nameof(CommunicationFailureCount),
        nameof(CommunicationLogDto),
        nameof(CommunicationsHealthDto),
        nameof(CommunicationSettingsView),
        nameof(CommunicationsHost),
        nameof(CommunicationsModule),
        nameof(CommunicationsPreviewContextDto),
        nameof(CommunicationsSummaryDto),
        nameof(SmsBalanceView),
        nameof(ICommunicationSettingsService),
        nameof(ICommunicationPrivacyService),
        nameof(ICommunicationsDatabase),
        nameof(ICommunicationsLicensing),
        nameof(ICommunicationsService),
        nameof(IEmailAccountSource),
        nameof(IExternalHttpAllowance),
        nameof(IMessageTemplateService),
        nameof(IResendDeliveryReports),
        nameof(IResendWebhookSecrets),
        nameof(ResendWebhookSecret),
        // The API quarantines restored SMS at startup before workers run (backup restore).
        nameof(RestoredSmsQuarantine),
        // The Admin refuses swapping the uSendit account while SMS are unresolved.
        nameof(SmsAccountChangeGuard),
        nameof(IPatientPortalLinkDelivery),
        nameof(IWaitlistOfferEmailDelivery),
        nameof(WaitlistOfferEmailRequest),
        nameof(IRecipientPreferencesService),
        nameof(ISmsAccountSource),
        nameof(ISmsCreditAdministration),
        nameof(MessageTemplateView),
        nameof(PatientCommunicationPreferences),
        nameof(SaveCommunicationSettings),
        nameof(SaveMessageTemplate),
        nameof(SmsLedgerKind),
        nameof(SmsLedgerView),
        nameof(SmsOperatorDisposition),
        nameof(SmsWalletView),
        nameof(UpdatePatientCommunicationPreferences),
    ];

    [GeneratedRegex(
        "Usendit|Resend|Outbox|SmsCredit|SmsWallet|SmsLedger|MessageTemplate|CommunicationSettings|"
            + "CommunicationReservation|RecipientGuard|RecipientCooldown|DeliveryGate|CommunicationPreferences|"
            + "ExternalCommunicationSafety|ExternalHttpSafety|NotificationInterceptor",
        RegexOptions.IgnoreCase
    )]
    private static partial Regex CommunicationsConcepts();

    private static IEnumerable<Assembly> ApplicationAssemblies()
    {
        return Directory
            .GetFiles(AppContext.BaseDirectory, "GabineteFlow.*.dll")
            .Select(path => Assembly.Load(AssemblyName.GetAssemblyName(path)))
            .Where(assembly => assembly != Module);
    }

    [Fact]
    public void Module_depends_only_on_the_shared_domain()
    {
        var references = Module
            .GetReferencedAssemblies()
            .Select(x => x.Name!)
            .Where(name => name.StartsWith("GabineteFlow", StringComparison.Ordinal))
            .ToArray();
        Assert.Equal(["GabineteFlow.Domain"], references);
    }

    [Fact]
    public void Public_surface_is_only_the_declared_contracts()
    {
        var exported = Module.GetExportedTypes().Select(x => x.Name).Order().ToArray();
        Assert.Equal(PublicSurface.Order().ToArray(), exported);
        Assert.All(
            Module.GetExportedTypes(),
            type => Assert.Equal("GabineteFlow.Communications", type.Namespace)
        );
    }

    [Fact]
    public void Internals_are_visible_only_to_test_assemblies()
    {
        var friends = Module.GetCustomAttributes<InternalsVisibleToAttribute>().Select(x => x.AssemblyName);
        Assert.All(
            friends,
            friend =>
                Assert.True(
                    friend.EndsWith(".Tests", StringComparison.Ordinal)
                        || friend == "DynamicProxyGenAssembly2",
                    friend
                )
        );
    }

    [Fact]
    public void No_other_assembly_implements_sending_templates_outbox_or_credits()
    {
        var leaks = ApplicationAssemblies()
            .SelectMany(assembly => assembly.GetTypes())
            .Where(type => !type.IsDefined(typeof(CompilerGeneratedAttribute), false))
            // Migration history keeps its names (TransactionalOutbox, MessageTemplates...): it only describes tables.
            .Where(type =>
                !typeof(Migration).IsAssignableFrom(type) && !typeof(ModelSnapshot).IsAssignableFrom(type)
            )
            // Admin portal configures integration credentials; it does not implement sending, templates, outbox or credits.
            .Where(type =>
                !type.Assembly.GetName().Name!.StartsWith("GabineteFlow.Admin", StringComparison.Ordinal)
            )
            .Where(type =>
                type.Namespace == "GabineteFlow.Communications" || CommunicationsConcepts().IsMatch(type.Name)
            )
            .Select(type => $"{type.Assembly.GetName().Name}: {type.FullName}")
            .ToArray();
        Assert.Empty(leaks);
    }

    [Fact]
    public void Persistence_and_http_stay_behind_the_declared_ports()
    {
        Type[] gateways = [typeof(ResendEmailGateway), typeof(UsenditSmsGateway)];
        var clientUsers = new HashSet<Type>();
        foreach (var type in Module.GetTypes())
        {
            // Attribute lambdas and async state machines to their enclosing class.
            var owner = type;
            while (owner.DeclaringType is { } parent)
                owner = parent;

            foreach (var call in CalledMethods(type))
            {
                if (call.DeclaringType is not { } target)
                    continue;

                var location = $"{type.FullName} calls {target.FullName}.{call.Name}";
                if (
                    target == typeof(IHttpClientFactory)
                    && call.Name == nameof(IHttpClientFactory.CreateClient)
                )
                    clientUsers.Add(owner);
                if (
                    target == typeof(HttpClient)
                    || target == typeof(HttpMessageInvoker)
                    || target == typeof(HttpClientJsonExtensions)
                )
                {
                    // The module may configure its named clients (bounded timeout); only gateways send through them.
                    var clientConfiguration =
                        owner == typeof(CommunicationsModule)
                        && target == typeof(HttpClient)
                        && call.Name == "set_Timeout";
                    Assert.True(clientConfiguration || gateways.Contains(owner), location);
                }

                Assert.False(BypassesTransport(target, call), location);
                if (owner != typeof(CommunicationsModule))
                    Assert.False(RequiresCompositionRoot(target, call), location);
            }
        }

        Assert.Equal(gateways.OrderBy(t => t.Name), clientUsers.OrderBy(t => t.Name));
    }

    private static bool BypassesTransport(Type target, MethodBase call) =>
        target.FullName switch
        {
            "System.Net.Http.HttpClient"
            or "System.Net.Http.HttpClientHandler"
            or "System.Net.Http.HttpMessageInvoker"
            or "System.Net.WebClient"
            or "System.Net.HttpListener"
            or "System.Net.Mail.SmtpClient"
            or "System.Net.Sockets.TcpClient"
            or "System.Net.Sockets.UdpClient"
            or "System.Net.Sockets.Socket" => call.IsConstructor,
            "System.Net.WebRequest" => call.Name.StartsWith("Create", StringComparison.Ordinal),
            "System.Net.Http.HttpClientFactoryExtensions" => call.Name == "CreateClient",
            _ => false,
        };

    private static bool RequiresCompositionRoot(Type target, MethodBase call) =>
        target.FullName switch
        {
            "System.Net.Http.SocketsHttpHandler"
            or "Npgsql.NpgsqlDataSourceBuilder"
            or "Npgsql.NpgsqlSlimDataSourceBuilder"
            or "Npgsql.NpgsqlConnection"
            or "Npgsql.NpgsqlConnectionStringBuilder" => call.IsConstructor,
            "Npgsql.NpgsqlDataSource" => call.Name == "Create",
            _ when typeof(DbContext).IsAssignableFrom(target)
                    || typeof(DbContextOptionsBuilder).IsAssignableFrom(target) => call.IsConstructor,
            _ when target.Namespace
                    is "Microsoft.EntityFrameworkCore"
                        or "Microsoft.Extensions.DependencyInjection" => call.Name
                is "AddDbContext"
                    or "AddDbContextPool"
                    or "AddDbContextFactory"
                    or "AddPooledDbContextFactory"
                    or "UseNpgsql"
                    or "UseSqlServer"
                    or "UseSqlite",
            _ => false,
        };

    private static readonly Dictionary<short, OperandType> Operands = typeof(OpCodes)
        .GetFields(BindingFlags.Public | BindingFlags.Static)
        .Select(field => (OpCode)field.GetValue(null)!)
        .ToDictionary(code => code.Value, code => code.OperandType);

    private static IEnumerable<MethodBase> CalledMethods(Type type)
    {
        foreach (var method in type.GetTypeInfo().DeclaredMembers.OfType<MethodBase>())
        {
            if (method.GetMethodBody()?.GetILAsByteArray() is not { } body)
                continue;

            using var il = new BinaryReader(new MemoryStream(body));
            while (il.BaseStream.Position < body.Length)
            {
                short code = il.ReadByte();
                if (code == 0xfe)
                    code = (short)(0xfe00 | il.ReadByte());
                var operand = Operands[code];
                if (operand == OperandType.InlineMethod)
                {
                    yield return method.Module.ResolveMethod(
                        il.ReadInt32(),
                        type.GetGenericArguments(),
                        (method as MethodInfo)?.GetGenericArguments()
                    )!;
                    continue;
                }

                var skip = operand switch
                {
                    OperandType.InlineNone => 0,
                    OperandType.ShortInlineBrTarget
                    or OperandType.ShortInlineI
                    or OperandType.ShortInlineVar => 1,
                    OperandType.InlineVar => 2,
                    OperandType.InlineI8 or OperandType.InlineR => 8,
                    OperandType.InlineSwitch => 4 * il.ReadInt32(),
                    _ => 4,
                };
                il.BaseStream.Position += skip;
            }
        }
    }
}

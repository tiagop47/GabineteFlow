using System.Globalization;
using System.Reflection;
using System.Security.Claims;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using System.Threading.RateLimiting;
using GabineteFlow.Admin.Core.Abstractions;
using GabineteFlow.Admin.Core.Persistence;
using GabineteFlow.Admin.Core.Services;
using GabineteFlow.Api.Establishments;
using GabineteFlow.Api.Middleware;
using GabineteFlow.Api.PatientPortal;
using GabineteFlow.Api.Public;
using GabineteFlow.Api.Signing;
using GabineteFlow.Api.Team;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Security;
using GabineteFlow.Application.Services;
using GabineteFlow.Communications;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Hosting;
using GabineteFlow.Infrastructure;
using GabineteFlow.Infrastructure.Integrations;
using GabineteFlow.Infrastructure.Security;
using GabineteFlow.Infrastructure.Services;
using GabineteFlow.Invoicing;
using GabineteFlow.Scheduling.Abstractions;
using GabineteFlow.Scheduling.Services;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Options;
using Npgsql;
using Serilog;
using Serilog.Events;
using Serilog.Formatting.Json;

namespace GabineteFlow.Api;

public static class DependencyInjection
{
    public static WebApplicationBuilder AddApiDependencies(this WebApplicationBuilder builder)
    {
        builder.ConfigureForwardedHeaders();
        builder.ConfigureLogging();
        builder.Services.AddInfrastructureServices(builder.Configuration);
        builder.Services.AddScoped<ICallerContextAccessor, HttpCallerContextAccessor>();
        // Email, SMS and marketing: one module, same database (schema "communications"). Delivery stays off in
        // Communications:Delivery:Mode (Off by default) and only the provider of a ready channel is reachable over HTTP.
        builder.Services.AddCommunications(
            builder.Configuration,
            CommunicationsHost.Api,
            builder.Configuration.GetConnectionString("Clinic")!
        );
        builder.Services.AddInvoicing();
        builder.Services.AddScoped<IInvoicingLicensing, InvoicingLicensing>();
        builder.Services.AddScoped<ICommunicationsLicensing, CommunicationsLicensing>();
        builder.Services.AddScoped<IBirthdaySource, XdBirthdaySource>();
        builder.Services.AddIntegrationSecretProtection(builder.Configuration, builder.Environment);
        builder.AddInstallationDatabase();
        builder.Services.AddScoped<ISmsAccountSource, StoredSmsAccountSource>();
        builder.Services.AddSingleton<IEmailAccountSource, StoredEmailAccountSource>();
        builder.Services.AddSingleton<IResendWebhookSecrets, StoredEmailWebhookSecrets>();
        builder.Services.UseStoredSmsAccounts();
        builder.AddSecurityServices();
        builder.AddControllersAndSerialization();
        builder.AddApplicationServices();

        return builder;
    }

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

    /// <summary>
    ///     Planning a reminder reads the Admin account while the appointment transaction holds its own
    ///     connection. With one shared pool, as many saves as connections would all wait for a second one. Npgsql
    ///     pools by connection string, so another application name gives these short reads their own pool.
    /// </summary>
    public static string AdminReadPool(string connection)
    {
        return new NpgsqlConnectionStringBuilder(connection)
        {
            ApplicationName = "gabineteflow-admin-reads",
        }.ConnectionString;
    }

    public static void AddInstallationDatabase(this WebApplicationBuilder builder)
    {
        var adminDbConn =
            builder.Configuration.GetConnectionString("Admin")
            ?? builder.Configuration.GetConnectionString("Clinic")
            ?? builder.Configuration.GetConnectionString("DefaultConnection")
            ?? builder.Configuration["Postgres:ConnectionString"];

        if (!string.IsNullOrWhiteSpace(adminDbConn))
        {
            adminDbConn = AdminReadPool(adminDbConn);
            builder.Services.AddDbContext<AdminDbContext>(options => options.UseNpgsql(adminDbConn));
            builder.Services.AddScoped<IPlatformErrorService, PlatformErrorService>();
            builder.Services.AddScoped<IRequestErrorRecorder>(sp =>
                sp.GetRequiredService<IPlatformErrorService>()
            );
        }

        var accessConnection = builder.Configuration.GetConnectionString("Entitlements") ?? adminDbConn;
        if (string.IsNullOrWhiteSpace(accessConnection))
        {
            throw new InvalidOperationException("Configure ConnectionStrings__Clinic.");
        }

        builder.Services.AddScoped<IOrganizationModules>(sp => new DatabaseOrganizationModules(
            accessConnection,
            sp.GetRequiredService<TimeProvider>()
        ));
        builder.Services.AddScoped<DatabaseEstablishmentAccessService>(
            sp => new DatabaseEstablishmentAccessService(
                accessConnection,
                sp.GetRequiredService<TimeProvider>()
            )
        );
        builder.Services.AddScoped<IEstablishmentAccessService>(sp =>
            sp.GetRequiredService<DatabaseEstablishmentAccessService>()
        );
        builder.Services.AddScoped<IEstablishmentDirectory>(sp =>
            sp.GetRequiredService<DatabaseEstablishmentAccessService>()
        );
        builder.Services.AddScoped<IPublicStoreDirectory>(sp => new DatabasePublicStoreDirectory(
            accessConnection
        ));
        builder.Services.AddScoped<IXdIntegrationService, EstablishmentXdService>();
    }

    public static void AddSecurityServices(this WebApplicationBuilder builder)
    {
        builder
            .Services.AddIdentity<AppUser, IdentityRole>(o =>
            {
                // Built-in checks off: PasswordPolicyValidator applies PasswordPolicy (also used by the Admin panel).
                o.Password.RequiredLength = PasswordPolicy.MinimumLength;
                o.Password.RequireLowercase = false;
                o.Password.RequireNonAlphanumeric = false;
                o.Password.RequireUppercase = false;
                o.Password.RequireDigit = false;
                o.Lockout.MaxFailedAccessAttempts = 5;
                o.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
            })
            .AddEntityFrameworkStores<ApplicationDbContext>()
            .AddPasswordValidator<PasswordPolicyValidator>()
            .AddDefaultTokenProviders()
            .AddClaimsPrincipalFactory<ClinicClaimsFactory>();

        builder.Services.AddScoped<IPatientPortalIdentity, PatientPortalIdentity>();
        builder
            .Services.AddAuthentication()
            .AddCookie(PatientPortalSession.Scheme, PatientPortalSession.Configure)
            .AddCookie(SigningSession.Scheme, SigningSession.Configure);

        builder.Services.Configure<DataProtectionTokenProviderOptions>(o =>
            o.TokenLifespan = TimeSpan.FromMinutes(30)
        );

        builder.Services.ConfigureApplicationCookie(o =>
        {
            o.Cookie.Name = "__Host-GabineteFlow";
            o.Cookie.HttpOnly = true;
            o.Cookie.SecurePolicy = CookieSecurePolicy.Always;
            o.Cookie.SameSite = SameSiteMode.Strict;
            o.ExpireTimeSpan = TimeSpan.FromHours(8);
            o.SlidingExpiration = false;
            o.Events.OnRedirectToLogin = ctx =>
            {
                ctx.Response.StatusCode = 401;
                return Task.CompletedTask;
            };
            o.Events.OnRedirectToAccessDenied = ctx =>
            {
                ctx.Response.StatusCode = 403;
                return Task.CompletedTask;
            };
        });

        builder.Services.Configure<SecurityStampValidatorOptions>(o => o.ValidationInterval = TimeSpan.Zero);

        var dataProtection = builder
            .Services.AddDataProtection()
            .SetApplicationName("GabineteFlow")
            .PersistKeysToFileSystem(
                new DirectoryInfo(
                    builder.Configuration["DataProtection:Path"]
                        ?? Path.Combine(builder.Environment.ContentRootPath, "keys")
                )
            );

        if (builder.Configuration["DataProtection:CertificatePath"] is { Length: > 0 } certificatePath)
        {
            dataProtection.ProtectKeysWithCertificate(
                X509CertificateLoader.LoadPkcs12FromFile(
                    certificatePath,
                    builder.Configuration["DataProtection:CertificatePassword"],
                    X509KeyStorageFlags.EphemeralKeySet
                )
            );
        }

        builder
            .Services.AddAuthorizationBuilder()
            .AddPolicy(
                "Clinic",
                p =>
                    p.RequireAuthenticatedUser()
                        .RequireAssertion(c =>
                            c.Resource is HttpContext h
                            && h.Features.Get<EstablishmentExecutionContext>() is not null
                        )
                        .RequireRole("Admin", "Reception", "Practitioner")
            )
            .AddPolicy(
                "Admin",
                p =>
                    p.RequireAuthenticatedUser()
                        .RequireAssertion(c =>
                            c.Resource is HttpContext h
                            && h.Features.Get<EstablishmentExecutionContext>() is not null
                        )
                        .RequireRole("Admin")
            );

        builder.Services.AddAntiforgery(o =>
        {
            o.HeaderName = "X-CSRF-TOKEN";
            o.Cookie.Name = "__Host-GabineteFlow-CSRF";
            o.Cookie.SecurePolicy = CookieSecurePolicy.Always;
            o.Cookie.SameSite = SameSiteMode.Strict;
        });

        builder.Services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = 429;
            o.OnRejected = (context, _) =>
            {
                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                {
                    context.HttpContext.Response.Headers.RetryAfter = (
                        (int)Math.Ceiling(retryAfter.TotalSeconds)
                    ).ToString(CultureInfo.InvariantCulture);
                }

                return ValueTask.CompletedTask;
            };

            static string UserOrAddress(HttpContext ctx)
            {
                return ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)
                    ?? HostingDefaults.ClientAddress(ctx);
            }

            o.AddFixedWindowPolicy("smart-scheduling", 60, TimeSpan.FromMinutes(1), UserOrAddress);
            // Series preview runs a conflict query per slot (up to 24) on every call.
            o.AddFixedWindowPolicy("appointment-series-preview", 30, TimeSpan.FromMinutes(1), UserOrAddress);
            o.AddFixedWindowPolicy("communications", 30, TimeSpan.FromMinutes(1), UserOrAddress);
            // Public booking page: browsing slots, and the much rarer request submission.
            o.AddFixedWindowPolicy("public-booking", 60, TimeSpan.FromMinutes(1));
            o.AddFixedWindowPolicy("public-appointment-confirmation", 30, TimeSpan.FromMinutes(1));
            o.AddFixedWindowPolicy("public-waitlist-offer", 30, TimeSpan.FromMinutes(1));
            o.AddFixedWindowPolicy("public-booking-request", 5, TimeSpan.FromMinutes(10), UserOrAddress);
            o.AddFixedWindowPolicy("login", 10, TimeSpan.FromMinutes(1));
            o.AddFixedWindowPolicy("patient-portal-link", 5, TimeSpan.FromMinutes(1));
            o.AddFixedWindowPolicy("patient-portal-redeem", 10, TimeSpan.FromMinutes(1));
            o.AddFixedWindowPolicy("patient-portal-pre-intake", 30, TimeSpan.FromMinutes(1), UserOrAddress);
            // Tablet signing: opening by secret per address; the session and the PIN exit per signing request.
            o.AddFixedWindowPolicy("signing-open", 10, TimeSpan.FromMinutes(1));
            o.AddFixedWindowPolicy("signing-session", 60, TimeSpan.FromMinutes(1), UserOrAddress);
            o.AddFixedWindowPolicy("signing-unlock", 10, TimeSpan.FromMinutes(1), UserOrAddress);
        });
    }

    public static void AddControllersAndSerialization(this WebApplicationBuilder builder)
    {
        builder.Services.ConfigureHttpJsonOptions(o => ConfigureJson(o.SerializerOptions));
        builder.Services.AddOpenApi();
        builder
            .Services.AddControllers(options => options.Filters.Add<EmployeeAccessFilter>())
            .AddJsonOptions(o => ConfigureJson(o.JsonSerializerOptions))
            .AddHttpProblems();
    }

    private static void ConfigureJson(JsonSerializerOptions options)
    {
        options.UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow;
        options.Converters.Add(new JsonStringEnumConverter(allowIntegerValues: false));
        options.NumberHandling = JsonNumberHandling.AllowReadingFromString;
        options.TypeInfoResolver = (
            options.TypeInfoResolver ?? new DefaultJsonTypeInfoResolver()
        ).WithAddedModifier(type =>
        {
            if (type.Type == typeof(AppointmentResponse))
            {
                type.PolymorphismOptions = new JsonPolymorphismOptions
                {
                    DerivedTypes =
                    {
                        new JsonDerivedType(typeof(AppointmentView)),
                        new JsonDerivedType(typeof(PersonalAppointmentView)),
                    },
                };
            }
            else if (type.Type == typeof(AppointmentDetailsResponse))
            {
                type.PolymorphismOptions = new JsonPolymorphismOptions
                {
                    DerivedTypes =
                    {
                        new JsonDerivedType(typeof(AppointmentDetails)),
                        new JsonDerivedType(typeof(PersonalAppointmentDetails)),
                    },
                };
            }
        });
    }

    public static void AddApplicationServices(this WebApplicationBuilder builder)
    {
        builder.Services.AddScoped(sp => new CashRegisterApplicationService(
            sp.GetRequiredService<ICashRegisterRepository>(),
            sp.GetRequiredService<IWorkspaceCatalogRepository>(),
            sp.GetRequiredService<IReportsRepository>(),
            sp.GetRequiredService<IXdIntegrationService>(),
            sp.GetRequiredService<TimeProvider>()
        ));
        builder.Services.AddScoped(sp => new ClinicalRecordsApplicationService(
            sp.GetRequiredService<IClinicalRecordsRepository>(),
            sp.GetRequiredService<IAppointmentRepository>(),
            sp.GetRequiredService<IPatientRepository>(),
            sp.GetRequiredService<TimeProvider>()
        ));
        builder.Services.AddSingleton<IXdSyncPlanKeyProvider>(sp => new PersistedXdSyncPlanKeyProvider(
            sp.GetRequiredService<IDataProtectionProvider>(),
            sp.GetRequiredService<IConfiguration>(),
            Path.Combine(builder.Environment.ContentRootPath, "keys")
        ));
        builder.Services.AddScoped<IAppointmentApplication, AppointmentApplication>();
        builder.Services.AddSingleton(sp =>
            AppointmentConfirmationConfiguration.Load(
                sp.GetRequiredService<IConfiguration>(),
                sp.GetRequiredService<IDataProtectionProvider>(),
                Path.Combine(builder.Environment.ContentRootPath, "keys")
            )
        );
        builder.Services.AddScoped<
            IPublicAppointmentConfirmationService,
            PublicAppointmentConfirmationService
        >();
        builder.Services.AddScoped<XdCustomerSyncApplicationService>();
        builder.Services.AddScoped<ClinicCatalogApplicationService>();
        builder.Services.AddScoped<ClinicApplication>(sp => new ClinicApplication(
            sp.GetRequiredService<IWorkspaceCatalogRepository>(),
            sp.GetRequiredService<IPatientRepository>(),
            sp.GetRequiredService<IAppointmentRepository>(),
            sp.GetRequiredService<ICashRegisterRepository>(),
            sp.GetRequiredService<IXdCustomerLinkRepository>(),
            sp.GetRequiredService<IXdIntegrationService>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetService<IOrganizationModules>(),
            sp.GetRequiredService<IAppointmentApplication>(),
            sp.GetRequiredService<CashRegisterApplicationService>(),
            sp.GetRequiredService<ClinicalRecordsApplicationService>(),
            sp.GetRequiredService<XdCustomerSyncApplicationService>(),
            sp.GetRequiredService<ClinicCatalogApplicationService>()
        ));
        builder.Services.AddScoped<IClinicApplicationService>(sp =>
            sp.GetRequiredService<ClinicApplication>()
        );
        builder.Services.AddScoped<IWorkspaceCatalogApplicationService>(sp =>
            sp.GetRequiredService<ClinicApplication>()
        );
        builder.Services.AddScoped<IPatientApplicationService>(sp =>
            sp.GetRequiredService<ClinicApplication>()
        );
        builder.Services.AddScoped<IXdCustomerApplicationService>(sp =>
            sp.GetRequiredService<ClinicApplication>()
        );
        builder.Services.AddScoped<IAppointmentApplicationService>(sp =>
            sp.GetRequiredService<ClinicApplication>()
        );
        builder.Services.AddScoped<ICashRegisterApplicationService>(sp =>
            sp.GetRequiredService<ClinicApplication>()
        );
        builder.Services.AddScoped<IClinicalRecordsApplicationService>(sp =>
            sp.GetRequiredService<ClinicApplication>()
        );
        builder.Services.AddScoped<IReportsApplicationService>(sp =>
            sp.GetRequiredService<ClinicApplication>()
        );
        builder.Services.AddScoped<EquipmentService>();
        builder.Services.AddScoped<EquipmentUtilizationService>();
        builder.Services.AddScoped<EquipmentBoardService>();
        builder.Services.AddScoped<OnlineBookingConfigurationService>();
        builder.Services.AddScoped<OnlineBookingRequestsService>();
        builder.Services.AddScoped<OnlineBookingPublicCatalogService>();
        builder.Services.AddScoped<OnlineBookingPortalRequestsService>();
        builder.Services.AddScoped<OnlineBookingService>();
        builder.Services.AddScoped<OnlineBookingPhotoService>();
        builder.Services.AddScoped<OnlineBookingCoverPhotoService>();
        builder.Services.AddScoped<PublicNewsService>();
        builder.Services.AddScoped<PublicBookingApplicationService>();
        builder.Services.AddScoped<PatientPortalPacksService>();
        builder.Services.AddScoped<PatientPortalEquipmentService>();
        builder.Services.AddScoped<PatientPortalMagicLinkService>();
        builder.Services.AddScoped<PublicPageMetadata>();
        builder.Services.AddSingleton<IPublicPageTemplate, WwwrootPublicPageTemplate>();
        builder.Services.AddMemoryCache(o =>
        {
            o.SizeLimit = 512;
            o.CompactionPercentage = 0.25;
        });
        builder.Services.AddSingleton<OnlineRequestExpiryService>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<OnlineRequestExpiryService>());
        builder.Services.AddSingleton<XdCustomerImportService>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<XdCustomerImportService>());
        builder.Services.AddScoped(sp => new PatientPrivacyService(
            sp.GetRequiredService<IPatientApplicationService>(),
            sp.GetRequiredService<IClinicalRecordsApplicationService>(),
            sp.GetRequiredService<IPatientPrivacyRepository>(),
            sp.GetRequiredService<IPatientContactPreferencesPort>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<AgendaAccessContext>(),
            sp.GetRequiredService<ISalesRepository>(),
            sp.GetRequiredService<ISessionPacksRepository>(),
            sp.GetService<ISigningRequestService>()
        ));
        builder.Services.AddScoped<SalesService>();
        builder.Services.AddScoped<SessionPacksApplicationService>();
        builder.Services.AddScoped<GiftVoucherService>();
        builder.Services.AddScoped<CashOpeningService>();
        builder.Services.AddScoped(sp => new TodayService(
            sp.GetRequiredService<IWorkspaceCatalogApplicationService>(),
            sp.GetRequiredService<IAppointmentApplicationService>(),
            sp.GetRequiredService<IXdCustomerApplicationService>(),
            sp.GetRequiredService<OnlineBookingService>(),
            sp.GetRequiredService<CashOpeningService>(),
            sp.GetRequiredService<ICommunicationHealthReader>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetService<ITodayQueries>()
        ));
        builder.Services.AddScoped<XdArticleImportService>();
        // Only the running API cleans technical rows; Infrastructure itself registers no background work.
        builder.Services.AddSingleton<DataRetentionService>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<DataRetentionService>());
        builder.Services.AddScoped<ISmartSchedulingService, SmartSchedulingService>();
        builder.Services.AddScoped<IPublicWaitlistOfferService, PublicWaitlistOfferService>();
        builder.Services.AddScoped<IWaitlistOfferNotificationSender, WaitlistOfferNotificationSender>();
        builder.Services.AddScoped<IAvailabilityApplicationService, AvailabilityApplicationService>();
        builder.Services.AddScoped<ISlotApplicationService, SlotApplicationService>();
        builder.Services.AddScoped(sp =>
        {
            var http = sp.GetRequiredService<IHttpContextAccessor>().HttpContext;
            var principal = http?.User;
            var tenant = http?.Features.Get<EstablishmentExecutionContext>();
            return new ClinicContext(
                tenant?.EstablishmentId ?? Guid.Empty,
                principal?.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty
            );
        });
        builder.Services.AddHttpContextAccessor();
    }

    public static async Task<bool> ExecuteCliCommandsAsync(this WebApplication app, string[] args)
    {
        if (args.Contains("--seed-demo"))
        {
            throw new InvalidOperationException(
                "O comando --seed-demo foi removido. Não foram criados dados nem contas."
            );
        }

        if (args.Contains("--bootstrap") || args.Contains("--initialize"))
        {
            throw new InvalidOperationException("Configure a empresa e o lider no painel Admin.");
        }

        if (args.Contains("--quarantine-restored-sms"))
        {
            await QuarantineRestoredSmsAsync(app);
            return true;
        }

        if (args.Contains("--check-migrations"))
        {
            await using var scope = app.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var known = db.Database.GetMigrations().ToHashSet(StringComparer.Ordinal);
            // The admin host shares __EFMigrationsHistory when both contexts use the same database.
            var adminMigrations = typeof(AdminDbContext)
                .Assembly.GetTypes()
                .Select(type => type.GetCustomAttribute<MigrationAttribute>()?.Id)
                .OfType<string>()
                .ToArray();
            known.UnionWith(adminMigrations);
            var applied = (await db.Database.GetAppliedMigrationsAsync()).ToArray();
            if (applied.Any(migration => !known.Contains(migration)))
            {
                Console.WriteLine(
                    "Database contains migrations unknown to this application version. Update refused."
                );
                Environment.ExitCode = 3;
                return true;
            }

            var pending = (await db.Database.GetPendingMigrationsAsync()).ToList();
            pending.AddRange(adminMigrations.Except(applied));
            Console.WriteLine(
                pending.Count == 0 ? "Database schema is current." : $"Pending migrations: {pending.Count}."
            );
            Environment.ExitCode = pending.Count == 0 ? 0 : 2;
            return true;
        }

        if (args.Contains("--migrate"))
        {
            await using var scope = app.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Database.MigrateAsync();
            return true;
        }

        return false;
    }

    private static async Task QuarantineRestoredSmsAsync(WebApplication app)
    {
        if (
            !string.Equals(
                app.Configuration["GF_DELIVERY_OVERRIDE"],
                "Off",
                StringComparison.OrdinalIgnoreCase
            )
        )
        {
            throw new InvalidOperationException(
                "Suspenda os envios antes de pôr os SMS restaurados em quarentena."
            );
        }

        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var companies = await db.Set<ClinicOrganization>()
            .Select(x => x.OrganizationId)
            .Distinct()
            .Take(2)
            .ToListAsync();
        if (companies.Count > 1)
        {
            throw new InvalidOperationException(
                "A instalação contém mais de uma empresa. Quarentena recusada."
            );
        }

        var quarantined =
            companies.Count == 0
                ? 0
                : await RestoredSmsQuarantine.ApplyAsync(db, companies[0], CancellationToken.None);
        Console.WriteLine($"SMS restaurados em quarentena: {quarantined}");
    }

    public static WebApplication UseApiPipeline(this WebApplication app)
    {
        app.UseRequestCorrelation();
        app.UseInternalReadiness();
        app.UseForwardedHeaders();
        app.UseMiddleware<ExceptionMiddleware>();
        app.UseWhen(
            ctx => ctx.Request.Path.StartsWithSegments("/api"),
            branch =>
                branch.UseStatusCodePages(status =>
                    HttpProblems.WriteAsync(status.HttpContext, status.HttpContext.Response.StatusCode)
                )
        );
        app.UseMiddleware<RequestBodyLimitMiddleware>();
        if (!app.Environment.IsDevelopment())
        {
            app.UseHsts();
        }

        app.UseHttpsRedirection();
        app.UseSecurityHeaders();
        // Keep the SPA shell out of static file resolution, including alternate path spellings.
        var staticFiles = app.Services.GetRequiredService<IOptions<StaticFileOptions>>().Value;
        var webFiles = staticFiles.FileProvider ?? app.Environment.WebRootFileProvider;
        staticFiles.FileProvider = new SpaStaticFileProvider(webFiles);
        app.UseStaticFiles(staticFiles);
        app.UseRouting();
        app.UseAuthentication();
        app.UseMiddleware<SigningModeLockMiddleware>();
        app.UseMiddleware<EstablishmentResolutionMiddleware>();
        app.UseMiddleware<PasswordChangeRequiredMiddleware>();
        app.UseAuthorization();
        app.UseRateLimiter();

        app.Use(
            async (ctx, next) =>
            {
                if (
                    ctx.Request.Path.StartsWithSegments("/api")
                    && !HttpMethods.IsGet(ctx.Request.Method)
                    && !HttpMethods.IsHead(ctx.Request.Method)
                    && !HttpMethods.IsOptions(ctx.Request.Method)
                )
                {
                    await ctx.RequestServices.GetRequiredService<IAntiforgery>().ValidateRequestAsync(ctx);
                }

                await next();
            }
        );

        app.MapGet(
                "/health/live",
                () =>
                    Results.Ok(
                        new
                        {
                            status = "alive",
                            revision = app.Configuration["Deployment:Revision"] ?? "development",
                        }
                    )
            )
            .AllowAnonymous();

        app.MapGet(
                "/health/ready",
                async (IDatabaseReadiness database, CancellationToken ct) =>
                    await database.CanConnectAsync(ct)
                        ? Results.Ok(new { status = "ready" })
                        : Results.StatusCode(503)
            )
            .RequireAuthorization("Admin");

        if (app.Environment.IsDevelopment())
        {
            app.MapOpenApi().RequireAuthorization("Admin");
        }

        app.MapControllers();
        MvcValidationWarmup.Run(app.Services);
        app.Map("/api/{**path}", (string? path) => Results.NotFound()).RequireAuthorization("Clinic");
        // Crawlers do not execute Angular: the two public routes need server-rendered tags and a real 404.
        string[] publicPageMethods = [HttpMethods.Get, HttpMethods.Head];
        app.MapMethods(
            "/g/{slug}",
            publicPageMethods,
            async (HttpContext ctx, string slug, PublicPageMetadata pages, CancellationToken ct) =>
                await pages.RenderAsync(ctx, slug, false, ct)
        );
        app.MapMethods(
            "/marcar/{slug}",
            publicPageMethods,
            async (HttpContext ctx, string slug, PublicPageMetadata pages, CancellationToken ct) =>
                await pages.RenderAsync(ctx, slug, true, ct)
        );
        app.MapMethods(
            "/marcar/{slug}/conta",
            publicPageMethods,
            (HttpContext ctx, string slug, PublicPageMetadata pages) => pages.RenderAccountShell(ctx)
        );
        app.MapMethods(
            "/lojas",
            publicPageMethods,
            (HttpContext ctx, PublicPageMetadata pages) => pages.RenderStoresShell(ctx)
        );
        // The root redirects client-side to the store chooser for anonymous visitors.
        app.MapMethods(
            "/",
            publicPageMethods,
            (HttpContext ctx, PublicPageMetadata pages) => pages.RenderRootShell(ctx)
        );
        // Public child routes and isolated tablet signing share the frontend public-route boundary.
        foreach (
            var pattern in new[]
            {
                "/assinar/{**path}",
                "/g/{slug}/{**path}",
                "/marcar/{slug}/{**path}",
                "/confirmar/{**path}",
                "/vaga/{**path}",
            }
        )
        {
            app.MapMethods(
                pattern,
                publicPageMethods,
                (HttpContext ctx, PublicPageMetadata pages) => pages.RenderPublicShell(ctx)
            );
        }

        async Task<IResult> StaffShell(HttpContext http)
        {
            var index = webFiles.GetFileInfo("index.html");
            if (!index.Exists)
            {
                return Results.NotFound();
            }

            using var reader = new StreamReader(index.CreateReadStream());
            var html = await reader.ReadToEndAsync(http.RequestAborted);
            return PublicPageMetadata.HtmlResponse(http, html, StatusCodes.Status200OK);
        }

        Func<HttpContext, Task<IResult>> staffShell = StaffShell;
        app.MapMethods("/index.html", publicPageMethods, staffShell);
        app.MapFallback(staffShell).WithMetadata(new HttpMethodMetadata(publicPageMethods));

        return app;
    }
}

/// <summary>The module sends only for organizations that bought "Communications".</summary>
internal sealed class CommunicationsLicensing(IOrganizationModules modules) : ICommunicationsLicensing
{
    public Task<bool> IsLicensedAsync(Guid organizationId, CancellationToken ct)
    {
        return modules.HasModuleAsync(organizationId, "Communications", ct);
    }

    public Task<bool> IsChannelLicensedAsync(Guid organizationId, string channel, CancellationToken ct)
    {
        return channel switch
        {
            "sms" or "email" => IsLicensedAsync(organizationId, ct),
            _ => Task.FromResult(false),
        };
    }
}

internal sealed class InvoicingLicensing(IOrganizationModules modules) : IInvoicingLicensing
{
    public Task<bool> HasModuleAsync(Guid organizationId, string moduleCode, CancellationToken ct)
    {
        return modules.HasModuleAsync(organizationId, moduleCode, ct);
    }
}

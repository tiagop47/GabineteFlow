using GabineteFlow.Api.Establishments;
using GabineteFlow.Api.Middleware;
using GabineteFlow.Api.Public;
using GabineteFlow.Api.Signing;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Hosting;
using GabineteFlow.Infrastructure;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace GabineteFlow.Api;

public static partial class DependencyInjection
{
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

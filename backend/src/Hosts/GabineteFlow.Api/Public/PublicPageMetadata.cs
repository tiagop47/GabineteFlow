using System.Net;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using GabineteFlow.Api.Middleware;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Services;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Hosting;
using Microsoft.Extensions.Caching.Memory;

namespace GabineteFlow.Api.Public;

/// <summary>
///     The index.html used by the SPA, read from wwwroot when published. Tests and unpublished
///     builds get a minimal skeleton so the same injection path is always exercised.
/// </summary>
public interface IPublicPageTemplate
{
    string Read();
}

public sealed class WwwrootPublicPageTemplate(IWebHostEnvironment environment) : IPublicPageTemplate
{
    private const string Skeleton = """
        <!doctype html>
        <html lang="pt-PT">
          <head><meta charset="utf-8" /><base href="/" /></head>
          <body><gf-root ngCspNonce="__GF_SPA_STYLE_NONCE__"></gf-root></body>
        </html>
        """;

    public string Read()
    {
        var root = environment.WebRootPath;
        if (!string.IsNullOrEmpty(root))
        {
            var path = Path.Combine(root, "index.html");
            if (File.Exists(path))
            {
                return File.ReadAllText(path);
            }
        }

        return Skeleton;
    }
}

/// <summary>
///     Renders link-preview tags into the HTML served for the two anonymous Angular routes.
///     Crawlers do not run JavaScript, so the tags must exist in the server response. Each route reads
///     its own public DTO and follows the same access rules as its public API.
/// </summary>
public sealed partial class PublicPageMetadata(
    PublicBookingApplicationService booking,
    IPublicPageTemplate template,
    IMemoryCache cache,
    IPersistenceFailureClassifier failures,
    ILogger<PublicPageMetadata> logger
)
{
    private const int CacheSeconds = 30;
    private const int RegexTimeoutMs = 250;
    private static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(CacheSeconds);

    [GeneratedRegex(
        "<title\\b[^>]*>.*?</title>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant,
        RegexTimeoutMs
    )]
    private static partial Regex TitleTagRegex();

    private const string StaffLinkRel = "(?:manifest|apple-touch-icon|apple-touch-startup-image)";
    private const string StaffMetaName =
        "(?:apple-mobile-web-app-title|apple-mobile-web-app-capable|mobile-web-app-capable|apple-mobile-web-app-status-bar-style|application-name|theme-color|color-scheme)";

    [GeneratedRegex(
        $$"""<(?:link\b[^>]*?\srel\s*=\s*(?:"{{StaffLinkRel}}"|'{{StaffLinkRel}}'|{{StaffLinkRel}})|meta\b[^>]*?\sname\s*=\s*(?:"{{StaffMetaName}}"|'{{StaffMetaName}}'|{{StaffMetaName}}))(?=[\s/>])[^>]*>""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        RegexTimeoutMs
    )]
    private static partial Regex StaffInstallTagRegex();

    [GeneratedRegex(
        """<meta\b[^>]*?\sname\s*=\s*(?:"viewport"|'viewport'|viewport)(?=[\s/>])[^>]*>""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        RegexTimeoutMs
    )]
    private static partial Regex ViewportTagRegex();

    [GeneratedRegex(@"\s+", RegexOptions.None, RegexTimeoutMs)]
    private static partial Regex WhitespaceRegex();

    private static readonly JsonSerializerOptions JsonLdOptions = new()
    {
        Encoder = JavaScriptEncoder.Default,
    };

    public IResult RenderPublicShell(HttpContext http)
    {
        return HtmlResponse(
            http,
            Inject(template.Read(), "<title>GabineteFlow</title>"),
            StatusCodes.Status200OK
        );
    }

    internal static string NotFoundPage(string? knownSlug = null)
    {
        var actionHref = "/";
        var actionLabel = "Voltar ao início";
        if (!string.IsNullOrWhiteSpace(knownSlug))
        {
            actionHref = "/g/" + Uri.EscapeDataString(knownSlug);
            actionLabel = "Ver página inicial";
        }

        return StatusPage(
            "Página não encontrada",
            "O endereço que indicou não existe ou já não está disponível.",
            actionHref,
            actionLabel
        );
    }

    /// <summary>
    ///     Static fallback for the public page routes: a failed read must still answer HTML,
    ///     never problem+json, and carries no clinic data. Never cached, so the next request retries.
    /// </summary>
    internal static string UnavailablePage()
    {
        return StatusPage(
            "Serviço temporariamente indisponível",
            "Não foi possível carregar a página. Tente novamente dentro de momentos.",
            "",
            "Tentar novamente"
        );
    }

    private static string StatusPage(string title, string message, string actionHref, string actionLabel)
    {
        return $$"""
            <!doctype html>
            <html lang="pt-PT">
              <head>
                <meta charset="utf-8" />
                <meta name="viewport" content="width=device-width, initial-scale=1" />
                <meta name="robots" content="noindex" />
                <title>{{title}} · GabineteFlow</title>
                <style nonce="__GF_STATUS_STYLE_NONCE__">
                  :root {
                    color-scheme: light;
                    --canvas: #f6f7f1;
                    --surface: #fffefa;
                    --ink: #243b32;
                    --muted: #5b685d;
                    --line: #e3e7dc;
                    --brand: #285548;
                    --brand-hover: #1e4339;
                    --brand-soft: #dfeae4;
                  }
                  * { box-sizing: border-box; }
                  body {
                    margin: 0;
                    min-height: 100vh;
                    font-family: "Inter Variable", "Segoe UI", system-ui, sans-serif;
                    font-size: 16px;
                    line-height: 1.5;
                    color: var(--ink);
                    background: var(--canvas);
                    display: grid;
                    place-items: center;
                    padding: 24px 16px;
                  }
                  .card {
                    width: 100%;
                    max-width: 32rem;
                    background: var(--surface);
                    border: 1px solid var(--line);
                    border-radius: 28px;
                    padding: 32px 24px;
                    text-align: center;
                    box-shadow: 0 1px 2px rgb(36 59 50 / 0.06);
                  }
                  .illustration {
                    width: 96px;
                    height: 96px;
                    margin: 0 auto 16px;
                    display: block;
                  }
                  h1 {
                    margin: 0;
                    font-size: 1.5rem;
                    line-height: 1.25;
                    font-weight: 600;
                    letter-spacing: -0.01em;
                  }
                  p {
                    margin: 12px 0 0;
                    color: var(--muted);
                  }
                  .actions { margin-top: 24px; }
                  .action {
                    display: inline-flex;
                    align-items: center;
                    justify-content: center;
                    min-height: 44px;
                    min-width: 44px;
                    padding: 10px 20px;
                    border-radius: 999px;
                    background: var(--brand);
                    color: #fffefa;
                    font: inherit;
                    font-weight: 500;
                    text-decoration: none;
                  }
                  .action:hover { background: var(--brand-hover); }
                  .action:focus-visible {
                    outline: 2px solid var(--brand);
                    outline-offset: 2px;
                  }
                  @media (min-width: 640px) {
                    .card { padding: 40px 32px; }
                    h1 { font-size: 1.875rem; }
                  }
                </style>
              </head>
              <body>
                <main class="card">
                  <svg class="illustration" viewBox="0 0 96 96" fill="none" aria-hidden="true" focusable="false">
                    <circle cx="48" cy="48" r="40" fill="var(--brand-soft)" />
                    <path d="M48 28c-8.837 0-16 7.163-16 16 0 6.07 3.383 11.35 8.364 14.053l.636.333V64a3 3 0 0 0 3 3h8a3 3 0 0 0 3-3v-5.614l.636-.333C60.617 55.35 64 50.07 64 44c0-8.837-7.163-16-16-16Z" fill="var(--surface)" stroke="var(--brand)" stroke-width="3" stroke-linejoin="round"/>
                    <path d="M42 72h12" stroke="var(--brand)" stroke-width="3" stroke-linecap="round"/>
                    <path d="M44 44a4 4 0 1 1 8 0c0 1.8-1.2 2.8-2.4 3.7-.9.67-1.6 1.3-1.6 2.55V52" stroke="var(--brand)" stroke-width="3" stroke-linecap="round" stroke-linejoin="round"/>
                    <circle cx="48" cy="57.5" r="1.75" fill="var(--brand)" />
                  </svg>
                  <h1>{{title}}</h1>
                  <p>{{message}}</p>
                  <div class="actions">
                    <a class="action" href="{{actionHref}}">{{actionLabel}}</a>
                  </div>
                </main>
              </body>
            </html>
            """;
    }

    public async Task<IResult> RenderAsync(
        HttpContext http,
        string slug,
        bool bookingPage,
        CancellationToken ct
    )
    {
        var origin = $"{http.Request.Scheme}://{http.Request.Host}";
        var key = (Route: bookingPage ? "public-meta:m" : "public-meta:g", Slug: slug, Origin: origin);
        if (cache.TryGetValue(key, out CachedPage? hit) && hit is not null)
        {
            return Respond(http, hit);
        }

        CachedPage page;
        try
        {
            if (bookingPage)
            {
                var bookingDetails = await booking.GetPageAsync(slug, ct);
                page = new CachedPage(
                    false,
                    BuildHtml(
                        origin,
                        PageUrl(origin, bookingPage, OnlineBookingSettings.ValidSlug(slug)),
                        bookingDetails.ClinicName,
                        Description(bookingDetails.ClinicName, bookingDetails.Intro),
                        bookingDetails.Practitioners
                    )
                );
            }
            else
            {
                var home = await booking.GetHomeAsync(slug, ct);
                page = new CachedPage(
                    false,
                    BuildHtml(
                        origin,
                        PageUrl(origin, bookingPage, home.Slug),
                        home.ClinicName,
                        Description(home.ClinicName, home.Intro, home.Tagline, home.About),
                        home.Team,
                        home.CoverImageUrl,
                        home.Tagline,
                        home.Contacts,
                        true
                    )
                );
            }
        }
        catch (NotFoundException)
        {
            // Invalid, disabled or unlicensed address: no clinic data reaches the response.
            page = new CachedPage(true, NotFoundPage());
        }
        catch (Exception ex)
            when (ex is not OperationCanceledException || !http.RequestAborted.IsCancellationRequested)
        {
            // Page routes answer HTML even when the read fails; problem+json would leave the
            // visitor without the SPA. The fallback carries no clinic data and is not cached.
            return await UnavailableAsync(http, ex);
        }

        cache.Set(
            key,
            page,
            new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = Lifetime, Size = 1 }
        );
        return Respond(http, page);
    }

    public IResult RenderAccountShell(HttpContext http)
    {
        return HtmlResponse(
            http,
            Inject(template.Read(), "<title>Área de cliente · GabineteFlow</title>"),
            StatusCodes.Status200OK
        );
    }

    /// <summary>Store chooser (/lojas): static link-preview tags, cached per origin like the clinic pages.</summary>
    public IResult RenderStoresShell(HttpContext http)
    {
        return RenderCached(http, "public-meta:lojas", origin => StoresHtml(origin));
    }

    /// <summary>
    ///     Root (/): anonymous visitors are redirected client-side to the store chooser, so the
    ///     page shares the /lojas preview tags but keeps the staff install metadata.
    /// </summary>
    public IResult RenderRootShell(HttpContext http)
    {
        return RenderCached(http, "public-meta:raiz", origin => StoresHtml(origin, true));
    }

    private IResult RenderCached(HttpContext http, string route, Func<string, string> html)
    {
        var origin = $"{http.Request.Scheme}://{http.Request.Host}";
        var key = (Route: route, Slug: "", Origin: origin);
        if (cache.TryGetValue(key, out CachedPage? hit) && hit is not null)
        {
            return Respond(http, hit);
        }

        var page = new CachedPage(false, html(origin));
        cache.Set(
            key,
            page,
            new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = Lifetime, Size = 1 }
        );
        return Respond(http, page);
    }

    private string StoresHtml(string origin, bool keepStaffInstall = false)
    {
        const string title = "Estabelecimentos · GabineteFlow";
        const string description = "Escolha o estabelecimento e faça a sua marcação online.";
        var pageUrl = $"{origin}/lojas";
        var tags = new StringBuilder()
            .Append("<title>")
            .Append(Encode(title))
            .Append("</title>")
            .Append("<meta name=\"description\" content=\"")
            .Append(Encode(description))
            .Append("\" />")
            .Append("<link rel=\"canonical\" href=\"")
            .Append(Encode(pageUrl))
            .Append("\" />")
            .Append("<meta property=\"og:type\" content=\"website\" />")
            .Append("<meta property=\"og:site_name\" content=\"GabineteFlow\" />")
            .Append("<meta property=\"og:title\" content=\"")
            .Append(Encode(title))
            .Append("\" />")
            .Append("<meta property=\"og:description\" content=\"")
            .Append(Encode(description))
            .Append("\" />")
            .Append("<meta property=\"og:url\" content=\"")
            .Append(Encode(pageUrl))
            .Append("\" />")
            .Append("<meta name=\"twitter:card\" content=\"summary\" />")
            .Append("<meta name=\"twitter:title\" content=\"")
            .Append(Encode(title))
            .Append("\" />")
            .Append("<meta name=\"twitter:description\" content=\"")
            .Append(Encode(description))
            .Append("\" />");
        return Inject(template.Read(), tags.ToString(), keepStaffInstall);
    }

    private async Task<IResult> UnavailableAsync(HttpContext http, Exception error)
    {
        var transient = failures.Classify(error) == PersistenceFailure.Transient;
        var status = transient
            ? StatusCodes.Status503ServiceUnavailable
            : StatusCodes.Status500InternalServerError;
        await RequestErrorDiagnostics.RecordAsync(
            http,
            error,
            status,
            logger,
            http.GetEndpoint() as RouteEndpoint
        );
        http.Response.Headers.CacheControl = "no-store";
        if (transient)
        {
            http.Response.Headers.RetryAfter = "1";
        }

        return HtmlResponse(http, UnavailablePage(), status);
    }

    private static IResult Respond(HttpContext http, CachedPage page)
    {
        return HtmlResponse(
            http,
            page.Html,
            page.NotFound ? StatusCodes.Status404NotFound : StatusCodes.Status200OK
        );
    }

    internal static IResult HtmlResponse(HttpContext http, string html, int statusCode)
    {
        var nonce = SecurityHeaders.SetHtmlStyleNonce(http.Response);
        html =
            statusCode == StatusCodes.Status200OK
                ? ApplySpaStyleNonce(html, nonce)
                : html.Replace(
                    """<style nonce="__GF_STATUS_STYLE_NONCE__">""",
                    $"""<style nonce="{nonce}">""",
                    StringComparison.Ordinal
                );
        const string contentType = "text/html; charset=utf-8";
        if (!HttpMethods.IsHead(http.Request.Method))
        {
            return Results.Content(html, contentType, statusCode: statusCode);
        }

        http.Response.ContentType = contentType;
        http.Response.ContentLength = Encoding.UTF8.GetByteCount(html);
        return Results.StatusCode(statusCode);
    }

    private static string ApplySpaStyleNonce(string html, string nonce)
    {
        const string rootAttribute = " ngCspNonce=\"__GF_SPA_STYLE_NONCE__\"";
        const string assetAttribute = " nonce=\"__GF_SPA_STYLE_NONCE__\"";
        // Angular lowercases the root attribute and also copies the marker to generated assets.
        var index = html.IndexOf(rootAttribute, StringComparison.OrdinalIgnoreCase);
        if (index < 0 || html.LastIndexOf(rootAttribute, StringComparison.OrdinalIgnoreCase) != index)
        {
            throw new InvalidOperationException("The SPA index must contain exactly one ngCspNonce marker.");
        }

        return html.Replace(rootAttribute, $" ngCspNonce=\"{nonce}\"", StringComparison.OrdinalIgnoreCase)
            .Replace(assetAttribute, $" nonce=\"{nonce}\"", StringComparison.Ordinal);
    }

    private string BuildHtml(
        string origin,
        string pageUrl,
        string clinicName,
        string pageDescription,
        IReadOnlyList<PublicPractitioner> team,
        string? coverImageUrl = null,
        string? tagline = null,
        PublicHomeContacts? contacts = null,
        bool homepage = false
    )
    {
        // Same composition the SPA applies in applySeo, so server tags and the hydrated tab match.
        var trimmedTagline = tagline?.Trim();
        var displayName = string.IsNullOrEmpty(trimmedTagline)
            ? clinicName
            : $"{clinicName} · {trimmedTagline}";
        var title = Encode(displayName);
        var description = Encode(pageDescription);
        var url = Encode(pageUrl);
        // The homepage cover is the preferred link-preview image; practitioner photos remain the fallback.
        var image = coverImageUrl is not null
            ? AbsoluteImage(origin, coverImageUrl)
            : PublishedImage(origin, team);
        var isCover = coverImageUrl is not null;

        var tags = new StringBuilder()
            .Append("<title>")
            .Append(title)
            .Append("</title>")
            .Append("<meta name=\"description\" content=\"")
            .Append(description)
            .Append("\" />")
            .Append("<link rel=\"canonical\" href=\"")
            .Append(url)
            .Append("\" />")
            .Append("<meta property=\"og:type\" content=\"website\" />")
            .Append("<meta property=\"og:site_name\" content=\"GabineteFlow\" />")
            .Append("<meta property=\"og:title\" content=\"")
            .Append(title)
            .Append("\" />")
            .Append("<meta property=\"og:description\" content=\"")
            .Append(description)
            .Append("\" />")
            .Append("<meta property=\"og:url\" content=\"")
            .Append(url)
            .Append("\" />");
        if (image is not null)
        {
            tags.Append("<meta property=\"og:image\" content=\"").Append(Encode(image)).Append("\" />");
            if (isCover)
            {
                // The cover pipeline always emits 1200 × 675 PNGs.
                tags.Append("<meta property=\"og:image:alt\" content=\"")
                    .Append(Encode($"Capa de {clinicName}"))
                    .Append("\" />")
                    .Append("<meta property=\"og:image:width\" content=\"1200\" />")
                    .Append("<meta property=\"og:image:height\" content=\"675\" />");
            }
        }

        tags.Append("<meta name=\"twitter:card\" content=\"")
            .Append(image is null ? "summary" : "summary_large_image")
            .Append("\" />")
            .Append("<meta name=\"twitter:title\" content=\"")
            .Append(title)
            .Append("\" />")
            .Append("<meta name=\"twitter:description\" content=\"")
            .Append(description)
            .Append("\" />");
        if (image is not null)
        {
            tags.Append("<meta name=\"twitter:image\" content=\"").Append(Encode(image)).Append("\" />");
        }

        if (homepage)
        {
            tags.Append("<script type=\"application/ld+json\">")
                .Append(MedicalBusinessJsonLd(pageUrl, clinicName, image, contacts))
                .Append("</script>");
        }

        return Inject(template.Read(), tags.ToString());
    }

    /// <summary>
    ///     Local-search structured data for the public homepage. Contacts arrive already gated by
    ///     ShowContacts; the HTML-safe encoder makes a </script> breakout impossible.
    /// </summary>
    private static string MedicalBusinessJsonLd(
        string pageUrl,
        string clinicName,
        string? image,
        PublicHomeContacts? contacts
    )
    {
        var business = new JsonObject
        {
            ["@context"] = "https://schema.org",
            ["@type"] = "MedicalBusiness",
            ["name"] = clinicName,
            ["url"] = pageUrl,
        };
        if (!string.IsNullOrWhiteSpace(image))
        {
            business["image"] = image;
        }

        if (Clean(contacts?.Phone) is { } phone)
        {
            business["telephone"] = phone;
        }

        if (Clean(contacts?.Email) is { } email)
        {
            business["email"] = email;
        }

        if (contacts is not null)
        {
            var address = new JsonObject { ["@type"] = "PostalAddress" };
            if (Clean(contacts.AddressLine) is { } street)
            {
                address["streetAddress"] = street;
            }

            if (Clean(contacts.PostalCode) is { } postalCode)
            {
                address["postalCode"] = postalCode;
            }

            if (Clean(contacts.City) is { } city)
            {
                address["addressLocality"] = city;
            }

            if (address.Count > 1)
            {
                address["addressCountry"] = "PT";
                business["address"] = address;
            }
        }

        return JsonSerializer.Serialize(business, JsonLdOptions);
    }

    private static string? Clean(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    /// <summary>
    ///     Replaces the SPA title and prepends the tags before &lt;/head&gt;, keeping the
    ///     published index.html shell (scripts, styles and root element) intact. Staff install tags are
    ///     dropped unless the page is also the staff entry point (root).
    /// </summary>
    internal static string Inject(string html, string tags, bool keepStaffInstall = false)
    {
        var cleaned = keepStaffInstall ? html : StaffInstallTagRegex().Replace(html, string.Empty);
        if (!keepStaffInstall)
        {
            cleaned = ViewportTagRegex()
                .Replace(
                    cleaned,
                    """<meta name="viewport" content="width=device-width, initial-scale=1" />"""
                );
            tags += """<meta name="theme-color" content="#244f46" />""";
        }

        var withoutTitle = TitleTagRegex().Replace(cleaned, string.Empty);
        var index = withoutTitle.LastIndexOf("</head>", StringComparison.OrdinalIgnoreCase);
        return index < 0 ? withoutTitle + tags : withoutTitle.Insert(index, tags);
    }

    private static string Description(
        string clinicName,
        string? intro,
        string? tagline = null,
        string? about = null
    )
    {
        intro = intro?.Trim();
        if (!string.IsNullOrEmpty(intro))
        {
            return intro;
        }

        tagline = tagline?.Trim();
        if (!string.IsNullOrEmpty(tagline))
        {
            return tagline;
        }

        about = about?.Trim();
        if (!string.IsNullOrEmpty(about))
        {
            var flat = WhitespaceRegex().Replace(about, " ").Trim();
            return flat.Length <= 160 ? flat : flat[..160];
        }

        return $"Consulte os serviços, a equipa e os contactos de {clinicName}.";
    }

    private static string? PublishedImage(string origin, IReadOnlyList<PublicPractitioner> team)
    {
        return AbsoluteImage(
            origin,
            team.Select(p => p.ImageUrl).FirstOrDefault(url => !string.IsNullOrWhiteSpace(url))
        );
    }

    private static string? AbsoluteImage(string origin, string? relative)
    {
        if (relative is null)
        {
            return null;
        }

        try
        {
            var absolute = new Uri(new Uri(origin), relative);
            return absolute.Scheme is "http" or "https" ? absolute.ToString() : null;
        }
        catch (UriFormatException)
        {
            return null;
        }
    }

    private static string PageUrl(string origin, bool bookingPage, string slug)
    {
        var path = bookingPage ? "/marcar/" : "/g/";
        return $"{origin}{path}{Uri.EscapeDataString(slug)}";
    }

    private static string Encode(string value)
    {
        return WebUtility.HtmlEncode(value ?? string.Empty);
    }

    private sealed record CachedPage(bool NotFound, string Html);
}

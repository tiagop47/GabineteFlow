using System.Net;
using GabineteFlow.Api.Public;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.FileProviders;
using Moq;
using Npgsql;

namespace GabineteFlow.Api.Integration.Tests;

/// <summary>Real routing and HTML output for the server-rendered tags of the two anonymous routes.
/// The public booking repository is a strict mock, so any read outside the public contract fails.</summary>
public sealed class PublicPageMetaHttpTests
{
    private const string Slug = "gabinete";
    private const string ClinicName = "Clinica <Sao> & \"Filha\"";
    private const string Intro = "Bem-vindo & \"seguro\" <script>alert(1)</script>";

    [Theory]
    [InlineData("/g/", false)]
    [InlineData("/g/", true)]
    [InlineData("/marcar/", false)]
    [InlineData("/marcar/", true)]
    public async Task Public_routes_render_encoded_tags_and_never_private_data(string prefix, bool photo)
    {
        using var root = new ControllerTests.ControllerFactory();
        var profile = new PublicProfile(root.ClinicId);
        profile.Update(
            "Fala sobre nos",
            "Sobre a clinica",
            "Rua Secreta 1",
            "8000-001",
            "Faro",
            "+351 289 000 000",
            "geral@example.invalid",
            null,
            ["Estacionamento"],
            true,
            true,
            false,
            false
        );
        IReadOnlyList<PublicPractitioner> team = photo
            ?
            [
                new PublicPractitioner(
                    Guid.NewGuid(),
                    "Ana",
                    $"/api/public/booking/{Slug}/images/{Guid.NewGuid()}"
                ),
            ]
            : [new PublicPractitioner(Guid.NewGuid(), "Ana")];
        var booking = Repository(root.ClinicId, profile, team);
        using var factory = Public(root, booking);
        using var client = Client(factory);

        using var response = await client.GetAsync($"{prefix}{Slug}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/html; charset=utf-8", response.Content.Headers.ContentType?.ToString());
        Assert.True(response.Headers.CacheControl!.NoStore);
        var html = await response.Content.ReadAsStringAsync();

        // /g/ composes "name · tagline" like the SPA; /marcar/ keeps the clinic name only.
        var expectedTitle =
            prefix == "/g/"
                ? "Clinica &lt;Sao&gt; &amp; &quot;Filha&quot; &#183; Fala sobre nos"
                : "Clinica &lt;Sao&gt; &amp; &quot;Filha&quot;";
        Assert.Contains($"<title>{expectedTitle}</title>", html);
        Assert.Contains(
            "content=\"Bem-vindo &amp; &quot;seguro&quot; &lt;script&gt;alert(1)&lt;/script&gt;\"",
            html
        );
        Assert.Contains("<meta property=\"og:type\" content=\"website\" />", html);
        Assert.Contains($"content=\"https://localhost{prefix}{Slug}\"", html);
        Assert.Contains("<meta name=\"twitter:card\" content=\"", html);
        Assert.DoesNotContain("<script>alert(1)</script>", html);
        Assert.DoesNotContain("Rua Secreta 1", html);
        Assert.DoesNotContain("+351 289 000 000", html);
        Assert.DoesNotContain("geral@example.invalid", html);
        Assert.DoesNotContain("Aviso reservado à resposta da API", html);
        Assert.DoesNotContain("price", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Estacionamento", html);

        if (photo)
        {
            Assert.Contains(
                "<meta property=\"og:image\" content=\"https://localhost/api/public/booking/",
                html
            );
            Assert.Contains(
                "<meta name=\"twitter:image\" content=\"https://localhost/api/public/booking/",
                html
            );
            Assert.Contains("summary_large_image", html);
        }
        else
        {
            Assert.DoesNotContain("og:image", html);
            Assert.DoesNotContain("twitter:image", html);
            Assert.Contains("summary\"", html);
        }
    }

    [Fact]
    public async Task Tags_are_injected_into_the_published_index_html_replacing_its_title()
    {
        using var root = new ControllerTests.ControllerFactory();
        var booking = Repository(root.ClinicId, null, []);
        using var factory = Public(root, booking, template: new FixedTemplate());
        using var client = Client(factory);

        var html = await client.GetStringAsync($"/g/{Slug}");

        Assert.Contains("<gf-root ngCspNonce=", html);
        Assert.DoesNotContain("<title>GabineteFlow</title>", html);
        Assert.Contains("<title>", html);
        Assert.True(
            html.IndexOf("og:title", StringComparison.Ordinal)
                < html.LastIndexOf("</head>", StringComparison.Ordinal)
        );
    }

    [Theory]
    [InlineData("/g/gabinete")]
    [InlineData("/marcar/gabinete")]
    [InlineData("/marcar/unknown/conta")]
    [InlineData("/lojas")]
    [InlineData("/assinar")]
    [InlineData("/assinar/documento")]
    [InlineData("/g/gabinete/outro")]
    [InlineData("/marcar/gabinete/servicos")]
    public async Task Public_shell_omits_staff_install_metadata(string path)
    {
        using var root = new ControllerTests.ControllerFactory();
        var booking = Repository(root.ClinicId, null, []);
        using var factory = Public(root, booking, template: new FixedTemplate());
        using var client = Client(factory);

        var html = await client.GetStringAsync(path);

        Assert.Contains("<gf-root ngCspNonce=", html);
        Assert.Contains("<script src=\"main.js\" nonce=", html);
        Assert.Contains("<link rel=\"icon\" href=\"favicon.svg\">", html);
        Assert.DoesNotContain("manifest.webmanifest", html);
        Assert.DoesNotContain("apple-touch-icon", html);
        foreach (var tag in InstallTags)
        {
            Assert.DoesNotContain(tag, html);
        }

        Assert.DoesNotContain("viewport-fit=cover", html);
        Assert.Contains("content=\"width=device-width, initial-scale=1\"", html);
        Assert.Contains("content=\"#244f46\"", html);
        Assert.DoesNotContain("#fffefa", html);
    }

    [Theory]
    [InlineData("\"")]
    [InlineData("'")]
    [InlineData("")]
    public async Task Public_shell_matches_metadata_values_with_supported_quotes_and_boundaries(string quote)
    {
        var validLink = $"""<LINK href="remove.webmanifest" REL = {quote}MANIFEST{quote}/>""";
        var validMeta = $"""<META content="remove" NAME = {quote}APPLICATION-NAME{quote}>""";
        var validViewport = $"""<META content="remove" NAME = {quote}VIEWPORT{quote}>""";
        string[] retained =
        [
            """<link rel="manifest' href="mismatched.webmanifest">""",
            """<link rel=manifest-extra href="other.webmanifest">""",
            """<link data-rel=manifest href="different-attribute.webmanifest">""",
            """<meta name='application-name" content="mismatched-staff">""",
            """<meta name=application-name-extra content="longer-staff">""",
            """<meta name="viewport' content="mismatched-viewport">""",
            """<meta name=viewport-extra content="longer-viewport">""",
            """<meta name="viewport"extra content="missing-boundary">""",
        ];
        var template = new InlineTemplate(
            $"""<html><head>{validLink}{validMeta}{validViewport}{string.Concat(retained)}</head><body><gf-root ngCspNonce="__GF_SPA_STYLE_NONCE__"></gf-root></body></html>"""
        );
        using var root = new ControllerTests.ControllerFactory();
        using var factory = Public(root, Repository(root.ClinicId, null, []), template: template);
        using var client = Client(factory);

        var html = await client.GetStringAsync("/lojas");

        Assert.DoesNotContain(validLink, html);
        Assert.DoesNotContain(validMeta, html);
        Assert.DoesNotContain(validViewport, html);
        Assert.Contains("""<meta name="viewport" content="width=device-width, initial-scale=1" />""", html);
        foreach (var tag in retained)
        {
            Assert.Contains(tag, html);
        }
    }

    [Fact]
    public async Task Root_shares_the_store_preview_tags_and_keeps_staff_install_metadata()
    {
        using var root = new ControllerTests.ControllerFactory();
        var booking = Repository(root.ClinicId, null, []);
        using var factory = Public(root, booking, template: new FixedTemplate());
        using var client = Client(factory);

        var html = await client.GetStringAsync("/");

        Assert.Contains("<title>Estabelecimentos &#183; GabineteFlow</title>", html);
        Assert.Contains("<link rel=\"canonical\" href=\"https://localhost/lojas\" />", html);
        Assert.DoesNotContain("<title>GabineteFlow</title>", html);
        Assert.Contains("<gf-root ngCspNonce=", html);
        // The root is also the staff entry point: install metadata must survive.
        Assert.Contains("manifest.webmanifest", html);
        Assert.Contains("apple-touch-icon", html);
    }

    [Fact]
    public async Task Root_keeps_its_tags_when_the_published_index_html_and_assets_exist()
    {
        using var root = new ControllerTests.ControllerFactory();
        var booking = Repository(root.ClinicId, null, []);
        var template = new FixedTemplate();
        var webRoot = Directory.CreateTempSubdirectory("gabineteflow-wwwroot-");
        try
        {
            await File.WriteAllTextAsync(Path.Combine(webRoot.FullName, "index.html"), template.Read());
            await File.WriteAllTextAsync(Path.Combine(webRoot.FullName, "main.js"), "console.log('spa');");
            using var factory = Public(root, booking, template: template, webRoot: webRoot.FullName);
            using var client = Client(factory);

            // With a real wwwroot the static file must not swallow "/" before the endpoint runs.
            var rootHtml = await client.GetStringAsync("/");
            Assert.Contains("<title>Estabelecimentos &#183; GabineteFlow</title>", rootHtml);
            Assert.Contains("<link rel=\"canonical\"", rootHtml);
            Assert.Contains("<gf-root ngCspNonce=", rootHtml);

            using var headRequest = new HttpRequestMessage(HttpMethod.Head, "/");
            using var head = await client.SendAsync(headRequest);
            Assert.Equal(HttpStatusCode.OK, head.StatusCode);
            Assert.Empty(await head.Content.ReadAsByteArrayAsync());

            Assert.Equal("console.log('spa');", await client.GetStringAsync("/main.js"));
            var nonces = new HashSet<string>();
            foreach (var path in new[] { "/", "/", "/index.html", "/entrar" })
            {
                using var response = await client.GetAsync(path);
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                var html = await response.Content.ReadAsStringAsync();
                var nonce = AssertStylePolicy(response);
                Assert.True(nonces.Add(nonce));
                Assert.Contains($"""<gf-root ngCspNonce="{nonce}"></gf-root>""", html);
                Assert.Contains($"""<link rel="stylesheet" href="styles.css" nonce="{nonce}">""", html);
                Assert.Contains($"""<script src="main.js" nonce="{nonce}"></script>""", html);
                Assert.DoesNotContain("__GF_SPA_STYLE_NONCE__", html);
                if (path != "/")
                {
                    Assert.Contains("<title>GabineteFlow</title>", html);
                    Assert.DoesNotContain("og:title", html);
                }
            }

            Assert.True(nonces.Add(AssertStylePolicy(head)));

            foreach (var path in new[] { "/index.html", "/entrar" })
            {
                using var staffHeadRequest = new HttpRequestMessage(HttpMethod.Head, path);
                using var staffHead = await client.SendAsync(staffHeadRequest);
                Assert.Equal(HttpStatusCode.OK, staffHead.StatusCode);
                Assert.True(nonces.Add(AssertStylePolicy(staffHead)));
                Assert.Equal("text/html", staffHead.Content.Headers.ContentType?.MediaType);
                Assert.Empty(await staffHead.Content.ReadAsByteArrayAsync());
            }

            var alias = new Uri(client.BaseAddress!.GetLeftPart(UriPartial.Authority) + "//index.html");
            using var aliasResponse = await client.GetAsync(alias);
            Assert.Equal(HttpStatusCode.NotFound, aliasResponse.StatusCode);
            Assert.DoesNotContain("__GF_SPA_STYLE_NONCE__", await aliasResponse.Content.ReadAsStringAsync());

            using var post = await client.PostAsync("/index.html", null);
            Assert.Equal(HttpStatusCode.MethodNotAllowed, post.StatusCode);
        }
        finally
        {
            Directory.Delete(webRoot.FullName, true);
        }
    }

    [Theory]
    [InlineData("<gf-root></gf-root>")]
    [InlineData(
        """
            <gf-root ngCspNonce="__GF_SPA_STYLE_NONCE__"></gf-root>
            <gf-root ngCspNonce="__GF_SPA_STYLE_NONCE__"></gf-root>
            """
    )]
    public async Task Invalid_shell_marker_returns_a_styled_uncacheable_error(string template)
    {
        using var root = new ControllerTests.ControllerFactory();
        using var factory = Public(
            root,
            Repository(root.ClinicId, null, []),
            template: new InlineTemplate(template)
        );
        using var client = Client(factory);

        using var response = await client.GetAsync("/assinar");
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        var nonce = AssertStylePolicy(response);
        Assert.Contains($"""<style nonce="{nonce}">""", await response.Content.ReadAsStringAsync());
    }

    private static string AssertStylePolicy(HttpResponseMessage response)
    {
        Assert.True(response.Headers.CacheControl!.NoStore);
        var csp = response.Headers.GetValues("Content-Security-Policy").Single();
        Assert.Contains("script-src 'self';", csp);
        Assert.Contains("frame-src https://www.google.com;", csp);
        Assert.Contains("style-src-attr 'none';", csp);
        Assert.DoesNotContain("'unsafe-inline'", csp);
        const string prefix = "style-src 'self' 'nonce-";
        var directive = Assert.Single(
            csp.Split(';'),
            part => part.TrimStart().StartsWith(prefix, StringComparison.Ordinal)
        );
        var nonce = directive.Trim()[prefix.Length..^1];
        Assert.Equal(32, Convert.FromBase64String(nonce).Length);
        return nonce;
    }

    [Fact]
    public async Task Public_head_preserves_the_get_status_and_staff_keeps_the_manifest()
    {
        using var root = new ControllerTests.ControllerFactory();
        var booking = Repository(root.ClinicId, null, []);
        booking
            .Setup(x => x.FindPublicPageBySlugAsync("unknown", It.IsAny<CancellationToken>()))
            .ReturnsAsync((PublicBookingTarget?)null);
        booking
            .Setup(x => x.FindEnabledBySlugAsync("unknown", It.IsAny<CancellationToken>()))
            .ReturnsAsync((PublicBookingTarget?)null);
        var template = new FixedTemplate();
        var webRoot = Directory.CreateTempSubdirectory("gabineteflow-meta-");
        var index = Path.Combine(webRoot.FullName, "index.html");
        try
        {
            await File.WriteAllTextAsync(index, template.Read());
            using var factory = Public(root, booking, template: template, webRoot: webRoot.FullName);
            using var client = Client(factory);

            var staffHtml = await client.GetStringAsync("/entrar");
            Assert.Contains("manifest.webmanifest", staffHtml);
            foreach (var path in new[] { "/entrar", "/hoje", "/agenda", "/meu-gabinete" })
            {
                var html = await client.GetStringAsync(path);
                foreach (var tag in InstallTags)
                {
                    Assert.Contains(tag, html);
                }

                Assert.Contains("viewport-fit=cover", html);
                Assert.Contains("#fffefa", html);
            }

            foreach (
                var (path, status) in new (string, HttpStatusCode)[]
                {
                    ($"/g/{Slug}", HttpStatusCode.OK),
                    ($"/marcar/{Slug}", HttpStatusCode.OK),
                    ("/g/unknown", HttpStatusCode.NotFound),
                    ("/marcar/unknown", HttpStatusCode.NotFound),
                    ("/marcar/unknown/conta", HttpStatusCode.OK),
                    ("/assinar", HttpStatusCode.OK),
                    ("/assinar/documento", HttpStatusCode.OK),
                }
            )
            {
                using var request = new HttpRequestMessage(HttpMethod.Head, path);
                using var response = await client.SendAsync(request);
                Assert.Equal(status, response.StatusCode);
                Assert.Empty(await response.Content.ReadAsByteArrayAsync());
            }
        }
        finally
        {
            File.Delete(index);
            webRoot.Delete();
        }
    }

    [Theory]
    [InlineData("/g/", "unknown")]
    [InlineData("/g/", "disabled")]
    [InlineData("/g/", "unlicensed")]
    [InlineData("/marcar/", "unknown")]
    [InlineData("/marcar/", "disabled")]
    [InlineData("/marcar/", "unlicensed")]
    public async Task Unknown_disabled_or_unlicensed_address_answers_a_friendly_404(
        string prefix,
        string mode
    )
    {
        using var root = new ControllerTests.ControllerFactory();
        var booking = new Mock<IOnlineBookingRepository>(MockBehavior.Strict);
        var target = mode == "unknown" ? null : new PublicBookingTarget(root.ClinicId, root.ClinicId);
        if (prefix == "/marcar/")
        {
            booking
                .Setup(x => x.FindEnabledBySlugAsync(Slug, It.IsAny<CancellationToken>()))
                .ReturnsAsync(mode == "disabled" ? null : target);
        }
        else
        {
            booking
                .Setup(x => x.FindPublicPageBySlugAsync(Slug, It.IsAny<CancellationToken>()))
                .ReturnsAsync(target);
            if (mode == "disabled")
            {
                booking
                    .Setup(x => x.GetEnabledHomeAsync(root.ClinicId, Slug, It.IsAny<CancellationToken>()))
                    .ReturnsAsync((PublicHomeContent?)null);
            }
        }

        using var factory = Public(root, booking, mode != "unlicensed", new FixedTemplate());
        using var client = Client(factory);

        using var response = await client.GetAsync($"{prefix}{Slug}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.True(response.Headers.CacheControl!.NoStore);
        var html = await response.Content.ReadAsStringAsync();
        Assert.Contains($"""<style nonce="{AssertStylePolicy(response)}">""", html);
        Assert.Contains("Página não encontrada", html);
        Assert.Contains("O endereço que indicou não existe ou já não está disponível.", html);
        Assert.Contains(">Voltar ao início</a>", html);
        Assert.Contains("href=\"/\"", html);
        Assert.Contains("<svg", html);
        Assert.Contains("border-radius: 28px;", html);
        Assert.Contains("border-radius: 999px;", html);
        Assert.Contains("lang=\"pt-PT\"", html);
        Assert.DoesNotContain(ClinicName, html);
        Assert.DoesNotContain(Slug, html);
        Assert.DoesNotContain("og:title", html);
        Assert.DoesNotContain("<link rel=\"stylesheet\"", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<script src", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<img src=\"http", html, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task Homepage_publication_and_booking_availability_govern_their_own_html_routes(
        bool pagePublished,
        bool bookingEnabled
    )
    {
        using var root = new ControllerTests.ControllerFactory();
        var booking = Repository(root.ClinicId, null, [], pagePublished, bookingEnabled);
        using var factory = Public(root, booking);
        using var client = Client(factory);

        foreach (var (prefix, available) in new[] { ("/g/", pagePublished), ("/marcar/", bookingEnabled) })
        {
            var path = prefix + Slug.ToUpperInvariant();
            using var get = await client.GetAsync(path);
            using var headRequest = new HttpRequestMessage(HttpMethod.Head, path);
            using var head = await client.SendAsync(headRequest);
            var expectedStatus = available ? HttpStatusCode.OK : HttpStatusCode.NotFound;

            Assert.Equal(expectedStatus, get.StatusCode);
            Assert.Equal(expectedStatus, head.StatusCode);
            Assert.Equal(get.Content.Headers.ContentType, head.Content.Headers.ContentType);
            var getNonce = AssertStylePolicy(get);
            Assert.NotEqual(getNonce, AssertStylePolicy(head));
            Assert.Empty(await head.Content.ReadAsByteArrayAsync());
            var html = await get.Content.ReadAsStringAsync();
            Assert.Contains(
                available ? $"ngCspNonce=\"{getNonce}\"" : $"""<style nonce="{getNonce}">""",
                html
            );
            if (available)
            {
                Assert.Contains("<title>Clinica &lt;Sao&gt; &amp; &quot;Filha&quot;</title>", html);
                Assert.Contains($"content=\"https://localhost{prefix}{Slug}\"", html);
            }
            else
            {
                Assert.True(get.Headers.CacheControl!.NoStore);
                Assert.Contains("Página não encontrada", html);
                Assert.DoesNotContain("og:title", html);
            }
        }
    }

    [Fact]
    public async Task The_rendered_page_is_cached_only_briefly()
    {
        using var root = new ControllerTests.ControllerFactory();
        var booking = Repository(root.ClinicId, null, []);
        var cache = new TestMemoryCache();
        using var factory = Public(root, booking, memoryCache: cache);
        using var client = Client(factory);

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/g/{Slug}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/g/{Slug}")).StatusCode);

        booking.Verify(x => x.FindPublicPageBySlugAsync(Slug, It.IsAny<CancellationToken>()), Times.Once);
        booking.Verify(
            x => x.GetEnabledHomeAsync(root.ClinicId, Slug, It.IsAny<CancellationToken>()),
            Times.Once
        );

        // Past the 30-second lifetime the page is rendered again and picks up fresh data.
        cache.UtcNow = cache.UtcNow.AddSeconds(31);
        booking
            .Setup(x => x.GetEnabledHomeAsync(root.ClinicId, Slug, It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                new PublicHomeContent(
                    "Clinica Nova",
                    "Europe/Lisbon",
                    Intro,
                    null,
                    [],
                    [],
                    [],
                    BookingEnabled: true,
                    HasCoverImage: false
                )
            );
        var refreshed = await client.GetStringAsync($"/g/{Slug}");
        Assert.Contains("<title>Clinica Nova</title>", refreshed);
        booking.Verify(
            x => x.FindPublicPageBySlugAsync(Slug, It.IsAny<CancellationToken>()),
            Times.Exactly(2)
        );
        booking.Verify(
            x => x.GetEnabledHomeAsync(root.ClinicId, Slug, It.IsAny<CancellationToken>()),
            Times.Exactly(2)
        );
    }

    [Fact]
    public async Task Cached_metadata_uses_the_origin_of_each_request()
    {
        using var root = new ControllerTests.ControllerFactory();
        var photo = $"/api/public/booking/{Slug}/images/{Guid.NewGuid()}";
        var booking = Repository(root.ClinicId, null, [new PublicPractitioner(Guid.NewGuid(), "Ana", photo)]);
        using var factory = Public(root, booking);
        using var primary = Client(factory);
        using var alternate = factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://127.0.0.1:9443"),
                AllowAutoRedirect = false,
            }
        );

        foreach (var client in new[] { primary, alternate, primary })
        {
            var origin = client.BaseAddress!.GetLeftPart(UriPartial.Authority);
            var html = await client.GetStringAsync($"/g/{Slug}");

            Assert.Contains($"<meta property=\"og:url\" content=\"{origin}/g/{Slug}\"", html);
            Assert.Contains($"<meta property=\"og:image\" content=\"{origin}{photo}\"", html);
        }

        booking.Verify(
            x => x.FindPublicPageBySlugAsync(Slug, It.IsAny<CancellationToken>()),
            Times.Exactly(2)
        );
    }

    [Fact]
    public async Task Homepage_metadata_adds_canonical_local_business_data_and_cover_image_details()
    {
        using var root = new ControllerTests.ControllerFactory();
        var profile = new PublicProfile(root.ClinicId);
        profile.Update(
            "Clinica familiar",
            null,
            "Rua Ficticia 10",
            "8000-999",
            "Faro",
            "+351 289 000 000",
            "geral@example.invalid",
            null,
            [],
            true,
            true,
            false,
            true
        );
        var booking = Repository(root.ClinicId, profile, [], hasCover: true);
        using var factory = Public(root, booking);
        using var client = Client(factory);

        var html = await client.GetStringAsync($"/g/{Slug}");

        var clinicTitle = "Clinica &lt;Sao&gt; &amp; &quot;Filha&quot;";
        var composed = $"{clinicTitle} &#183; Clinica familiar";
        Assert.Contains($"<title>{composed}</title>", html);
        Assert.Contains($"<meta property=\"og:title\" content=\"{composed}\" />", html);
        Assert.Contains($"<meta name=\"twitter:title\" content=\"{composed}\" />", html);
        Assert.Contains($"<link rel=\"canonical\" href=\"https://localhost/g/{Slug}\" />", html);

        var cover = "/api/public/booking/gabinete/cover";
        Assert.Contains($"<meta property=\"og:image\" content=\"https://localhost{cover}\" />", html);
        Assert.Contains($"<meta property=\"og:image:alt\" content=\"Capa de {clinicTitle}\" />", html);
        Assert.Contains("<meta property=\"og:image:width\" content=\"1200\" />", html);
        Assert.Contains("<meta property=\"og:image:height\" content=\"675\" />", html);

        Assert.Equal(1, html.Split("application/ld+json", StringSplitOptions.None).Length - 1);
        Assert.Contains("\"@context\":\"https://schema.org\"", html);
        Assert.Contains("\"@type\":\"MedicalBusiness\"", html);
        Assert.Contains("\"url\":\"https://localhost/g/gabinete\"", html);
        Assert.Contains($"\"image\":\"https://localhost{cover}\"", html);
        // JavaScriptEncoder.Default also escapes '+', keeping the JSON HTML-safe.
        Assert.Contains("\"telephone\":\"\\u002B351 289 000 000\"", html);
        Assert.Contains("\"email\":\"geral@example.invalid\"", html);
        Assert.Contains("\"@type\":\"PostalAddress\"", html);
        Assert.Contains("\"streetAddress\":\"Rua Ficticia 10\"", html);
        Assert.Contains("\"postalCode\":\"8000-999\"", html);
        Assert.Contains("\"addressLocality\":\"Faro\"", html);
        Assert.Contains("\"addressCountry\":\"PT\"", html);
        // The HTML-safe encoder keeps clinic text from breaking out of the script element.
        Assert.Contains("\\u003CSao\\u003E", html);
        Assert.DoesNotContain("<Sao>", html);

        var bookingHtml = await client.GetStringAsync($"/marcar/{Slug}");
        Assert.DoesNotContain("MedicalBusiness", bookingHtml);
        Assert.DoesNotContain("og:image:alt", bookingHtml);
        Assert.DoesNotContain("og:image:width", bookingHtml);
    }

    [Theory]
    [InlineData("/g/", "40P01", HttpStatusCode.ServiceUnavailable)]
    [InlineData("/marcar/", "40P01", HttpStatusCode.ServiceUnavailable)]
    [InlineData("/g/", "22001", HttpStatusCode.InternalServerError)]
    [InlineData("/marcar/", "22001", HttpStatusCode.InternalServerError)]
    public async Task Public_page_routes_answer_html_when_the_read_fails(
        string prefix,
        string sqlState,
        HttpStatusCode expected
    )
    {
        using var root = new ControllerTests.ControllerFactory();
        var booking = Repository(root.ClinicId, null, []);
        var failure = new PostgresException("synthetic failure", "ERROR", "ERROR", sqlState);
        if (prefix == "/g/")
        {
            booking
                .Setup(x => x.FindPublicPageBySlugAsync(Slug, It.IsAny<CancellationToken>()))
                .ThrowsAsync(failure);
        }
        else
        {
            booking
                .Setup(x => x.FindEnabledBySlugAsync(Slug, It.IsAny<CancellationToken>()))
                .ThrowsAsync(failure);
        }

        using var factory = Public(root, booking, template: new FixedTemplate());
        using var client = Client(factory);

        // The failure page is not cached: every request retries the read.
        foreach (var _ in new[] { 0, 1 })
        {
            using var response = await client.GetAsync($"{prefix}{Slug}");

            Assert.Equal(expected, response.StatusCode);
            Assert.Equal("text/html; charset=utf-8", response.Content.Headers.ContentType?.ToString());
            Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
            if (expected == HttpStatusCode.ServiceUnavailable)
            {
                Assert.Equal("1", Assert.Single(response.Headers.GetValues("Retry-After")));
            }
            else
            {
                Assert.False(response.Headers.Contains("Retry-After"));
            }

            var html = await response.Content.ReadAsStringAsync();
            Assert.Contains("Serviço temporariamente indisponível", html);
            Assert.Contains("Tentar novamente", html);
            Assert.Contains("lang=\"pt-PT\"", html);
            Assert.DoesNotContain(ClinicName, html);
            Assert.DoesNotContain("og:title", html);
            Assert.DoesNotContain("<script src", html, StringComparison.OrdinalIgnoreCase);
        }

        booking.Verify(
            x => x.FindPublicPageBySlugAsync(Slug, It.IsAny<CancellationToken>()),
            prefix == "/g/" ? Times.Exactly(2) : Times.Never()
        );
        booking.Verify(
            x => x.FindEnabledBySlugAsync(Slug, It.IsAny<CancellationToken>()),
            prefix == "/marcar/" ? Times.Exactly(2) : Times.Never()
        );
    }

    [Theory]
    [InlineData("/lojas", "40P01", HttpStatusCode.ServiceUnavailable)]
    [InlineData("/", "40P01", HttpStatusCode.ServiceUnavailable)]
    [InlineData("/marcar/gabinete/conta", "40P01", HttpStatusCode.ServiceUnavailable)]
    [InlineData("/lojas", "22001", HttpStatusCode.InternalServerError)]
    [InlineData("/", "22001", HttpStatusCode.InternalServerError)]
    [InlineData("/marcar/gabinete/conta", "22001", HttpStatusCode.InternalServerError)]
    public async Task Shell_routes_answer_html_when_the_shell_read_fails(
        string path,
        string sqlState,
        HttpStatusCode expected
    )
    {
        using var root = new ControllerTests.ControllerFactory();
        var booking = Repository(root.ClinicId, null, []);
        var failure = new PostgresException("synthetic shell failure", "ERROR", "ERROR", sqlState);
        using var factory = Public(root, booking, template: new FailingTemplate(failure));
        using var client = Client(factory);

        // The failure page is not cached: every request retries the shell read.
        foreach (var _ in new[] { 0, 1 })
        {
            using var response = await client.GetAsync(path);

            Assert.Equal(expected, response.StatusCode);
            Assert.Equal("text/html; charset=utf-8", response.Content.Headers.ContentType?.ToString());
            Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
            if (expected == HttpStatusCode.ServiceUnavailable)
            {
                Assert.Equal("1", Assert.Single(response.Headers.GetValues("Retry-After")));
            }
            else
            {
                Assert.False(response.Headers.Contains("Retry-After"));
            }

            var html = await response.Content.ReadAsStringAsync();
            Assert.Contains("Serviço temporariamente indisponível", html);
            Assert.Contains("Tentar novamente", html);
            Assert.Contains("lang=\"pt-PT\"", html);
            Assert.DoesNotContain("synthetic shell failure", html);
            Assert.DoesNotContain(sqlState, html);
            Assert.DoesNotContain("og:title", html);
        }
    }

    [Theory]
    [InlineData("/lojas", "40P01", HttpStatusCode.ServiceUnavailable)]
    [InlineData("/", "22001", HttpStatusCode.InternalServerError)]
    public async Task Shell_routes_answer_html_headers_on_head_when_the_read_fails(
        string path,
        string sqlState,
        HttpStatusCode expected
    )
    {
        using var root = new ControllerTests.ControllerFactory();
        var booking = Repository(root.ClinicId, null, []);
        var failure = new PostgresException("synthetic shell failure", "ERROR", "ERROR", sqlState);
        using var factory = Public(root, booking, template: new FailingTemplate(failure));
        using var client = Client(factory);

        using var request = new HttpRequestMessage(HttpMethod.Head, path);
        using var response = await client.SendAsync(request);

        Assert.Equal(expected, response.StatusCode);
        Assert.Equal("text/html; charset=utf-8", response.Content.Headers.ContentType?.ToString());
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        if (expected == HttpStatusCode.ServiceUnavailable)
        {
            Assert.Equal("1", Assert.Single(response.Headers.GetValues("Retry-After")));
        }

        Assert.Empty(await response.Content.ReadAsByteArrayAsync());
    }

    [Theory]
    [InlineData("/lojas")]
    [InlineData("/g/gabinete")]
    [InlineData("/marcar/gabinete")]
    public async Task Failure_before_the_endpoint_still_answers_html_on_public_routes(string path)
    {
        using var root = new ControllerTests.ControllerFactory();
        var booking = Repository(root.ClinicId, null, []);
        using var factory = Public(root, booking, withoutPageMetadata: true);
        using var client = Client(factory);

        using var response = await client.GetAsync(path);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal("text/html; charset=utf-8", response.Content.Headers.ContentType?.ToString());
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        var html = await response.Content.ReadAsStringAsync();
        Assert.Contains("Serviço temporariamente indisponível", html);
        Assert.DoesNotContain("synthetic page metadata failure", html);
        Assert.DoesNotContain("PublicPageMetadata", html);
    }

    private static Mock<IOnlineBookingRepository> Repository(
        Guid clinic,
        PublicProfile? profile,
        IReadOnlyList<PublicPractitioner> team,
        bool pagePublished = true,
        bool bookingEnabled = true,
        bool hasCover = false
    )
    {
        var booking = new Mock<IOnlineBookingRepository>(MockBehavior.Strict);
        var target = new PublicBookingTarget(clinic, clinic);
        booking
            .Setup(x => x.FindPublicPageBySlugAsync(Slug, It.IsAny<CancellationToken>()))
            .ReturnsAsync(pagePublished ? target : null);
        if (pagePublished)
        {
            booking
                .Setup(x => x.GetEnabledHomeAsync(clinic, Slug, It.IsAny<CancellationToken>()))
                .ReturnsAsync(
                    new PublicHomeContent(
                        ClinicName,
                        "Europe/Lisbon",
                        Intro,
                        profile,
                        [],
                        team,
                        [],
                        bookingEnabled,
                        HasCoverImage: hasCover
                    )
                );
        }

        booking
            .Setup(x => x.FindEnabledBySlugAsync(Slug, It.IsAny<CancellationToken>()))
            .ReturnsAsync(bookingEnabled ? target : null);
        if (bookingEnabled)
        {
            var serviceId = Guid.NewGuid();
            var settings = new OnlineBookingSettings(clinic, Slug);
            settings.Update(true, Slug, 12, 30, [serviceId], Intro, "Aviso reservado à resposta da API");
            booking
                .Setup(x => x.GetSettingsAsync(clinic, It.IsAny<CancellationToken>()))
                .ReturnsAsync(settings);
            booking
                .Setup(x => x.GetClinicAsync(clinic, It.IsAny<CancellationToken>()))
                .ReturnsAsync((ClinicName, "Europe/Lisbon"));
            booking
                .Setup(x => x.ListServicesAsync(clinic, settings.ServiceIds, It.IsAny<CancellationToken>()))
                .ReturnsAsync([]);
            booking
                .Setup(x => x.ListBookablePractitionersAsync(clinic, It.IsAny<CancellationToken>()))
                .ReturnsAsync(team);
            booking
                .Setup(x => x.ListPublishedEquipmentForBookingAsync(clinic, It.IsAny<CancellationToken>()))
                .ReturnsAsync([]);
        }

        return booking;
    }

    private static WebApplicationFactory<Program> Public(
        ControllerTests.ControllerFactory root,
        Mock<IOnlineBookingRepository> booking,
        bool licensed = true,
        IPublicPageTemplate? template = null,
        string? webRoot = null,
        bool withoutPageMetadata = false,
        IMemoryCache? memoryCache = null
    )
    {
        var modules = new Mock<IOrganizationModules>();
        modules
            .Setup(x =>
                x.HasModuleAsync(root.ClinicId, OnlineBookingModule.Code, It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(licensed);
        return root.WithWebHostBuilder(builder =>
        {
            if (webRoot is not null)
            {
                builder.UseWebRoot(webRoot);
            }

            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IOnlineBookingRepository>();
                services.AddSingleton(booking.Object);
                services.RemoveAll<IOrganizationModules>();
                services.AddSingleton(modules.Object);
                // The SPA fallback must serve this test's index.html, never a stale local build in wwwroot.
                if (webRoot is not null)
                {
                    services.Configure<StaticFileOptions>(options =>
                        options.FileProvider = new PhysicalFileProvider(webRoot)
                    );
                }

                if (template is not null)
                {
                    services.RemoveAll<IPublicPageTemplate>();
                    services.AddSingleton(template);
                }

                if (withoutPageMetadata)
                {
                    // Still a registered service, so routing accepts it; resolution fails per request.
                    services.RemoveAll<PublicPageMetadata>();
                    services.AddScoped<PublicPageMetadata>(_ =>
                        throw new InvalidOperationException("synthetic page metadata failure")
                    );
                }
                if (memoryCache is not null)
                {
                    services.RemoveAll<IMemoryCache>();
                    services.AddSingleton(memoryCache);
                }
            });
        });
    }

    private static HttpClient Client(WebApplicationFactory<Program> factory)
    {
        return factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                AllowAutoRedirect = false,
            }
        );
    }

    private sealed class FailingTemplate(Exception failure) : IPublicPageTemplate
    {
        public string Read()
        {
            throw failure;
        }
    }

    private static readonly string[] InstallTags =
    [
        "apple-mobile-web-app-title",
        "apple-mobile-web-app-capable",
        "mobile-web-app-capable",
        "apple-mobile-web-app-status-bar-style",
        "application-name",
        "apple-touch-startup-image",
    ];

    private sealed record InlineTemplate(string Html) : IPublicPageTemplate
    {
        public string Read() => Html;
    }

    private sealed class FixedTemplate : IPublicPageTemplate
    {
        public string Read()
        {
            return """
                <!doctype html><html lang="pt-PT"><head><meta charset="utf-8" />
                <title>GabineteFlow</title>
                <meta name="viewport" content="width=device-width, initial-scale=1, viewport-fit=cover, interactive-widget=resizes-content">
                <meta name="theme-color" content="#fffefa" media="(prefers-color-scheme: light)">
                <meta name="theme-color" content="#fffefa" media="(prefers-color-scheme: dark)">
                <meta name="apple-mobile-web-app-capable" content="yes">
                <meta name='mobile-web-app-capable' content="yes">
                <meta name=apple-mobile-web-app-status-bar-style content="default">
                <meta name="application-name" content="GabineteFlow">
                <link rel="apple-touch-startup-image" href="splash/test.png" media="(device-width: 390px)">
                <link rel="icon" href="favicon.svg">
                <link href="manifest.webmanifest" rel="manifest">
                <link rel='apple-touch-icon' href="icons/apple-touch-icon.png">
                <meta name=apple-mobile-web-app-title content="GabineteFlow">
                <link rel="stylesheet" href="styles.css" nonce="__GF_SPA_STYLE_NONCE__">
                </head><body><gf-root ngcspnonce="__GF_SPA_STYLE_NONCE__"></gf-root><script src="main.js" nonce="__GF_SPA_STYLE_NONCE__"></script></body></html>
                """;
        }
    }
}

using System.Buffers.Binary;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Moq;

namespace GabineteFlow.Api.Integration.Tests;

public sealed class OnlineBookingPhotoHttpTests
{
    private static readonly Guid Person = Guid.NewGuid();

    [Theory]
    [InlineData("Reception", true, true)]
    [InlineData("Practitioner", true, true)]
    [InlineData("Admin", false, true)]
    [InlineData("Admin", true, false)]
    public async Task Access_role_module_and_revocation_are_checked_before_reading_photos(
        string role,
        bool licensed,
        bool access
    )
    {
        using var root = new ControllerTests.ControllerFactory();
        var photos = new Mock<IOnlineBookingPhotoRepository>(MockBehavior.Strict);
        using var factory = Configure(root, photos, role, licensed, access);
        using var client = Client(factory, role);
        using var result = await client.GetAsync($"/api/online-booking/practitioners/{Person}/photo");
        Assert.Equal(HttpStatusCode.Forbidden, result.StatusCode);
        photos.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Other_clinic_person_returns_404_and_put_without_csrf_is_rejected()
    {
        using var root = new ControllerTests.ControllerFactory();
        var photos = new Mock<IOnlineBookingPhotoRepository>(MockBehavior.Strict);
        photos
            .Setup(x => x.PractitionerExistsAsync(root.ClinicId, Person, It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);
        using var factory = Configure(root, photos);
        using var client = Client(factory);
        using var get = await client.GetAsync($"/api/online-booking/practitioners/{Person}/photo");
        Assert.Equal(HttpStatusCode.NotFound, get.StatusCode);
        using var put = await client.PutAsJsonAsync(
            $"/api/online-booking/practitioners/{Person}/photo",
            new SaveOnlineBookingPhoto(null, false, true, 0)
        );
        Assert.Equal(HttpStatusCode.BadRequest, put.StatusCode);
        photos.Verify(
            x => x.GetAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()),
            Times.Never
        );
    }

    [Fact]
    public async Task Admin_reads_and_writes_only_the_authorized_clinic_and_receives_no_store()
    {
        using var root = new ControllerTests.ControllerFactory();
        var photos = new Mock<IOnlineBookingPhotoRepository>(MockBehavior.Strict);
        photos
            .Setup(x => x.PractitionerExistsAsync(root.ClinicId, Person, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        photos
            .Setup(x => x.GetAsync(root.ClinicId, Person, It.IsAny<CancellationToken>()))
            .ReturnsAsync((OnlineBookingPhoto?)null);
        photos
            .Setup(x =>
                x.SaveAsync(
                    It.Is<OnlineBookingPhoto>(p =>
                        p.ClinicId == root.ClinicId && p.PractitionerId == Person && !p.Published
                    ),
                    true,
                    new ClinicContext(root.ClinicId, "actor"),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(Task.CompletedTask);
        using var factory = Configure(root, photos);
        using var client = Client(factory);
        using var get = await client.GetAsync($"/api/online-booking/practitioners/{Person}/photo");
        Assert.Equal(HttpStatusCode.OK, get.StatusCode);
        Assert.True(get.Headers.CacheControl!.NoStore);
        var csrf = await client.GetFromJsonAsync<JsonElement>("/api/auth/csrf");
        using var request = new HttpRequestMessage(
            HttpMethod.Put,
            $"/api/online-booking/practitioners/{Person}/photo"
        )
        {
            Content = JsonContent.Create(new SaveOnlineBookingPhoto(null, false, true, 0)),
        };
        request.Headers.Add("X-CSRF-TOKEN", csrf.GetProperty("token").GetString());
        using var put = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        var saved = await put.Content.ReadFromJsonAsync<OnlineBookingPhotoView>();
        Assert.False(saved!.Published);
        Assert.Equal(1, saved.Version);
    }

    [Theory]
    [InlineData(true, true, true, true, HttpStatusCode.OK)]
    [InlineData(false, true, true, true, HttpStatusCode.NotFound)]
    [InlineData(true, false, true, true, HttpStatusCode.NotFound)]
    [InlineData(true, true, false, true, HttpStatusCode.NotFound)]
    [InlineData(true, true, true, false, HttpStatusCode.NotFound)]
    public async Task Public_image_requires_current_licence_publication_and_bookable_person(
        bool licensed,
        bool published,
        bool bookable,
        bool enabled,
        HttpStatusCode expected
    )
    {
        using var root = new ControllerTests.ControllerFactory();
        var photos = new Mock<IOnlineBookingPhotoRepository>(MockBehavior.Strict);
        var photo = new OnlineBookingPhoto(root.ClinicId, Person);
        photo.Update([137, 80, 78, 71], published);
        photos
            .Setup(x => x.GetAsync(root.ClinicId, Person, It.IsAny<CancellationToken>()))
            .ReturnsAsync(photo);
        var booking = new Mock<IOnlineBookingRepository>(MockBehavior.Strict);
        var settings = new OnlineBookingSettings(root.ClinicId, "gabinete");
        var service = Guid.NewGuid();
        settings.Update(enabled, "gabinete", 0, 30, [service], null);
        booking
            .Setup(x => x.FindPublicAccessBySlugAsync("gabinete", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PublicBookingTarget(root.ClinicId, root.ClinicId));
        booking
            .Setup(x => x.GetSettingsAsync(root.ClinicId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(settings);
        booking
            .Setup(x => x.GetProfileAsync(root.ClinicId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((PublicProfile?)null);
        booking
            .Setup(x => x.GetClinicAsync(root.ClinicId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(("Gabinete", "Europe/Lisbon"));
        booking
            .Setup(x =>
                x.ListServicesAsync(
                    root.ClinicId,
                    It.IsAny<IReadOnlyList<Guid>>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync([new PublicService(service, "Consulta", 30)]);
        booking
            .Setup(x => x.GetVisiblePublicPhotoAsync(root.ClinicId, Person, It.IsAny<CancellationToken>()))
            .ReturnsAsync(bookable && published ? photo.Png : null);
        var modules = new Mock<IOrganizationModules>();
        modules
            .Setup(x =>
                x.HasModuleAsync(root.ClinicId, OnlineBookingModule.Code, It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(licensed);
        using var factory = Configure(root, photos)
            .WithWebHostBuilder(builder =>
                builder.ConfigureTestServices(services =>
                {
                    services.RemoveAll<IOnlineBookingRepository>();
                    services.AddSingleton(booking.Object);
                    services.RemoveAll<IOrganizationModules>();
                    services.AddSingleton(modules.Object);
                })
            );
        using var client = Client(factory);
        using var result = await client.GetAsync($"/api/public/booking/gabinete/images/{Person}");
        Assert.Equal(expected, result.StatusCode);
        booking.Verify(
            x => x.ListBookablePractitionersAsync(root.ClinicId, It.IsAny<CancellationToken>()),
            Times.Never
        );
        booking.Verify(
            x => x.ListPublishedEquipmentForBookingAsync(root.ClinicId, It.IsAny<CancellationToken>()),
            Times.Never
        );
        if (expected == HttpStatusCode.OK)
        {
            Assert.Equal("image/png", result.Content.Headers.ContentType!.MediaType);
            Assert.True(result.Headers.CacheControl!.NoStore);
            Assert.Equal("nosniff", result.Headers.GetValues("X-Content-Type-Options").Single());
        }
    }

    [Theory]
    [InlineData("Reception", true, true)]
    [InlineData("Practitioner", true, true)]
    [InlineData("Admin", false, true)]
    [InlineData("Admin", true, false)]
    public async Task Equipment_access_role_module_and_revocation_are_checked_before_reading_photos(
        string role,
        bool licensed,
        bool access
    )
    {
        using var root = new ControllerTests.ControllerFactory();
        var photos = new Mock<IOnlineBookingPhotoRepository>(MockBehavior.Strict);
        using var factory = Configure(root, photos, role, licensed, access);
        using var client = Client(factory, role);
        using var result = await client.GetAsync($"/api/online-booking/equipment/{Guid.NewGuid()}/photo");
        Assert.Equal(HttpStatusCode.Forbidden, result.StatusCode);
        photos.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Equipment_photo_contract_uses_equipment_id_and_rejects_other_kinds_of_ids()
    {
        var equipment = Guid.NewGuid();
        var practitioner = Guid.NewGuid();
        var foreign = Guid.NewGuid();
        using var root = new ControllerTests.ControllerFactory();
        var photos = new Mock<IOnlineBookingPhotoRepository>(MockBehavior.Strict);
        photos
            .Setup(x =>
                x.EquipmentExistsAsync(root.ClinicId, It.IsAny<Guid>(), It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(false);
        photos
            .Setup(x => x.EquipmentExistsAsync(root.ClinicId, equipment, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        photos
            .Setup(x => x.GetAsync(root.ClinicId, equipment, It.IsAny<CancellationToken>()))
            .ReturnsAsync((OnlineBookingPhoto?)null);
        using var factory = Configure(root, photos);
        using var client = Client(factory);

        using var get = await client.GetAsync($"/api/online-booking/equipment/{equipment}/photo");
        Assert.Equal(HttpStatusCode.OK, get.StatusCode);
        Assert.True(get.Headers.CacheControl!.NoStore);
        using var document = JsonDocument.Parse(await get.Content.ReadAsStringAsync());
        var view = document.RootElement;
        Assert.Equal(equipment, view.GetProperty("equipmentId").GetGuid());
        Assert.Equal(JsonValueKind.Null, view.GetProperty("pngBase64").ValueKind);
        Assert.False(view.GetProperty("published").GetBoolean());
        Assert.Equal(0, view.GetProperty("version").GetInt32());
        Assert.False(view.TryGetProperty("practitionerId", out _));

        // A practitioner id and another clinic's equipment are out of scope: both answer 404.
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await client.GetAsync($"/api/online-booking/equipment/{practitioner}/photo")).StatusCode
        );
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await client.GetAsync($"/api/online-booking/equipment/{foreign}/photo")).StatusCode
        );
    }

    [Fact]
    public async Task Equipment_photo_put_without_csrf_is_rejected()
    {
        using var root = new ControllerTests.ControllerFactory();
        var photos = new Mock<IOnlineBookingPhotoRepository>(MockBehavior.Strict);
        using var factory = Configure(root, photos);
        using var client = Client(factory);
        using var put = await client.PutAsJsonAsync(
            $"/api/online-booking/equipment/{Guid.NewGuid()}/photo",
            new SaveOnlineBookingPhoto(null, false, true, 0)
        );
        Assert.Equal(HttpStatusCode.BadRequest, put.StatusCode);
        photos.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Equipment_photo_save_rejects_stale_versions()
    {
        var equipment = Guid.NewGuid();
        using var root = new ControllerTests.ControllerFactory();
        var photos = new Mock<IOnlineBookingPhotoRepository>(MockBehavior.Strict);
        photos
            .Setup(x => x.EquipmentExistsAsync(root.ClinicId, equipment, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        photos
            .Setup(x => x.GetAsync(root.ClinicId, equipment, It.IsAny<CancellationToken>()))
            .ReturnsAsync((OnlineBookingPhoto?)null);
        using var factory = Configure(root, photos);
        using var client = Client(factory);
        var csrf = await client.GetFromJsonAsync<JsonElement>("/api/auth/csrf");
        using var request = new HttpRequestMessage(
            HttpMethod.Put,
            $"/api/online-booking/equipment/{equipment}/photo"
        )
        {
            Content = JsonContent.Create(new SaveOnlineBookingPhoto(null, false, false, 1)),
        };
        request.Headers.Add("X-CSRF-TOKEN", csrf.GetProperty("token").GetString());
        using var put = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.PreconditionFailed, put.StatusCode);
    }

    [Fact]
    public async Task Equipment_photo_publish_then_remove_controls_the_public_image()
    {
        var equipment = Guid.NewGuid();
        using var root = new ControllerTests.ControllerFactory();
        var photos = new Mock<IOnlineBookingPhotoRepository>(MockBehavior.Strict);
        OnlineBookingPhoto? stored = null;
        photos
            .Setup(x => x.EquipmentExistsAsync(root.ClinicId, equipment, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        photos
            .Setup(x => x.GetAsync(root.ClinicId, equipment, It.IsAny<CancellationToken>()))
            .Returns((Guid _, Guid _, CancellationToken _) => Task.FromResult(stored));
        photos
            .Setup(x =>
                x.SaveAsync(
                    It.Is<OnlineBookingPhoto>(p =>
                        p.ClinicId == root.ClinicId && p.PractitionerId == equipment
                    ),
                    It.IsAny<bool>(),
                    new ClinicContext(root.ClinicId, "actor"),
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback<OnlineBookingPhoto, bool, ClinicContext, CancellationToken>(
                (photo, _, _, _) => stored = photo
            )
            .Returns(Task.CompletedTask);

        var booking = new Mock<IOnlineBookingRepository>(MockBehavior.Strict);
        var settings = new OnlineBookingSettings(root.ClinicId, "gabinete");
        settings.Update(true, "gabinete", 0, 30, [Guid.NewGuid()], null);
        booking
            .Setup(x => x.FindPublicAccessBySlugAsync("gabinete", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PublicBookingTarget(root.ClinicId, root.ClinicId));
        booking
            .Setup(x => x.GetSettingsAsync(root.ClinicId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(settings);
        booking
            .Setup(x => x.GetVisiblePublicPhotoAsync(root.ClinicId, equipment, It.IsAny<CancellationToken>()))
            .Returns(
                (Guid _, Guid _, CancellationToken _) =>
                    Task.FromResult(stored is { Published: true, Png.Length: > 0 } ? stored.Png : null)
            );
        var modules = new Mock<IOrganizationModules>();
        modules
            .Setup(x =>
                x.HasModuleAsync(root.ClinicId, OnlineBookingModule.Code, It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(true);
        using var factory = Configure(root, photos)
            .WithWebHostBuilder(builder =>
                builder.ConfigureTestServices(services =>
                {
                    services.RemoveAll<IOnlineBookingRepository>();
                    services.AddSingleton(booking.Object);
                    services.RemoveAll<IOrganizationModules>();
                    services.AddSingleton(modules.Object);
                })
            );
        using var client = Client(factory);
        var csrf = await client.GetFromJsonAsync<JsonElement>("/api/auth/csrf");

        async Task<HttpResponseMessage> PutPhoto(SaveOnlineBookingPhoto body)
        {
            using var request = new HttpRequestMessage(
                HttpMethod.Put,
                $"/api/online-booking/equipment/{equipment}/photo"
            )
            {
                Content = JsonContent.Create(body),
            };
            request.Headers.Add("X-CSRF-TOKEN", csrf.GetProperty("token").GetString());
            return await client.SendAsync(request);
        }

        using var published = await PutPhoto(new SaveOnlineBookingPhoto(Png(2, 2), true, false, 0));
        Assert.Equal(HttpStatusCode.OK, published.StatusCode);
        using var savedDocument = JsonDocument.Parse(await published.Content.ReadAsStringAsync());
        var saved = savedDocument.RootElement;
        Assert.Equal(equipment, saved.GetProperty("equipmentId").GetGuid());
        Assert.False(saved.TryGetProperty("practitionerId", out _));
        Assert.True(saved.GetProperty("published").GetBoolean());
        Assert.Equal(1, saved.GetProperty("version").GetInt32());

        using var image = await client.GetAsync($"/api/public/booking/gabinete/images/{equipment}");
        Assert.Equal(HttpStatusCode.OK, image.StatusCode);
        Assert.Equal("image/png", image.Content.Headers.ContentType!.MediaType);

        using var removed = await PutPhoto(new SaveOnlineBookingPhoto(null, false, true, 1));
        Assert.Equal(HttpStatusCode.OK, removed.StatusCode);
        using var removedDocument = JsonDocument.Parse(await removed.Content.ReadAsStringAsync());
        Assert.False(removedDocument.RootElement.GetProperty("published").GetBoolean());
        Assert.Equal(2, removedDocument.RootElement.GetProperty("version").GetInt32());

        using var gone = await client.GetAsync($"/api/public/booking/gabinete/images/{equipment}");
        Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
    }

    private static string Png(uint width, uint height)
    {
        var ihdr = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(ihdr, width);
        BinaryPrimitives.WriteUInt32BigEndian(ihdr.AsSpan(4), height);
        ihdr[8] = 8;
        ihdr[9] = 6;
        var stride = checked((int)width * 4 + 1);
        var pixels = new byte[stride * (int)height];
        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.SmallestSize, true))
            zlib.Write(pixels);
        using var output = new MemoryStream();
        output.Write([137, 80, 78, 71, 13, 10, 26, 10]);
        Chunk(output, "IHDR", ihdr);
        Chunk(output, "IDAT", compressed.ToArray());
        Chunk(output, "IEND", []);
        return Convert.ToBase64String(output.ToArray());
    }

    private static void Chunk(Stream output, string type, byte[] bytes)
    {
        Span<byte> number = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(number, bytes.Length);
        output.Write(number);
        var payload = System.Text.Encoding.ASCII.GetBytes(type).Concat(bytes).ToArray();
        output.Write(payload);
        uint checksum = 0xffffffff;
        foreach (var value in payload)
        {
            checksum ^= value;
            for (var i = 0; i < 8; i++)
                checksum = (checksum & 1) != 0 ? 0xedb88320 ^ (checksum >> 1) : checksum >> 1;
        }
        BinaryPrimitives.WriteUInt32BigEndian(number, ~checksum);
        output.Write(number);
    }

    private static WebApplicationFactory<Program> Configure(
        ControllerTests.ControllerFactory root,
        Mock<IOnlineBookingPhotoRepository> photos,
        string role = "Admin",
        bool licensed = true,
        bool access = true
    )
    {
        return root.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IOnlineBookingPhotoRepository>();
                services.AddSingleton(photos.Object);
                var rights = new Mock<IEstablishmentAccessService>();
                rights
                    .Setup(x =>
                        x.ResolveContextAsync("actor", It.IsAny<Guid?>(), It.IsAny<CancellationToken>())
                    )
                    .ReturnsAsync(
                        new EstablishmentAccessResult(
                            access
                                ? EstablishmentAccessStatus.Authorized
                                : EstablishmentAccessStatus.Forbidden,
                            access
                                ? new EstablishmentExecutionContext(
                                    root.ClinicId,
                                    root.ClinicId,
                                    "actor",
                                    role,
                                    licensed
                                        ? new HashSet<string> { "Core", "OnlineBooking" }
                                        : new HashSet<string> { "Core" }
                                )
                                : null
                        )
                    );
                services.RemoveAll<IEstablishmentAccessService>();
                services.AddSingleton(rights.Object);
            })
        );
    }

    private static HttpClient Client(WebApplicationFactory<Program> factory, string role = "Admin")
    {
        var client = factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                AllowAutoRedirect = false,
            }
        );
        client.DefaultRequestHeaders.Add("X-Test-Role", role);
        return client;
    }
}

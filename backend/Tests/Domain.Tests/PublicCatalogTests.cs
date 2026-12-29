using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Domain.Tests;

public sealed class PublicCatalogTests
{
    private static readonly Guid Clinic = Guid.NewGuid();

    [Fact]
    public void Service_activation_toggles_and_bumps_the_version()
    {
        var service = new Service(Clinic, "Consulta", 30, 20);
        service.Deactivate();
        Assert.False(service.Active);
        Assert.Equal(2, service.Version);
        service.Activate();
        Assert.True(service.Active);
        Assert.Equal(3, service.Version);
    }

    [Fact]
    public void Service_description_is_trimmed_optional_multiline_and_limited()
    {
        var service = new Service(Clinic, "Consulta", 30, 20, description: "  Primeira linha\nSegunda  ");
        Assert.Equal("Primeira linha\nSegunda", service.Description);
        service.Update("Consulta", 30, 20, null, null, "   ");
        Assert.Null(service.Description);
        service.Update("Consulta", 30, 20, null, null, new string('a', Service.DescriptionMaxLength));
        Assert.Equal(Service.DescriptionMaxLength, service.Description!.Length);
        var version = service.Version;
        Assert.Throws<DomainException>(() =>
            service.Update("Consulta", 30, 20, null, null, new string('a', Service.DescriptionMaxLength + 1))
        );
        Assert.Throws<DomainException>(() => service.Update("Consulta", 30, 20, null, null, "nul\0aqui"));
        Assert.Equal(version, service.Version);
    }

    [Fact]
    public void Older_service_update_keeps_the_description()
    {
        var service = new Service(Clinic, "Consulta", 30, 20, description: "Texto");
        service.Update("Consulta 2", 45, 25, null);
        Assert.Equal("Texto", service.Description);
    }

    [Fact]
    public void Catalog_type_archive_and_restore_bump_the_version_and_keep_the_description_on_rename()
    {
        var type = new CatalogType(Clinic, "Service", "Laser", " Tratamentos a laser ");
        Assert.True(type.Active);
        Assert.Equal("Tratamentos a laser", type.Description);
        type.SetActive(false);
        Assert.False(type.Active);
        Assert.Equal(2, type.Version);
        type.Rename("Laser médico");
        Assert.Equal("Tratamentos a laser", type.Description);
        type.SetActive(true);
        Assert.True(type.Active);
        Assert.Throws<DomainException>(() =>
            type.Update("Laser", new string('a', CatalogType.DescriptionMaxLength + 1))
        );
        Assert.Throws<DomainException>(() => type.Update("Laser", "linha\nquebrada"));
    }

    [Fact]
    public void Equipment_is_unpublished_by_default_and_old_updates_keep_publication()
    {
        var machine = new Equipment(Clinic, "Laser");
        Assert.False(machine.Published);
        machine.Update("Laser", true, true, "Depilação");
        Assert.True(machine.Published);
        machine.Update("Laser 2", true);
        Assert.True(machine.Published);
        Assert.Equal("Depilação", machine.PublicDescription);
        Assert.Throws<DomainException>(() =>
            machine.Update("Laser", true, true, new string('a', Equipment.PublicDescriptionMaxLength + 1))
        );
    }

    [Fact]
    public void Public_profile_defaults_and_first_save_version()
    {
        var profile = new PublicProfile(Clinic);
        Assert.Equal(0, profile.Version);
        Assert.True(profile.ShowServices);
        Assert.True(profile.ShowTeam);
        Assert.False(profile.ShowEquipment);
        Assert.True(profile.ShowContacts);
        Assert.Empty(profile.Highlights);
        Save(profile);
        Assert.Equal(1, profile.Version);
        Assert.Equal("Rua A", profile.AddressLine);
        Assert.Equal(["Estacionamento", "Acesso"], profile.Highlights);
    }

    [Theory]
    [InlineData("tagline", 121)]
    [InlineData("about", 2001)]
    [InlineData("address", 201)]
    [InlineData("postal", 21)]
    [InlineData("city", 101)]
    [InlineData("hours", 501)]
    public void Public_profile_rejects_long_fields(string field, int length)
    {
        var text = new string('a', length);
        var profile = new PublicProfile(Clinic);
        Assert.Throws<DomainException>(() =>
            profile.Update(
                field == "tagline" ? text : null,
                field == "about" ? text : null,
                field == "address" ? text : null,
                field == "postal" ? text : null,
                field == "city" ? text : null,
                null,
                null,
                field == "hours" ? text : null,
                [],
                true,
                true,
                false,
                true
            )
        );
        Assert.Equal(0, profile.Version);
    }

    [Theory]
    [InlineData("289 000 000", true)]
    [InlineData("+351 (289) 000-000", true)]
    [InlineData("ligue já", false)]
    [InlineData("+ - ( )", false)]
    [InlineData("1234567890123456789012345678901", false)]
    public void Public_profile_validates_the_business_phone(string phone, bool valid)
    {
        var profile = new PublicProfile(Clinic);

        void Act()
        {
            profile.Update(null, null, null, null, null, phone, null, null, [], true, true, false, true);
        }

        if (valid)
        {
            Act();
        }
        else
        {
            Assert.Throws<DomainException>(Act);
        }
    }

    [Theory]
    [InlineData("geral@example.invalid", true)]
    [InlineData("sem-arroba", false)]
    [InlineData("a@b", false)]
    public void Public_profile_validates_the_business_email(string email, bool valid)
    {
        var profile = new PublicProfile(Clinic);

        void Act()
        {
            profile.Update(null, null, null, null, null, null, email, null, [], true, true, false, true);
        }

        if (valid)
        {
            Act();
        }
        else
        {
            Assert.Throws<DomainException>(Act);
        }
    }

    [Fact]
    public void Public_profile_limits_highlights_count_and_length_and_rejects_blank_items()
    {
        var profile = new PublicProfile(Clinic);
        Assert.Throws<DomainException>(() => Highlights(profile, ["1", "2", "3", "4", "5", "6", "7"]));
        Assert.Throws<DomainException>(() => Highlights(profile, [new string('a', 81)]));
        Assert.Throws<DomainException>(() => Highlights(profile, ["  "]));
        Assert.Throws<DomainException>(() => Highlights(profile, ["tab\tinválido"]));
        Highlights(profile, ["1", "2", "3", "4", "5", " 6 "]);
        Assert.Equal("6", profile.Highlights[^1]);
    }

    private static void Highlights(PublicProfile profile, string[] items)
    {
        profile.Update(null, null, null, null, null, null, null, null, items, true, true, false, true);
    }

    private static void Save(PublicProfile profile)
    {
        profile.Update(
            " Cuidamos de si ",
            "Linha 1\nLinha 2",
            "Rua A",
            "8000-001",
            "Faro",
            "289000000",
            "geral@example.invalid",
            "Seg-Sex 9h-19h",
            ["Estacionamento", "Acesso"],
            true,
            true,
            true,
            true
        );
    }
}

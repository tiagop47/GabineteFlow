using System.Text.Json;
using GabineteFlow.Application.Dtos;

namespace GabineteFlow.Application.Tests.Unitarios;

// Older clients do not send the new fields; saving from them must not clear descriptions or unpublish machines.
public sealed class OmittedPublicFieldsTests
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    [Fact]
    public void Service_description_omitted_is_not_specified_and_null_clears()
    {
        var omitted = JsonSerializer.Deserialize<UpdateService>(
            """{"name":"Laser","durationMinutes":30,"price":40,"typeId":null,"version":1}""",
            Web
        )!;
        var cleared = JsonSerializer.Deserialize<UpdateService>(
            """{"name":"Laser","durationMinutes":30,"price":40,"typeId":null,"version":1,"description":null}""",
            Web
        )!;
        Assert.False(omitted.DescriptionSpecified);
        Assert.True(cleared.DescriptionSpecified);
        Assert.Null(cleared.Description);
    }

    [Fact]
    public void Equipment_publication_omitted_is_not_specified()
    {
        var omitted = JsonSerializer.Deserialize<UpdateEquipment>(
            """{"name":"Laser","active":true,"version":1}""",
            Web
        )!;
        var set = JsonSerializer.Deserialize<UpdateEquipment>(
            """{"name":"Laser","active":true,"version":1,"published":true,"publicDescription":"Depilação"}""",
            Web
        )!;
        Assert.False(omitted.PublishedSpecified);
        Assert.False(omitted.PublicDescriptionSpecified);
        Assert.True(set.PublishedSpecified);
        Assert.True(set.Published);
        Assert.Equal("Depilação", set.PublicDescription);
    }

    [Fact]
    public void Catalog_type_description_omitted_is_not_specified()
    {
        var omitted = JsonSerializer.Deserialize<UpdateCatalogType>("""{"name":"Laser","version":1}""", Web)!;
        Assert.False(omitted.DescriptionSpecified);
    }
}

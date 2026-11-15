using System.Text.Json;
using GabineteFlow.Application.Dtos;

namespace GabineteFlow.Application.Tests.Unitarios;

// Older clients do not send equipmentId; saving a service from them must not remove its machine.
public sealed class UpdateServiceEquipmentTests
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    [Fact]
    public void Omitted_machine_is_not_specified()
    {
        var request = JsonSerializer.Deserialize<UpdateService>(
            """{"name":"Laser","durationMinutes":30,"price":40,"typeId":null,"version":1}""",
            Web
        )!;

        Assert.False(request.EquipmentIdSpecified);
        Assert.Null(request.EquipmentId);
    }

    [Fact]
    public void Explicit_null_removes_and_a_value_selects_the_machine()
    {
        var machine = Guid.NewGuid();
        var removed = JsonSerializer.Deserialize<UpdateService>(
            """{"name":"Laser","durationMinutes":30,"price":40,"version":1,"equipmentId":null}""",
            Web
        )!;
        var selected = JsonSerializer.Deserialize<UpdateService>(
            $$"""{"name":"Laser","durationMinutes":30,"price":40,"version":1,"equipmentId":"{{machine}}"}""",
            Web
        )!;

        Assert.True(removed.EquipmentIdSpecified);
        Assert.Null(removed.EquipmentId);
        Assert.True(selected.EquipmentIdSpecified);
        Assert.Equal(machine, selected.EquipmentId);
    }
}

using GabineteFlow.Admin.Api.Controllers;
using Microsoft.AspNetCore.Mvc;

namespace GabineteFlow.Admin.Tests.Services;

public sealed class AdminControllerArchitectureTests
{
    [Fact]
    public void Controllers_do_not_receive_repositories_or_persistence_implementations()
    {
        var controllers = typeof(AdminControllerBase)
            .Assembly.GetTypes()
            .Where(t => !t.IsAbstract && typeof(ControllerBase).IsAssignableFrom(t));
        foreach (var controller in controllers)
        foreach (var parameter in controller.GetConstructors().SelectMany(x => x.GetParameters()))
        {
            var type = parameter.ParameterType;
            Assert.False(
                type.Name.Contains("Repository", StringComparison.Ordinal),
                $"{controller.Name}: {type.Name}"
            );
            Assert.False(
                type.Namespace?.Contains(".Persistence", StringComparison.Ordinal) == true,
                $"{controller.Name}: {type.Name}"
            );
            Assert.False(
                type.Name.EndsWith("DbContext", StringComparison.Ordinal),
                $"{controller.Name}: {type.Name}"
            );
        }
    }
}

using GabineteFlow.Application.Abstractions;
using GabineteFlow.Communications;
using GabineteFlow.Domain.Commercial;
using Moq;

namespace GabineteFlow.Application.Tests.Unitarios;

public sealed class CommunicationsLicensingTests
{
    [Theory]
    [InlineData("sms", true, true)]
    [InlineData("email", true, true)]
    [InlineData("sms", false, false)]
    [InlineData("email", false, false)]
    [InlineData("unknown", true, false)]
    public async Task Channels_use_the_communications_license(string channel, bool licensed, bool expected)
    {
        var organizationId = Guid.NewGuid();
        var modules = new Mock<IOrganizationModules>(MockBehavior.Strict);
        modules
            .Setup(m => m.HasModuleAsync(organizationId, ModuleCatalog.Communications, default))
            .ReturnsAsync(licensed);
        var type = typeof(Api.DependencyInjection).Assembly.GetType(
            "GabineteFlow.Api.CommunicationsLicensing",
            true
        )!;
        var licensing = (ICommunicationsLicensing)Activator.CreateInstance(type, modules.Object)!;

        Assert.Equal(expected, await licensing.IsChannelLicensedAsync(organizationId, channel, default));
        modules.Verify(
            m => m.HasModuleAsync(organizationId, ModuleCatalog.Communications, default),
            channel == "unknown" ? Times.Never() : Times.Once()
        );
        modules.VerifyNoOtherCalls();
    }
}

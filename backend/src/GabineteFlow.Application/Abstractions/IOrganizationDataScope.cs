namespace GabineteFlow.Application.Abstractions;

public interface IOrganizationDataScope
{
    IDisposable BeginSystem();
    IDisposable BeginOrganization(Guid organizationId);
}

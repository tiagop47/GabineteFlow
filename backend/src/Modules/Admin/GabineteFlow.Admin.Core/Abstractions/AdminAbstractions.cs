namespace GabineteFlow.Admin.Core.Abstractions;

/// <summary>
/// Contrato composto de persistência para a administração central (Control Plane).
/// Novos consumidores devem injetar os contratos segregados específicos (ISP) definidos em
/// <c>SegregatedAdminRepositoryInterfaces.cs</c>.
/// </summary>
public interface IAdminRepository
    : IAdminOrganizationRepository,
        IAdminSubscriptionRepository,
        IAdminAuthorizationRepository,
        IAdminAuditRepository,
        IAdminIntegrationRepository,
        IAdminTransactionRunner,
        IAdminTelemetryRepository;

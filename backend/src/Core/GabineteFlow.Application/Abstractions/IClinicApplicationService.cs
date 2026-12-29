namespace GabineteFlow.Application.Abstractions;

/// <summary>
///     Composed facade over the segregated subdomain application contracts.
///     New consumers and controllers should inject the narrow subdomain interface(s) they actually require (ISP).
/// </summary>
public interface IClinicApplicationService
    : IWorkspaceCatalogApplicationService,
        IPatientApplicationService,
        IXdCustomerApplicationService,
        IAppointmentApplicationService,
        ICashRegisterApplicationService,
        IClinicalRecordsApplicationService,
        IReportsApplicationService;

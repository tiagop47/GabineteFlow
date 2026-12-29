using GabineteFlow.Scheduling.Abstractions;

namespace GabineteFlow.Application.Abstractions;

/// <summary>
///     Contrato composto do repositório operacional do GabineteFlow (Tenant Plane).
///     Novos serviços devem injetar a interface segregada específica em
///     <see cref="IWorkspaceCatalogRepository" />, <see cref="IPatientRepository" />,
///     <see cref="ICashRegisterRepository" />, <see cref="IClinicalRecordsRepository" />,
///     <see cref="IReportsRepository" /> ou <see cref="IAppointmentRepository" />.
/// </summary>
public interface IClinicRepository
    : IAppointmentRepository,
        IWorkspaceCatalogRepository,
        IPatientRepository,
        ICashRegisterRepository,
        IClinicalRecordsRepository,
        IReportsRepository;

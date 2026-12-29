using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;

namespace GabineteFlow.Scheduling.Abstractions;

/// <summary>Validated UTC instants in request order. Service defaults are resolved at booking time.</summary>
public sealed record AppointmentSeriesPlan(
    Guid PatientId,
    Guid ServiceId,
    Guid PractitionerId,
    IReadOnlyList<DateTimeOffset> StartsAt,
    int? DurationMinutes,
    decimal? ExpectedPrice,
    string? AdministrativeNotes
);

// Implementations must enforce tenant scope and persist booking, idempotency and audit atomically.
public interface IAppointmentRepository
{
    Task<AppointmentSeriesPreviewResponse> PreviewSeriesAsync(
        ClinicContext context,
        PreviewAppointmentSeriesRequest request,
        CancellationToken ct
    );

    Task<CreatedAppointmentSeries> ScheduleSeriesAsync(
        ClinicContext context,
        ScheduleAppointmentSeriesRequest request,
        string key,
        CancellationToken ct
    );

    // The application passes the parsed plan directly, avoiding a second validation and parse.
    Task<AppointmentSeriesPreviewResponse> PreviewAppointmentSeriesAsync(
        ClinicContext context,
        AppointmentSeriesPlan plan,
        CancellationToken ct
    );

    Task<CreatedAppointmentSeries> AddAppointmentSeriesAsync(
        ClinicContext context,
        AppointmentSeriesPlan plan,
        string key,
        string hash,
        CancellationToken ct
    );

    /// <summary>
    /// Procura um paciente pelo seu identificador único, garantindo o isolamento pelo gabinete.
    /// </summary>
    /// <param name="clinic">Identificador do gabinete.</param>
    /// <param name="id">Identificador único do paciente.</param>
    /// <param name="ct">Token de cancelamento.</param>
    /// <returns>Entidade <see cref="Patient"/> se pertencer ao gabinete, ou <c>null</c>.</returns>
    Task<Patient?> GetPatientAsync(Guid clinic, Guid id, CancellationToken ct);

    /// <summary>
    /// Procura um serviço específico pertencente ao gabinete.
    /// </summary>
    /// <param name="clinic">Identificador do gabinete.</param>
    /// <param name="id">Identificador único do serviço.</param>
    /// <param name="ct">Token de cancelamento.</param>
    /// <returns>Entidade <see cref="Service"/> se encontrada, ou <c>null</c>.</returns>
    Task<Service?> GetServiceAsync(Guid clinic, Guid id, CancellationToken ct);

    /// <summary>
    /// Procura um profissional de saúde específico pertencente ao gabinete.
    /// </summary>
    /// <param name="clinic">Identificador do gabinete.</param>
    /// <param name="id">Identificador único do profissional.</param>
    /// <param name="ct">Token de cancelamento.</param>
    /// <returns>Entidade <see cref="Practitioner"/> se encontrada, ou <c>null</c>.</returns>
    Task<Practitioner?> GetPractitionerAsync(Guid clinic, Guid id, CancellationToken ct);

    /// <summary>
    /// Verifica se uma requisição com a mesma chave de idempotência já foi processada anteriormente.
    /// Garante que chamadas duplicadas por falhas de rede devolvam a mesma resposta original.
    /// </summary>
    /// <param name="context">Contexto da clínica executora.</param>
    /// <param name="key">Chave de idempotência (enviada no cabeçalho Idempotency-Key).</param>
    /// <param name="hash">Hash SHA-256 do corpo da requisição (previne alteração do payload).</param>
    /// <param name="ct">Token de cancelamento.</param>
    /// <returns>Resultado da marcação original se já processada, ou <c>null</c> se for a primeira vez.</returns>
    Task<CreatedAppointment?> ReplayAsync(
        ClinicContext context,
        string key,
        string hash,
        CancellationToken ct
    );

    /// <summary>
    /// Carrega os participantes sob lock transacional, constrói e persiste uma nova marcação de consulta
    /// juntamente com o registo de idempotência e a entrada de auditoria.
    /// </summary>
    /// <param name="context">Contexto da clínica executora.</param>
    /// <param name="patientId">Identificador único do paciente.</param>
    /// <param name="serviceId">Identificador único do serviço.</param>
    /// <param name="practitionerId">Identificador único do profissional.</param>
    /// <param name="key">Chave de idempotência associada.</param>
    /// <param name="hash">Hash do payload associado.</param>
    /// <param name="build">Fábrica de domínio executada sobre as entidades relidas sob lock.</param>
    /// <param name="ct">Token de cancelamento.</param>
    /// <returns>Dados consolidados da consulta criada.</returns>
    Task<CreatedAppointment> AddAppointmentAsync(
        ClinicContext context,
        Guid patientId,
        Guid serviceId,
        Guid practitionerId,
        string key,
        string hash,
        Func<Patient, Service, Practitioner, Appointment> build,
        CancellationToken ct
    );

    /// <summary>
    /// Aprova atomicamente um pedido online, opcionalmente trocando para uma ficha de paciente existente
    /// e desativando o duplicado não verificado na mesma transação sob lock determinístico.
    /// </summary>
    Task<AppointmentView> ApproveOnlineAppointmentAsync(
        ClinicContext context,
        Guid id,
        int version,
        Guid? existingPatientId,
        CancellationToken ct
    );

    /// <summary>
    /// Obtém a projeção detalhada de uma consulta, incluindo nomes do paciente, profissional e serviço.
    /// </summary>
    /// <param name="clinic">Identificador do gabinete.</param>
    /// <param name="id">Identificador único da consulta.</param>
    /// <param name="ct">Token de cancelamento.</param>
    /// <returns>Projeção <see cref="AppointmentView"/> se encontrada, ou <c>null</c>.</returns>
    Task<AppointmentView?> GetAppointmentAsync(Guid clinic, Guid id, CancellationToken ct);

    /// <summary>
    /// Lista as consultas agendadas num intervalo temporal no fuso horário do gabinete,
    /// com filtro opcional por paciente.
    /// </summary>
    /// <param name="clinic">Identificador do gabinete.</param>
    /// <param name="from">Início do intervalo temporal.</param>
    /// <param name="to">Fim do intervalo temporal.</param>
    /// <param name="patient">Identificador opcional de paciente.</param>
    /// <param name="ct">Token de cancelamento.</param>
    /// <returns>Lista de consultas marcadas no intervalo.</returns>
    Task<IReadOnlyList<AppointmentView>> ListAppointmentsAsync(
        Guid clinic,
        DateTimeOffset from,
        DateTimeOffset to,
        Guid? patient,
        CancellationToken ct
    );

    /// <summary>
    /// Atualiza uma consulta médica com verificação de concorrência otimista (versão inteira)
    /// e registo na pista de auditoria.
    /// </summary>
    /// <param name="context">Contexto da clínica executora.</param>
    /// <param name="id">Identificador da consulta.</param>
    /// <param name="version">Versão concorrente esperada.</param>
    /// <param name="update">Ação de mutação a aplicar sobre a entidade de domínio.</param>
    /// <param name="action">Nome da ação para registo de auditoria (ex.: "Cancelled", "Rescheduled").</param>
    /// <param name="ct">Token de cancelamento.</param>
    /// <returns>Projeção atualizada da consulta com versão incrementada.</returns>
    Task<AppointmentView> UpdateAppointmentAsync(
        ClinicContext context,
        Guid id,
        int version,
        Action<Appointment> update,
        string action,
        CancellationToken ct
    );

    /// <summary>
    /// Reagenda uma marcação (data/hora, duração e opcionalmente profissional) sob locks determinísticos,
    /// verificando versão otimista, elegibilidade do profissional, sobreposições, deslocação e auditoria.
    /// </summary>
    Task<AppointmentView> RescheduleAppointmentAsync(
        ClinicContext context,
        Guid id,
        int version,
        DateTimeOffset startsAt,
        int durationMinutes,
        Guid? practitionerId,
        CancellationToken ct
    );
}

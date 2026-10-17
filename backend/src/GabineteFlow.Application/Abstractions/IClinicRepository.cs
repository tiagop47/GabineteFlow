using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;

namespace GabineteFlow.Application.Abstractions;

/// <summary>
/// Contrato do repositório operacional do GabineteFlow (Tenant Plane).
/// Implementa as consultas e mutações isoladas por gabinete (ClinicId),
/// garantindo integridade referencial, concorrência otimista, idempotência e registo de auditoria.
/// </summary>
public interface IClinicRepository
{
    // =========================================================================
    // Paginação Operacional
    // =========================================================================

    /// <summary>
    /// Consulta paginada de pacientes de um gabinete, com ordenação estável por nome e ID.
    /// </summary>
    /// <param name="clinic">Identificador único do gabinete.</param>
    /// <param name="query">Termo de pesquisa (nome, NIF, telefone).</param>
    /// <param name="page">Número da página (1-based).</param>
    /// <param name="pageSize">Quantidade de registos por página.</param>
    /// <param name="ct">Token de cancelamento.</param>
    /// <returns>Página de entidades <see cref="Patient"/>.</returns>
    Task<PagedResult<Patient>> PatientsPageAsync(Guid clinic, string query, int page, int pageSize, CancellationToken ct);

    /// <summary>
    /// Consulta paginada do catálogo de serviços do gabinete.
    /// </summary>
    /// <param name="clinic">Identificador do gabinete.</param>
    /// <param name="query">Termo de filtro por nome do serviço.</param>
    /// <param name="page">Número da página.</param>
    /// <param name="pageSize">Quantidade de registos por página.</param>
    /// <param name="ct">Token de cancelamento.</param>
    /// <returns>Página de entidades <see cref="Service"/>.</returns>
    Task<PagedResult<Service>> ServicesPageAsync(Guid clinic, string query, int page, int pageSize, CancellationToken ct);

    /// <summary>
    /// Consulta paginada dos profissionais de saúde do gabinete.
    /// </summary>
    /// <param name="clinic">Identificador do gabinete.</param>
    /// <param name="query">Termo de filtro por nome do profissional.</param>
    /// <param name="page">Número da página.</param>
    /// <param name="pageSize">Quantidade de registos por página.</param>
    /// <param name="ct">Token de cancelamento.</param>
    /// <returns>Página de entidades <see cref="Practitioner"/>.</returns>
    Task<PagedResult<Practitioner>> PractitionersPageAsync(Guid clinic, string query, int page, int pageSize, CancellationToken ct);

    // =========================================================================
    // Definições do Gabinete (Workspace)
    // =========================================================================

    /// <summary>
    /// Obtém as definições do gabinete (nome e fuso horário).
    /// </summary>
    /// <param name="clinic">Identificador do gabinete.</param>
    /// <param name="ct">Token de cancelamento.</param>
    /// <returns>Projeção <see cref="WorkspaceView"/> com os dados atuais.</returns>
    Task<WorkspaceView> GetWorkspaceAsync(Guid clinic, CancellationToken ct);

    /// <summary>
    /// Atualiza as definições do gabinete e regista a auditoria correspondente.
    /// </summary>
    /// <param name="context">Contexto da clínica com o utilizador autor.</param>
    /// <param name="request">Novos dados de workspace.</param>
    /// <param name="ct">Token de cancelamento.</param>
    /// <returns>Projeção do workspace atualizado.</returns>
    Task<WorkspaceView> UpdateWorkspaceAsync(ClinicContext context, UpdateWorkspace request, CancellationToken ct);

    // =========================================================================
    // Pacientes e Ligações Externas XD
    // =========================================================================

    /// <summary>
    /// Procura um paciente pelo seu identificador único, garantindo o isolamento pelo gabinete.
    /// </summary>
    /// <param name="clinic">Identificador do gabinete.</param>
    /// <param name="id">Identificador único do paciente.</param>
    /// <param name="ct">Token de cancelamento.</param>
    /// <returns>Entidade <see cref="Patient"/> se pertencer ao gabinete, ou <c>null</c>.</returns>
    Task<Patient?> GetPatientAsync(Guid clinic, Guid id, CancellationToken ct);

    /// <summary>
    /// Executa uma pesquisa rápida por nome, telefone ou NIF para preenchimento de seletores.
    /// </summary>
    /// <param name="clinic">Identificador do gabinete.</param>
    /// <param name="query">Termo de pesquisa.</param>
    /// <param name="page">Página pretendida.</param>
    /// <param name="ct">Token de cancelamento.</param>
    /// <returns>Lista de pacientes encontrados.</returns>
    Task<IReadOnlyList<Patient>> SearchPatientsAsync(Guid clinic, string query, int page, CancellationToken ct);

    /// <summary>
    /// Persiste um novo paciente, opcionalmente com referência externa ao cliente XD e entrada de auditoria.
    /// </summary>
    /// <param name="patient">Entidade paciente a adicionar.</param>
    /// <param name="reference">Referência opcional para vínculo com cliente XD.</param>
    /// <param name="actor">Identificador do utilizador que realizou a ação.</param>
    /// <param name="ct">Token de cancelamento.</param>
    Task AddPatientAsync(Patient patient, ExternalCustomerReference? reference, string actor, CancellationToken ct);

    /// <summary>
    /// Obtém o conjunto de IDs numéricos de clientes XD já vinculados a pacientes deste gabinete.
    /// Utilizado para evitar importações em duplicado.
    /// </summary>
    /// <param name="clinic">Identificador do gabinete.</param>
    /// <param name="connectionId">Identificador da ligação XD.</param>
    /// <param name="ct">Token de cancelamento.</param>
    /// <returns>Conjunto de IDs de clientes já vinculados.</returns>
    Task<IReadOnlySet<int>> GetLinkedCustomerIdsAsync(Guid clinic, Guid connectionId, CancellationToken ct);

    /// <summary>
    /// Obtém o conjunto de chaves textuais de clientes XD já vinculados.
    /// </summary>
    /// <param name="clinic">Identificador do gabinete.</param>
    /// <param name="connectionId">Identificador da ligação XD.</param>
    /// <param name="ct">Token de cancelamento.</param>
    /// <returns>Conjunto de chaves de clientes já vinculados.</returns>
    Task<IReadOnlySet<string>> GetLinkedCustomerKeysAsync(Guid clinic, Guid connectionId, CancellationToken ct);

    /// <summary>
    /// Insere múltiplos pacientes e respetivas referências externas em lote (batch insert transacional).
    /// </summary>
    /// <param name="items">Lista de pares contendo paciente e referência externa.</param>
    /// <param name="actor">Identificador do utilizador executor.</param>
    /// <param name="ct">Token de cancelamento.</param>
    Task AddPatientsBatchAsync(IReadOnlyList<(Patient patient, ExternalCustomerReference reference)> items, string actor, CancellationToken ct);

    /// <summary>
    /// Obtém a referência externa XD associada a um paciente local.
    /// </summary>
    /// <param name="clinic">Identificador do gabinete.</param>
    /// <param name="patient">Identificador do paciente.</param>
    /// <param name="ct">Token de cancelamento.</param>
    /// <returns>Entidade <see cref="ExternalCustomerReference"/> se existir, ou <c>null</c>.</returns>
    Task<ExternalCustomerReference?> GetReferenceAsync(Guid clinic, Guid patient, CancellationToken ct);

    /// <summary>
    /// Cria ou atualiza o vínculo de um paciente local a um cliente externo do XD.
    /// </summary>
    /// <param name="reference">Referência com identificadores locais e remotos.</param>
    /// <param name="actor">Identificador do utilizador executor.</param>
    /// <param name="ct">Token de cancelamento.</param>
    Task LinkCustomerAsync(ExternalCustomerReference reference, string actor, CancellationToken ct);

    // =========================================================================
    // Serviços e Tratamentos
    // =========================================================================

    /// <summary>
    /// Procura um serviço específico pertencente ao gabinete.
    /// </summary>
    /// <param name="clinic">Identificador do gabinete.</param>
    /// <param name="id">Identificador único do serviço.</param>
    /// <param name="ct">Token de cancelamento.</param>
    /// <returns>Entidade <see cref="Service"/> se encontrada, ou <c>null</c>.</returns>
    Task<Service?> GetServiceAsync(Guid clinic, Guid id, CancellationToken ct);

    /// <summary>
    /// Lista todos os serviços ativos de um gabinete.
    /// </summary>
    /// <param name="clinic">Identificador do gabinete.</param>
    /// <param name="ct">Token de cancelamento.</param>
    /// <returns>Coleção de serviços registados.</returns>
    Task<IReadOnlyList<Service>> ListServicesAsync(Guid clinic, CancellationToken ct);

    /// <summary>
    /// Adiciona um novo serviço ao catálogo do gabinete e regista a auditoria correspondente.
    /// </summary>
    /// <param name="service">Entidade do serviço a persistir.</param>
    /// <param name="actor">Utilizador autor da criação.</param>
    /// <param name="ct">Token de cancelamento.</param>
    Task AddServiceAsync(Service service, string actor, CancellationToken ct);

    // =========================================================================
    // Profissionais de Saúde
    // =========================================================================

    /// <summary>
    /// Procura um profissional de saúde específico pertencente ao gabinete.
    /// </summary>
    /// <param name="clinic">Identificador do gabinete.</param>
    /// <param name="id">Identificador único do profissional.</param>
    /// <param name="ct">Token de cancelamento.</param>
    /// <returns>Entidade <see cref="Practitioner"/> se encontrada, ou <c>null</c>.</returns>
    Task<Practitioner?> GetPractitionerAsync(Guid clinic, Guid id, CancellationToken ct);

    /// <summary>
    /// Lista todos os profissionais de saúde ativos do gabinete.
    /// </summary>
    /// <param name="clinic">Identificador do gabinete.</param>
    /// <param name="ct">Token de cancelamento.</param>
    /// <returns>Lista de profissionais registados.</returns>
    Task<IReadOnlyList<Practitioner>> ListPractitionersAsync(Guid clinic, CancellationToken ct);

    /// <summary>
    /// Adiciona um novo profissional de saúde ao gabinete com registo de auditoria.
    /// </summary>
    /// <param name="practitioner">Entidade do profissional a adicionar.</param>
    /// <param name="actor">Utilizador autor da criação.</param>
    /// <param name="ct">Token de cancelamento.</param>
    Task AddPractitionerAsync(Practitioner practitioner, string actor, CancellationToken ct);

    // =========================================================================
    // Agenda e Marcações de Consultas
    // =========================================================================

    /// <summary>
    /// Verifica se uma requisição com a mesma chave de idempotência já foi processada anteriormente.
    /// Garante que chamadas duplicadas por falhas de rede devolvam a mesma resposta original.
    /// </summary>
    /// <param name="context">Contexto da clínica executora.</param>
    /// <param name="key">Chave de idempotência (enviada no cabeçalho Idempotency-Key).</param>
    /// <param name="hash">Hash SHA-256 do corpo da requisição (previne alteração do payload).</param>
    /// <param name="ct">Token de cancelamento.</param>
    /// <returns>Resultado da marcação original se já processada, ou <c>null</c> se for a primeira vez.</returns>
    Task<CreatedAppointment?> ReplayAsync(ClinicContext context, string key, string hash, CancellationToken ct);

    /// <summary>
    /// Adiciona uma nova marcação de consulta à base de dados, gravando simultaneamente
    /// o registo de idempotência e a entrada de auditoria.
    /// </summary>
    /// <param name="appointment">Entidade da consulta a persistir.</param>
    /// <param name="context">Contexto da clínica executora.</param>
    /// <param name="key">Chave de idempotência associada.</param>
    /// <param name="hash">Hash do payload associado.</param>
    /// <param name="ct">Token de cancelamento.</param>
    /// <returns>Dados consolidados da consulta criada.</returns>
    Task<CreatedAppointment> AddAppointmentAsync(Appointment appointment, ClinicContext context, string key, string hash, CancellationToken ct);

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
    Task<IReadOnlyList<AppointmentView>> ListAppointmentsAsync(Guid clinic, DateTimeOffset from, DateTimeOffset to, Guid? patient, CancellationToken ct);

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
    Task<AppointmentView> UpdateAppointmentAsync(ClinicContext context, Guid id, int version, Action<Appointment> update, string action, CancellationToken ct);

    // =========================================================================
    // Movimentos de Caixa e POS
    // =========================================================================

    /// <summary>
    /// Persiste um movimento financeiro na folha de caixa do dia (entrada ou saída) e gera auditoria.
    /// </summary>
    /// <param name="context">Contexto da clínica executora.</param>
    /// <param name="movement">Entidade do movimento de caixa.</param>
    /// <param name="ct">Token de cancelamento.</param>
    /// <returns>Projeção <see cref="CashMovementView"/> do movimento registado.</returns>
    Task<CashMovementView> AddCashMovementAsync(ClinicContext context, CashMovement movement, CancellationToken ct);

    /// <summary>
    /// Lista todos os movimentos de caixa de um gabinete num intervalo temporal,
    /// otimizado com projeção direta em SQL (LEFT JOIN) para máxima performance.
    /// </summary>
    /// <param name="clinic">Identificador do gabinete.</param>
    /// <param name="from">Início do intervalo.</param>
    /// <param name="to">Fim do intervalo.</param>
    /// <param name="ct">Token de cancelamento.</param>
    /// <returns>Lista de movimentos com dados da consulta e paciente associados.</returns>
    Task<IReadOnlyList<CashMovementView>> ListCashMovementsAsync(Guid clinic, DateTimeOffset from, DateTimeOffset to, CancellationToken ct);

    // =========================================================================
    // Prontuário Clínico & Evoluções
    // =========================================================================

    /// <summary>
    /// Obtém uma nota clínica ou evolução pelo seu identificador.
    /// </summary>
    Task<ClinicalRecord?> GetClinicalRecordAsync(Guid clinic, Guid id, CancellationToken ct);

    /// <summary>
    /// Lista o histórico e linha do tempo de notas clínicas de um paciente.
    /// </summary>
    Task<IReadOnlyList<ClinicalRecord>> ListClinicalRecordsByPatientAsync(Guid clinic, Guid patientId, bool includeConfidential, CancellationToken ct);

    /// <summary>
    /// Adiciona uma nova nota clínica ou registo de evolução ao prontuário do paciente.
    /// </summary>
    Task<ClinicalRecord> AddClinicalRecordAsync(ClinicalRecord record, string actor, CancellationToken ct);

    /// <summary>
    /// Atualiza uma nota clínica existente e regista auditoria da alteração.
    /// </summary>
    Task<ClinicalRecord> UpdateClinicalRecordAsync(ClinicalRecord record, string actor, CancellationToken ct);
}

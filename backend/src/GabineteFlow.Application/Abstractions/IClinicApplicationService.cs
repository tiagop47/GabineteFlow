using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Enums;

namespace GabineteFlow.Application.Abstractions;

/// <summary>
/// Contrato de serviço da camada de aplicação para a operação clínica do GabineteFlow (Tenant Plane).
/// Centraliza todos os casos de uso de agendamento, gestão de pacientes, catálogo de serviços e médicos,
/// sincronização com o software de faturação XD, conferência de caixa e relatórios analíticos.
/// </summary>
public interface IClinicApplicationService
{
    Task<AppointmentView> AuthorizeClinicalAccessAsync(
        ClinicContext context,
        Guid id,
        int version,
        CancellationToken ct
    );
    Task<AppointmentView> RecordAttendanceAsync(
        ClinicContext context,
        Guid id,
        int version,
        string state,
        bool arrivalOnly,
        CancellationToken ct
    );
    Task<PagedResult<PatientAppointmentHistoryItem>> PatientAppointmentHistoryAsync(
        Guid clinic,
        Guid patient,
        int page,
        int pageSize,
        CancellationToken ct
    );
    Task<PatientView> UpdatePatientAsync(
        ClinicContext context,
        Guid id,
        UpdatePatient request,
        CancellationToken ct
    );
    Task<PatientView> SetPatientActiveAsync(
        ClinicContext context,
        Guid id,
        ChangeActive request,
        CancellationToken ct
    );
    Task<ServiceView> UpdateServiceAsync(
        ClinicContext context,
        Guid id,
        UpdateService request,
        CancellationToken ct
    );
    Task<PractitionerView> UpdatePractitionerAsync(
        ClinicContext context,
        Guid id,
        UpdatePractitioner request,
        CancellationToken ct
    );
    Task<IReadOnlyList<CatalogTypeView>> ListCatalogTypesAsync(Guid clinic, CancellationToken ct);
    Task<CatalogTypeView> CreateCatalogTypeAsync(
        ClinicContext context,
        CreateCatalogType request,
        CancellationToken ct
    );
    Task<ServiceView> SetServiceActiveAsync(
        ClinicContext context,
        Guid id,
        ChangeActive request,
        CancellationToken ct
    );
    Task<CatalogTypeView> SetCatalogTypeActiveAsync(
        ClinicContext context,
        Guid id,
        ChangeActive request,
        CancellationToken ct
    );
    Task<CatalogTypeView> UpdateCatalogTypeAsync(
        ClinicContext context,
        Guid id,
        UpdateCatalogType request,
        CancellationToken ct
    );

    // =========================================================================
    // Pacientes e Fichas Clínicas
    // =========================================================================

    /// <summary>
    /// Devolve uma página paginada e pesquisável de pacientes do gabinete.
    /// Suporta pesquisa por nome, NIF, telefone ou email com ordenação estável.
    /// </summary>
    /// <param name="clinic">Identificador único do gabinete/clínica (ClinicId).</param>
    /// <param name="query">Termo de pesquisa opcional.</param>
    /// <param name="page">Número da página (1-based).</param>
    /// <param name="pageSize">Número de registos por página.</param>
    /// <param name="ct">Token de cancelamento da operação.</param>
    /// <returns>Resultado paginado contendo os pacientes e metadados de paginação.</returns>
    Task<PagedResult<PatientView>> PatientsPageAsync(
        Guid clinic,
        string? query,
        int page,
        int pageSize,
        CancellationToken ct,
        bool archived = false
    );

    /// <summary>
    /// Obtém a ficha detalhada de um paciente específico pertencente ao gabinete.
    /// </summary>
    /// <param name="clinic">Identificador único do gabinete.</param>
    /// <param name="id">Identificador único do paciente.</param>
    /// <param name="ct">Token de cancelamento da operação.</param>
    /// <returns>Dados do paciente projetados em <see cref="PatientView"/>.</returns>
    Task<PatientView> GetPatientAsync(Guid clinic, Guid id, CancellationToken ct);

    /// <summary>
    /// Pesquisa rápida de pacientes para autocompletar na marcação de consultas.
    /// </summary>
    /// <param name="clinic">Identificador único do gabinete.</param>
    /// <param name="query">Nome, telefone ou NIF para filtrar.</param>
    /// <param name="page">Página pretendida (opcional).</param>
    /// <param name="ct">Token de cancelamento da operação.</param>
    /// <returns>Lista de pacientes encontrados.</returns>
    Task<IReadOnlyList<PatientView>> SearchPatientsAsync(
        Guid clinic,
        string? query,
        int? page,
        CancellationToken ct
    );

    /// <summary>
    /// Cria um novo paciente local no gabinete e, se o XD estiver ativo,
    /// tenta o aprovisionamento/sincronização transparente do cliente no software de faturação.
    /// </summary>
    /// <param name="context">Contexto da clínica com ID do gabinete e utilizador autor.</param>
    /// <param name="request">Dados cadastrais do paciente (nome, NIF, contactos, morada).</param>
    /// <param name="ct">Token de cancelamento da operação.</param>
    /// <returns>Dados do paciente criado.</returns>
    Task<PatientView> CreatePatientAsync(ClinicContext context, CreatePatient request, CancellationToken ct);

    /// <summary>
    /// Importa um cliente existente na base de dados do software XD para a ficha de pacientes do GabineteFlow.
    /// </summary>
    /// <param name="context">Contexto da clínica executora.</param>
    /// <param name="customerId">Identificador numérico do cliente no XD.</param>
    /// <param name="ct">Token de cancelamento da operação.</param>
    /// <returns>Ficha do paciente criada/sincronizada localmente.</returns>
    Task<PatientView> ImportPatientAsync(ClinicContext context, int customerId, CancellationToken ct);

    /// <summary>
    /// Associa manualmente um paciente local já existente a um registo de cliente do XD.
    /// </summary>
    /// <param name="context">Contexto da clínica executora.</param>
    /// <param name="patientId">Identificador do paciente local.</param>
    /// <param name="customerId">Identificador do cliente no XD.</param>
    /// <param name="ct">Token de cancelamento da operação.</param>
    Task LinkPatientAsync(ClinicContext context, Guid patientId, int customerId, CancellationToken ct);

    /// <summary>
    /// Executa uma sincronização bidirecional em lote entre os clientes do XD e os pacientes locais.
    /// </summary>
    /// <param name="context">Contexto da clínica executora.</param>
    /// <param name="ct">Token de cancelamento da operação.</param>
    /// <returns>Estatísticas do processo de sincronização (novos, atualizados, erros).</returns>
    Task<XdSyncResult> SyncAllXdCustomersAsync(
        ClinicContext context,
        CancellationToken ct,
        string? planToken = null
    );

    /// <summary>What importing would do, without writing anything.</summary>
    Task<XdSyncPreview> PreviewXdSyncAsync(ClinicContext context, CancellationToken ct);

    /// <summary>Records still missing from the XD, for the clinic to create them there.</summary>
    Task<PagedResult<PatientView>> PatientsNotInXdAsync(
        ClinicContext context,
        int page,
        int pageSize,
        CancellationToken ct
    );

    Task<IReadOnlyList<XdContactIssueView>> XdContactIssuesAsync(Guid clinic, CancellationToken ct);

    Task ResolveXdContactIssueAsync(ClinicContext context, Guid id, bool useXd, CancellationToken ct);

    Task ResolveXdContactIssueAsync(
        ClinicContext context,
        Guid id,
        bool useXd,
        int? version,
        CancellationToken ct
    );

    // =========================================================================
    // Catálogo de Serviços e Tratamentos
    // =========================================================================

    /// <summary>
    /// Devolve uma página paginada do catálogo de serviços/tratamentos do gabinete.
    /// </summary>
    /// <param name="clinic">Identificador do gabinete.</param>
    /// <param name="query">Termo de filtro opcional (nome do serviço).</param>
    /// <param name="page">Número da página.</param>
    /// <param name="pageSize">Quantidade de itens por página.</param>
    /// <param name="ct">Token de cancelamento da operação.</param>
    /// <param name="status">active, inactive ou all (omissão: all).</param>
    /// <returns>Página de serviços com preços e durações padrão.</returns>
    Task<PagedResult<ServiceView>> ServicesPageAsync(
        Guid clinic,
        string? query,
        int page,
        int pageSize,
        string? status,
        CancellationToken ct
    );

    /// <summary>
    /// Lista todos os serviços ativos disponíveis para seleção na agenda e orçamentos.
    /// </summary>
    /// <param name="clinic">Identificador do gabinete.</param>
    /// <param name="ct">Token de cancelamento da operação.</param>
    /// <returns>Lista completa de serviços ativos do gabinete.</returns>
    Task<IReadOnlyList<ServiceView>> ListServicesAsync(Guid clinic, CancellationToken ct);

    /// <summary>
    /// Cria um novo tipo de serviço/tratamento no catálogo com duração e preço base em cêntimos.
    /// </summary>
    /// <param name="context">Contexto da clínica executora.</param>
    /// <param name="request">Dados do serviço (nome, duração em minutos, preço).</param>
    /// <param name="ct">Token de cancelamento da operação.</param>
    /// <returns>Dados do serviço criado.</returns>
    Task<ServiceView> CreateServiceAsync(ClinicContext context, CreateService request, CancellationToken ct);

    // =========================================================================
    // Corpo Clínico / Profissionais de Saúde
    // =========================================================================

    /// <summary>
    /// Devolve uma página com os profissionais de saúde (médicos, terapeutas) do gabinete.
    /// </summary>
    /// <param name="clinic">Identificador do gabinete.</param>
    /// <param name="query">Filtro por nome ou especialidade.</param>
    /// <param name="page">Número da página.</param>
    /// <param name="pageSize">Registos por página.</param>
    /// <param name="ct">Token de cancelamento da operação.</param>
    /// <returns>Página de profissionais registados.</returns>
    Task<PagedResult<PractitionerView>> PractitionersPageAsync(
        Guid clinic,
        string? query,
        int page,
        int pageSize,
        CancellationToken ct
    );

    /// <summary>
    /// Lista todos os profissionais de saúde ativos associados ao gabinete.
    /// </summary>
    /// <param name="clinic">Identificador do gabinete.</param>
    /// <param name="ct">Token de cancelamento da operação.</param>
    /// <returns>Lista de profissionais disponíveis para marcação de consultas.</returns>
    Task<IReadOnlyList<PractitionerView>> ListPractitionersAsync(Guid clinic, CancellationToken ct);

    /// <summary>
    /// Regista um novo profissional no corpo clínico do gabinete.
    /// </summary>
    /// <param name="context">Contexto da clínica executora.</param>
    /// <param name="request">Dados do profissional (nome, cor da agenda, especialidade).</param>
    /// <param name="ct">Token de cancelamento da operação.</param>
    /// <returns>Dados do profissional criado.</returns>
    Task<PractitionerView> CreatePractitionerAsync(
        ClinicContext context,
        CreatePractitioner request,
        CancellationToken ct
    );

    // =========================================================================
    // Agenda e Marcações de Consultas
    // =========================================================================

    /// <summary>
    /// Agenda uma nova consulta médica validando sobreposições na agenda com exclusão de PostgreSQL (btree_gist),
    /// idempotência por chave de requisição e persistência do snapshot do preço do serviço.
    /// </summary>
    /// <param name="context">Contexto da clínica executora.</param>
    /// <param name="request">Detalhes da marcação (paciente, médico, serviço, data/hora).</param>
    /// <param name="key">Chave de idempotência enviada pelo cliente (previne duplicações na rede).</param>
    /// <param name="ct">Token de cancelamento da operação.</param>
    /// <returns>Identificador e dados da marcação efetuada.</returns>
    Task<CreatedAppointment> ScheduleAsync(
        ClinicContext context,
        ScheduleAppointment request,
        string key,
        CancellationToken ct
    );

    /// <summary>
    /// Obtém os detalhes completos de uma marcação, com enriquecimento opcional de dados financeiros/faturação.
    /// </summary>
    /// <param name="clinic">Identificador do gabinete.</param>
    /// <param name="id">Identificador único da consulta.</param>
    /// <param name="enrich">Se <c>true</c>, inclui dados externos de cliente e saldo.</param>
    /// <param name="ct">Token de cancelamento da operação.</param>
    /// <returns>Detalhes consolidados da marcação em <see cref="AppointmentDetails"/>.</returns>
    Task<AppointmentDetails> GetAppointmentAsync(Guid clinic, Guid id, bool enrich, CancellationToken ct);

    /// <summary>
    /// Transita o estado de uma consulta (ex.: Scheduled -> Completed, Cancelled ou NoShow),
    /// utilizando controlo de concorrência otimista via versão inteira.
    /// </summary>
    /// <param name="context">Contexto da clínica executora.</param>
    /// <param name="id">Identificador da consulta.</param>
    /// <param name="version">Versão atual da consulta conhecida pelo cliente (deteta conflitos de edição simultânea).</param>
    /// <param name="target">Novo estado pretendido.</param>
    /// <param name="ct">Token de cancelamento da operação.</param>
    /// <returns>Consulta atualizada com a nova versão incrementada.</returns>
    /// <summary>
    /// Liquida diretamente uma consulta gratuita (preço previsto de 0,00 €) sem gerar movimento financeiro na folha de caixa.
    /// </summary>
    Task<AppointmentView> SettleFreeAppointmentAsync(
        ClinicContext context,
        Guid id,
        int version,
        CancellationToken ct
    );

    Task<AppointmentView> TransitionAsync(
        ClinicContext context,
        Guid id,
        int version,
        AppointmentStatus target,
        CancellationToken ct
    );

    /// <summary>
    /// Reagenda uma consulta para um novo horário ou médico, validando disponibilidade de slot e versão concorrente.
    /// </summary>
    /// <param name="context">Contexto da clínica executora.</param>
    /// <param name="id">Identificador da consulta a reagendar.</param>
    /// <param name="version">Versão concorrente atual.</param>
    /// <param name="request">Novo início e fim pretendidos.</param>
    /// <param name="ct">Token de cancelamento da operação.</param>
    /// <returns>Consulta com o novo horário gravado.</returns>
    Task<AppointmentView> RescheduleAsync(
        ClinicContext context,
        Guid id,
        int version,
        RescheduleAppointment request,
        CancellationToken ct
    );

    /// <summary>
    /// Lista as consultas agendadas num determinado intervalo de datas (em formato ISO 8601),
    /// com filtro opcional por paciente específico.
    /// </summary>
    /// <param name="clinic">Identificador do gabinete.</param>
    /// <param name="from">Data/hora de início do intervalo.</param>
    /// <param name="to">Data/hora de fim do intervalo.</param>
    /// <param name="patient">Identificador opcional de paciente para filtrar histórico.</param>
    /// <param name="ct">Token de cancelamento da operação.</param>
    /// <returns>Lista de consultas marcadas dentro do intervalo.</returns>
    Task<IReadOnlyList<AppointmentView>> ListAppointmentsAsync(
        Guid clinic,
        string from,
        string to,
        Guid? patient,
        CancellationToken ct
    );

    // =========================================================================
    // Configurações do Gabinete (Workspace)
    // =========================================================================

    /// <summary>
    /// Obtém as configurações gerais do gabinete (nome e fuso horário IANA).
    /// </summary>
    /// <param name="clinic">Identificador do gabinete.</param>
    /// <param name="ct">Token de cancelamento da operação.</param>
    /// <returns>Configurações em <see cref="WorkspaceView"/>.</returns>
    Task<WorkspaceView> GetWorkspaceAsync(Guid clinic, CancellationToken ct);

    /// <summary>
    /// Atualiza as configurações do gabinete (nome e fuso horário) e gera o registo de auditoria correspondente.
    /// </summary>
    /// <param name="context">Contexto da clínica executora.</param>
    /// <param name="request">Novas configurações a aplicar.</param>
    /// <param name="ct">Token de cancelamento da operação.</param>
    /// <returns>Configurações atualizadas.</returns>
    Task<WorkspaceView> UpdateWorkspaceAsync(
        ClinicContext context,
        UpdateWorkspace request,
        CancellationToken ct
    );

    // =========================================================================
    // Integração XD (Faturação e Clientes Externos)
    // =========================================================================

    /// <summary>
    /// Consulta as capacidades atuais da integração XD (se está ativa, modo de apenas leitura ou bidirecional).
    /// </summary>
    /// <returns>Estrutura <see cref="XdCapabilities"/> com o estado de conectividade.</returns>
    XdCapabilities GetXdCapabilities();

    /// <summary>
    /// Pesquisa clientes diretamente na base de dados XD com suporte a paginação por cursor (afterId).
    /// </summary>
    /// <param name="query">Termo de pesquisa (nome, NIF ou código do cliente).</param>
    /// <param name="afterId">Cursor do último ID de cliente obtido na página anterior.</param>
    /// <param name="ct">Token de cancelamento da operação.</param>
    /// <returns>Lista de clientes encontrados no software XD.</returns>
    Task<IReadOnlyList<XdCustomer>> SearchXdCustomersAsync(string query, int? afterId, CancellationToken ct);

    /// <summary>
    /// Obtém os utilizadores/colaboradores registados no software XD para efeitos de mapeamento e relatórios.
    /// </summary>
    Task<IReadOnlyList<XdEmployee>> GetXdEmployeesAsync(CancellationToken ct);

    // =========================================================================
    // Movimentos de Caixa e Conferência Cega (POS / Cash Register)
    // =========================================================================

    /// <summary>
    /// Regista uma entrada ou saída de dinheiro ou pagamento eletrónico na folha de caixa do dia.
    /// </summary>
    /// <param name="context">Contexto da clínica executora.</param>
    /// <param name="request">Dados do movimento (valor em cêntimos, método, tipo de movimento, nota, consulta associada).</param>
    /// <param name="ct">Token de cancelamento da operação.</param>
    /// <returns>Dados do movimento de caixa registado.</returns>
    Task<CashMovementView> AddCashMovementAsync(
        ClinicContext context,
        CreateCashMovement request,
        CancellationToken ct
    );

    Task<CreatedCashMovement> AddCashMovementAsync(
        ClinicContext context,
        CreateCashMovement request,
        string? idempotencyKey,
        CancellationToken ct
    );

    /// <summary>
    /// Obtém o resumo diário dos movimentos de caixa agrupados por método de pagamento (Numerário, Multibanco, MB WAY).
    /// </summary>
    /// <param name="clinic">Identificador do gabinete.</param>
    /// <param name="dateString">Data pretendida (formato YYYY-MM-DD), ou <c>null</c> para a data de hoje.</param>
    /// <param name="ct">Token de cancelamento da operação.</param>
    /// <returns>Resumo diário com total de entradas, saídas e saldo líquido.</returns>
    Task<CashRegisterSummary> GetDailyCashRegisterAsync(
        Guid clinic,
        string? dateString,
        CancellationToken ct
    );

    /// <summary>
    /// Resumo do dia para o líder: receita do dia de caixa por origem (artigos, sessões, outros),
    /// sessões pagas nesse dia e movimentos agrupados por cliente. Só Admin do gabinete.
    /// </summary>
    Task<DailySummaryReport> GetDailySummaryAsync(Guid clinic, string? dateString, CancellationToken ct);

    /// <summary>
    /// Emite um relatório de reconciliação de caixa comparando os pagamentos registados
    /// com as consultas faturadas do dia.
    /// </summary>
    /// <param name="clinic">Identificador do gabinete.</param>
    /// <param name="dateString">Data pretendida no fuso horário do gabinete.</param>
    /// <param name="ct">Token de cancelamento da operação.</param>
    /// <returns>Relatório de reconciliação analítico.</returns>
    Task<CashReconciliationReport> GetCashReconciliationAsync(
        Guid clinic,
        string? dateString,
        CancellationToken ct
    );

    /// <summary>
    /// Executa o fecho cego de caixa (Blind Cash Close): a receção declara as contagens físicas de notas e moedas
    /// sem ver o total do sistema. O sistema calcula discrepâncias e regista o fecho definitivo.
    /// </summary>
    /// <param name="context">Contexto da clínica executora.</param>
    /// <param name="request">Valores contados em numerário e terminais TPA.</param>
    /// <param name="ct">Token de cancelamento da operação.</param>
    /// <returns>Resultado do fecho cego com indicação de quebras ou sobras de caixa.</returns>
    Task<BlindCashCloseResult?> GetCashClosureAsync(Guid clinic, string date, CancellationToken ct);

    Task ReopenCashClosureAsync(
        ClinicContext context,
        string date,
        ReopenCashClosure request,
        CancellationToken ct
    );

    Task<BlindCashCloseResult> PerformBlindCashCloseAsync(
        ClinicContext context,
        BlindCashCloseRequest request,
        CancellationToken ct
    );

    // =========================================================================
    // Relatórios de Atividade e Produtividade
    // =========================================================================

    /// <summary>
    /// Devolve o relatório de atividade consolidado do gabinete no período especificado:
    /// total de consultas realizadas, canceladas, faltas, faturação estimada e distribuição por profissional.
    /// </summary>
    /// <param name="clinic">Identificador do gabinete.</param>
    /// <param name="from">Início do período em formato ISO 8601.</param>
    /// <param name="to">Fim do período em formato ISO 8601.</param>
    /// <param name="ct">Token de cancelamento da operação.</param>
    /// <returns>Métricas de atividade em <see cref="ActivityReport"/>.</returns>
    Task<ActivityReport> GetActivityReportAsync(Guid clinic, string from, string to, CancellationToken ct);

    // =========================================================================
    // Prontuário Clínico & Evoluções (Clinical Records)
    // =========================================================================

    /// <summary>
    /// Regista uma nova nota de evolução clínica ou anamnese no prontuário do paciente.
    /// </summary>
    Task<ClinicalRecordView> AddClinicalRecordAsync(
        ClinicContext context,
        Guid patientId,
        CreateClinicalRecord request,
        CancellationToken ct,
        string? idempotencyKey = null
    );

    /// <summary>
    /// Atualiza ou retifica uma nota clínica existente no prontuário do paciente.
    /// </summary>
    Task<ClinicalRecordView> UpdateClinicalRecordAsync(
        ClinicContext context,
        Guid patientId,
        Guid recordId,
        UpdateClinicalRecord request,
        CancellationToken ct
    );

    /// <summary>
    /// Consulta o histórico e linha do tempo de notas clínicas do paciente, aplicando regras de confidencialidade médica.
    /// </summary>
    Task<IReadOnlyList<ClinicalRecordView>> GetPatientClinicalTimelineAsync(
        ClinicContext context,
        Guid patientId,
        CancellationToken ct
    );

    /// <summary>
    /// Lista as pré-fichas clínicas do paciente nos gabinetes autorizados para leitura clínica.
    /// </summary>
    Task<IReadOnlyList<PatientPreIntakeExport>> ListPatientPreIntakesAsync(
        Guid clinic,
        Guid patientId,
        CancellationToken ct
    );

    /// <summary>Establishments of the same organization where the caller may read cross-clinic history.</summary>
    Task<IReadOnlyList<Guid>> AuthorizedHistoryClinicsAsync(
        Guid clinic,
        CancellationToken ct,
        bool clinical = false
    );
}

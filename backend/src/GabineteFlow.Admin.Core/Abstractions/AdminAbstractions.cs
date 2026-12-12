using GabineteFlow.Admin.Core.Dtos;
using GabineteFlow.Admin.Domain.Entities;

namespace GabineteFlow.Admin.Core.Abstractions;

/// <summary>
/// Contrato de persistência para a administração central (Control Plane).
/// Gere organizações, estabelecimentos, subscrições comerciais, módulos licenciados,
/// acessos de utilizadores e pistas de auditoria no schema administrativo.
/// </summary>
public interface IAdminRepository
{
    Task<IReadOnlyList<UserAccessView>> ListUserAccessViewsAsync(
        Guid organizationId,
        Guid? establishmentId,
        CancellationToken ct
    );
    Task<OrganizationView?> GetOrganizationViewAsync(Guid organizationId, CancellationToken ct);
    Task<EstablishmentView?> GetEstablishmentViewAsync(
        Guid organizationId,
        Guid establishmentId,
        CancellationToken ct
    );
    Task<IReadOnlyList<AuthorizationOrganization>> ListAuthorizationOrganizationsAsync(CancellationToken ct);
    Task<IReadOnlyList<AuthorizedEstablishment>> ListAuthorizedEstablishmentsAsync(
        string userId,
        Guid organizationId,
        CancellationToken ct
    );
    Task<AuthorizationSubscription?> GetAuthorizationSubscriptionAsync(
        Guid organizationId,
        CancellationToken ct
    );
    Task<IReadOnlyList<string>> ListAuthorizationModulesAsync(Guid subscriptionId, CancellationToken ct);
    Task<IReadOnlyList<Establishment>> ListLeaderEstablishmentsAsync(string userId, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<Establishment>>([]);

    // =========================================================================
    // Organizações (Clientes Contratantes)
    // =========================================================================

    /// <summary>
    /// Obtém a lista de todas as organizações registadas no sistema comercial,
    /// ordenadas alfabeticamente por denominação social (LegalName).
    /// </summary>
    /// <param name="ct">Token de cancelamento da operação assíncrona.</param>
    /// <returns>Lista somente de leitura com as projeções <see cref="OrganizationView"/>.</returns>
    Task<IReadOnlyList<OrganizationView>> ListOrganizationsAsync(CancellationToken ct);

    /// <summary>
    /// Procura uma organização específica através do seu identificador único.
    /// </summary>
    /// <param name="id">Identificador único (UUID) da organização.</param>
    /// <param name="ct">Token de cancelamento da operação assíncrona.</param>
    /// <returns>A entidade <see cref="Organization"/> encontrada, ou <c>null</c> caso não exista.</returns>
    Task<Organization?> GetOrganizationAsync(Guid id, CancellationToken ct);

    /// <summary>
    /// Adiciona uma nova organização comercial à base de dados administrativa.
    /// </summary>
    /// <param name="org">Entidade da organização a persistir.</param>
    /// <param name="ct">Token de cancelamento da operação assíncrona.</param>
    Task AddOrganizationAsync(Organization org, CancellationToken ct);

    /// <summary>
    /// Atualiza os dados cadastrais ou estado de uma organização existente.
    /// </summary>
    /// <param name="org">Entidade da organização com as propriedades atualizadas.</param>
    /// <param name="ct">Token de cancelamento da operação assíncrona.</param>
    Task UpdateOrganizationAsync(Organization org, CancellationToken ct);

    // =========================================================================
    // Estabelecimentos (Unidades / Gabinetes Físicos)
    // =========================================================================

    /// <summary>
    /// Lista todos os estabelecimentos pertencentes a uma determinada organização.
    /// </summary>
    /// <param name="organizationId">Identificador único da organização detentora.</param>
    /// <param name="ct">Token de cancelamento da operação assíncrona.</param>
    /// <returns>Lista com as projeções <see cref="EstablishmentView"/> dos gabinetes da organização.</returns>
    Task<IReadOnlyList<EstablishmentView>> ListEstablishmentsAsync(Guid organizationId, CancellationToken ct);

    /// <summary>
    /// Obtém os dados de um estabelecimento através do seu identificador único.
    /// </summary>
    /// <param name="id">Identificador único (UUID) do estabelecimento.</param>
    /// <param name="ct">Token de cancelamento da operação assíncrona.</param>
    /// <returns>A entidade <see cref="Establishment"/> correspondente, ou <c>null</c> se não for encontrada.</returns>
    Task<Establishment?> GetEstablishmentAsync(Guid id, CancellationToken ct);

    /// <summary>
    /// Cria um novo estabelecimento no schema administrativo e sincroniza atomicamente
    /// o registo base na tabela operacional <c>public.Clinics</c> com o mesmo identificador.
    /// </summary>
    /// <param name="est">Entidade do estabelecimento a criar.</param>
    /// <param name="ct">Token de cancelamento da operação assíncrona.</param>
    Task AddEstablishmentAsync(Establishment est, CancellationToken ct);

    /// <summary>
    /// Atualiza os dados de um estabelecimento e reflete as alterações de nome/fuso horário
    /// no registo correspondente da clínica operacional.
    /// </summary>
    /// <param name="est">Entidade do estabelecimento com as alterações.</param>
    /// <param name="ct">Token de cancelamento da operação assíncrona.</param>
    Task UpdateEstablishmentAsync(Establishment est, CancellationToken ct);

    // =========================================================================
    // Subscrições Comerciais
    // =========================================================================

    /// <summary>
    /// Obtém a subscrição comercial associada a uma organização (leitura normal sem lock).
    /// </summary>
    /// <param name="organizationId">Identificador da organização.</param>
    /// <param name="ct">Token de cancelamento da operação assíncrona.</param>
    /// <returns>A <see cref="Subscription"/> da organização, ou <c>null</c> caso ainda não tenha sido provisionada.</returns>
    Task<Subscription?> GetSubscriptionByOrganizationAsync(Guid organizationId, CancellationToken ct);

    /// <summary>
    /// Obtém a subscrição de uma organização adquirindo um lock pessimista de linha (SELECT FOR UPDATE)
    /// no PostgreSQL, serializando operações concorrentes que dependam dos limites de utilizadores ou estado.
    /// </summary>
    /// <param name="organizationId">Identificador da organização.</param>
    /// <param name="ct">Token de cancelamento da operação assíncrona.</param>
    /// <returns>A <see cref="Subscription"/> bloqueada para escrita até ao fecho da transação.</returns>
    Task<Subscription?> GetSubscriptionForUpdateAsync(Guid organizationId, CancellationToken ct);

    /// <summary>
    /// Obtém uma subscrição diretamente pelo seu identificador primário.
    /// </summary>
    /// <param name="id">Identificador único da subscrição.</param>
    /// <param name="ct">Token de cancelamento da operação assíncrona.</param>
    /// <returns>A entidade <see cref="Subscription"/> encontrada, ou <c>null</c>.</returns>
    Task<Subscription?> GetSubscriptionAsync(Guid id, CancellationToken ct);

    /// <summary>
    /// Persiste uma nova subscrição comercial associada a uma organização.
    /// </summary>
    /// <param name="sub">Entidade de subscrição com limites e períodos definidos.</param>
    /// <param name="ct">Token de cancelamento da operação assíncrona.</param>
    Task AddSubscriptionAsync(Subscription sub, CancellationToken ct);

    /// <summary>
    /// Atualiza o estado, limites de utilizadores, períodos ou motivos de suspensão da subscrição.
    /// </summary>
    /// <param name="sub">Entidade de subscrição atualizada.</param>
    /// <param name="ct">Token de cancelamento da operação assíncrona.</param>
    Task UpdateSubscriptionAsync(Subscription sub, CancellationToken ct);

    // =========================================================================
    // Módulos Licenciados
    // =========================================================================

    /// <summary>
    /// Lista todos os módulos contratados no âmbito de uma subscrição específica.
    /// </summary>
    /// <param name="subscriptionId">Identificador da subscrição.</param>
    /// <param name="ct">Token de cancelamento da operação assíncrona.</param>
    /// <returns>Coleção de <see cref="SubscriptionModule"/> ativos ou configurados.</returns>
    Task<IReadOnlyList<SubscriptionModule>> ListModulesAsync(Guid subscriptionId, CancellationToken ct);

    /// <summary>
    /// Regista a atribuição de um novo módulo funcional (ex.: "Core", "Communications", "XD")
    /// a nível de organização ou restringido a um estabelecimento específico.
    /// </summary>
    /// <param name="module">Entidade que representa o módulo atribuído.</param>
    /// <param name="ct">Token de cancelamento da operação assíncrona.</param>
    Task AddModuleAsync(SubscriptionModule module, CancellationToken ct);

    /// <summary>
    /// Atualiza as configurações ou o estado de ativação de um módulo contratado.
    /// </summary>
    /// <param name="module">Entidade do módulo com as alterações.</param>
    /// <param name="ct">Token de cancelamento da operação assíncrona.</param>
    Task UpdateModuleAsync(SubscriptionModule module, CancellationToken ct);

    // =========================================================================
    // Acessos e Permissões de Utilizadores (Memberships)
    // =========================================================================

    /// <summary>
    /// Obtém todos os vínculos de acesso de utilizadores a estabelecimentos de uma organização.
    /// </summary>
    /// <param name="organizationId">Identificador da organização.</param>
    /// <param name="ct">Token de cancelamento da operação assíncrona.</param>
    /// <returns>Lista de vínculos <see cref="EstablishmentAccess"/> registados.</returns>
    Task<IReadOnlyList<EstablishmentAccess>> ListUserAccessesByOrganizationAsync(
        Guid organizationId,
        CancellationToken ct
    );

    /// <summary>
    /// Obtém a lista de utilizadores com autorização de acesso a um estabelecimento específico.
    /// </summary>
    /// <param name="establishmentId">Identificador do estabelecimento.</param>
    /// <param name="ct">Token de cancelamento da operação assíncrona.</param>
    /// <returns>Lista de utilizadores e respetivos papéis atribuídos ao estabelecimento.</returns>
    Task<IReadOnlyList<EstablishmentAccess>> ListUserAccessesByEstablishmentAsync(
        Guid establishmentId,
        CancellationToken ct
    );

    /// <summary>
    /// Obtém todos os acessos ativos de um utilizador, independentemente da organização ou estabelecimento.
    /// Utilizado na resolução e seleção de contexto operacional após o login.
    /// </summary>
    /// <param name="userId">Identificador único do utilizador (Identity User Id).</param>
    /// <param name="ct">Token de cancelamento da operação assíncrona.</param>
    /// <returns>Lista de acessos ativos onde o utilizador tem autorização válida.</returns>
    Task<IReadOnlyList<EstablishmentAccess>> ListActiveUserAccessesAsync(string userId, CancellationToken ct);

    /// <summary>
    /// Procura o registo de acesso de um determinado utilizador a um estabelecimento específico.
    /// </summary>
    /// <param name="establishmentId">Identificador do estabelecimento.</param>
    /// <param name="userId">Identificador do utilizador.</param>
    /// <param name="ct">Token de cancelamento da operação assíncrona.</param>
    /// <returns>O vínculo <see cref="EstablishmentAccess"/> se existir, ou <c>null</c>.</returns>
    Task<EstablishmentAccess?> GetUserAccessAsync(Guid establishmentId, string userId, CancellationToken ct);

    /// <summary>
    /// Calcula o número de contas de utilizador distintas e ativas na organização (COUNT DISTINCT UserId).
    /// Se um utilizador aceder a múltiplos estabelecimentos da mesma organização, conta apenas como 1 assento consumido.
    /// </summary>
    /// <param name="organizationId">Identificador da organização.</param>
    /// <param name="ct">Token de cancelamento da operação assíncrona.</param>
    /// <returns>Número total de contas ativas únicas consumidas na organização.</returns>
    Task<int> CountDistinctActiveUsersInOrganizationAsync(Guid organizationId, CancellationToken ct);

    /// <summary>
    /// Concede acesso a um utilizador num estabelecimento com um determinado papel (Admin, Reception, Practitioner).
    /// </summary>
    /// <param name="access">Entidade que formaliza a concessão de acesso.</param>
    /// <param name="ct">Token de cancelamento da operação assíncrona.</param>
    Task AddUserAccessAsync(EstablishmentAccess access, CancellationToken ct);

    /// <summary>
    /// Atualiza as propriedades de um acesso existente (ex.: alteração de papel ou revogação/desativação).
    /// </summary>
    /// <param name="access">Entidade de acesso atualizada.</param>
    /// <param name="ct">Token de cancelamento da operação assíncrona.</param>
    Task UpdateUserAccessAsync(EstablishmentAccess access, CancellationToken ct);

    // =========================================================================
    // Auditoria Comercial
    // =========================================================================

    /// <summary>
    /// Grava um evento de auditoria administrativa (criação de entidade, suspensão, reativação, etc.).
    /// Assegura rastreabilidade sem incluir segredos nem dados clínicos confidenciais.
    /// </summary>
    /// <param name="audit">Registo de auditoria comercial com ator, ação, alvo e detalhes.</param>
    /// <param name="ct">Token de cancelamento da operação assíncrona.</param>
    Task AddAuditEntryAsync(CommercialAuditEntry audit, CancellationToken ct);

    /// <summary>
    /// Consulta o histórico recente de eventos de auditoria, com filtro opcional por entidade alvo.
    /// </summary>
    /// <param name="targetId">Identificador opcional da entidade para filtrar (ex.: ID da organização).</param>
    /// <param name="limit">Número máximo de entradas a devolver (por defeito 50, máximo 200).</param>
    /// <param name="ct">Token de cancelamento da operação assíncrona.</param>
    /// <returns>Lista ordenada cronologicamente de forma descendente com os eventos registados.</returns>
    Task<IReadOnlyList<CommercialAuditView>> ListAuditEntriesAsync(
        Guid? targetId,
        int limit,
        CancellationToken ct
    );

    // =========================================================================
    // Ligações de Integração (XD / Faturação Externa)
    // =========================================================================

    Task<IReadOnlyList<IntegrationConnection>> ListIntegrationsByOrganizationAsync(
        Guid organizationId,
        CancellationToken ct
    );
    Task<IntegrationConnection?> GetIntegrationAsync(Guid id, CancellationToken ct);
    Task<bool> HasUnresolvedSmsSubmissionsAsync(Guid organizationId, CancellationToken ct);
    Task<IReadOnlyList<Guid>> ListOpenUnknownSmsAsync(Guid organizationId, CancellationToken ct);
    Task<IReadOnlyList<Guid>> CloseUnknownSmsWithoutResendAsync(
        Guid organizationId,
        DateTimeOffset closedAt,
        Guid[] reviewedIds,
        CancellationToken ct
    );
    Task<IntegrationConnection?> GetIntegrationByEstablishmentAsync(
        Guid establishmentId,
        CancellationToken ct
    );
    Task AddIntegrationConnectionAsync(IntegrationConnection connection, CancellationToken ct);
    Task UpdateIntegrationConnectionAsync(IntegrationConnection connection, CancellationToken ct);
    Task DeleteIntegrationConnectionAsync(Guid id, CancellationToken ct);
    Task<IReadOnlyList<IntegrationEstablishmentView>> ListIntegrationEstablishmentsAsync(
        IReadOnlyCollection<Guid> integrationIds,
        CancellationToken ct
    );

    Task<IReadOnlyList<EstablishmentOwnerView>> ListEstablishmentOwnersAsync(
        IReadOnlyCollection<Guid> establishmentIds,
        CancellationToken ct
    );

    Task<IReadOnlyList<Guid>> ListEstablishmentIdsForIntegrationAsync(
        Guid integrationId,
        CancellationToken ct
    );
    Task SetEstablishmentIntegrationsAsync(
        Guid integrationId,
        IEnumerable<Guid> establishmentIds,
        CancellationToken ct
    );

    // =========================================================================
    // Controlo Transacional e Concorrência
    // =========================================================================

    /// <summary>
    /// Executa uma função assíncrona dentro de uma transação atómica na base de dados,
    /// com suporte a estratégia de repetição de erros transientes (IExecutionStrategy).
    /// Devolve o resultado da operação após o commit bem-sucedido.
    /// </summary>
    /// <typeparam name="T">Tipo do valor retornado pela operação.</typeparam>
    /// <param name="operation">Função assíncrona que executa as mutações de dados.</param>
    /// <param name="ct">Token de cancelamento da operação.</param>
    /// <returns>O resultado gerado pela operação.</returns>
    Task<T> ExecuteInTransactionAsync<T>(Func<Task<T>> operation, CancellationToken ct);

    /// <summary>
    /// Executa uma ação assíncrona sem retorno dentro de uma transação atómica na base de dados,
    /// garantindo commit ou rollback integral em caso de exceção.
    /// </summary>
    /// <param name="operation">Ação assíncrona a executar.</param>
    /// <param name="ct">Token de cancelamento da operação.</param>
    Task ExecuteInTransactionAsync(Func<Task> operation, CancellationToken ct);

    // =========================================================================
    // Telemetria Operacional da Base de Dados e Séries Históricas
    // =========================================================================

    Task<(long DatabaseSizeBytes, int ActiveConnections)> GetPostgresOperationalMetricsAsync(
        CancellationToken ct
    );
    Task<IReadOnlyList<DailyMetricPointView>> GetRealDailyTelemetryPointsAsync(
        Guid? organizationId,
        int days,
        CancellationToken ct
    );
    Task<IReadOnlyDictionary<Guid, OrganizationActivityView>> GetOrganizationActivityAsync(
        DateTimeOffset now,
        CancellationToken ct
    );
}

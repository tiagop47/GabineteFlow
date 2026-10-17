using GabineteFlow.Application.Dtos;

namespace GabineteFlow.Application.Abstractions;

/// <summary>
/// Serviço de resolução e verificação de direitos de acesso multi-tenant e subscrição.
/// Avalia os direitos operacionais de um utilizador combinando a sua associação a estabelecimentos,
/// o estado da organização proprietária e a validade/módulos da subscrição contratada.
/// Nunca confia em permissões ou papéis armazenados em cookies ou tokens sem revalidação no servidor.
/// </summary>
public interface ITenantEntitlementService
{
    /// <summary>
    /// Resolve e valida o contexto de execução multi-tenant de um utilizador para um determinado estabelecimento (ou seleção automática).
    /// </summary>
    /// <param name="userId">Identificador global/único do utilizador autenticado.</param>
    /// <param name="establishmentId">
    /// Identificador do estabelecimento alvo solicitado. Caso seja <see langword="null"/>, o serviço tenta selecionar
    /// automaticamente se o utilizador possuir acesso a exatamente um estabelecimento ativo e regularizado.
    /// Se possuir múltiplos acessos ativos, devolve status de seleção necessária (<see cref="TenantResolutionStatus.SelectionRequired"/>).
    /// </param>
    /// <param name="ct">Token de cancelamento da operação assíncrona.</param>
    /// <returns>
    /// Uma instância de <see cref="TenantResolution"/> contendo o estado da resolução (<see cref="TenantResolutionStatus.Authorized"/>,
    /// <see cref="TenantResolutionStatus.Forbidden"/>, <see cref="TenantResolutionStatus.SubscriptionRestricted"/> ou <see cref="TenantResolutionStatus.SelectionRequired"/>)
    /// e, quando autorizado, o contexto <see cref="TenantExecutionContext"/> preenchido com a organização, estabelecimento, papel e módulos ativos.
    /// Retorna Forbidden para identificadores inexistentes ou sem acesso, sem divulgar a sua existência.
    /// </returns>
    Task<TenantResolution> ResolveContextAsync(string userId, Guid? establishmentId, CancellationToken ct);
}

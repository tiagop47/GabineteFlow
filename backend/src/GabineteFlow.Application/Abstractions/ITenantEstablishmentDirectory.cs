using GabineteFlow.Application.Dtos;

namespace GabineteFlow.Application.Abstractions;

/// <summary>
/// Diretório e catálogo de estabelecimentos autorizados por utilizador no modelo multi-tenant.
/// Permite enumerar os estabelecimentos operacionais aos quais um utilizador tem acesso ativo,
/// suportando fluxos de seleção de estabelecimento no frontend e alternância de contexto (workspace switching).
/// </summary>
public interface ITenantEstablishmentDirectory
{
    /// <summary>
    /// Lista todos os estabelecimentos aos quais o utilizador possui acesso explícito e ativo,
    /// garantindo que tanto o estabelecimento como a organização mãe se encontram com estatuto operacional ativo.
    /// </summary>
    /// <param name="userId">Identificador global/único do utilizador autenticado.</param>
    /// <param name="ct">Token de cancelamento da operação assíncrona.</param>
    /// <returns>
    /// Coleção somente-leitura de <see cref="TenantEstablishmentView"/> ordenados por organização e estabelecimento.
    /// Retorna uma lista vazia caso o utilizador não possua associações ativas ou autorizadas.
    /// </returns>
    Task<IReadOnlyList<TenantEstablishmentView>> ListAsync(string userId, CancellationToken ct);
}

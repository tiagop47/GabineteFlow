using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;

namespace GabineteFlow.Application.Abstractions;

/// <summary>
///     Serviço de integração e interoperabilidade com o software de faturação XD / MariaDB.
///     Disponibiliza operações de consulta de clientes e leitura de documentos financeiros (totais por método de
///     pagamento)
///     com isolamento de transação e garantia de segurança (operações de leitura executadas sob transações estritamente
///     READ ONLY).
/// </summary>
public interface IXdIntegrationService
{
    /// <summary>
    ///     Identificador único determinístico da ligação ativa à base de dados do XD.
    ///     Utilizado para auditoria, telemetria e diagnóstico sem expor credenciais ou cadeias de ligação no sistema.
    /// </summary>
    Guid ConnectionId { get; }

    /// <summary>
    ///     Conjunto de capacidades ativas e suportadas pela ligação corrente ao XD
    ///     (ex.: leitura de entidades e consulta de totais diários).
    /// </summary>
    XdCapabilities Capabilities { get; }

    /// <summary>Whether the document totals are demonstrably restricted to the current clinic.</summary>
    bool HasVerifiedReconciliationScope => false;

    /// <summary>
    ///     The only write to the XD: the mobile or email of a customer already linked, and only if the XD still
    ///     holds <paramref name="expected" />. Off unless enabled on the connection.
    /// </summary>
    Task<XdContactWriteResult> WriteCustomerContactAsync(
        int customerId,
        string customerKey,
        XdContactField field,
        string? expected,
        string value,
        CancellationToken ct
    );

    /// <summary>Complete read-only article catalog, including inactive families and discontinued items.</summary>
    Task<XdArticleCatalog> GetArticleCatalogAsync(CancellationToken ct);

    /// <summary>
    ///     Pesquisa clientes ativos no XD filtrando por nome ou número de identificação fiscal (NIF/VAT).
    ///     Suporta paginação eficiente baseada em cursor (<paramref name="afterId" />).
    /// </summary>
    /// <param name="query">Termo de pesquisa textual (pesquisado no nome ou no NIF).</param>
    /// <param name="afterId">Cursor do último identificador processado na página anterior (utilizar 0 para o início).</param>
    /// <param name="ct">Token de cancelamento da operação assíncrona.</param>
    /// <returns>Lista de entidades clientes encontradas até ao limite por página.</returns>
    Task<IReadOnlyList<XdCustomer>> SearchCustomersAsync(string query, int afterId, CancellationToken ct);

    /// <summary>
    ///     Obtém todos os clientes ativos pertencentes ao tipo de entidade de faturação configurado no XD.
    /// </summary>
    /// <param name="ct">Token de cancelamento da operação assíncrona.</param>
    /// <returns>Lista com todas as entidades de clientes ativas registadas no XD.</returns>
    Task<IReadOnlyList<XdCustomer>> GetAllCustomersAsync(CancellationToken ct);

    /// <summary>
    ///     Obtém os dados de um cliente específico no XD através do seu identificador numérico interno.
    /// </summary>
    /// <param name="id">Identificador primário da entidade no XD.</param>
    /// <param name="ct">Token de cancelamento da operação assíncrona.</param>
    /// <returns>O cliente correspondente se existir e estiver ativo; caso contrário, <see langword="null" />.</returns>
    Task<XdCustomer?> GetCustomerAsync(int id, CancellationToken ct);

    /// <summary>Read-only birth dates of active XD customers. Missing or invalid dates are null.</summary>
    Task<IReadOnlyList<XdCustomerBirthday>> GetCustomerBirthdaysAsync(
        IReadOnlyCollection<string> customerKeys,
        CancellationToken ct
    );

    /// <summary>
    ///     Agrega e obtém os totais faturados no XD agrupados por método de pagamento para uma data de calendário específica.
    ///     Utilizado principalmente no processo de conferência cega e fecho de caixa diário.
    /// </summary>
    /// <param name="date">Data da qual se pretendem consultar os documentos e pagamentos registados.</param>
    /// <param name="ct">Token de cancelamento da operação assíncrona.</param>
    /// <returns>Lista com os subtotais agregados por descrição de método de pagamento (ex.: Numerário, Multibanco, MBWay).</returns>
    Task<IReadOnlyList<XdMethodTotal>> GetDailyTotalsAsync(DateOnly date, CancellationToken ct);

    /// <summary>
    ///     Obtém todos os utilizadores/colaboradores ativos registados no software XD.
    ///     Utilizado para associar e mapear profissionais da clínica a operadores de faturação.
    /// </summary>
    Task<IReadOnlyList<XdEmployee>> GetEmployeesAsync(CancellationToken ct);

    /// <summary>
    ///     Agrega e obtém os totais faturados no XD agrupados por colaborador e método de pagamento para uma data específica.
    ///     Permite emitir relatórios de produção e de reconciliação de caixa individualizados por profissional.
    /// </summary>
    Task<IReadOnlyList<XdEmployeeDailyTotal>> GetDailyTotalsByEmployeeAsync(
        DateOnly date,
        CancellationToken ct
    );

    /// <summary>
    ///     Which of the given customers have a non-cancelled sales invoice (FT, FR or FS) on each XD local day
    ///     from <paramref name="from" /> to <paramref name="to" /> inclusive. XD does not link invoices to
    ///     appointments, so the caller matches by customer and day. Read-only.
    /// </summary>
    Task<IReadOnlyList<XdBilledDay>> GetBilledDaysAsync(
        IReadOnlyCollection<string> customerKeys,
        DateOnly from,
        DateOnly to,
        CancellationToken ct
    );
}

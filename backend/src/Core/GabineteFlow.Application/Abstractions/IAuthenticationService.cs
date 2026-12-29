using GabineteFlow.Application.Dtos;

namespace GabineteFlow.Application.Abstractions;

/// <summary>
///     Serviço de autenticação, encerramento de sessão e recuperação de metadados da sessão operacional.
///     Fornece abstração sobre o sistema de identidade (ASP.NET Core Identity), gerindo logins locais,
///     cookies de sessão e a projeção do estado atual do operador (<see cref="SessionView" />).
/// </summary>
public interface IAuthenticationService
{
    /// <summary>
    ///     Autentica as credenciais do utilizador com suporte a bloqueio contra tentativas abusivas (lockout).
    /// </summary>
    /// <param name="clinicId">Identificador do estabelecimento ou clínica no âmbito da tentativa de login.</param>
    /// <param name="request">Dados de submissão do formulário de autenticação contendo nome de utilizador e palavra-passe.</param>
    /// <returns>
    ///     <see langword="true" /> caso as credenciais sejam válidas e o utilizador tenha permissão para aceder;
    ///     caso contrário, <see langword="false" />.
    /// </returns>
    Task<bool> LoginAsync(Guid clinicId, LoginRequest request);

    /// <summary>
    ///     Encerra a sessão ativa do utilizador corrente, invalidando o cookie de autenticação emitido pelo servidor.
    /// </summary>
    /// <returns>Tarefa assíncrona que conclui o logout.</returns>
    Task LogoutAsync();

    /// <summary>
    ///     Obtém os dados e metadados da sessão operacional corrente para o operador e estabelecimento fornecidos.
    /// </summary>
    /// <param name="context">Contexto da clínica/estabelecimento e identificador do operador autenticado.</param>
    /// <param name="ct">Token de cancelamento da operação assíncrona.</param>
    /// <returns>
    ///     Uma projeção <see cref="SessionView" /> contendo o utilizador, nome de utilizador, papéis efetivos,
    ///     identificador e nome da clínica, e o respetivo fuso horário configurado.
    /// </returns>
    Task<SessionView> GetSessionAsync(ClinicContext context, CancellationToken ct);

    /// <summary>
    ///     Altera a palavra-passe do próprio utilizador, confirmando a atual. Remove a obrigação de mudança
    ///     imposta por uma reposição, invalida as outras sessões e mantém a sessão corrente.
    /// </summary>
    /// <returns><see langword="false" /> se a palavra-passe atual estiver errada ou a nova não cumprir os requisitos.</returns>
    Task<bool> ChangePasswordAsync(string userId, ChangePasswordRequest request);
}

using GabineteFlow.Admin.Core.Dtos;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Admin.Domain.Enums;
using GabineteFlow.Admin.Domain.Exceptions;

namespace GabineteFlow.Admin.Core.Services;

public sealed partial class IntegrationAdminService
{
    public async Task<IntegrationConnectionView> ConfigureUSenditIntegrationAsync(
        string actorId,
        Guid organizationId,
        Guid? integrationId,
        ConfigureUSenditIntegrationRequest request,
        CancellationToken ct
    )
    {
        return await repository.ExecuteInTransactionAsync(
            async () =>
            {
                var existing = await LoadEditableIntegrationAsync(
                    organizationId,
                    integrationId,
                    IntegrationProvider.USendit,
                    "A ligação selecionada não é uma conta uSendit.",
                    ct
                );

                var password = ResolveUSenditPassword(existing, request.Password);
                ValidateUSenditRequest(request, password);
                await EnsureSingleActiveProviderAsync(
                    organizationId,
                    existing?.Id,
                    IntegrationProvider.USendit,
                    "Esta empresa já tem uma conta uSendit. Edite a ligação existente.",
                    ct
                );

                var now = clock.GetUtcNow();
                var config = BuildUSenditConfig(request, password);
                var rawConfig = RequireSecretProtection()
                    .Protect(organizationId, IntegrationConfigSerializer.SerializeUSendit(config));
                var connection = await SaveIntegrationConnectionAsync(
                    existing,
                    organizationId,
                    request.Name.Trim(),
                    IntegrationProvider.USendit,
                    rawConfig,
                    now,
                    ct
                );

                await AddIntegrationAuditAsync(
                    actorId,
                    existing is not null ? "Integration.USenditUpdated" : "Integration.USenditCreated",
                    connection.Id,
                    $"Name={connection.Name},Mode={request.Mode},Sender={request.SenderName}",
                    now,
                    ct
                );

                return (await GetIntegrationAsync(connection.Id, ct))!;
            },
            ct
        );
    }

    private string ResolveUSenditPassword(IntegrationConnection? existing, string? requestedPassword)
    {
        if (!string.IsNullOrEmpty(requestedPassword) || existing is null)
            return requestedPassword ?? "";

        var prevConfig = IntegrationConfigSerializer.DeserializeUSendit(
            existing.EncryptedConfiguration,
            existing.OrganizationId,
            secretProtection
        );
        return prevConfig?.Password ?? "";
    }

    private static void ValidateUSenditRequest(ConfigureUSenditIntegrationRequest request, string password)
    {
        if (string.IsNullOrWhiteSpace(request.Username) || string.IsNullOrWhiteSpace(password))
            throw new AdminConflictException(
                "Indique o utilizador e a palavra-passe do subutilizador uSendit."
            );
        if (request.Mode is not ("Sandbox" or "Live"))
            throw new AdminConflictException("Escolha o modo Sandbox ou Live.");
        if (string.IsNullOrWhiteSpace(request.SenderName) || request.SenderName.Trim().Length > 16)
            throw new AdminConflictException("Indique o remetente autorizado para este subutilizador.");
        ValidateUSenditCredits(request.PricePerSegmentPortugal);
        ValidateUSenditCredits(request.PricePerSegmentInternational);
        if (request.DailyLimitOrg <= 0 || request.DailyLimitPlatform <= 0)
            throw new AdminConflictException(
                "Os limites diários têm de ser números inteiros de créditos entre 1 e 2147483647."
            );
    }

    private static void ValidateUSenditCredits(decimal value)
    {
        if (value <= 0 || value > int.MaxValue || decimal.Truncate(value) != value)
            throw new AdminConflictException(
                "As tarifas têm de ser números inteiros de créditos entre 1 e 2147483647."
            );
    }

    private static USenditConnectionConfig BuildUSenditConfig(
        ConfigureUSenditIntegrationRequest request,
        string password
    ) =>
        new(
            request.Username.Trim(),
            password,
            request.SenderName.Trim(),
            request.Mode,
            request.PricePerSegmentPortugal,
            request.PricePerSegmentInternational,
            request.DailyLimitOrg,
            request.DailyLimitPlatform,
            NormalizeAndValidateUSenditEndpoint(request.Mode, request.Endpoint)
        );

    private static string NormalizeAndValidateUSenditEndpoint(string mode, string? rawEndpoint)
    {
        var host = mode == "Live" ? "api.usendit.pt" : "apitest.usendit.pt";
        var endpoint = string.IsNullOrWhiteSpace(rawEndpoint)
            ? $"https://{host}/v2/remoteusendit.asmx"
            : rawEndpoint.Trim().TrimEnd('/');
        if (
            !Uri.TryCreate(endpoint, UriKind.Absolute, out var uri)
            || uri.Scheme != "https"
            || !uri.IsDefaultPort
            || !string.IsNullOrEmpty(uri.UserInfo)
            || !string.IsNullOrEmpty(uri.Query)
            || !string.IsNullOrEmpty(uri.Fragment)
            || !uri.Host.Equals(host, StringComparison.OrdinalIgnoreCase)
            || uri.AbsolutePath != "/v2/remoteusendit.asmx"
        )
            throw new AdminConflictException(
                "Use o endpoint oficial uSendit correspondente ao modo selecionado."
            );
        return $"https://{host}/v2/remoteusendit.asmx";
    }

    public async Task<TestIntegrationResult> TestUSenditIntegrationAsync(
        ConfigureUSenditIntegrationRequest request,
        CancellationToken ct
    )
    {
        if (string.IsNullOrWhiteSpace(request.Username) || string.IsNullOrWhiteSpace(request.Password))
            return new(
                false,
                "Utilizador e palavra-passe são obrigatórios para testar a conta uSendit.",
                null
            );

        if (request.Mode is not ("Live" or "Sandbox"))
            return new(false, "Escolha o modo Sandbox ou Live.", null);

        string endpoint;
        try
        {
            endpoint = NormalizeAndValidateUSenditEndpoint(request.Mode, request.Endpoint);
        }
        catch (AdminConflictException error)
        {
            return new(false, error.Message, null);
        }
        if (httpClients is null)
            return new(false, "O serviço de teste de credenciais não está configurado.", null);

        try
        {
            using var http = httpClients.CreateClient("USenditCredentials");
            using var content = new FormUrlEncodedContent(
                new Dictionary<string, string>
                {
                    ["username"] = request.Username.Trim(),
                    ["password"] = request.Password,
                }
            );
            using var response = await http.PostAsync($"{endpoint}/AuthenticateUser", content, ct);
            if (!response.IsSuccessStatusCode)
                return new(
                    false,
                    $"Não foi possível validar a conta uSendit (HTTP {(int)response.StatusCode}).",
                    null
                );

            return ReadUSenditAuthenticationResult(
                await response.Content.ReadAsStringAsync(ct),
                request.Mode
            );
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // Provider bodies and exception messages can contain credentials; never return them to the UI.
            return new(
                false,
                "Não foi possível validar a conta uSendit. Verifique a ligação e tente novamente.",
                null
            );
        }
    }

    private static TestIntegrationResult ReadUSenditAuthenticationResult(string body, string mode)
    {
        var xml = System.Xml.Linq.XDocument.Parse(body);
        var states = xml.Descendants().Where(x => x.Name.LocalName == "AuthenticateResultStatus").ToArray();
        var balances = xml.Descendants().Where(x => x.Name.LocalName == "UserCredits").ToArray();
        if (states.Length != 1)
            return new(false, "Resposta uSendit inválida: não foi possível confirmar a autenticação.", null);
        var state = states[0].Value.Trim();
        if (state is not ("0" or "SUCCESS"))
            return new(
                false,
                state switch
                {
                    "1" or "USER_UNKNOWN" =>
                        "Credenciais recusadas pela uSendit. Verifique o utilizador e a palavra-passe.",
                    "2" or "PENDING_SMS_CONFIRMATION_CODE" =>
                        "A conta uSendit aguarda confirmação por SMS no portal do fornecedor.",
                    _ => "A uSendit não confirmou a autenticação. Tente novamente mais tarde.",
                },
                null
            );
        if (
            balances.Length != 1
            || !int.TryParse(
                balances[0].Value,
                System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture,
                out var credits
            )
            || credits < 0
        )
            return new(false, "Conta autenticada, mas a uSendit não devolveu um saldo válido.", null);
        return new(
            true,
            $"Credenciais válidas · {credits} créditos disponíveis ({mode}). Não foi enviado nenhum SMS. O teste não valida o remetente nem o tipo de utilizador.",
            mode,
            credits
        );
    }
}

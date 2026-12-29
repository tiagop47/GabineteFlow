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
        return await transactions.ExecuteInTransactionAsync(
            async () =>
            {
                var existing = await LoadEditableIntegrationAsync(
                    organizationId,
                    integrationId,
                    IntegrationProvider.USendit,
                    "A ligação selecionada não é uma conta uSendit.",
                    ct
                );

                var previous = existing is null
                    ? null
                    : IntegrationConfigSerializer.DeserializeUSendit(
                        existing.EncryptedConfiguration,
                        organizationId,
                        secretProtection
                    );
                var password = ResolveUSenditPassword(existing, previous, request.Password);
                ValidateUSenditRequest(request, password);
                await EnsureSingleActiveProviderAsync(
                    organizationId,
                    existing?.Id,
                    IntegrationProvider.USendit,
                    "Esta empresa já tem uma conta uSendit. Edite a ligação existente.",
                    ct
                );

                var config = BuildUSenditConfig(request, password);
                if (
                    previous is null
                    || previous.Username?.Trim() != config.Username
                    || previous.Mode != config.Mode
                )
                {
                    await EnsureSmsAccountCanChangeAsync(organizationId, ct);
                }

                var now = clock.GetUtcNow();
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

    /// <summary>Closes the organization's Unknown SMS without resending, so the uSendit account can be replaced.
    /// The messages stay Unknown: no delivery or failure is claimed. Returns how many were closed now.</summary>
    public async Task<int> CloseUnknownSmsWithoutResendAsync(
        string actorId,
        Guid organizationId,
        string confirmation,
        CancellationToken ct
    )
    {
        return await transactions.ExecuteInTransactionAsync(
            async () =>
            {
                _ =
                    await organizations.GetOrganizationAsync(organizationId, ct)
                    ?? throw new AdminNotFoundException("Organização não encontrada.");
                await subscriptions.GetSubscriptionForUpdateAsync(organizationId, ct);
                await integrations.HasUnresolvedSmsSubmissionsAsync(organizationId, ct);
                var reviewed = await integrations.ListOpenUnknownSmsAsync(organizationId, ct);
                if (
                    Communications.SmsOperatorDisposition.Confirmation(organizationId, reviewed)
                    != confirmation
                )
                {
                    throw new AdminConflictException(
                        "O conjunto de SMS mudou. Reveja os envios e confirme novamente."
                    );
                }

                var now = clock.GetUtcNow();
                var closed = await integrations.CloseUnknownSmsWithoutResendAsync(
                    organizationId,
                    now,
                    reviewed.ToArray(),
                    ct
                );
                if (closed.Count == 0)
                {
                    return 0;
                }

                var dispositionId = Guid.NewGuid();
                foreach (var chunk in closed.Chunk(20))
                {
                    await audit.AddAuditEntryAsync(
                        new CommercialAuditEntry(
                            Guid.NewGuid(),
                            actorId,
                            "Integration.SmsClosedWithoutResend",
                            "Organization",
                            organizationId,
                            $"DispositionId={dispositionId},Count={closed.Count},MessageIds={string.Join('|', chunk)}",
                            now
                        ),
                        ct
                    );
                }

                return closed.Count;
            },
            ct
        );
    }

    private async Task EnsureSmsAccountCanChangeAsync(Guid organizationId, CancellationToken ct)
    {
        if (await integrations.HasUnresolvedSmsSubmissionsAsync(organizationId, ct))
        {
            throw new AdminConflictException(
                "A conta uSendit tem SMS em processamento ou com resultado por confirmar. Aguarde o processamento e reconcilie os envios na conta original antes de a substituir, mudar o modo ou arquivar."
            );
        }
    }

    private static string ResolveUSenditPassword(
        IntegrationConnection? existing,
        USenditConnectionConfig? previous,
        string? requestedPassword
    )
    {
        if (!string.IsNullOrEmpty(requestedPassword) || existing is null)
        {
            return requestedPassword ?? "";
        }

        return previous?.Password
            ?? throw new AdminConflictException(
                "Não foi possível ler a configuração uSendit guardada para preservar a palavra-passe. Volte a indicar a palavra-passe."
            );
    }

    private static void ValidateUSenditRequest(ConfigureUSenditIntegrationRequest request, string password)
    {
        if (string.IsNullOrWhiteSpace(request.Username) || string.IsNullOrWhiteSpace(password))
        {
            throw new AdminConflictException(
                "Indique o utilizador e a palavra-passe do subutilizador uSendit."
            );
        }

        if (request.Mode is not ("Sandbox" or "Live"))
        {
            throw new AdminConflictException("Escolha o modo Sandbox ou Live.");
        }

        if (string.IsNullOrWhiteSpace(request.SenderName) || request.SenderName.Trim().Length > 16)
        {
            throw new AdminConflictException("Indique o remetente autorizado para este subutilizador.");
        }

        ValidateUSenditCredits(request.PricePerSegmentPortugal);
        ValidateUSenditCredits(request.PricePerSegmentInternational);
        if (request.DailyLimitOrg <= 0 || request.DailyLimitPlatform <= 0)
        {
            throw new AdminConflictException(
                "Os limites diários têm de ser números inteiros de créditos entre 1 e 2147483647."
            );
        }
    }

    private static void ValidateUSenditCredits(decimal value)
    {
        if (value <= 0 || value > 1000 || decimal.Truncate(value) != value)
        {
            throw new AdminConflictException(
                "As tarifas têm de ser números inteiros de créditos entre 1 e 1000."
            );
        }
    }

    private static USenditConnectionConfig BuildUSenditConfig(
        ConfigureUSenditIntegrationRequest request,
        string password
    )
    {
        return new USenditConnectionConfig(
            request.Username.Trim(),
            password,
            request.SenderName.Trim(),
            request.Mode,
            request.PricePerSegmentPortugal,
            request.PricePerSegmentInternational,
            request.DailyLimitOrg,
            request.DailyLimitPlatform,
            CanonicalUSenditEndpoint(request.Mode)
        );
    }

    public static string CanonicalUSenditEndpoint(string mode)
    {
        return mode == "Live"
            ? "https://api.usendit.pt/v2/remoteusendit.asmx"
            : "https://apitest.usendit.pt/v2/remoteusendit.asmx";
    }

    public async Task<TestIntegrationResult> TestUSenditIntegrationAsync(
        ConfigureUSenditIntegrationRequest request,
        CancellationToken ct
    )
    {
        if (string.IsNullOrWhiteSpace(request.Username) || string.IsNullOrWhiteSpace(request.Password))
        {
            return new TestIntegrationResult(
                false,
                "Utilizador e palavra-passe são obrigatórios para testar a conta uSendit.",
                null
            );
        }

        if (request.Mode is not ("Live" or "Sandbox"))
        {
            return new TestIntegrationResult(false, "Escolha o modo Sandbox ou Live.", null);
        }

        var endpoint = CanonicalUSenditEndpoint(request.Mode);
        if (httpClients is null)
        {
            return new TestIntegrationResult(
                false,
                "O serviço de teste de credenciais não está configurado.",
                null
            );
        }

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
            {
                return new TestIntegrationResult(
                    false,
                    $"Não foi possível validar a conta uSendit (HTTP {(int)response.StatusCode}).",
                    null
                );
            }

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
            return new TestIntegrationResult(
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
        {
            return new TestIntegrationResult(
                false,
                "Resposta uSendit inválida: não foi possível confirmar a autenticação.",
                null
            );
        }

        var state = states[0].Value.Trim();
        if (state is not ("0" or "SUCCESS"))
        {
            return new TestIntegrationResult(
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
        }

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
        {
            return new TestIntegrationResult(
                false,
                "Conta autenticada, mas a uSendit não devolveu um saldo válido.",
                null
            );
        }

        return new TestIntegrationResult(
            true,
            $"Credenciais válidas · {credits} créditos disponíveis ({mode}). Não foi enviado nenhum SMS. O teste não valida o remetente nem o tipo de utilizador.",
            mode,
            credits
        );
    }
}

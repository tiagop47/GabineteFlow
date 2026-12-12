using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using GabineteFlow.Admin.Core.Abstractions;
using GabineteFlow.Admin.Core.Dtos;
using GabineteFlow.Admin.Core.Services;
using GabineteFlow.Admin.Domain.Enums;
using GabineteFlow.Admin.Domain.Exceptions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace GabineteFlow.Admin.Api.Pages.Integrations;

public sealed class IndexModel(
    IAdminRepository repository,
    AdminApplicationService applicationService,
    IntegrationSecretProtection? secretProtection = null
) : PageModel
{
    public sealed record OrgWithEstablishments(
        OrganizationView Organization,
        IReadOnlyList<EstablishmentView> Establishments
    );

    private const string MissingCompany = "Configure primeiro a empresa desta instalação.";

    public string? InstallationCompanyName { get; private set; }
    public string? InstallationCompanyError { get; private set; }

    public IReadOnlyList<IntegrationConnectionView> Integrations { get; private set; } = [];
    public IReadOnlyList<Guid> OpenUnknownSmsIds { get; private set; } = [];
    public int OpenUnknownSmsCount => OpenUnknownSmsIds.Count;
    public IReadOnlyList<OrgWithEstablishments> Organizations { get; private set; } = [];

    [BindProperty(SupportsGet = true)]
    public string ActiveTab { get; set; } = "xd";

    // --- XD Properties ---
    [BindProperty]
    public Guid? IntegrationId { get; set; }

    [BindProperty]
    [StringLength(100)]
    public string Name { get; set; } = "XD Central";

    [BindProperty]
    [StringLength(100)]
    public string Host { get; set; } = "127.0.0.1";

    [BindProperty]
    [Range(1, 65535)]
    public int Port { get; set; } = 3308;

    [BindProperty]
    [StringLength(50)]
    public string Database { get; set; } = "xd";

    [BindProperty]
    [StringLength(50)]
    public string DbUser { get; set; } = "";

    [BindProperty]
    public string? Password { get; set; }

    [BindProperty]
    public int CustomerEntityType { get; set; } = 0;

    [BindProperty]
    public bool ContactWriteEnabled { get; set; }

    [BindProperty]
    public List<Guid> SelectedEstablishmentIds { get; set; } = [];

    // --- uSendit Properties ---
    [BindProperty]
    public Guid? USenditIntegrationId { get; set; }

    [BindProperty]
    [StringLength(100)]
    public string USenditName { get; set; } = "uSendit SMS Gateway";

    [BindProperty]
    [StringLength(100)]
    public string USenditUsername { get; set; } = "";

    [BindProperty]
    public string? USenditPassword { get; set; }

    [BindProperty]
    [StringLength(16)]
    public string USenditSenderName { get; set; } = "";

    [BindProperty]
    public string USenditMode { get; set; } = "Sandbox";

    [BindProperty]
    public decimal USenditPricePortugal { get; set; } = 1;

    [BindProperty]
    public decimal USenditPriceInternational { get; set; } = 4;

    [BindProperty]
    public int USenditDailyLimitOrg { get; set; } = 200;

    [BindProperty]
    public int USenditDailyLimitPlatform { get; set; } = 1000;

    public string USenditOfficialEndpoint => IntegrationAdminService.CanonicalUSenditEndpoint(USenditMode);

    // --- Resend Properties ---
    [BindProperty]
    public Guid? ResendIntegrationId { get; set; }

    [BindProperty]
    [StringLength(100)]
    public string ResendName { get; set; } = "Resend Email";

    [BindProperty]
    public string? ResendApiKey { get; set; }

    [BindProperty]
    [StringLength(200)]
    public string ResendFromEmail { get; set; } = "";

    [BindProperty]
    [StringLength(100)]
    public string? ResendFromName { get; set; }

    [BindProperty]
    [StringLength(200)]
    public string? ResendReplyTo { get; set; }

    [BindProperty]
    [StringLength(200)]
    public string? ResendBaseUrl { get; set; }

    [BindProperty]
    public string? ResendWebhookSigningSecret { get; set; }

    public async Task OnGetAsync([FromQuery] string? tab, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(tab))
            ActiveTab = tab.ToLowerInvariant();
        await LoadDataAsync(ct, loadSaved: true);
    }

    public async Task<IActionResult> OnPostSaveAsync(CancellationToken ct)
    {
        ActiveTab = "xd";
        var actorId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "PlatformOwner";

        if (ValidateXdModelState() is { } xdValidationError)
        {
            TempData["Error"] = xdValidationError;
            await LoadDataAsync(ct);
            return Page();
        }

        try
        {
            var company = await ResolveInstallationCompanyAsync(ct);
            if (company is null)
            {
                TempData["Error"] = InstallationCompanyError;
                await LoadDataAsync(ct);
                return Page();
            }

            if (string.IsNullOrWhiteSpace(DbUser))
            {
                TempData["Error"] = "Indique o utilizador da base de dados XD.";
                await LoadDataAsync(ct);
                return Page();
            }

            var req = new ConfigureXdIntegrationRequest(
                Name,
                Host,
                Port,
                Database,
                DbUser,
                Password,
                CustomerEntityType,
                ContactWriteEnabled
            );

            await applicationService.ConfigureXdIntegrationAsync(
                actorId,
                company.Id,
                IntegrationId,
                req,
                SelectedEstablishmentIds,
                ct
            );

            TempData["Success"] =
                $"Ligação XD '{Name}' guardada com sucesso e associada aos estabelecimentos selecionados!";
            return RedirectToPage(new { tab = "xd" });
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            TempData["Error"] = PageErrors.Report(HttpContext, ex, "Não foi possível guardar a ligação XD.");
            await LoadDataAsync(ct);
            return Page();
        }
    }

    public async Task<IActionResult> OnPostTestAsync(CancellationToken ct)
    {
        ActiveTab = "xd";
        if (ValidateXdModelState() is { } xdValidationError)
        {
            TempData["Error"] = xdValidationError;
            await LoadDataAsync(ct);
            return Page();
        }
        // A refused installation never contacts a provider.
        if (await ResolveInstallationCompanyAsync(ct) is null)
        {
            TempData["Error"] = InstallationCompanyError;
            await LoadDataAsync(ct);
            return Page();
        }
        var req = new ConfigureXdIntegrationRequest(
            Name,
            Host,
            Port,
            Database,
            DbUser,
            Password,
            CustomerEntityType
        );

        var result = await applicationService.TestXdIntegrationAsync(req, ct);
        if (result.Success)
            TempData["Success"] = result.Message;
        else
            TempData["Error"] = result.Message;

        await LoadDataAsync(ct);
        return Page();
    }

    public async Task<IActionResult> OnPostSaveUSenditAsync(CancellationToken ct)
    {
        ActiveTab = "usendit";
        var actorId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "PlatformOwner";

        if (ValidateUSenditModelState() is { } uSenditValidationError)
        {
            TempData["Error"] = uSenditValidationError;
            await LoadDataAsync(ct);
            return Page();
        }

        if (string.IsNullOrWhiteSpace(USenditUsername))
        {
            TempData["Error"] = "O utilizador da conta uSendit é obrigatório.";
            await LoadDataAsync(ct);
            return Page();
        }

        try
        {
            var company = await ResolveInstallationCompanyAsync(ct);
            if (company is null)
            {
                TempData["Error"] = InstallationCompanyError;
                await LoadDataAsync(ct);
                return Page();
            }

            var req = new ConfigureUSenditIntegrationRequest(
                USenditName,
                USenditUsername,
                USenditPassword ?? "",
                USenditSenderName,
                USenditMode,
                USenditPricePortugal,
                USenditPriceInternational,
                USenditDailyLimitOrg,
                USenditDailyLimitPlatform
            );

            await applicationService.ConfigureUSenditIntegrationAsync(
                actorId,
                company.Id,
                USenditIntegrationId,
                req,
                ct
            );

            TempData["Success"] =
                $"Gateway SMS uSendit '{USenditName}' guardado com sucesso no modo {USenditMode}!";
            return RedirectToPage(new { tab = "usendit" });
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            TempData["Error"] = PageErrors.Report(
                HttpContext,
                ex,
                "Não foi possível guardar o gateway uSendit."
            );
            await LoadDataAsync(ct);
            return Page();
        }
    }

    public async Task<IActionResult> OnPostTestUSenditAsync(CancellationToken ct)
    {
        ActiveTab = "usendit";
        // A refused installation never contacts a provider.
        if (await ResolveInstallationCompanyAsync(ct) is null)
        {
            TempData["Error"] = InstallationCompanyError;
            await LoadDataAsync(ct);
            return Page();
        }
        if (string.IsNullOrWhiteSpace(USenditUsername) || string.IsNullOrWhiteSpace(USenditPassword))
        {
            TempData["Error"] = "Indique o utilizador e a palavra-passe para testar as credenciais.";
            await LoadDataAsync(ct);
            return Page();
        }

        var req = new ConfigureUSenditIntegrationRequest(
            USenditName,
            USenditUsername,
            USenditPassword,
            USenditSenderName,
            USenditMode,
            USenditPricePortugal,
            USenditPriceInternational,
            USenditDailyLimitOrg,
            USenditDailyLimitPlatform
        );

        var result = await applicationService.TestUSenditIntegrationAsync(req, ct);
        if (result.Success)
            TempData["Success"] = result.Message;
        else
            TempData["Error"] = result.Message;

        await LoadDataAsync(ct);
        return Page();
    }

    public async Task<IActionResult> OnPostSaveResendAsync(CancellationToken ct)
    {
        ActiveTab = "resend";
        var actorId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "PlatformOwner";

        try
        {
            var company = await ResolveInstallationCompanyAsync(ct);
            if (company is null)
            {
                TempData["Error"] = InstallationCompanyError;
                await LoadDataAsync(ct);
                return Page();
            }

            var req = new ConfigureResendIntegrationRequest(
                ResendName,
                ResendApiKey ?? "",
                ResendFromEmail,
                ResendFromName,
                ResendReplyTo,
                ResendBaseUrl,
                ResendWebhookSigningSecret
            );

            await applicationService.ConfigureResendIntegrationAsync(
                actorId,
                company.Id,
                ResendIntegrationId,
                req,
                ct
            );

            TempData["Success"] = $"Conta Resend '{ResendName}' guardada com sucesso para {ResendFromEmail}!";
            return RedirectToPage(new { tab = "resend" });
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            TempData["Error"] = PageErrors.Report(
                HttpContext,
                ex,
                "Não foi possível guardar a conta Resend."
            );
            await LoadDataAsync(ct);
            return Page();
        }
    }

    public string UnknownSmsConfirmation { get; set; } = "";

    public async Task<IActionResult> OnPostCloseUnknownSmsAsync(
        string confirmation,
        bool confirmed,
        CancellationToken ct
    )
    {
        ActiveTab = "usendit";
        var actorId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "PlatformOwner";
        try
        {
            if (await ResolveInstallationCompanyAsync(ct) is not { } company)
            {
                TempData["Error"] = InstallationCompanyError;
                return RedirectToPage(new { tab = ActiveTab });
            }

            if (!confirmed)
                throw new AdminConflictException("Confirme que reviu os SMS no portal uSendit.");
            var closed = await applicationService.CloseUnknownSmsWithoutResendAsync(
                actorId,
                company.Id,
                confirmation,
                ct
            );
            TempData["Success"] =
                closed == 0
                    ? "Não havia SMS com resultado desconhecido por encerrar."
                    : $"{closed} SMS encerrado(s) sem reenvio. O resultado continua desconhecido.";
        }
        catch (AdminConflictException ex)
        {
            TempData["Error"] = ex.Message;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            TempData["Error"] = PageErrors.Report(HttpContext, ex, "Não foi possível encerrar os SMS.");
        }

        return RedirectToPage(new { tab = ActiveTab });
    }

    public async Task<IActionResult> OnPostDeleteAsync(Guid id, CancellationToken ct)
    {
        var actorId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "PlatformOwner";
        try
        {
            if (await ResolveInstallationCompanyAsync(ct) is null)
            {
                TempData["Error"] = InstallationCompanyError;
                return RedirectToPage(new { tab = ActiveTab });
            }

            await applicationService.DeleteIntegrationAsync(actorId, id, ct);
            TempData["Success"] = "Ligação arquivada. Os registos e as associações foram conservados.";
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            TempData["Error"] = PageErrors.Report(HttpContext, ex, "Não foi possível arquivar a ligação.");
        }

        return RedirectToPage(new { tab = ActiveTab });
    }

    private bool HasModelStateErrors(params string[] fields) =>
        fields.Any(field => ModelState.TryGetValue(field, out var entry) && entry.Errors.Count > 0);

    private string? ValidateUSenditModelState()
    {
        if (
            HasModelStateErrors(
                nameof(USenditPricePortugal),
                nameof(USenditPriceInternational),
                nameof(USenditDailyLimitOrg),
                nameof(USenditDailyLimitPlatform)
            )
        )
            return "As tarifas uSendit têm de ser números inteiros de créditos entre 1 e 1000, e os limites diários entre 1 e 2147483647.";

        if (HasModelStateErrors(nameof(USenditIntegrationId)))
            return "O identificador da ligação uSendit é inválido.";

        return null;
    }

    private string? ValidateXdModelState()
    {
        if (HasModelStateErrors(nameof(Port)))
            return "A porta do servidor XD tem de ser um número inteiro entre 1 e 65535.";

        if (HasModelStateErrors(nameof(CustomerEntityType)))
            return "O tipo de entidade de cliente XD tem de ser um número inteiro válido.";

        if (HasModelStateErrors(nameof(IntegrationId), nameof(SelectedEstablishmentIds)))
            return "Verifique os dados introduzidos na ligação XD.";

        return null;
    }

    private async Task<OrganizationView?> ResolveInstallationCompanyAsync(CancellationToken ct)
    {
        try
        {
            var company = InstallationCompany.Resolve(await repository.ListOrganizationsAsync(ct));
            InstallationCompanyName = company?.LegalName;
            InstallationCompanyError = company is null ? MissingCompany : null;
            return company;
        }
        catch (AdminConflictException ex)
        {
            InstallationCompanyName = null;
            InstallationCompanyError = ex.Message;
            return null;
        }
    }

    private async Task LoadDataAsync(CancellationToken ct, bool loadSaved = false)
    {
        USenditPassword = null;
        ModelState.Remove(nameof(USenditPassword));
        // Secrets are write-only: never repopulate them into the form.
        ResendApiKey = null;
        ResendWebhookSigningSecret = null;
        ModelState.Remove(nameof(ResendApiKey));
        ModelState.Remove(nameof(ResendWebhookSigningSecret));

        // The repository refuses to list anything when the installation company is missing or ambiguous,
        // so resolve it first and show the refusal instead of failing the whole page.
        var company = await ResolveInstallationCompanyAsync(ct);
        if (company is null)
        {
            Integrations = [];
            return;
        }

        try
        {
            Integrations = await applicationService.ListIntegrationsAsync(ct);
        }
        catch (AdminConflictException ex)
        {
            // A second company created between the two reads: same refusal as above.
            InstallationCompanyName = null;
            InstallationCompanyError = ex.Message;
            Integrations = [];
            Organizations = [];
            return;
        }

        Organizations = [new(company, await repository.ListEstablishmentsAsync(company.Id, ct))];
        var unknownIds = await repository.ListOpenUnknownSmsAsync(company.Id, ct);
        OpenUnknownSmsIds = unknownIds;
        UnknownSmsConfirmation = GabineteFlow.Communications.SmsOperatorDisposition.Confirmation(
            company.Id,
            unknownIds
        );

        var existingUSendit = Integrations.FirstOrDefault(x =>
            x.Provider == IntegrationProvider.USendit
            && x.Status != "Archived"
            && x.OrganizationId == company.Id
        );
        if (loadSaved && existingUSendit is not null)
        {
            USenditIntegrationId = existingUSendit.Id;
            USenditName = existingUSendit.Name;
            var raw = await repository.GetIntegrationAsync(existingUSendit.Id, ct);
            if (raw is not null)
            {
                var cfg = IntegrationConfigSerializer.DeserializeUSendit(
                    raw.EncryptedConfiguration,
                    raw.OrganizationId,
                    secretProtection
                );
                if (cfg is not null)
                {
                    USenditUsername = cfg.Username;
                    USenditSenderName = cfg.SenderName;
                    USenditMode = cfg.Mode;
                    USenditPricePortugal = cfg.PricePerSegmentPortugal;
                    USenditPriceInternational = cfg.PricePerSegmentInternational;
                    USenditDailyLimitOrg = cfg.DailyLimitOrg;
                    USenditDailyLimitPlatform = cfg.DailyLimitPlatform;
                }
            }
        }

        var existingResend = Integrations.FirstOrDefault(x =>
            x.Provider == IntegrationProvider.Resend
            && x.Status != "Archived"
            && x.OrganizationId == company.Id
        );
        if (loadSaved && existingResend is not null)
        {
            ResendIntegrationId = existingResend.Id;
            ResendName = existingResend.Name;
            var raw = await repository.GetIntegrationAsync(existingResend.Id, ct);
            if (raw is not null)
            {
                var cfg = IntegrationConfigSerializer.DeserializeResend(
                    raw.EncryptedConfiguration,
                    raw.OrganizationId,
                    secretProtection
                );
                if (cfg is not null)
                {
                    ResendFromEmail = cfg.FromEmail;
                    ResendFromName = cfg.FromName;
                    ResendReplyTo = cfg.ReplyTo;
                    ResendBaseUrl = cfg.BaseUrl;
                    // ApiKey and WebhookSigningSecret stay blank: a blank field preserves the stored value.
                }
            }
        }
    }
}

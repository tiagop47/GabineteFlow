using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using GabineteFlow.Admin.Core.Abstractions;
using GabineteFlow.Admin.Core.Dtos;
using GabineteFlow.Admin.Core.Services;
using GabineteFlow.Admin.Domain.Enums;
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

    public IReadOnlyList<IntegrationConnectionView> Integrations { get; private set; } = [];
    public IReadOnlyList<OrgWithEstablishments> Organizations { get; private set; } = [];

    [BindProperty(SupportsGet = true)]
    public string ActiveTab { get; set; } = "xd";

    // --- XD Properties ---
    [BindProperty]
    public Guid? IntegrationId { get; set; }

    [BindProperty]
    public Guid OrganizationId { get; set; }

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
    public string DbUser { get; set; } = "root";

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

    [BindProperty(SupportsGet = true)]
    public Guid? USenditOrganizationId { get; set; }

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

    [BindProperty]
    public string? USenditEndpoint { get; set; }

    // --- Resend Properties ---
    [BindProperty]
    public Guid? ResendIntegrationId { get; set; }

    [BindProperty(SupportsGet = true)]
    public Guid? ResendOrganizationId { get; set; }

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

        if (OrganizationId == Guid.Empty)
        {
            ModelState.AddModelError(nameof(OrganizationId), "A organização é obrigatória.");
            await LoadDataAsync(ct);
            return Page();
        }

        try
        {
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
                OrganizationId,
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

        if (string.IsNullOrWhiteSpace(USenditUsername))
        {
            TempData["Error"] = "O utilizador da conta uSendit é obrigatório.";
            await LoadDataAsync(ct);
            return Page();
        }

        try
        {
            var orgId = USenditOrganizationId ?? Guid.Empty;
            if (orgId == Guid.Empty)
            {
                TempData["Error"] = "Selecione a empresa que vai usar este subutilizador uSendit.";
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
                USenditDailyLimitPlatform,
                USenditEndpoint
            );

            await applicationService.ConfigureUSenditIntegrationAsync(
                actorId,
                orgId,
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
            USenditDailyLimitPlatform,
            USenditEndpoint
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
            var orgId = ResendOrganizationId ?? Guid.Empty;
            if (orgId == Guid.Empty)
            {
                TempData["Error"] = "Selecione a empresa que vai usar esta conta Resend.";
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
                orgId,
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

    public async Task<IActionResult> OnPostDeleteAsync(Guid id, CancellationToken ct)
    {
        var actorId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "PlatformOwner";
        try
        {
            await applicationService.DeleteIntegrationAsync(actorId, id, ct);
            TempData["Success"] = "Ligação arquivada. Os registos e as associações foram conservados.";
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            TempData["Error"] = PageErrors.Report(HttpContext, ex, "Não foi possível arquivar a ligação.");
        }

        return RedirectToPage(new { tab = ActiveTab });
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
        Integrations = await applicationService.ListIntegrationsAsync(ct);

        var orgs = await repository.ListOrganizationsAsync(ct);
        var company = InstallationCompany.Resolve(orgs);
        USenditOrganizationId ??= company?.Id;
        ResendOrganizationId ??= company?.Id;
        if (OrganizationId == Guid.Empty)
            OrganizationId = company?.Id ?? Guid.Empty;
        var orgList = new List<OrgWithEstablishments>();
        foreach (var org in orgs)
        {
            var establishments = await repository.ListEstablishmentsAsync(org.Id, ct);
            orgList.Add(new OrgWithEstablishments(org, establishments));
        }
        Organizations = orgList;

        var existingUSendit = Integrations.FirstOrDefault(x =>
            x.Provider == IntegrationProvider.USendit
            && x.Status != "Archived"
            && x.OrganizationId == USenditOrganizationId
        );
        if (loadSaved && existingUSendit is not null)
        {
            USenditIntegrationId = existingUSendit.Id;
            USenditOrganizationId = existingUSendit.OrganizationId;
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
                    USenditEndpoint = cfg.Endpoint;
                }
            }
        }

        var existingResend = Integrations.FirstOrDefault(x =>
            x.Provider == IntegrationProvider.Resend
            && x.Status != "Archived"
            && x.OrganizationId == ResendOrganizationId
        );
        if (loadSaved && existingResend is not null)
        {
            ResendIntegrationId = existingResend.Id;
            ResendOrganizationId = existingResend.OrganizationId;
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

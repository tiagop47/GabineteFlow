using System.ComponentModel.DataAnnotations;
using GabineteFlow.Admin.Core.Abstractions;
using GabineteFlow.Admin.Core.Dtos;
using GabineteFlow.Admin.Core.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace GabineteFlow.Admin.Api.Pages.Integrations;

public sealed class IndexModel(IAdminRepository repository, AdminApplicationService applicationService)
    : PageModel
{
    public sealed record OrgWithEstablishments(
        OrganizationView Organization,
        IReadOnlyList<EstablishmentView> Establishments
    );

    public IReadOnlyList<IntegrationConnectionView> Integrations { get; private set; } = [];
    public IReadOnlyList<OrgWithEstablishments> Organizations { get; private set; } = [];

    [BindProperty]
    public Guid? IntegrationId { get; set; }

    [BindProperty]
    [Required(ErrorMessage = "A organização é obrigatória.")]
    public Guid OrganizationId { get; set; }

    [BindProperty]
    [Required(ErrorMessage = "O nome da ligação é obrigatório.")]
    [StringLength(100)]
    public string Name { get; set; } = "XD Central";

    [BindProperty]
    [Required(ErrorMessage = "O endereço do servidor XD é obrigatório.")]
    [StringLength(100)]
    public string Host { get; set; } = "127.0.0.1";

    [BindProperty]
    [Range(1, 65535)]
    public int Port { get; set; } = 3308;

    [BindProperty]
    [Required(ErrorMessage = "O nome da base de dados é obrigatório.")]
    [StringLength(50)]
    public string Database { get; set; } = "xd";

    [BindProperty]
    [Required(ErrorMessage = "O utilizador do MariaDB é obrigatório.")]
    [StringLength(50)]
    public string DbUser { get; set; } = "root";

    [BindProperty]
    public string? Password { get; set; }

    [BindProperty]
    public int CustomerEntityType { get; set; } = 0;

    [BindProperty]
    public List<Guid> SelectedEstablishmentIds { get; set; } = [];

    // USendit Form Bindings
    [BindProperty]
    public Guid? USenditIntegrationId { get; set; }

    [BindProperty]
    public Guid USenditOrganizationId { get; set; }

    [BindProperty]
    public string USenditName { get; set; } = "USendit SMS Gateway";

    [BindProperty]
    public string USenditApiKey { get; set; } = "";

    [BindProperty]
    public string? USenditUsername { get; set; }

    [BindProperty]
    public string USenditSenderName { get; set; } = "GabineteFlow";

    [BindProperty]
    public List<Guid> USenditSelectedEstablishmentIds { get; set; } = [];

    // Mailgun Form Bindings
    [BindProperty]
    public Guid? MailgunIntegrationId { get; set; }

    [BindProperty]
    public Guid MailgunOrganizationId { get; set; }

    [BindProperty]
    public string MailgunName { get; set; } = "Mailgun Transacional & Lembretes";

    [BindProperty]
    public string MailgunApiKey { get; set; } = "";

    [BindProperty]
    public string MailgunDomain { get; set; } = "mg.gabineteflow.pt";

    [BindProperty]
    public string MailgunRegion { get; set; } = "EU";

    [BindProperty]
    public string MailgunFromEmail { get; set; } = "notificacoes@mg.gabineteflow.pt";

    [BindProperty]
    public string MailgunFromName { get; set; } = "GabineteFlow";

    [BindProperty]
    public List<Guid> MailgunSelectedEstablishmentIds { get; set; } = [];

    public async Task OnGetAsync(CancellationToken ct)
    {
        await LoadDataAsync(ct);
    }

    public async Task<IActionResult> OnPostSaveAsync(CancellationToken ct)
    {
        var actorId = User.Identity?.Name ?? "PlatformOwner";

        if (!ModelState.IsValid)
        {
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
                CustomerEntityType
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
            return RedirectToPage();
        }
        catch (Exception ex)
        {
            TempData["Error"] = "Erro ao guardar ligação XD: " + ex.Message;
            await LoadDataAsync(ct);
            return Page();
        }
    }

    public async Task<IActionResult> OnPostTestAsync(CancellationToken ct)
    {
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
        {
            TempData["Success"] = result.Message;
        }
        else
        {
            TempData["Error"] = result.Message;
        }

        await LoadDataAsync(ct);
        return Page();
    }

    public async Task<IActionResult> OnPostSaveUSenditAsync(CancellationToken ct)
    {
        var actorId = User.Identity?.Name ?? "PlatformOwner";

        if (USenditOrganizationId == Guid.Empty)
        {
            TempData["Error"] = "Selecione uma organização para o gateway USendit.";
            await LoadDataAsync(ct);
            return Page();
        }

        try
        {
            var req = new ConfigureUSenditIntegrationRequest(
                USenditName,
                USenditApiKey,
                USenditUsername,
                USenditSenderName
            );

            await applicationService.ConfigureUSenditIntegrationAsync(
                actorId,
                USenditOrganizationId,
                USenditIntegrationId,
                req,
                USenditSelectedEstablishmentIds,
                ct
            );

            TempData["Success"] = $"Configuração USendit '{USenditName}' guardada. Envios de SMS bloqueados.";
            return RedirectToPage();
        }
        catch (Exception ex)
        {
            TempData["Error"] = "Erro ao configurar USendit: " + ex.Message;
            await LoadDataAsync(ct);
            return Page();
        }
    }

    public async Task<IActionResult> OnPostTestUSenditAsync(CancellationToken ct)
    {
        var req = new ConfigureUSenditIntegrationRequest(
            USenditName,
            USenditApiKey,
            USenditUsername,
            USenditSenderName
        );

        var result = await applicationService.TestUSenditIntegrationAsync(req, ct);
        if (result.Success)
        {
            TempData["Success"] = result.Message;
        }
        else
        {
            TempData["Error"] = result.Message;
        }

        await LoadDataAsync(ct);
        return Page();
    }

    public async Task<IActionResult> OnPostSaveMailgunAsync(CancellationToken ct)
    {
        var actorId = User.Identity?.Name ?? "PlatformOwner";

        if (MailgunOrganizationId == Guid.Empty)
        {
            TempData["Error"] = "Selecione uma organização para o gateway Mailgun.";
            await LoadDataAsync(ct);
            return Page();
        }

        try
        {
            var req = new ConfigureMailgunIntegrationRequest(
                MailgunName,
                MailgunApiKey,
                MailgunDomain,
                MailgunRegion,
                MailgunFromEmail,
                MailgunFromName
            );

            await applicationService.ConfigureMailgunIntegrationAsync(
                actorId,
                MailgunOrganizationId,
                MailgunIntegrationId,
                req,
                MailgunSelectedEstablishmentIds,
                ct
            );

            TempData["Success"] =
                $"Configuração Mailgun '{MailgunName}' guardada. Envios de email bloqueados.";
            return RedirectToPage();
        }
        catch (Exception ex)
        {
            TempData["Error"] = "Erro ao configurar Mailgun: " + ex.Message;
            await LoadDataAsync(ct);
            return Page();
        }
    }

    public async Task<IActionResult> OnPostTestMailgunAsync(CancellationToken ct)
    {
        var req = new ConfigureMailgunIntegrationRequest(
            MailgunName,
            MailgunApiKey,
            MailgunDomain,
            MailgunRegion,
            MailgunFromEmail,
            MailgunFromName
        );

        var result = await applicationService.TestMailgunIntegrationAsync(req, ct);
        if (result.Success)
        {
            TempData["Success"] = result.Message;
        }
        else
        {
            TempData["Error"] = result.Message;
        }

        await LoadDataAsync(ct);
        return Page();
    }

    public async Task<IActionResult> OnPostDeleteAsync(Guid id, CancellationToken ct)
    {
        var actorId = User.Identity?.Name ?? "PlatformOwner";
        try
        {
            await applicationService.DeleteIntegrationAsync(actorId, id, ct);
            TempData["Success"] = "Ligação arquivada. Os registos e as associações foram conservados.";
        }
        catch (Exception ex)
        {
            TempData["Error"] = "Erro ao arquivar ligação: " + ex.Message;
        }

        return RedirectToPage();
    }

    private async Task LoadDataAsync(CancellationToken ct)
    {
        Integrations = await applicationService.ListIntegrationsAsync(ct);

        var orgs = await repository.ListOrganizationsAsync(ct);
        var orgList = new List<OrgWithEstablishments>();
        foreach (var org in orgs)
        {
            var establishments = await repository.ListEstablishmentsAsync(org.Id, ct);
            orgList.Add(new OrgWithEstablishments(org, establishments));
        }
        Organizations = orgList;
    }
}

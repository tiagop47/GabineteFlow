using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using GabineteFlow.Admin.Core.Services;
using GabineteFlow.Admin.Domain.Entities;
using GabineteFlow.Admin.Domain.Exceptions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace GabineteFlow.Admin.Api.Pages.Backups;

public sealed class IndexModel(BackupAdministrationService backups) : PageModel
{
    public BackupOverview Overview { get; private set; } = null!;
    public BackupDestination? Editing { get; private set; }

    [BindProperty]
    public bool Enabled { get; set; } = true;

    [BindProperty]
    public TimeOnly DailyAt { get; set; } = new(3, 0);

    [BindProperty]
    [StringLength(80)]
    public string TimeZone { get; set; } = "Europe/Lisbon";

    [BindProperty]
    [Range(1, 365)]
    public int LocalRetentionDays { get; set; } = 30;

    [BindProperty]
    [Range(1, 3650)]
    public int RemoteRetentionDays { get; set; } = 90;

    [BindProperty]
    [Range(0, 90)]
    public int RestoreTestIntervalDays { get; set; } = 7;

    [BindProperty]
    [StringLength(1000)]
    public string? EncryptionRecipients { get; set; }

    [BindProperty]
    public int PolicyVersion { get; set; }

    [BindProperty]
    public Guid? DestinationId { get; set; }

    [BindProperty]
    [StringLength(100)]
    public string DestinationName { get; set; } = "";

    [BindProperty]
    [StringLength(253)]
    public string Host { get; set; } = "";

    [BindProperty]
    [Range(1, 65535)]
    public int Port { get; set; } = 22;

    [BindProperty]
    [StringLength(32)]
    public string Username { get; set; } = "";

    [BindProperty]
    [StringLength(251)]
    public string RemoteDirectory { get; set; } = "/backups/gabineteflow";

    [BindProperty]
    [StringLength(2100)]
    public string? HostKey { get; set; }

    private string Actor => User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "PlatformOwner";

    public async Task OnGetAsync(Guid? edit, CancellationToken ct)
    {
        await LoadAsync(edit, ct);
        var policy = Overview.Policy;
        (
            Enabled,
            DailyAt,
            TimeZone,
            LocalRetentionDays,
            RemoteRetentionDays,
            RestoreTestIntervalDays,
            EncryptionRecipients,
            PolicyVersion
        ) = (
            policy.Enabled,
            policy.DailyAt,
            policy.TimeZone,
            policy.LocalRetentionDays,
            policy.RemoteRetentionDays,
            policy.RestoreTestIntervalDays,
            policy.EncryptionRecipients,
            policy.Version
        );
        if (Editing is { } d)
        {
            (DestinationId, DestinationName, Host, Port, Username, RemoteDirectory, HostKey) = (
                d.Id,
                d.Name,
                d.Host,
                d.Port,
                d.Username,
                d.RemoteDirectory,
                d.HostKey
            );
        }
    }

    public Task<IActionResult> OnPostPolicyAsync(CancellationToken ct)
    {
        return Run(
            () =>
                backups.SavePolicyAsync(
                    Actor,
                    new SaveBackupPolicy(
                        Enabled,
                        DailyAt,
                        TimeZone,
                        LocalRetentionDays,
                        RemoteRetentionDays,
                        RestoreTestIntervalDays,
                        EncryptionRecipients,
                        PolicyVersion
                    ),
                    ct
                ),
            "Política de backup guardada. O servidor aplica-a no próximo ciclo (até 1 minuto)."
        );
    }

    public Task<IActionResult> OnPostDestinationAsync(CancellationToken ct)
    {
        var request = new SaveBackupDestination(
            DestinationName,
            Host,
            Port,
            Username,
            RemoteDirectory,
            HostKey
        );
        return Run(
            () =>
                DestinationId is { } id
                    ? backups.UpdateDestinationAsync(Actor, id, request, ct)
                    : backups.AddDestinationAsync(Actor, request, ct),
            "Destino guardado. Foi pedido um teste de ligação ao servidor."
        );
    }

    public Task<IActionResult> OnPostTestAsync(Guid id, CancellationToken ct)
    {
        return Run(
            () => backups.RequestTestAsync(id, ct),
            "Teste de ligação pedido. O resultado aparece em menos de 1 minuto."
        );
    }

    public Task<IActionResult> OnPostTrustAsync(Guid id, CancellationToken ct)
    {
        return Run(
            () => backups.TrustObservedHostKeyAsync(Actor, id, ct),
            "Chave do servidor confirmada. Os envios para este destino ficam ativos."
        );
    }

    public Task<IActionResult> OnPostToggleAsync(Guid id, bool active, CancellationToken ct)
    {
        return Run(
            () => backups.SetDestinationActiveAsync(Actor, id, active, ct),
            active ? "Destino ativado." : "Destino desativado. O histórico é conservado."
        );
    }

    public Task<IActionResult> OnPostRunAsync(CancellationToken ct)
    {
        return Run(
            () => backups.RequestRunAsync(Actor, ct),
            "Backup pedido. O servidor inicia-o em menos de 1 minuto."
        );
    }

    private async Task<IActionResult> Run(Func<Task> action, string success)
    {
        // The page has several forms and every [BindProperty] is validated on every handler:
        // only the fields this form posted count. Field rules themselves live in the domain.
        foreach (var key in ModelState.Keys.Where(k => !Request.Form.ContainsKey(k)).ToList())
        {
            ModelState.Remove(key);
        }

        if (!ModelState.IsValid)
        {
            TempData["Error"] = string.Join(
                " ",
                ModelState.Values.SelectMany(v => v.Errors).Select(e => e.ErrorMessage)
            );
            return RedirectToPage();
        }

        try
        {
            await action();
            TempData["Success"] = success;
        }
        catch (AdminDomainException ex)
        {
            TempData["Error"] = PageErrors.Report(
                HttpContext,
                ex,
                "Não foi possível executar a operação de cópia de segurança."
            );
        }

        return RedirectToPage();
    }

    private async Task LoadAsync(Guid? edit, CancellationToken ct)
    {
        Overview = await backups.GetAsync(ct);
        Editing = edit is { } id ? Overview.Destinations.FirstOrDefault(x => x.Id == id) : null;
    }
}

using GabineteFlow.Admin.Core.Abstractions;
using GabineteFlow.Admin.Core.Services;
using Microsoft.AspNetCore.Mvc;

namespace GabineteFlow.Admin.Api.ViewComponents;

/// <summary>
///     Conditions that need the operator, shown on every page of the panel: backups that are not
///     reaching another server and unresolved application errors. Sending is blocked, so the panel is the alert.
/// </summary>
public sealed class OperationalAlertsViewComponent(
    BackupAdministrationService backups,
    IPlatformErrorService errors,
    TimeProvider clock
) : ViewComponent
{
    public async Task<IViewComponentResult> InvokeAsync()
    {
        var ct = HttpContext.RequestAborted;
        var alerts = new List<Alert>();
        var backup = await backups.GetAsync(ct);
        if (!backup.AgentOnline)
        {
            alerts.Add(new Alert("O agente de backup na VPS não dá sinal.", "/admin/backups"));
        }
        else if (
            backup.Policy.Enabled
            && (
                backup.LastOffsiteSuccess is not { } last || clock.GetUtcNow() - last > TimeSpan.FromHours(36)
            )
        )
        {
            alerts.Add(
                new Alert(
                    backup.LastOffsiteSuccess is { } at
                        ? $"Última cópia fora da VPS há {(int)(clock.GetUtcNow() - at).TotalHours} h."
                        : "Ainda não existe nenhuma cópia fora da VPS.",
                    "/admin/backups"
                )
            );
        }

        // A failed restore test pauses retention on the server: copies pile up on disk until a
        // later run verifies again, so this is critical and stays until a verified run clears it.
        if (backup.RestoreTestFailureAt is { } failedAt)
        {
            alerts.Add(
                new Alert(
                    $"O último teste de restauro falhou ({failedAt:dd/MM/yyyy HH:mm} UTC). A retenção de cópias está pausada e os backups acumulam-se em disco até à próxima verificação.",
                    "/admin/backups"
                )
            );
        }

        var summary = await errors.GetSummaryAsync(ct);
        if (summary.Last24HoursCount > 0)
        {
            alerts.Add(
                new Alert(
                    $"{summary.Last24HoursCount} erro(s) da aplicação nas últimas 24 h ({summary.UnresolvedCount} por resolver).",
                    "/admin/errors"
                )
            );
        }

        return View(alerts);
    }

    public sealed record Alert(string Message, string Link);
}

using GabineteFlow.Admin.Core.Dtos;
using GabineteFlow.Admin.Core.Services;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace GabineteFlow.Admin.Api.Pages.Audit;

public sealed class IndexModel(AdminReadService readService) : PageModel
{
    public IReadOnlyList<CommercialAuditView> Entries { get; private set; } = [];

    public async Task OnGetAsync(CancellationToken ct)
    {
        Entries = await readService.ListAuditAsync(null, 100, ct);
    }
}

using GabineteFlow.Admin.Core.Abstractions;
using GabineteFlow.Admin.Core.Dtos;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace GabineteFlow.Admin.Api.Pages.Audit;

public sealed class IndexModel(IAdminRepository repository) : PageModel
{
    public IReadOnlyList<CommercialAuditView> Entries { get; private set; } = [];

    public async Task OnGetAsync(CancellationToken ct)
    {
        Entries = await repository.ListAuditEntriesAsync(null, 100, ct);
    }
}

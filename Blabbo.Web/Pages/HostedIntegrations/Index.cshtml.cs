using Blabbo.Core.Services;
using Blabbo.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Blabbo.Web.Pages.HostedIntegrations;

public sealed class IndexModel(HostedIntegrationService integrations, ICurrentAccountAccessor accounts) : PageModel
{
    public IReadOnlyList<HostedIntegrationSummary> Items { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync(CancellationToken ct)
    {
        var account = await accounts.GetAsync(ct);
        if (account is null) return Forbid();
        Items = await integrations.ListAsync(account.Id, ct);
        return Page();
    }
}

using AgentDock.Core.Data;
using AgentDock.Core.Mcp;
using AgentDock.Core.Services;
using AgentDock.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;

namespace AgentDock.Web.Pages.HostedIntegrations;

[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class EditModel(HostedIntegrationService integrations, IAgentService agents,
    IConnectionService connections, ICurrentAccountAccessor accounts) : PageModel
{
    [BindProperty] public HostedIntegrationInput Input { get; set; } = new();
    [BindProperty] public string? KeyName { get; set; }
    [TempData] public string? Notice { get; set; }
    public HostedIntegration? Integration { get; private set; }
    public IReadOnlyList<SelectListItem> AgentOptions { get; private set; } = [];
    public IReadOnlyList<SelectListItem> ConnectionOptions { get; private set; } = [];
    public IReadOnlyList<HostedKeySummary> Keys { get; private set; } = [];
    public IReadOnlyList<McpToolSnapshot> Tools { get; private set; } = [];
    public IReadOnlyList<string> Errors { get; private set; } = [];
    public string? NewKey { get; private set; }

    public async Task<IActionResult> OnGetAsync(Guid? id, CancellationToken ct)
    {
        var account = await accounts.GetAsync(ct);
        if (account is null) return Forbid();
        return await LoadAsync(account.Id, id, ct) ? Page() : NotFound();
    }

    public async Task<IActionResult> OnPostAsync(Guid? id, CancellationToken ct)
    {
        var account = await accounts.GetAsync(ct);
        if (account is null) return Forbid();
        if (!ModelState.IsValid)
        {
            Errors = ["Check the form values and try again."];
            return await LoadAsync(account.Id, id, ct, keepInput: true) ? Page() : NotFound();
        }

        var result = await integrations.SaveAsync(account.Id, id, Input, ct);
        if (result.Integration is not null)
        {
            Notice = "Integration saved.";
            return RedirectToPage(new { id = result.Integration.Id });
        }

        Errors = result.Errors;
        return await LoadAsync(account.Id, id, ct, keepInput: true) ? Page() : NotFound();
    }

    public async Task<IActionResult> OnPostCreateKeyAsync(Guid id, CancellationToken ct)
    {
        var account = await accounts.GetAsync(ct);
        if (account is null) return Forbid();
        if (!await LoadAsync(account.Id, id, ct)) return NotFound();
        ModelState.Clear();
        var name = KeyName?.Trim() ?? "";
        if (name.Length is < 1 or > 100)
        {
            Errors = ["Enter a name for this key up to 100 characters."];
            return Page();
        }
        NewKey = await integrations.CreateKeyAsync(account.Id, id, name, ct);
        if (NewKey is null) return NotFound();
        Keys = await integrations.KeysAsync(account.Id, id, ct);
        KeyName = null;
        return Page();
    }

    public async Task<IActionResult> OnPostRevokeKeyAsync(Guid id, Guid keyId, CancellationToken ct)
    {
        var account = await accounts.GetAsync(ct);
        if (account is null) return Forbid();
        if (!await integrations.RevokeKeyAsync(account.Id, id, keyId, ct)) return NotFound();
        Notice = "Key revoked.";
        return RedirectToPage(new { id });
    }

    private async Task<bool> LoadAsync(Guid account, Guid? id, CancellationToken ct, bool keepInput = false)
    {
        if (id.HasValue)
        {
            Integration = await integrations.GetAsync(account, id.Value, ct);
            if (Integration is null) return false;
            Keys = await integrations.KeysAsync(account, id.Value, ct);
            if (!keepInput)
            {
                Input = new HostedIntegrationInput
                {
                    Name = Integration.Name, AgentId = Integration.AgentId, ConnectionId = Integration.ConnectionId,
                    HistoryMode = Integration.HistoryMode, CredentialMode = Integration.CredentialMode,
                    WorkspaceArgument = Integration.WorkspaceArgument, Enabled = Integration.Enabled,
                    PageContextEnabled = Integration.PageContextEnabled,
                    AllowedTools = string.Join("\n", HostedIntegrationService.ToolNames(Integration))
                };
            }
        }

        AgentOptions = (await agents.ListAsync(account, ct))
            .Select(agent => new SelectListItem(agent.Name, agent.Id.ToString())).ToArray();
        ConnectionOptions = (await connections.ListAsync(account, ct)).Where(c => c.Connection.Kind == "Mcp")
            .Select(c => new SelectListItem(c.Connection.Name, c.Connection.Id.ToString())).ToArray();
        if (Input.ConnectionId is Guid connectionId)
            Tools = await connections.SnapshotsAsync(account, connectionId, ct);
        return true;
    }
}

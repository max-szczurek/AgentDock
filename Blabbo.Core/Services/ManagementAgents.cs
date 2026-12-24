using Blabbo.Core.Data;

namespace Blabbo.Core.Services;

// Deliberately omit raw prompts, connection details, transcripts, internal IDs and credentials.
public sealed record AgentSummary(Guid Id, string Name, bool Published, bool Enabled);
public sealed record AgentVersion(string Revision, string Name, string DefaultModel, bool LockModelFamily,
    bool ShowModelSelector, bool KnowledgeRequired, AppearanceSettings Appearance, string[] Origins)
{
    public string? Description { get; init; }
    public string? PinnedModelId { get; init; }
    public required string[] AllowedModelFamilies { get; init; }
    public int MaxOutputTokens { get; init; }
    public bool AllowExternalSessionId { get; init; }
    public bool WebSearchEnabled { get; init; }
    public int WebSearchMaxUses { get; init; }
    public required string WebSearchDomainMode { get; init; }
    public required List<string> WebSearchDomains { get; init; }
    public required AgentLimits Limits { get; init; }

    public static AgentVersion From(Agent agent) => new(Convert.ToBase64String(agent.ConcurrencyStamp),
        agent.Name, agent.DefaultModelFamily, agent.LockModelFamily, agent.ShowModelSelector,
        agent.KnowledgeRequired, AppearanceSettings.FromJson(agent.AppearanceJson),
        agent.Origins.Where(o => o.AccountId == agent.AccountId && o.AgentId == agent.Id)
            .Select(o => o.Origin).Order().ToArray())
    {
        Description = agent.Description, PinnedModelId = agent.PinnedModelId,
        AllowedModelFamilies = agent.AllowedModelFamilies.Split(','), MaxOutputTokens = agent.MaxOutputTokens,
        AllowExternalSessionId = agent.AllowExternalSessionId, WebSearchEnabled = agent.WebSearchEnabled,
        WebSearchMaxUses = agent.WebSearchMaxUses, WebSearchDomainMode = agent.WebSearchDomainMode,
        WebSearchDomains = AgentService.ToInput(agent).WebSearchDomains, Limits = AgentLimits.FromJson(agent.LimitsJson)
    };
}

public sealed record AgentDetail(Guid Id, bool Enabled, AgentVersion? Draft, AgentVersion? Published)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public string Tag => $"\"{Effective.Revision}.{Published?.Revision}\"";
    public static string VersionTag(Agent working, Agent root) =>
        $"\"{Convert.ToBase64String(working.ConcurrencyStamp)}.{(root.HasPublished ? Convert.ToBase64String(root.ConcurrencyStamp) : null)}\"";
    public bool InstructionsChanged { get; init; }
    public AgentVersion Effective => (Draft ?? Published)!;

    public IEnumerable<string> Changes()
    {
        if (Draft == null) yield break;
        if (Published == null) { yield return "unpublished"; yield break; }
        if (InstructionsChanged) yield return "systemPrompt";
        if (Draft.Description != Published.Description) yield return "description";
        if (Draft.PinnedModelId != Published.PinnedModelId) yield return "pinnedModelId";
        if (!Draft.AllowedModelFamilies.SequenceEqual(Published.AllowedModelFamilies)) yield return "allowedModelFamilies";
        if (Draft.MaxOutputTokens != Published.MaxOutputTokens) yield return "maxOutputTokens";
        if (Draft.AllowExternalSessionId != Published.AllowExternalSessionId) yield return "allowExternalSessionId";
        if (Draft.WebSearchEnabled != Published.WebSearchEnabled) yield return "webSearchEnabled";
        if (Draft.WebSearchMaxUses != Published.WebSearchMaxUses) yield return "webSearchMaxUses";
        if (Draft.WebSearchDomainMode != Published.WebSearchDomainMode) yield return "webSearchDomainMode";
        if (!Draft.WebSearchDomains.SequenceEqual(Published.WebSearchDomains)) yield return "webSearchDomains";
        if (Draft.Limits.ToJson() != Published.Limits.ToJson()) yield return "limits";
        if (Draft.Name != Published.Name) yield return "name";
        if (Draft.DefaultModel != Published.DefaultModel) yield return "defaultModel";
        if (Draft.LockModelFamily != Published.LockModelFamily) yield return "lockModelFamily";
        if (Draft.ShowModelSelector != Published.ShowModelSelector) yield return "showModelSelector";
        if (Draft.KnowledgeRequired != Published.KnowledgeRequired) yield return "knowledgeRequired";
        if (!Draft.Origins.SequenceEqual(Published.Origins)) yield return "origins";
        if (Draft.Appearance != Published.Appearance) yield return "appearance";
    }
}

public sealed class ManagementAgents(IAgentService agents, AgentDraftService drafts)
{
    public async Task<AgentSummary[]> ListAsync(Guid account, CancellationToken ct) =>
        (await agents.ListAsync(account, ct)).Select(a =>
            new AgentSummary(a.Id, a.Name, a.HasPublished, a.Status == "Enabled")).ToArray();

    public async Task<AgentDetail?> GetAsync(Guid account, Guid id, CancellationToken ct)
    {
        if (await agents.GetAsync(account, id, ct) is not { } root) return null;
        var draft = root.HasPublished ? await drafts.FindAsync(account, id, ct) : root;
        return new(id, root.Status == "Enabled", draft == null ? null : AgentVersion.From(draft),
            root.HasPublished ? AgentVersion.From(root) : null)
        { InstructionsChanged = draft != null && root.HasPublished && draft.SystemPrompt != root.SystemPrompt };
    }

    // Null means omitted. An empty optional value explicitly clears the field.
    public async Task<AgentResult> UpdateAppearanceAsync(Account owner, Guid id, byte[] expected,
        string? title, string? welcomeMessage, CancellationToken ct)
    {
        if (await agents.GetAsync(owner.Id, id, ct) is not { } root) return AgentResult.Fail("Agent not found.");
        var input = AgentService.ToInput(await drafts.FindAsync(owner.Id, id, ct) ?? root);
        input.ConcurrencyStamp = expected;
        input.Appearance = input.Appearance with
        {
            Title = title ?? input.Appearance.Title,
            WelcomeMessage = welcomeMessage ?? input.Appearance.WelcomeMessage
        };
        return await SaveAsync(owner, id, input, ct);
    }

    public Task<AgentResult> SaveAsync(Account owner, Guid id, AgentInput input, CancellationToken ct)
    {
        input.Appearance = input.Appearance with { Title = input.Appearance.Title.Trim() };
        return drafts.SaveAsync(owner.Id, id, input, ct, owner.OwnerUserId);
    }
}

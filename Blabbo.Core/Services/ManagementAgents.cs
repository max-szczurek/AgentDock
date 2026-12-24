using Blabbo.Core.Data;

namespace Blabbo.Core.Services;

// Deliberately omit raw prompts, connection details, transcripts, internal IDs and credentials.
public sealed record AgentSummary(Guid Id, string Name, bool Published, bool Enabled);
public sealed record AgentVersion(string Revision, string Name, string DefaultModel, bool LockModelFamily,
    bool ShowModelSelector, bool KnowledgeRequired, AppearanceSettings Appearance, string[] Origins)
{
    public static AgentVersion From(Agent agent) => new(Convert.ToBase64String(agent.ConcurrencyStamp),
        agent.Name, agent.DefaultModelFamily, agent.LockModelFamily, agent.ShowModelSelector,
        agent.KnowledgeRequired, AppearanceSettings.FromJson(agent.AppearanceJson),
        agent.Origins.Where(o => o.AccountId == agent.AccountId && o.AgentId == agent.Id)
            .Select(o => o.Origin).Order().ToArray());
}

public sealed record AgentDetail(Guid Id, bool Enabled, AgentVersion? Draft, AgentVersion? Published)
{
    public AgentVersion Effective => (Draft ?? Published)!;

    public IEnumerable<string> Changes()
    {
        if (Draft == null) yield break;
        if (Published == null) { yield return "unpublished"; yield break; }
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
            root.HasPublished ? AgentVersion.From(root) : null);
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

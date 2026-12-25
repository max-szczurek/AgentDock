using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Blabbo.Core.Data;
using Blabbo.Core.Runtime;
using Microsoft.EntityFrameworkCore;

namespace Blabbo.Core.Knowledge;

public sealed record KnowledgeRead(Guid LibraryId, Guid? SyncRequestId, Guid? VisitorGrantId,
    Guid? SourceId = null, int? SourceVersion = null);
public sealed record HostedKnowledgeAccess(Guid User, Guid Workspace, Guid? IntegrationId, Guid? KeyId, string HistoryMode, DateTime? UpdatedUtc = null);

// These values are supplied by authenticated server entry points, never bound from a request body.
public sealed record KnowledgeTurn(Agent Agent, string Text, VisitorSession? Session = null, Conversation? Conversation = null,
    string? PreviewOwner = null, HostedKnowledgeAccess? Hosted = null, IReadOnlyList<ExecutionMessage>? HostMessages = null,
    Guid? ThreadId = null, string? Continuation = null)
{
    public bool IsPreview => Session?.Mode == "Preview";
}

public sealed record KnowledgeEvidence(bool Engaged, bool Unavailable, IReadOnlyList<KnowledgeHit> Passages, IReadOnlyList<KnowledgeRead> Reads,
    string? Reference = null, bool Clarify = false);

/// <summary>Resolves the authorized revision and its bindings before accessing any provider.</summary>
public sealed class KnowledgeRetrieval(BlabboDbContext db, KnowledgeOptions options, KnowledgeLibraries libraries, TimeProvider time,
    IDataProtectionProvider protection)
{
    internal AnswerReferences References { get; } = new(protection, time);

    private async Task<string?> PreviousToken(KnowledgeTurn request, CancellationToken ct)
    {
        if (request.Conversation is not { } c) return request.Continuation;
        var json = await db.ConversationMessages.AsNoTracking()
            .Where(m => m.AccountId == request.Agent.AccountId && m.ConversationId == c.Id && m.Role == "assistant")
            .OrderByDescending(m => m.Sequence)
            .Select(m => m.KnowledgePreview && !m.IsIncomplete && m.StopReason == "end_turn" ? m.ContentJson : null)
            .FirstOrDefaultAsync(ct);
        if (json == null) return null;
        try
        {
            using var content = JsonDocument.Parse(json);
            var blocks = content.RootElement;
            return blocks.ValueKind == JsonValueKind.Array && blocks.GetArrayLength() > 0 &&
                blocks[0].ValueKind == JsonValueKind.Object && blocks[0].TryGetProperty("answerReference", out var token)
                && token.ValueKind == JsonValueKind.String ? token.GetString() : null;
        }
        catch (JsonException) { return null; }
    }

    private const int PassageLimit = 5;
    private const int CharacterBudget = 6_000;

    public async Task<KnowledgeEvidence> RetrieveAsync(KnowledgeTurn request, CancellationToken ct,
        Func<string[], string?, Task<string?>>? resolve = null)
    {
        var required = request.Agent.KnowledgeRequired;
        if (request.IsPreview ? request.PreviewOwner is null : !request.Agent.KnowledgeEverPublished)
            return new(false, false, [], []);
        if (!options.Allows(request.Agent.AccountId))
            return new(required, required, [], []);

        if (!await IsCurrentAsync(request, [], ct)) return new(true, true, [], []);
        var assigned = await Bindings(request).OrderBy(x => x.Library.Id).Take(3).ToListAsync(ct);
        if (assigned.Count == 0) return new(required, required && !request.IsPreview, [], []);

        var query = request.Text.Trim();
        if (query.Length == 0) return new(true, false, [], []);
        var expanded = !request.IsPreview && options.ConversationMemory;
        var position = expanded ? AnswerReferences.Position(query) : null;
        string? reference = null;
        string? selected = null;
        KnowledgeRead[] dependencies = [];
        if (position is { } index)
        {
            reference = await PreviousToken(request, ct);
            var state = References.Open(request, reference);
            if (state == null || index == 0 || index > state.Labels.Length ||
                !await IsCurrentAsync(request, state.Reads, ct))
                return new(true, false, [], [], Clarify: true);
            dependencies = state.Reads;
            selected = index == -1 ? state.Labels[^1] : state.Labels[index - 1];
        }
        if (resolve != null && expanded && (selected != null || KnowledgeFollowups.Candidate(query)))
        {
            var prior = await KnowledgeFollowups.PriorAsync(db, request, ct);
            if (selected != null || prior.Length > 0 || query.Length > 500)
            {
                var resolved = await resolve(prior, selected);
                if (resolved == null) return new(true, false, [], []);
                query = resolved;
            }
        }
        if (query.Length > 500) query = query[..500].TrimEnd();
        if (dependencies.Length > 0 && !await IsCurrentAsync(request, dependencies, ct))
            return new(true, true, [], []);
        var passages = new List<IReadOnlyList<KnowledgeHit>>();
        var previewReads = new List<KnowledgeRead>();
        var unavailable = false;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(24));
        foreach (var assignment in assigned)
        {
            var library = assignment.Library;
            var read = new KnowledgeRead(library.Id, library.SyncRequestId, null);
            if (request.IsPreview ? library.State != "Ready" : !KnowledgeVisitorAccess.CanSearch(library))
            {
                unavailable = true;
                continue;
            }
            try
            {
                if (request.IsPreview && !await IsCurrentAsync(request, [read], timeout.Token))
                    return new(true, true, [], []);
                var hits = await libraries.SearchRevisionAsync(request.Agent.AccountId, library.Id,
                    request.Agent.DraftOfId ?? request.Agent.Id, request.Agent.Id, query, timeout.Token, forVisitors: !request.IsPreview);
                if (request.IsPreview) previewReads.Add(read);
                passages.Add(hits.Take(expanded ? KnowledgeExcerpt.CandidateCount : PassageLimit).ToList());
            }
            catch (Exception ex) when (ex is KeyNotFoundException or KnowledgeInputException)
            {
                unavailable = true;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                unavailable = true;
                break;
            }
        }
        var merged = expanded ? KnowledgeExcerpt.SelectEvidence(passages, query) : Merge(passages);
        // Verify every passage that will enter the answer request, even if the model never cites it.
        if (!request.IsPreview && merged.Any(hit => hit.Read is null)) return new(true, true, [], []);
        var reads = request.IsPreview ? previewReads.ToArray() : merged.Select(hit => hit.Read!).Concat(dependencies).Distinct().ToArray();
        return await IsCurrentAsync(request, reads, ct) ? new(true, unavailable, merged, reads, reference) : new(true, true, [], []);
    }

    private static List<KnowledgeHit> Merge(List<IReadOnlyList<KnowledgeHit>> passages)
    {
        // Round robin across libraries so the first library cannot consume the whole budget.
        var merged = new List<KnowledgeHit>();
        var seen = new HashSet<(string Url, Guid? Document, string Text)>();
        var used = 0;
        for (var i = 0; i < PassageLimit && merged.Count < PassageLimit && used < CharacterBudget; i++)
        {
            foreach (var set in passages.Where(s => i < s.Count))
            {
                var hit = set[i];
                if (string.IsNullOrWhiteSpace(hit.Text) || !seen.Add((hit.SourceUrl, hit.DocumentId, hit.Text))) continue;
                var length = Math.Min(hit.Text.Length, CharacterBudget - used);
                if (length <= 0 || merged.Count >= PassageLimit) break;
                merged.Add(hit with { Text = hit.Text[..length] });
                used += length;
            }
        }
        return merged;
    }

    public async Task<bool> IsCurrentAsync(KnowledgeTurn request, IReadOnlyList<KnowledgeRead> reads, CancellationToken ct)
    {
        var agent = request.Agent;
        if (!options.Allows(agent.AccountId)) return false;
        var current = db.Agents.AsNoTracking().Where(a => a.AccountId == agent.AccountId && a.Id == agent.Id && a.DeletedUtc == null
            && db.Accounts.Any(x => x.Id == a.AccountId && x.Status == "Active"));
        if (request.IsPreview)
        {
            if (request.PreviewOwner is not { } owner) return false;
            current = current.Where(a => db.Accounts.Any(x => x.Id == a.AccountId && x.OwnerUserId == owner)
                && (a.DraftOfId != null || !db.Agents.Any(d => d.AccountId == a.AccountId
                    && d.DraftOfId == a.Id && d.DeletedUtc == null)));
        }
        else
        {
            current = current.Where(a => a.DraftOfId == null && a.HasPublished && a.Status == "Enabled" && a.KnowledgeEverPublished);
            if (request.Hosted is { } host)
            {
                if (host.User == Guid.Empty || host.Workspace == Guid.Empty) return false;
                if (host.IntegrationId is { } integration)
                    current = current.Where(a => db.HostedIntegrations.Any(i => i.Id == integration
                        && i.AccountId == a.AccountId && i.AgentId == a.Id && i.Enabled && i.HistoryMode == host.HistoryMode && i.UpdatedUtc == host.UpdatedUtc
                        && db.HostedIntegrationKeys.Any(k => k.IntegrationId == i.Id && k.Id == host.KeyId && k.RevokedUtc == null)));
                else if (host.KeyId is not null) return false;
            }
        }

        if (request.Session is { } session)
        {
            if (!MatchesConversation(request, session)) return false;
            var now = time.GetUtcNow().UtcDateTime;
            var sessions = db.VisitorSessions.Where(s => s.Id == session.Id && s.AgentId == agent.Id
                && s.AccountId == agent.AccountId && s.Mode == session.Mode && s.RevokedUtc == null);
            if (session.Mode == "Signed")
            {
                if (request.Hosted is not { } host || host.HistoryMode != HostedIntegration.ManagedHistory) return false;
                var identity = host.IntegrationId is null ? $"inventory:{host.User:N}:{host.Workspace:N}" : host.User.ToString("N");
                sessions = sessions.Where(s => s.ExternalUserId == identity && s.ExternalSessionId == host.Workspace
                    && s.HostedIntegrationId == host.IntegrationId);
            }
            else
            {
                if (request.Hosted is not null || session.Mode is not ("Public" or "Preview")) return false;
                sessions = sessions.Where(s => s.ExpiresUtc > now);
                if (session.Mode == "Public")
                    current = current.Where(a => a.IdentityMode == "Public" && a.Origins.Any(o => o.Origin == session.HostOrigin));
            }
            if (!await sessions.AnyAsync(ct)) return false;
        }
        else if (request.Hosted is not { HistoryMode: "Host" } || request.Conversation is not null) return false;

        var stamp = await current.Select(a => a.ConcurrencyStamp).SingleOrDefaultAsync(ct);
        if (stamp is null || !stamp.AsSpan().SequenceEqual(agent.ConcurrencyStamp)) return false;
        if (reads.Count == 0) return true;

        var ids = reads.Select(x => x.LibraryId).ToArray();
        if (!request.IsPreview)
        {
            var approved = await KnowledgeVisitorAccess.CurrentReadsAsync(db, agent.AccountId, agent.Id, ids, ct);
            return reads.All(approved.Contains);
        }
        var ready = await Bindings(request).Where(x => ids.Contains(x.Library.Id)
                && x.Library.State == "Ready" && x.Library.KnowledgeBaseId != null)
            .Select(x => new KnowledgeRead(x.Library.Id, x.Library.SyncRequestId, null)).ToListAsync(ct);
        return ready.Count == reads.Count && reads.All(ready.Contains);
    }

    private static bool MatchesConversation(KnowledgeTurn request, VisitorSession session)
    {
        var a = request.Agent;
        var c = request.Conversation;
        return session.AccountId == a.AccountId && session.AgentId == a.Id
            && c is not null && c.AccountId == a.AccountId && c.AgentId == a.Id
            && c.HostedIntegrationId == session.HostedIntegrationId && c.ExternalUserId == session.ExternalUserId
            && (session.ExternalSessionId is null ? c.VisitorSessionId == session.Id : c.ExternalSessionId == session.ExternalSessionId);
    }

    private IQueryable<Binding> Bindings(KnowledgeTurn request) =>
        from library in db.KnowledgeLibraries.AsNoTracking()
        join link in db.AgentKnowledgeLibraries on new { library.AccountId, LibraryId = library.Id } equals new { link.AccountId, link.LibraryId }
        where library.AccountId == request.Agent.AccountId && link.AgentId == request.Agent.Id
            && (request.IsPreview || link.VisitorSourceGrantsJson != null)
        select new Binding { Library = library };

    private sealed class Binding
    {
        public KnowledgeLibrary Library { get; init; } = null!;
    }
}

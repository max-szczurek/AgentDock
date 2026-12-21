using Blabbo.Core.Data;
using Blabbo.Core.Services;
using Microsoft.EntityFrameworkCore;

namespace Blabbo.Core.Knowledge;

public sealed record KnowledgeSelection(IReadOnlyList<Guid> Libraries, bool Required, IReadOnlyList<Guid>? VisitorLibraries = null);

public sealed class KnowledgeAssignments(BlabboDbContext db, AgentDraftService drafts, KnowledgeOptions options)
{
    public async Task<Agent?> WorkingAsync(Guid accountId, Guid rootId, CancellationToken ct) =>
        await drafts.FindAsync(accountId, rootId, ct)
        ?? await db.Agents.AsNoTracking().SingleOrDefaultAsync(a => a.AccountId == accountId && a.Id == rootId
            && a.DraftOfId == null && a.DeletedUtc == null, ct);

    public async Task<KnowledgeSelection> LoadAsync(Agent working, CancellationToken ct)
    {
        var links = await db.AgentKnowledgeLibraries.AsNoTracking()
            .Where(a => a.AccountId == working.AccountId && a.AgentId == working.Id).ToListAsync(ct);
        return new(links.Select(a => a.LibraryId).ToArray(), working.KnowledgeRequired,
            links.Where(a => a.VisitorGrantId != null).Select(a => a.LibraryId).ToArray());
    }

    public Task<IReadOnlyList<string>> SaveAsync(Guid accountId, Guid rootId, byte[]? revision,
        IEnumerable<Guid> libraries, bool required, CancellationToken ct, IEnumerable<Guid>? visitorLibraries = null)
    {
        if (!options.Allows(accountId)) throw new KeyNotFoundException();
        var ids = libraries.Distinct().Take(4).ToArray();
        if (ids.Length > 3) return Task.FromResult<IReadOnlyList<string>>(["Choose up to three libraries."]);
        if (required && ids.Length == 0) return Task.FromResult<IReadOnlyList<string>>(["Assign a library before requiring sources."]);
        var visitorIds = (visitorLibraries ?? []).Distinct().Take(4).ToArray();
        if (visitorIds.Except(ids).Any()) return Task.FromResult<IReadOnlyList<string>>(
            ["Assign a library before approving it for visitors."]);
        return drafts.SaveAssignmentsAsync(accountId, rootId, revision,
            workingId => ReplaceAsync(accountId, workingId, ids, required, visitorIds, ct), ct);
    }

    private async Task<IReadOnlyList<string>> ReplaceAsync(Guid accountId, Guid workingId, Guid[] ids, bool required, Guid[] visitorIds, CancellationToken ct)
    {
        var count = await db.KnowledgeLibraries.CountAsync(l => l.AccountId == accountId
            && l.State != "Deleting" && ids.Contains(l.Id), ct);
        if (count != ids.Length) return ["A selected library is unavailable."];
        var working = await db.Agents.SingleAsync(a => a.AccountId == accountId && a.Id == workingId, ct);
        var current = await db.AgentKnowledgeLibraries.Where(l => l.AccountId == accountId && l.AgentId == workingId).ToListAsync(ct);
        db.AgentKnowledgeLibraries.RemoveRange(current.Where(a => !ids.Contains(a.LibraryId)));
        foreach (var link in current.Where(a => ids.Contains(a.LibraryId)))
            link.VisitorGrantId = visitorIds.Contains(link.LibraryId) ? link.VisitorGrantId ?? Guid.NewGuid() : null;
        db.AgentKnowledgeLibraries.AddRange(ids.Except(current.Select(a => a.LibraryId)).Select(id => new AgentKnowledgeLibrary
        {
            AccountId = accountId, AgentId = workingId, LibraryId = id,
            VisitorGrantId = visitorIds.Contains(id) ? Guid.NewGuid() : null
        }));
        working.KnowledgeRequired = required;
        return [];
    }
}

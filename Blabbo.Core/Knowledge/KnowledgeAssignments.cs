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
        var links = await (from link in db.AgentKnowledgeLibraries.AsNoTracking()
            join library in db.KnowledgeLibraries.AsNoTracking()
                on new { link.AccountId, link.LibraryId } equals new { library.AccountId, LibraryId = library.Id }
            where link.AccountId == working.AccountId && link.AgentId == working.Id
            select new
            {
                link.LibraryId,
                Approved = link.VisitorGrantId != null && link.VisitorSourceSetVersion == library.SourceSetVersion
            }).ToListAsync(ct);
        return new(links.Select(a => a.LibraryId).ToArray(), working.KnowledgeRequired,
            links.Where(a => a.Approved).Select(a => a.LibraryId).ToArray());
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
        var versions = await db.KnowledgeLibraries.Where(l => l.AccountId == accountId
            && l.State != "Deleting" && ids.Contains(l.Id))
            .ToDictionaryAsync(l => l.Id, l => l.SourceSetVersion, ct);
        if (versions.Count != ids.Length) return ["A selected library is unavailable."];
        var working = await db.Agents.SingleAsync(a => a.AccountId == accountId && a.Id == workingId, ct);
        var current = await db.AgentKnowledgeLibraries.Where(l => l.AccountId == accountId && l.AgentId == workingId).ToListAsync(ct);
        db.AgentKnowledgeLibraries.RemoveRange(current.Where(a => !ids.Contains(a.LibraryId)));
        foreach (var link in current.Where(a => ids.Contains(a.LibraryId)))
        {
            var version = versions[link.LibraryId];
            link.VisitorGrantId = visitorIds.Contains(link.LibraryId)
                ? (link.VisitorSourceSetVersion == version ? link.VisitorGrantId : null) ?? Guid.NewGuid()
                : null;
            link.VisitorSourceSetVersion = version;
        }
        db.AgentKnowledgeLibraries.AddRange(ids.Except(current.Select(a => a.LibraryId)).Select(id => new AgentKnowledgeLibrary
        {
            AccountId = accountId, AgentId = workingId, LibraryId = id,
            VisitorGrantId = visitorIds.Contains(id) ? Guid.NewGuid() : null, VisitorSourceSetVersion = versions[id]
        }));
        working.KnowledgeRequired = required;
        return [];
    }
}

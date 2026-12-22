using System.Globalization;
using System.Text.Json;
using Blabbo.Core.Data;
using Blabbo.Core.Services;
using Microsoft.EntityFrameworkCore;

namespace Blabbo.Core.Knowledge;

public sealed record KnowledgeSelection(IReadOnlyList<Guid> Libraries, bool Required,
    IReadOnlyList<KnowledgeSourceApproval>? VisitorSources = null, bool VisitorApprovalNeedsReview = false);

public sealed record KnowledgeSourceApproval(Guid SourceId, int LibraryVersion)
{
    public string FormValue => $"{SourceId:N}:{LibraryVersion.ToString(CultureInfo.InvariantCulture)}";

    public static KnowledgeSourceApproval? Parse(string value)
    {
        var fields = value.Split(':', 2);
        return fields.Length == 2 && Guid.TryParseExact(fields[0], "N", out var id)
            && int.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out var version)
            ? new(id, version) : null;
    }

    internal static Guid[] ReadIds(string? json)
    {
        if (json is null) return [];
        try { return JsonSerializer.Deserialize<Guid[]>(json) ?? []; }
        catch (JsonException) { return []; }
    }
}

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
                link.LibraryId, library.SourceSetVersion,
                Approvals = link.VisitorGrantId != null && link.VisitorSourceSetVersion == library.SourceSetVersion
                    ? link.VisitorSourcesJson : null,
                NeedsReview = link.VisitorGrantId != null && link.VisitorSourceSetVersion != library.SourceSetVersion
            }).ToListAsync(ct);
        return new(links.Select(a => a.LibraryId).ToArray(), working.KnowledgeRequired,
            links.SelectMany(a => KnowledgeSourceApproval.ReadIds(a.Approvals)
                .Select(id => new KnowledgeSourceApproval(id, a.SourceSetVersion))).ToArray(),
            links.Any(a => a.NeedsReview));
    }

    public Task<IReadOnlyList<string>> SaveAsync(Guid accountId, Guid rootId, byte[]? revision,
        IEnumerable<Guid> libraries, bool required, CancellationToken ct, IEnumerable<KnowledgeSourceApproval>? visitorSources = null)
    {
        if (!options.Allows(accountId)) throw new KeyNotFoundException();
        var ids = libraries.Distinct().Take(4).ToArray();
        if (ids.Length > 3) return Task.FromResult<IReadOnlyList<string>>(["Choose up to three libraries."]);
        if (required && ids.Length == 0) return Task.FromResult<IReadOnlyList<string>>(["Assign a library before requiring sources."]);
        var approvals = (visitorSources ?? []).Distinct().Take(16).ToArray();
        if (approvals.Length > 15)
            return Task.FromResult<IReadOnlyList<string>>(["Choose up to fifteen visitor sources."]);
        return drafts.SaveAssignmentsAsync(accountId, rootId, revision,
            workingId => ReplaceAsync(accountId, workingId, ids, required, approvals, ct), ct);
    }

    private async Task<IReadOnlyList<string>> ReplaceAsync(Guid accountId, Guid workingId, Guid[] ids, bool required,
        KnowledgeSourceApproval[] approvals, CancellationToken ct)
    {
        var libraries = await db.KnowledgeLibraries.AsNoTracking().Include(l => l.Sources)
            .Where(l => l.AccountId == accountId && l.State != "Deleting" && ids.Contains(l.Id)).ToListAsync(ct);
        if (libraries.Count != ids.Length) return ["A selected library is unavailable."];

        var available = libraries.SelectMany(l => l.Sources
            .Where(s => s.VisitorEligible && s.DocumentState != "Removing")
            .Select(s => new KnowledgeSourceApproval(s.Id, l.SourceSetVersion))).ToHashSet();
        if (!available.IsSupersetOf(approvals))
            return ["Choose eligible sources from assigned libraries. If a source changed, reload the page and review it again."];

        var working = await db.Agents.SingleAsync(a => a.AccountId == accountId && a.Id == workingId, ct);
        var current = await db.AgentKnowledgeLibraries.Where(l => l.AccountId == accountId && l.AgentId == workingId).ToListAsync(ct);
        db.AgentKnowledgeLibraries.RemoveRange(current.Where(a => !ids.Contains(a.LibraryId)));
        var approved = approvals.Select(a => a.SourceId).ToHashSet();
        foreach (var library in libraries)
        {
            var link = current.SingleOrDefault(a => a.LibraryId == library.Id);
            if (link is null)
            {
                link = new() { AccountId = accountId, AgentId = workingId, LibraryId = library.Id };
                db.AgentKnowledgeLibraries.Add(link);
            }
            var sourceIds = library.Sources.Where(s => approved.Contains(s.Id)).Select(s => s.Id).Order().ToArray();
            var json = sourceIds.Length == 0 ? null : JsonSerializer.Serialize(sourceIds);
            if (link.VisitorSourceSetVersion != library.SourceSetVersion || link.VisitorSourcesJson != json)
                link.VisitorGrantId = json is null ? null : Guid.NewGuid();
            link.VisitorSourceSetVersion = library.SourceSetVersion;
            link.VisitorSourcesJson = json;
        }
        working.KnowledgeRequired = required;
        return [];
    }
}

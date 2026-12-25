using System.Data;
using System.Security.Cryptography;
using Blabbo.Core.Data;
using Microsoft.EntityFrameworkCore;

namespace Blabbo.Core.Knowledge;

public sealed record ManualSlot(Guid SourceId, Guid OriginalObject, int OriginalVersion);
public sealed record ManualTarget(Guid AgentId, ManualSlot First, ManualSlot Second);
public enum ManualState { Blocked, Indexing, Failed, Checking, Published, Current }

public sealed partial class KnowledgeLibraries
{
    private sealed record Pair(Agent Agent, KnowledgeLibrary Live, KnowledgeLibrary Spare)
    {
        public KnowledgeSource Active => Live.Sources.Single();
        public KnowledgeSource Candidate => Spare.Sources.Single();
    }

    private static string ManualKey(KnowledgeSource source, string hash, int version) =>
        $"{KnowledgeDocuments.Prefix(source)}help-{hash}-{version}.md";

    private static bool MatchesSlot(KnowledgeSource s, ManualSlot slot)
    {
        if (s.Kind != KnowledgeSource.Document || s.Id != slot.SourceId || !s.VisitorEligible
            || s.PublicDocumentUrl != null || s.IsPastedText || s.DocumentName != "user-manual.md"
            || s.DocumentKey is not { } key || s.DocumentState is not ("Stored" or "Uploading")) return false;
        var prefix = KnowledgeDocuments.Prefix(s);
        if (s.ApprovalVersion == slot.OriginalVersion && s.DocumentState == "Stored")
            return key == $"{prefix}{slot.OriginalObject:N}.md";
        // Owner uploads use random GUIDs. Never adopt or overwrite one, even if its filename matches.
        var start = prefix.Length + "help-".Length;
        return s.ApprovalVersion > slot.OriginalVersion && key.Length >= start + 64
            && key == ManualKey(s, key.Substring(start, 64), s.ApprovalVersion);
    }

    private async Task<Pair?> LoadPairAsync(ManualTarget target, CancellationToken ct)
    {
        var agent = await db.Agents.SingleOrDefaultAsync(a => a.Id == target.AgentId && a.DraftOfId == null
            && a.HasPublished && a.Status == "Enabled" && a.DeletedUtc == null && a.KnowledgeRequired
            && a.KnowledgeEverPublished && db.Accounts.Any(x => x.Id == a.AccountId && x.Status == "Active"), ct);
        if (agent == null || !options.Allows(agent.AccountId) || !options.DocumentsConfigured) return null;
        var ids = new[] { target.First.SourceId, target.Second.SourceId };
        var libraries = await Owned(agent.AccountId).Include(l => l.Sources)
            .Where(l => l.Sources.Any(s => ids.Contains(s.Id))).ToListAsync(ct);
        if (libraries.Count != 2 || libraries.Any(l => l.Sources.Count != 1 || l.State == "Deleting"
            || !MatchesSlot(l.Sources[0], l.Sources[0].Id == ids[0] ? target.First : target.Second))) return null;
        var libraryIds = libraries.Select(l => l.Id).ToArray();
        var links = await db.AgentKnowledgeLibraries.Where(x => x.AccountId == agent.AccountId &&
            (x.AgentId == agent.Id || libraryIds.Contains(x.LibraryId))).ToListAsync(ct);
        if (links.Count != 1 || links[0].AgentId != agent.Id) return null;
        var live = libraries.SingleOrDefault(l => l.Id == links[0].LibraryId);
        if (live?.State != "Ready" || KnowledgeVisitorAccess.ReadSources(live, links[0].VisitorSourceGrantsJson).Count != 1
            || await db.Agents.AnyAsync(a => a.DraftOfId == agent.Id && a.DeletedUtc == null, ct)) return null;
        return new(agent, live, libraries.Single(l => l != live));
    }

    public async Task<bool?> ProbeActiveManualAsync(ManualTarget target, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        var pair = await LoadPairAsync(target, ct);
        if (pair == null || pair.Spare.State != "Syncing") return null;
        return await provider.HasIndexedDocumentAsync(pair.Live, pair.Active, ct);
    }

    // Called in a fresh worker scope. Only the embedded resource can supply the upload.
    public async Task<ManualState> SyncManualAsync(ManualTarget target, byte[] bytes,
        Func<CancellationToken, Task<bool>> stillDeployed, CancellationToken ct)
    {
        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        bool Matches(KnowledgeSource s) => s.DocumentKey == ManualKey(s, hash, s.ApprovalVersion);
        var pair = await LoadPairAsync(target, ct);
        if (pair == null) return ManualState.Blocked;
        if (Matches(pair.Active)) return ManualState.Current;
        if (pair.Spare.LeaseUntilUtc > Now || pair.Spare.State == "Syncing" || pair.Candidate.SyncQueued)
            return ManualState.Indexing;

        var stage = !Matches(pair.Candidate) || pair.Candidate.DocumentState == "Uploading";
        ValidatedKnowledgeDocument? upload = null;
        if (stage)
        {
            if (pair.Candidate.DocumentState == "Uploading" && !Matches(pair.Candidate)) return ManualState.Blocked;
            await using var input = new MemoryStream(bytes, writable: false);
            upload = await KnowledgeDocuments.ReadAsync("user-manual.md", input, options.DocumentScannerPath, ct);
        }
        else
        {
            if (pair.Spare.State == "Failed") return ManualState.Failed;
            if (pair.Spare.State != "Ready" || !KnowledgeVisitorAccess.IsIndexed(pair.Candidate)
                || !await provider.HasIndexedDocumentAsync(pair.Spare, pair.Candidate, ct)) return ManualState.Checking;
        }

        // No network I/O while holding locks. A draft, edit, revocation or newer rollout wins.
        if (!await stillDeployed(ct)) return ManualState.Blocked;
        db.ChangeTracker.Clear();
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var next = await LoadPairAsync(target, ct);
        if (next == null || next.Live.Id != pair.Live.Id || next.Spare.Id != pair.Spare.Id
            || !next.Agent.ConcurrencyStamp.SequenceEqual(pair.Agent.ConcurrencyStamp)
            || !next.Live.Version.SequenceEqual(pair.Live.Version) || !next.Spare.Version.SequenceEqual(pair.Spare.Version)
            || next.Candidate.DocumentKey != pair.Candidate.DocumentKey) return ManualState.Blocked;
        var source = next.Candidate;
        if (upload != null)
        {
            await PrepareDocumentAsync(next.Spare, source, upload, false, ct,
                ManualKey(source, hash, source.ApprovalVersion + 1));
            await tx.CommitAsync(ct);
            await WriteDocumentAsync(next.Spare, source, upload, ct);
            return ManualState.Indexing;
        }

        if (!Matches(source) || next.Spare.State != "Ready") return ManualState.Blocked;
        var result = await assignments.ReplaceAsync(next.Agent.AccountId, next.Agent.Id, [next.Spare.Id], true,
            [new(source.Id, source.ApprovalVersion)], ct);
        if (result.Count != 0) return ManualState.Blocked;
        next.Agent.UpdatedUtc = Now;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return ManualState.Published;
    }
}

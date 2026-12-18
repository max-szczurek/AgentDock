using System.Data;
using AgentDock.Core.Data;
using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Microsoft.EntityFrameworkCore;

namespace AgentDock.Core.Runtime;

public sealed record ChatAttachmentView(Guid Id, string Name, string Kind, long Size, DateTime ExpiresUtc, bool Deleted);
public sealed record ManagedAttachmentTurn(AttachmentContext? Context, IReadOnlyList<ChatAttachment> NewFiles, bool ReadOnly);

public sealed class AttachmentBlobs(BlobContainerClient? container)
{
    public bool Enabled => container is not null;
    private BlobClient Blob(Guid id) => (container ?? throw new InvalidDataException("Attachment storage is unavailable."))
        .GetBlobClient(id.ToString("N"));

    public Task Upload(Guid id, Stream source, CancellationToken ct) => Blob(id).UploadAsync(source,
        new BlobUploadOptions { Conditions = new BlobRequestConditions { IfNoneMatch = ETag.All } }, ct);

    public async Task<string> Scan(Guid id, CancellationToken ct)
    {
        try
        {
            var tags = (await Blob(id).GetTagsAsync(cancellationToken: ct)).Value.Tags;
            return tags.FirstOrDefault(tag => tag.Key.Equals("Malware Scanning scan result", StringComparison.OrdinalIgnoreCase)).Value switch
            {
                "No threats found" => "ready",
                null => "scanning",
                _ => "rejected"
            };
        }
        catch (RequestFailedException ex) when (ex.Status == 404) { return "rejected"; }
    }

    public async Task<Stream> Open(ChatAttachment file, CancellationToken ct)
    {
        if (!Enabled || file.Deleted || file.ExpiresUtc <= DateTime.UtcNow || await Scan(file.Id, ct) != "ready")
            throw new InvalidDataException("This attachment hasn’t passed its security scan or is no longer available.");
        return await Blob(file.Id).OpenReadAsync(cancellationToken: ct);
    }

    public Task Delete(Guid id, CancellationToken ct) => Blob(id).DeleteIfExistsAsync(DeleteSnapshotsOption.IncludeSnapshots, cancellationToken: ct);
}

public sealed class ManagedAttachments(AgentDockDbContext db, AttachmentBlobs storage)
{
    public static ChatAttachmentView View(ChatAttachment row) =>
        new(row.Id, row.Name, row.Kind, row.Size, row.ExpiresUtc, row.Deleted);

    public async Task<ChatAttachment> Reserve(Conversation chat, string name, string kind, long size, CancellationToken ct)
    {
        // Check the conversation limit and the account's byte quota in the same serializable transaction.
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var count = await db.ChatAttachments.CountAsync(f => f.ConversationId == chat.Id && !f.Deleted && f.ExpiresUtc > DateTime.UtcNow, ct);
        var used = await (from file in db.ChatAttachments
                          join conversation in db.Conversations on file.ConversationId equals conversation.Id
                          where conversation.AccountId == chat.AccountId && !file.Purged
                          select file.Size).SumAsync(ct);
        if (count >= 20 || used + size > AttachmentPolicy.MiB * 1024L)
            throw new InvalidDataException("The conversation or account has reached its attachment storage limit.");
        var item = new ChatAttachment
        {
            ConversationId = chat.Id, Name = name, Kind = kind, Size = size, ExpiresUtc = DateTime.UtcNow.AddDays(1)
        };
        db.ChatAttachments.Add(item);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return item;
    }

    public Task<ChatAttachment?> Get(Conversation chat, Guid id, CancellationToken ct) =>
        db.ChatAttachments.AsNoTracking().SingleOrDefaultAsync(file => file.ConversationId == chat.Id && file.Id == id &&
            !file.Deleted && file.ExpiresUtc > DateTime.UtcNow, ct);

    public async Task<bool> Delete(Conversation chat, Guid id, CancellationToken ct) =>
        await db.ChatAttachments.Where(file => file.ConversationId == chat.Id && file.Id == id)
            .ExecuteUpdateAsync(update => update.SetProperty(file => file.Deleted, true), ct) == 1;

    public async Task<ManagedAttachmentTurn> Prepare(Conversation chat, AttachmentPolicy policy, Guid[] ids, CancellationToken ct)
    {
        if (ids.Length > policy.MaxFiles || ids.Distinct().Count() != ids.Length ||
            ids.Length != 0 && (!storage.Enabled || !policy.Enabled))
            throw new InvalidDataException("These files exceed this agent or page’s attachment policy.");
        var current = ids.Length == 0 ? [] : await db.ChatAttachments
            .Where(file => file.ConversationId == chat.Id && ids.Contains(file.Id) && file.TurnId == null &&
                !file.Deleted && file.ExpiresUtc > DateTime.UtcNow).ToArrayAsync(ct);
        var past = await db.ChatAttachments.AsNoTracking().Where(file => file.ConversationId == chat.Id && file.TurnId != null)
            .OrderByDescending(file => file.Id).Take(20).ToArrayAsync(ct);
        if (current.Length != ids.Length || current.Sum(file => file.Size) > policy.MaxTotalMiB * (long)AttachmentPolicy.MiB)
            throw new InvalidDataException("One or more selected files are unavailable or too large.");

        var documents = new List<AttachmentDocument>();
        long bytes = 0;
        var pages = 0;
        if (storage.Enabled && policy.Enabled)
        {
            foreach (var file in current.Concat(past.Where(file => !file.Deleted && file.ExpiresUtc > DateTime.UtcNow)))
            {
                if (!policy.Accepts(file.Kind, file.Size))
                {
                    if (file.TurnId is null) throw new InvalidDataException("A selected file exceeds the attachment policy.");
                    continue;
                }
                if (documents.Count >= policy.MaxFiles || bytes + file.Size > policy.MaxTotalMiB * (long)AttachmentPolicy.MiB) break;
                try
                {
                    await using var input = await storage.Open(file, ct);
                    using var payload = new MemoryStream((int)file.Size);
                    await input.CopyToAsync(payload, ct);
                    var document = AttachmentDocument.Read(new(file.Id, file.Name, payload.ToArray()));
                    if (pages + document.Pages > 50)
                    {
                        if (file.TurnId is null) throw new InvalidDataException("A turn can analyze up to 50 PDF pages.");
                        continue;
                    }
                    documents.Add(document);
                    pages += document.Pages;
                    bytes += file.Size;
                }
                catch (InvalidDataException) when (file.TurnId is not null) { }
            }
        }

        return new(documents.Count > 0 ? new AttachmentContext(documents) : null, current, past.Length > 0 || current.Length > 0);
    }
}

using System.Security.Cryptography;
using System.Text;
using Blabbo.Core.Data;
using Microsoft.EntityFrameworkCore;

namespace Blabbo.Core.Services;

public sealed record KeySummary(Guid Id, string Label, string Suffix, DateTime CreatedUtc, DateTime? ExpiresUtc,
    DateTime? LastUsedUtc, DateTime? RevokedUtc);

public sealed class ManagementKeys(BlabboDbContext db, TimeProvider clock)
{
    private const string Prefix = "blb_mgmt_";
    private static byte[] Digest(string key) => SHA256.HashData(Encoding.ASCII.GetBytes(key));

    private IQueryable<ManagementKey> Owned(Account owner) => db.ManagementKeys
        .Where(k => k.AccountId == owner.Id && k.OwnerUserId == owner.OwnerUserId);

    public Task<List<KeySummary>> ListAsync(Account owner, CancellationToken ct) =>
        Owned(owner).OrderByDescending(k => k.CreatedUtc)
            .Select(k => new KeySummary(k.Id, k.Label, k.Suffix, k.CreatedUtc, k.ExpiresUtc, k.LastUsedUtc, k.RevokedUtc))
            .ToListAsync(ct);

    private void Audit(ManagementKey key, string operation) => db.ManagementEvents.Add(new()
    {
        ActorId = key.OwnerUserId, AccountId = key.AccountId, ResourceId = key.Id,
        Operation = operation, CreatedUtc = clock.GetUtcNow().UtcDateTime
    });

    public async Task<(Guid Id, string Secret)> CreateAsync(Account owner, string label, int days, CancellationToken ct)
    {
        label = label.Trim();
        if (label.Length is < 1 or > 80 || label.Any(char.IsControl) || days is not (0 or 7 or 30 or 90 or 365))
            throw new ArgumentException("Choose a name and a valid expiration.");
        var id = Guid.NewGuid();
        var secret = $"{Prefix}{id:N}_{Convert.ToHexString(RandomNumberGenerator.GetBytes(32))}";
        var now = clock.GetUtcNow().UtcDateTime;
        var key = new ManagementKey
        {
            Id = id, AccountId = owner.Id, OwnerUserId = owner.OwnerUserId, Label = label,
            Digest = Digest(secret), Suffix = secret[^6..], CreatedUtc = now,
            ExpiresUtc = days == 0 ? null : now.AddDays(days)
        };
        db.ManagementKeys.Add(key);
        Audit(key, "key.created");
        await db.SaveChangesAsync(ct);
        return (id, secret);
    }

    public async Task<bool> RevokeAsync(Account owner, Guid id, CancellationToken ct)
    {
        var key = await Owned(owner).SingleOrDefaultAsync(k => k.Id == id, ct);
        if (key == null) return false;
        if (key.RevokedUtc != null) return true;
        key.RevokedUtc = clock.GetUtcNow().UtcDateTime;
        Audit(key, "key.revoked");
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { return false; }
        return true;
    }

    public Guid? AuthenticatedKey { get; private set; }

    public async Task<Guid?> AuthenticateAsync(string secret, CancellationToken ct)
    {
        if (secret.Length != Prefix.Length + 97 || !secret.StartsWith(Prefix, StringComparison.Ordinal)
            || secret[Prefix.Length + 32] != '_' || !Guid.TryParseExact(secret.AsSpan(Prefix.Length, 32), "N", out var id))
            return null;
        var now = clock.GetUtcNow().UtcDateTime;
        var key = await db.ManagementKeys.SingleOrDefaultAsync(k => k.Id == id && k.RevokedUtc == null
            && (k.ExpiresUtc == null || k.ExpiresUtc > now) && db.Accounts.Any(a =>
                a.Id == k.AccountId && a.OwnerUserId == k.OwnerUserId && a.Status == "Active"), ct);
        if (key == null || !CryptographicOperations.FixedTimeEquals(key.Digest, Digest(secret))) return null;
        key.LastUsedUtc = now;
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { return null; }
        AuthenticatedKey = key.Id;
        return key.AccountId;
    }
}

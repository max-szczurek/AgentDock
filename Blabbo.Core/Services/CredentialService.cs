using System.Text.Json;
using Blabbo.Core.Data;
using Blabbo.Core.Models;
using Blabbo.Core.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace Blabbo.Core.Services;

public sealed record CredentialView(
    Guid Id, string Status, string? Hint, DateTime? LastVerifiedUtc, string? LastErrorCode, bool NeedsReentry);

public sealed record SaveKeyResult(bool Success, string? Error, CredentialView? Credential);

public sealed record CatalogView(
    bool Available, string? Error, bool FromSnapshot, DateTime? FetchedUtc,
    IReadOnlyDictionary<ModelFamily, ResolvedModel> Families,
    IReadOnlyList<ModelInfoDto>? Models = null);

public sealed class ChatModelAccess(string key, CatalogView catalog)
{
    public string Key { get; } = key;
    public CatalogView Catalog { get; } = catalog;
}

public interface IAnthropicCredentialService
{
    Task<CredentialView?> GetActiveAsync(Guid accountId, CancellationToken ct = default);
    Task<SaveKeyResult> SaveKeyAsync(Guid accountId, string apiKey, CancellationToken ct = default);
    Task RemoveAsync(Guid accountId, CancellationToken ct = default);
    Task<CatalogView> GetCatalogAsync(Guid accountId, bool forceRefresh, CancellationToken ct = default);
    Task<ChatModelAccess?> GetChatModelAccessAsync(Guid accountId, CancellationToken ct = default);
    Task<string?> RevealActiveKeyAsync(Guid accountId, CancellationToken ct = default);
    Task<bool> HasActiveKeyAsync(Guid accountId, CancellationToken ct = default);
    Task MarkInvalidAsync(Guid accountId, string errorCode, CancellationToken ct = default);
}

public sealed class AnthropicCredentialService(
    BlabboDbContext db,
    SecretStore secrets,
    IAnthropicModelsClient models,
    IMemoryCache cache,
    TimeProvider time,
    ILogger<AnthropicCredentialService> logger) : IAnthropicCredentialService
{
    private const string Provider = "Anthropic";
    private static readonly TimeSpan CacheTtl = TimeSpan.FromHours(6);
    private static readonly TimeSpan SnapshotMaxAge = TimeSpan.FromDays(7);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<CredentialView?> GetActiveAsync(Guid accountId, CancellationToken ct = default)
    {
        var c = await ActiveAsync(accountId, ct);
        if (c == null) return null;
        var s = await db.Secrets.AsNoTracking().FirstOrDefaultAsync(x => x.Id == c.SecretId && x.AccountId == accountId, ct);
        var needsReentry = false;
        try { await secrets.RevealCoreAsync(accountId, c.SecretId, SecretPurpose.AnthropicApiKey, ct); }
        catch (SecretUnprotectException e) { needsReentry = true; logger.LogWarning(e, "Credential {Id} cannot be unwrapped", c.Id); }
        return new CredentialView(c.Id, c.Status, s?.Hint, c.LastVerifiedUtc, c.LastErrorCode, needsReentry);
    }

    public async Task<SaveKeyResult> SaveKeyAsync(Guid accountId, string apiKey, CancellationToken ct = default)
    {
        apiKey = (apiKey ?? "").Trim();
        if (apiKey.Length < 20 || apiKey.Any(char.IsWhiteSpace))
            return new SaveKeyResult(false, "That doesn't look like an Anthropic API key.", null);

        var check = await models.ListModelsAsync(apiKey, ct);
        if (check.Status == ModelsFetchStatus.Unauthorized)
            return new SaveKeyResult(false, "Anthropic rejected this key (Invalid). It was not saved.", null);

        var status = check.Status == ModelsFetchStatus.Ok ? "Valid" : "Unverified";
        var now = time.GetUtcNow().UtcDateTime;
        var secretId = await secrets.CreateAsync(accountId, SecretPurpose.AnthropicApiKey, apiKey, ct);
        var cred = new ProviderCredential
        {
            AccountId = accountId, Provider = Provider, SecretId = secretId, Status = status,
            LastVerifiedUtc = check.Status == ModelsFetchStatus.Ok ? now : null, LastErrorCode = check.ErrorCode,
        };

        await using var tx = db.Database.CurrentTransaction == null ? await db.Database.BeginTransactionAsync(ct) : null;
        var old = await ActiveAsync(accountId, ct);
        if (old != null)
        {
            old.ReplacedUtc = now;
            await db.SaveChangesAsync(ct);
        }
        db.ProviderCredentials.Add(cred);
        await db.SaveChangesAsync(ct);
        if (tx != null) await tx.CommitAsync(ct);

        if (old != null)
        {
            await secrets.ShredAsync(accountId, old.SecretId, ct);
            cache.Remove(CacheKey(old.Id));
        }
        if (check.Status == ModelsFetchStatus.Ok) await StoreCatalogAsync(cred.Id, check.Models, ct);

        return new SaveKeyResult(true, null, await GetActiveAsync(accountId, ct));
    }

    public async Task RemoveAsync(Guid accountId, CancellationToken ct = default)
    {
        var c = await ActiveAsync(accountId, ct);
        if (c == null) return;
        c.ReplacedUtc = time.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(ct);
        await secrets.ShredAsync(accountId, c.SecretId, ct);
        cache.Remove(CacheKey(c.Id));
        var snap = await db.ModelCatalogSnapshots.FindAsync([c.Id], ct);
        if (snap != null) { db.ModelCatalogSnapshots.Remove(snap); await db.SaveChangesAsync(ct); }
    }

    public async Task MarkInvalidAsync(Guid accountId, string errorCode, CancellationToken ct = default)
    {
        var c = await ActiveAsync(accountId, ct);
        if (c == null) return;
        c.Status = "Invalid"; c.LastErrorCode = errorCode;
        await db.SaveChangesAsync(ct);
        cache.Remove(CacheKey(c.Id));
    }

    public async Task<bool> HasActiveKeyAsync(Guid accountId, CancellationToken ct = default) =>
        await ActiveAsync(accountId, ct) != null;

    public async Task<string?> RevealActiveKeyAsync(Guid accountId, CancellationToken ct = default)
    {
        var credential = await ActiveAsync(accountId, ct);
        return credential is null ? null : await RevealKeyAsync(credential, ct);
    }

    public async Task<ChatModelAccess?> GetChatModelAccessAsync(Guid accountId, CancellationToken ct = default)
    {
        var credential = await ActiveAsync(accountId, ct);
        if (credential is null || await RevealKeyAsync(credential, ct) is not { } key) return null;

        var catalog = await LoadCatalogAsync(credential, forceRefresh: false, key, ct);
        return catalog.Available ? new ChatModelAccess(key, catalog) : null;
    }

    private async Task<string?> RevealKeyAsync(ProviderCredential credential, CancellationToken ct)
    {
        try { return await secrets.RevealCoreAsync(credential.AccountId, credential.SecretId, SecretPurpose.AnthropicApiKey, ct); }
        catch (SecretUnprotectException) { return null; }
    }

    public async Task<CatalogView> GetCatalogAsync(Guid accountId, bool forceRefresh, CancellationToken ct = default)
    {
        var credential = await ActiveAsync(accountId, ct);
        return credential is null
            ? new CatalogView(false, "No Anthropic API key saved.", false, null, new Dictionary<ModelFamily, ResolvedModel>())
            : await LoadCatalogAsync(credential, forceRefresh, null, ct);
    }

    private async Task<CatalogView> LoadCatalogAsync(ProviderCredential c, bool forceRefresh, string? key, CancellationToken ct)
    {
        if (!forceRefresh && cache.TryGetValue(CacheKey(c.Id), out CatalogView? cached) && cached != null) return cached;

        key ??= await RevealKeyAsync(c, ct);
        if (key is null)
            return new CatalogView(false, "The saved key needs to be re-entered.", false, null, new Dictionary<ModelFamily, ResolvedModel>());

        var snapshot = forceRefresh ? null : await ReadSnapshotAsync(c.Id, ct);
        if (c.Status == "Valid" && snapshot is not null)
        {
            var remaining = snapshot.FetchedUtc + CacheTtl - time.GetUtcNow().UtcDateTime;
            if (remaining > TimeSpan.Zero)
            {
                var saved = FromSnapshot(snapshot, isFallback: false);
                cache.Set(CacheKey(c.Id), saved, remaining);
                return saved;
            }
        }

        var fetch = await models.ListModelsAsync(key, ct);
        var now = time.GetUtcNow().UtcDateTime;

        if (fetch.Status == ModelsFetchStatus.Ok)
        {
            c.Status = "Valid"; c.LastVerifiedUtc = now; c.LastErrorCode = null;
            await db.SaveChangesAsync(ct);
            await StoreCatalogAsync(c.Id, fetch.Models, ct);
            var view = new CatalogView(true, null, false, now, ModelResolver.ResolveFamilies(fetch.Models, time.GetUtcNow()), fetch.Models);
            cache.Set(CacheKey(c.Id), view, CacheTtl);
            return view;
        }

        if (fetch.Status == ModelsFetchStatus.Unauthorized)
        {
            c.Status = "Invalid"; c.LastErrorCode = fetch.ErrorCode;
            await db.SaveChangesAsync(ct);
            cache.Remove(CacheKey(c.Id));
            return new CatalogView(false, "Anthropic rejected the saved key.", false, null, new Dictionary<ModelFamily, ResolvedModel>());
        }

        if (forceRefresh) snapshot = await ReadSnapshotAsync(c.Id, ct);
        if (snapshot != null && now - snapshot.FetchedUtc < SnapshotMaxAge)
        {
            logger.LogWarning("Model discovery failed ({Code}); using snapshot from {Fetched}", fetch.ErrorCode, snapshot.FetchedUtc);
            return FromSnapshot(snapshot, isFallback: true);
        }
        return new CatalogView(false, "Could not reach Anthropic to list models.", false, null, new Dictionary<ModelFamily, ResolvedModel>());
    }

    private Task<ModelCatalogSnapshot?> ReadSnapshotAsync(Guid credentialId, CancellationToken ct) =>
        db.ModelCatalogSnapshots.AsNoTracking().FirstOrDefaultAsync(s => s.ProviderCredentialId == credentialId, ct);

    private CatalogView FromSnapshot(ModelCatalogSnapshot snapshot, bool isFallback)
    {
        var models = JsonSerializer.Deserialize<List<ModelInfoDto>>(snapshot.ModelsJson, Json) ?? [];
        return new CatalogView(true, null, isFallback, snapshot.FetchedUtc, ModelResolver.ResolveFamilies(models, time.GetUtcNow()), models);
    }

    private async Task StoreCatalogAsync(Guid credentialId, IReadOnlyList<ModelInfoDto> list, CancellationToken ct)
    {
        var families = ModelResolver.ResolveFamilies(list, time.GetUtcNow());
        var modelsJson = JsonSerializer.Serialize(list, Json);
        var resolvedJson = JsonSerializer.Serialize(families.ToDictionary(k => k.Key.ToString(), v => v.Value), Json);
        var snap = await db.ModelCatalogSnapshots.FindAsync([credentialId], ct);
        if (snap == null) db.ModelCatalogSnapshots.Add(snap = new ModelCatalogSnapshot { ProviderCredentialId = credentialId });
        snap.FetchedUtc = time.GetUtcNow().UtcDateTime;
        snap.ModelsJson = modelsJson;
        snap.ResolvedJson = resolvedJson;
        await db.SaveChangesAsync(ct);
    }

    private Task<ProviderCredential?> ActiveAsync(Guid accountId, CancellationToken ct) =>
        db.ProviderCredentials.FirstOrDefaultAsync(x => x.AccountId == accountId && x.Provider == Provider && x.ReplacedUtc == null, ct);

    private static string CacheKey(Guid credentialId) => "models:" + credentialId;
}

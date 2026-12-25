using System.Data;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Blabbo.Core.Data;
using Blabbo.Core.Services;
using Microsoft.EntityFrameworkCore;

namespace Blabbo.Web.Services;

internal static partial class ManagementHosted
{
    public static void MapHostedManagement(this RouteGroupBuilder api)
    {
        const string root = "/hosted-integrations";
        const string item = root + "/{id:guid}";
        api.MapGet(root, (Delegate)((HttpContext ctx) => new Request(ctx).ListAsync()));
        api.MapGet(item, (Guid id, HttpContext ctx) => new Request(ctx).ReadAsync(id));
        api.MapGet(item + "/keys", (Guid id, HttpContext ctx) => new Request(ctx).ReadAsync(id, true));
        api.MapPost(root, (Delegate)((HttpContext ctx) => new Request(ctx).WriteAsync("create")));
        api.MapPut(item, (Guid id, HttpContext ctx) => new Request(ctx).WriteAsync("update", id));
        api.MapDelete(item, (Guid id, HttpContext ctx) => new Request(ctx).WriteAsync("delete", id));
        api.MapPost(item + "/keys", (Guid id, HttpContext ctx) => new Request(ctx).WriteAsync("issue", id));
        api.MapDelete(item + "/keys/{keyId:guid}", (Guid id, Guid keyId, HttpContext ctx) =>
            new Request(ctx).WriteAsync("revoke", id, keyId));

        api.MapGet("/provider", (Delegate)((HttpContext ctx) => new Request(ctx).ProviderAsync()));
        api.MapPut("/provider", (Delegate)((HttpContext ctx) => new Request(ctx).WriteAsync("provider.save")));
        api.MapDelete("/provider", (Delegate)((HttpContext ctx) => new Request(ctx).WriteAsync("provider.remove")));
        api.MapPost("/provider/refresh", (Delegate)((HttpContext ctx) => new Request(ctx).WriteAsync("provider.refresh")));
        api.MapPost("/agents/{id:guid}/test-search", (Guid id, HttpContext ctx) => new Request(ctx).WriteAsync("test-search", id));
        api.MapGet("/agents/{id:guid}/transcripts", (Guid id, HttpContext ctx, int? page, int? size) =>
            new Request(ctx).TranscriptsAsync(id, null, page ?? 1, size ?? 50));
        api.MapGet("/agents/{id:guid}/transcripts/{conversationId:guid}",
            (Guid id, Guid conversationId, HttpContext ctx, int? page, int? size) =>
                new Request(ctx).TranscriptsAsync(id, conversationId, page ?? 1, size ?? 50));
    }

    private sealed record Definition(string Name, Guid AgentId, string HistoryMode, bool Enabled,
        Guid? ConnectionId = null, string? CredentialMode = null, string? WorkspaceArgument = null,
        string[]? AllowedTools = null, bool PageContextEnabled = false);
    private sealed record KeyName(string Name);

    private static string Mode(string value) => value == HostedIntegration.ManagedHistory ? "Blabbo" : value;
    private static string Tag(object data) => "\"" + Convert.ToBase64String(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(data))) + "\"";
    private static IResult Error(int status, string error) => Results.Json(new { error }, statusCode: status);

    private sealed partial class Request(HttpContext ctx)
    {
        private readonly CancellationToken ct = ctx.RequestAborted;
        private readonly Guid owner = Guid.Parse(ctx.User.FindFirstValue("management_account")!);
        private readonly BlabboDbContext db = ctx.RequestServices.GetRequiredService<BlabboDbContext>();
        private HostedIntegrationService Hosted => ctx.RequestServices.GetRequiredService<HostedIntegrationService>();

        public async Task<IResult> ListAsync() => Results.Ok((await Hosted.ListAsync(owner, ct))
            .Select(i => new { i.Id, i.Name, i.Agent, historyMode = Mode(i.HistoryMode), i.Enabled }));

        public async Task<IResult> ReadAsync(Guid id, bool keysOnly = false)
        {
            var integration = await Hosted.GetAsync(owner, id, ct);
            if (integration == null) return Error(404, "not_found");
            var keys = await Hosted.KeysAsync(owner, id, ct);
            ctx.Response.Headers.ETag = Tag(new { integration, keys });
            if (keysOnly) return Results.Ok(keys);
            return Results.Ok(new
            {
                integration.Id, integration.Name, integration.AgentId, historyMode = Mode(integration.HistoryMode),
                integration.Enabled, integration.ConnectionId, integration.CredentialMode, integration.WorkspaceArgument,
                allowedTools = HostedIntegrationService.ToolNames(integration), integration.PageContextEnabled,
                integration.CreatedUtc, integration.UpdatedUtc, keys
            });
        }

        public async Task<IResult> WriteAsync(string op, Guid? id = null, Guid? keyId = null)
        {
            try { return await ExecuteAsync(op, id, keyId); }
            catch (JsonException) { return Error(400, "invalid_body"); }
            catch (DbUpdateConcurrencyException) { return Error(412, "stale_revision"); }
            catch (DbUpdateException e) when (e.InnerException is Microsoft.Data.SqlClient.SqlException { Number: 2601 or 2627 })
            { return Error(409, "conflict"); }
        }

        private async Task<IResult> ExecuteAsync(string op, Guid? id, Guid? keyId)
        {
            var req = ctx.Request;
            var match = req.Headers.IfMatch.ToString();
            if (op != "create" && match.Length == 0) return Error(428, "if_match_required");
            if (!Guid.TryParseExact(req.Headers["Idempotency-Key"].ToString(), "D", out var nonce) || nonce == Guid.Empty)
                return Error(400, "idempotency_key_required");
            const int max = 128 * 1024;
            if (req.ContentLength > max) return Error(413, "body_too_large");
            var bytes = new byte[max + 1];
            int length = await req.Body.ReadAtLeastAsync(bytes, bytes.Length, throwOnEndOfStream: false, cancellationToken: ct);
            if (length > max) return Error(413, "body_too_large");
            if (op is "create" or "update" or "issue" or "provider.save")
            {
                if (!req.HasJsonContentType()) return Error(415, "json_required");
            }
            else if (length != 0) return Error(400, "unexpected_body");

            var key = Guid.Parse(ctx.User.FindFirstValue("management_key")!);
            var actor = $"key:{key:N}";
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            hash.AppendData(Encoding.UTF8.GetBytes($"management.{op}\n{id}\n{keyId}\n{match}\n"));
            hash.AppendData(bytes, 0, length);
            var digest = hash.GetHashAndReset();

            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            if (db.Database.IsSqlServer())
                await db.Database.ExecuteSqlInterpolatedAsync($"SELECT Id FROM dbo.ManagementKey WITH (UPDLOCK) WHERE Id={key} AND AccountId={owner}", ct);
            var prior = await db.ManagementEvents.AsNoTracking().SingleOrDefaultAsync(e =>
                e.AccountId == owner && e.ActorId == actor && e.RequestId == nonce, ct);
            if (prior != null)
            {
                if (!digest.SequenceEqual(prior.RequestHash!)) return Error(409, "idempotency_conflict");
                ctx.Response.Headers["Idempotency-Replayed"] = "true";
                return Receipt(op, prior.ResourceId, null);
            }

            var resource = id ?? owner;
            string? secret = null;
            if (op.StartsWith("provider.", StringComparison.Ordinal) || op == "test-search")
            {
                var failure = await PrepareAccountWriteAsync(op, id, match, bytes.AsMemory(0, length));
                if (failure != null) return failure;
            }
            else
            {
                HostedIntegration? existing = null;
                if (id.HasValue)
                {
                    if (db.Database.IsSqlServer())
                        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT Id FROM dbo.HostedIntegration WITH (UPDLOCK) WHERE Id={resource} AND AccountId={owner}", ct);
                    existing = await Hosted.GetAsync(owner, resource, ct);
                    if (existing == null) return Error(404, "not_found");
                    var keys = await Hosted.KeysAsync(owner, resource, ct);
                    if (Tag(new { integration = existing, keys }) != match) return Error(412, "stale_revision");
                }
                switch (op)
                {
                    case "create":
                    case "update":
                        var input = ManagementJson.Parse<Definition>(bytes.AsSpan(0, length));
                        if (input.HistoryMode is not ("Host" or "Blabbo") ||
                            input.ConnectionId != null && input.CredentialMode == null ||
                            input.AllowedTools?.Any(t => string.IsNullOrWhiteSpace(t) || t.Contains(',') || t.Any(char.IsControl)) == true)
                            return Error(422, "invalid_configuration");
                        if (existing != null && (existing.AgentId != input.AgentId || Mode(existing.HistoryMode) != input.HistoryMode))
                            return Error(422, "immutable_agent_or_history");
                        var saved = await Hosted.SaveAsync(owner, id, new HostedIntegrationInput
                        {
                            Name = input.Name, AgentId = input.AgentId, Enabled = input.Enabled,
                            HistoryMode = input.HistoryMode == "Host" ? "Host" : HostedIntegration.ManagedHistory,
                            ConnectionId = input.ConnectionId, CredentialMode = input.CredentialMode ?? "Stored",
                            WorkspaceArgument = input.WorkspaceArgument, PageContextEnabled = input.PageContextEnabled,
                            AllowedTools = string.Join(",", input.AllowedTools ?? [])
                        }, ct);
                        if (saved.Integration == null)
                            return Results.Json(new { error = "validation_failed", details = saved.Errors }, statusCode: 422);
                        resource = saved.Integration.Id;
                        break;
                    case "issue":
                        var name = ManagementJson.Parse<KeyName>(bytes.AsSpan(0, length)).Name.Trim();
                        var issued = await Hosted.IssueKeyAsync(owner, resource, name, ct);
                        if (issued == null) return Error(422, "invalid_key_name");
                        resource = issued.Value.Id;
                        secret = issued.Value.Secret;
                        break;
                    case "revoke":
                        if (!await Hosted.RevokeKeyAsync(owner, resource, keyId!.Value, ct)) return Error(404, "not_found");
                        resource = keyId.Value;
                        break;
                    case "delete":
                        if (existing!.Enabled || await db.HostedIntegrationKeys.AnyAsync(k => k.IntegrationId == resource && k.RevokedUtc == null, ct)
                            || await db.VisitorSessions.AnyAsync(x => x.HostedIntegrationId == resource, ct)
                            || await db.Conversations.AnyAsync(x => x.HostedIntegrationId == resource, ct))
                            return Error(409, "integration_in_use");
                        db.HostedIntegrations.Remove(existing);
                        break;
                    default: throw new InvalidOperationException();
                }
            }

            db.ManagementEvents.Add(new ManagementEvent
            {
                ActorId = actor, AccountId = owner, RequestId = nonce, RequestHash = digest,
                ResourceId = resource, Operation = "management." + op, CreatedUtc = DateTime.UtcNow
            });
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            // Reserve billable probes before the external call. A retry cannot repeat a charge.
            if (op == "test-search") return await ProbeAsync();
            if (op == "provider.refresh") return await RefreshAsync();
            return Receipt(op, resource, secret);
        }

        private static IResult Receipt(string op, Guid resource, string? secret) => op switch
        {
            "create" => Results.Created($"/api/v1/hosted-integrations/{resource}", new { id = resource }),
            "issue" when secret != null => Results.Json(new { id = resource, secret }, statusCode: 201),
            "issue" => Results.Ok(new { id = resource, secretUnavailable = true }),
            "test-search" or "provider.refresh" => Error(409, "probe_already_requested"),
            "update" => Results.Ok(new { id = resource }),
            _ => Results.NoContent()
        };
    }
}

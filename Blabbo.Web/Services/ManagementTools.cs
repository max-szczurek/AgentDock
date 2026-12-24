using System.Data;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Blabbo.Core.Data;
using Blabbo.Core.HttpTools;
using Blabbo.Core.Mcp;
using Blabbo.Core.Services;
using Microsoft.EntityFrameworkCore;

namespace Blabbo.Web.Services;

internal static class ManagementTools
{
    public static void MapToolManagement(this RouteGroupBuilder api)
    {
        foreach (var kind in new[] { "skills", "connections", "http-tools" })
        {
            var path = "/" + kind;
            var item = path + "/{id:guid}";
            api.MapGet(path, (Delegate)((HttpContext ctx) => new Request(ctx, kind).ListAsync()));
            api.MapGet(item, (Guid id, HttpContext ctx) => new Request(ctx, kind).ReadAsync(id));
            api.MapPost(path, (Delegate)((HttpContext ctx) => new Request(ctx, kind).WriteAsync(null, "create")));
            api.MapMethods(item, [kind == "skills" ? "PATCH" : "PUT"],
                (Guid id, HttpContext ctx) => new Request(ctx, kind).WriteAsync(id, "update"));
            api.MapDelete(item, (Guid id, HttpContext ctx) => new Request(ctx, kind).WriteAsync(id, "delete"));
            if (kind != "skills")
                api.MapPost(item + "/test", (Guid id, HttpContext ctx) => new Request(ctx, kind).WriteAsync(id, "test"));
        }
        api.MapGet("/http-tools/{id:guid}/usage", (Guid id, HttpContext ctx) => new Request(ctx, "http-tools").UsageAsync(id));
        api.MapPost("/connections/{id:guid}/discover", (Guid id, HttpContext ctx) => new Request(ctx, "connections").WriteAsync(id, "discover"));
    }

    private sealed record SkillCreate(string FileName, string Content);
    private sealed record SkillEdit(string Content);
    private sealed record ConnectionBody(string Name, string Kind, string BaseUrl, string AuthType,
        string? BearerToken = null, Dictionary<string,string>? StaticHeaders = null, int TimeoutSeconds = 30);

    private static IResult Error(int status, string error) => Results.Json(new { error }, statusCode: status);
    private static IResult Invalid(IEnumerable<string> details) => Results.Json(new { error = "validation_failed", details }, statusCode: 422);
    private static string Tag(object data) => "\"" + Convert.ToBase64String(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(data))) + "\"";
    // Legacy connections may contain signed query strings. Keep these out of management responses.
    private static string PublicUrl(Connection c) => new Uri(c.BaseUrl).GetLeftPart(UriPartial.Path);
    private static object Summary(Connection c) => new { c.Id, c.Name, c.Kind, baseUrl = PublicUrl(c), c.AuthType, c.TimeoutSeconds, c.Status, c.LastTestedUtc };

    private sealed class Request(HttpContext ctx, string kind)
    {
        private readonly CancellationToken ct = ctx.RequestAborted;
        private readonly Guid owner = Guid.Parse(ctx.User.FindFirstValue("management_account")!);
        private readonly BlabboDbContext db = ctx.RequestServices.GetRequiredService<BlabboDbContext>();
        private ISkillService Skills => ctx.RequestServices.GetRequiredService<ISkillService>();
        private IConnectionService Connections => ctx.RequestServices.GetRequiredService<IConnectionService>();
        private IHttpToolService Tools => ctx.RequestServices.GetRequiredService<IHttpToolService>();

        public async Task<IResult> ListAsync() => kind switch
        {
            "skills" => Results.Ok(await Skills.ListAsync(owner, ct)),
            "connections" => Results.Ok((await Connections.ListAsync(owner, ct)).Select(x => Summary(x.Connection))),
            _ => Results.Ok((await Tools.ListAsync(owner, ct)).Select(x => new
                { x.Tool.Id, x.Tool.Name, x.Tool.DisplayName, x.Tool.ConnectionId, x.Tool.Version, x.Method, x.UsedByAgents }))
        };

        private async Task<object?> FindAsync(Guid id) => kind switch
        {
            "skills" => await Skills.GetAsync(owner, id, ct),
            "connections" => await Connections.GetAsync(owner, id, ct),
            _ => await Tools.GetAsync(owner, id, ct)
        };

        private static string Revision(object resource) => resource switch
        {
            SkillFile s => Tag(new { s.Id, s.Version }),
            HttpTool t => Tag(new { t.Id, t.Version }),
            Connection c => Tag(new { c.Id, c.Name, c.Kind, baseUrl = PublicUrl(c), c.AuthType, c.SecretId, c.StaticHeadersJson, c.TimeoutSeconds, c.UpdatedUtc.Ticks }),
            _ => throw new ArgumentException()
        };

        public async Task<IResult> UsageAsync(Guid id)
        {
            if (await Tools.GetAsync(owner, id, ct) == null) return Error(404, "not_found");
            var calls = await db.ToolExecutions.AsNoTracking()
                .Where(x => x.AccountId == owner && x.HttpToolId == id && x.StartedUtc != null)
                .GroupBy(x => x.HttpToolId)
                .Select(g => new { started = g.Count(), succeeded = g.Count(x => x.Status == "Succeeded") })
                .SingleOrDefaultAsync(ct);
            return Results.Ok(calls ?? new { started = 0, succeeded = 0 });
        }

        public async Task<IResult> ReadAsync(Guid id)
        {
            var resource = await FindAsync(id);
            if (resource == null) return Error(404, "not_found");
            ctx.Response.Headers.ETag = Revision(resource);
            switch (resource)
            {
                case SkillFile s:
                    return Results.Ok(new { s.Id, s.FileName, s.Content, s.Version, previewHtml = SkillMarkdown.Render(s.Content) });
                case HttpTool t:
                    return Results.Ok(new { t.Id, t.Name, t.DisplayName, t.Description, t.ConnectionId, t.Version,
                        inputSchema = JsonNode.Parse(t.InputSchemaJson), execution = JsonNode.Parse(t.ExecutionConfigJson) });
                case Connection c:
                    var input = await Connections.GetInputAsync(owner, id, ct);
                    var tools = await Connections.SnapshotsAsync(owner, id, ct);
                    return Results.Ok(new { c.Id, c.Name, c.Kind, baseUrl = PublicUrl(c), c.AuthType, c.TimeoutSeconds,
                        c.Status, c.LastTestedUtc, headerNames = input!.StaticHeaders.Keys,
                        tools = tools.Select(t => new { t.ToolName, t.Title, t.Description, t.SchemaHash,
                            inputSchema = JsonNode.Parse(t.InputSchemaJson), defaultConfirm = McpAnnotations.DefaultRequiresConfirmation(t.AnnotationsJson) }) });
                default: throw new InvalidOperationException();
            }
        }

        public async Task<IResult> WriteAsync(Guid? id, string op)
        {
            try { return await ExecuteAsync(id, op); }
            catch (JsonException) { return Error(400, "invalid_body"); }
            catch (InvalidDataException) { return Error(400, "invalid_file"); }
            catch (DbUpdateConcurrencyException) { return Error(412, "stale_revision"); }
            catch (DbUpdateException e) when (e.InnerException is Microsoft.Data.SqlClient.SqlException { Number: 2601 or 2627 })
            { return Error(409, "conflict"); }
        }

        private async Task<IResult> ExecuteAsync(Guid? id, string op)
        {
            var req = ctx.Request;
            var match = req.Headers.IfMatch.ToString();
            if (id != null && match.Length == 0) return Error(428, "if_match_required");
            if (!Guid.TryParseExact(req.Headers["Idempotency-Key"].ToString(), "D", out var nonce) || nonce == Guid.Empty)
                return Error(400, "idempotency_key_required");

            const int max = 512 * 1024;
            if (req.ContentLength > max) return Error(413, "body_too_large");
            using var stream = new MemoryStream();
            var buffer = new byte[8192];
            int n;
            while ((n = await req.Body.ReadAsync(buffer, ct)) != 0)
            {
                if (stream.Length + n > max) return Error(413, "body_too_large");
                stream.Write(buffer, 0, n);
            }
            var upload = kind == "skills" && op == "create" && req.HasFormContentType;
            if (op == "delete" || op == "discover" || op == "test" && kind == "connections")
            {
                if (stream.Length != 0) return Error(400, "unexpected_body");
            }
            else if (!upload && !req.HasJsonContentType()) return Error(415, "json_required");
            var bytes = stream.ToArray();
            var key = Guid.Parse(ctx.User.FindFirstValue("management_key")!);
            var actor = $"key:{key:N}";
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            hash.AppendData(Encoding.UTF8.GetBytes($"{kind}.{op}\n{id}\n{match}\n"));
            hash.AppendData(bytes);
            var digest = hash.GetHashAndReset();
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            if (db.Database.IsSqlServer())
                await db.Database.ExecuteSqlInterpolatedAsync($"SELECT Id FROM dbo.ManagementKey WITH (UPDLOCK) WHERE Id={key} AND AccountId={owner}", ct);
            var prior = await db.ManagementEvents.AsNoTracking().SingleOrDefaultAsync(e =>
                e.AccountId == owner && e.ActorId == actor && e.RequestId == nonce, ct);
            var probe = op is "test" or "discover";
            if (prior != null)
            {
                if (!digest.SequenceEqual(prior.RequestHash!)) return Error(409, "idempotency_conflict");
                ctx.Response.Headers["Idempotency-Replayed"] = "true";
                return probe ? Error(409, "probe_already_requested") : Receipt(prior.ResourceId, op);
            }

            var current = id.HasValue ? await FindAsync(id.Value) : null;
            if (id != null && current == null) return Error(404, "not_found");
            if (current != null && match != Revision(current)) return Error(412, "stale_revision");
            var target = id.GetValueOrDefault();
            JsonObject? args = null;
            if (probe)
            {
                if (current is HttpTool) args = ManagementJson.Parse<JsonObject>(bytes);
                if (op == "discover" && current is not Connection { Kind: "Mcp" }) return Error(422, "mcp_required");
            }
            else if (op == "delete")
            {
                var deleted = kind switch
                {
                    "skills" => (await Skills.DeleteAsync(owner, target, false, ct)).Deleted,
                    "connections" => (await Connections.DeleteAsync(owner, target, false, ct)).Deleted,
                    _ => (await Tools.DeleteAsync(owner, target, false, ct)).Deleted
                };
                if (!deleted) return Error(409, "resource_in_use");
            }
            else if (kind == "skills" && id == null)
            {
                SkillUpload file;
                if (upload)
                {
                    stream.Position = 0;
                    req.Body = stream;
                    var form = await req.ReadFormAsync(ct);
                    if (form.Files.Count != 1 || form.Files["file"] is not { } part) return Error(400, "invalid_file");
                    using var data = new MemoryStream();
                    await part.CopyToAsync(data, ct);
                    file = new(part.FileName, data.ToArray());
                }
                else
                {
                    var create = ManagementJson.Parse<SkillCreate>(bytes);
                    file = new(create.FileName, Encoding.UTF8.GetBytes(create.Content));
                }
                // The editor upserts by filename. POST must never overwrite an existing skill.
                if (SkillRules.TryNormalizeFileName(file.FileName, out var name, out _) &&
                    await db.SkillFiles.AnyAsync(x => x.AccountId == owner && x.FileName == name && x.DeletedUtc == null, ct))
                    return Error(409, "duplicate_skill");
                var saved = (await Skills.UploadAsync(owner, [file], ct)).Single();
                if (!saved.Success) return Invalid([saved.Error!]);
                target = saved.Id!.Value;
            }
            else if (kind == "skills")
            {
                var saved = await Skills.UpdateContentAsync(owner, target, ManagementJson.Parse<SkillEdit>(bytes).Content, ct);
                if (!saved.Success) return Invalid(saved.Errors);
            }
            else if (kind == "connections")
            {
                var body = ManagementJson.Parse<ConnectionBody>(bytes);
                if (body.StaticHeaders != null && (body.StaticHeaders.Values.Any(v => v == null) ||
                    body.StaticHeaders.Keys.Select(k => k.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count() != body.StaticHeaders.Count))
                    return Error(400, "invalid_headers");
                if (body.BaseUrl.Contains('?') || body.BaseUrl.Contains('#')) return Error(422, "base_url_path_only");
                var headers = body.StaticHeaders;
                if (current is Connection previous)
                {
                    if (body.Kind != previous.Kind) return Error(422, "immutable_kind");
                    var changed = previous.BaseUrl != body.BaseUrl.Trim();
                    if (changed && body.AuthType == "Bearer" && string.IsNullOrWhiteSpace(body.BearerToken))
                        return Error(422, "new_token_required");
                    if (!changed && headers == null) headers = (await Connections.GetInputAsync(owner, target, ct))!.StaticHeaders;
                }
                var input = new ConnectionInput { Name = body.Name, Kind = body.Kind, BaseUrl = body.BaseUrl,
                    AuthType = body.AuthType, BearerToken = body.BearerToken, StaticHeaders = headers ?? [], TimeoutSeconds = body.TimeoutSeconds };
                var saved = id == null ? await Connections.CreateAsync(owner, input, ct) : await Connections.UpdateAsync(owner, target, input, ct);
                if (!saved.Success) return Invalid(saved.Errors);
                target = saved.Connection!.Id;
            }
            else
            {
                var draft = ManagementJson.Parse<HttpToolDraft>(bytes);
                var x = draft.Execution;
                if (x.Parameters.Any(p => p == null) || x.Response.Select.Any(v => v == null) ||
                    x.StaticQuery.Values.Any(v => v == null) || draft.InputSchema["type"] is not JsonValue type ||
                    !type.TryGetValue<string>(out _)) return Error(400, "invalid_tool");
                var saved = await Tools.SaveAsync(owner, id, draft, ct);
                if (!saved.Success) return Invalid(saved.Errors);
                target = saved.Tool!.Id;
            }

            // Reserve probes before outbound I/O. A lost response must never cause a second external write.
            db.ManagementEvents.Add(new ManagementEvent { ActorId = actor, AccountId = owner, RequestId = nonce,
                RequestHash = digest, ResourceId = target, Operation = kind + "." + op, CreatedUtc = DateTime.UtcNow });
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            if (!probe) return Receipt(target, op);
            if (kind == "connections")
            {
                var result = op == "discover" ? (await Connections.DiscoverAsync(owner, target, ct)).Result
                    : await Connections.TestAsync(owner, target, ct);
                return result == null ? Error(404, "not_found") : Results.Ok(new { result.Ok, result.ToolCount });
            }
            var test = await Tools.TestAsync(owner, target, args!.ToJsonString(), ct, ((HttpTool)current!).Version);
            // Upstream responses can echo credentials. Never return the request URL or raw result.
            return test == null ? Error(404, "not_found") : Results.Ok(new
                { test.Ran, test.IsError, test.Status, test.HttpStatus, test.DurationMs });
        }

        private IResult Receipt(Guid target, string op) => op switch
        {
            "delete" => Results.NoContent(),
            "create" => Results.Created($"/api/v1/{kind}/{target}", new { id = target }),
            _ => Results.Ok(new { id = target })
        };
    }
}

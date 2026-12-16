using System.Security.Cryptography;
using System.Text;
using AgentDock.Core.Data;
using AgentDock.Core.Mcp;
using AgentDock.Core.Runtime;
using Microsoft.EntityFrameworkCore;

namespace AgentDock.Web.Widget;

/// <summary>Accepts authenticated backend-to-backend calls from a configured host.</summary>
internal sealed record HostedCaller(Agent Agent, Guid User, Guid Workspace, Uri McpUrl);

public static class HostedChatEndpoints
{
    public static void MapHostedChat(this WebApplication app)
    {
        var group = app.MapGroup("/api/hosted-chat/v1/conversations").AllowAnonymous();
        group.AddEndpointFilter(LegacyModeAsync);
        group.AddEndpointFilter(AuthorizeHostAsync);
        group.AddEndpointFilter(LoadLegacySessionAsync);
        group.MapGet("", (HttpContext context, IConversationService conversations, CancellationToken ct) =>
            conversations.ListAsync(context.Session(), ct));
        group.MapPost("", async (HttpContext context, IConversationService conversations, CancellationToken ct) =>
        {
            var conversation = await conversations.CreateAsync(context.Session(), ct);
            return Results.Json(new { conversation.Id, messages = Array.Empty<MessageView>() }, statusCode: 201);
        });
        group.MapGet("/{id:guid}", async (Guid id, HttpContext context, IConversationService conversations, CancellationToken ct) =>
        {
            var conversation = await conversations.GetOwnedAsync(context.Session(), id, ct);
            return conversation is null ? Results.NotFound() :
                Results.Ok(new { conversation.Id, messages = await conversations.MessagesAsync(conversation, ct) });
        });
        group.MapPost("/{id:guid}/turns", TurnAsync);
        group.MapGet("/export", ExportAsync);
    }

    private static ValueTask<object?> LegacyModeAsync(EndpointFilterInvocationContext invocation, EndpointFilterDelegate next)
    {
        var ctx = invocation.HttpContext;
        var mode = ctx.RequestServices.GetRequiredService<IConfiguration>()["AgentDock:HostedChat:HistoryMode"];
        if (string.Equals(mode, "Disabled", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(mode, "ReadOnly", StringComparison.OrdinalIgnoreCase) && !HttpMethods.IsGet(ctx.Request.Method))
            return ValueTask.FromResult<object?>(Results.NotFound());
        return next(invocation);
    }

    private static async Task<IResult> ExportAsync(int offset, HttpContext ctx, AgentDockDbContext db, CancellationToken ct)
    {
        if (offset < 0) return Results.BadRequest();
        var session = ctx.Session();
        const int pageSize = 10;
        var rows = await db.Conversations.AsNoTracking()
            .Where(c => c.AgentId == session.AgentId && c.AccountId == session.AccountId &&
                c.ExternalUserId == session.ExternalUserId && c.ExternalSessionId == session.ExternalSessionId &&
                c.DeletedUtc == null && c.MessageCount > 0)
            .OrderBy(c => c.Id).Skip(offset).Take(pageSize + 1)
            .Select(c => new ConversationView(c.Id, c.Title, c.UpdatedUtc)).ToListAsync(ct);
        return Results.Ok(new
        {
            conversations = rows.Take(pageSize),
            nextOffset = rows.Count > pageSize ? (int?)checked(offset + pageSize) : null
        });
    }

    internal static bool IsHostedAgent(IConfiguration config, Guid agentId) =>
        Guid.TryParse(config["AgentDock:HostedChat:AgentId"], out var configured) && configured == agentId;

    internal static async ValueTask<object?> AuthorizeHostAsync(EndpointFilterInvocationContext invocation, EndpointFilterDelegate next)
    {
        var context = invocation.HttpContext;
        var services = context.RequestServices;
        var config = services.GetRequiredService<IConfiguration>();
        context.Response.Headers.CacheControl = "no-store";
        if (config["AgentDock:HostedChat:HostKey"] is not { Length: >= 32 } key ||
            !Guid.TryParse(config["AgentDock:HostedChat:AgentId"], out var agentId) ||
            !Uri.TryCreate(config["AgentDock:HostedChat:McpUrl"], UriKind.Absolute, out var mcpUrl) ||
            mcpUrl.Scheme != Uri.UriSchemeHttps || mcpUrl.UserInfo.Length > 0)
            return Results.NotFound();

        var authorization = context.Request.Headers.Authorization.ToString();
        var expected = SHA256.HashData(Encoding.UTF8.GetBytes("Bearer " + key));
        if (!CryptographicOperations.FixedTimeEquals(expected, SHA256.HashData(Encoding.UTF8.GetBytes(authorization))))
            return Results.Unauthorized();

        if (!Guid.TryParse(context.Request.Headers["X-AgentDock-User"], out var user) || user == Guid.Empty ||
            !Guid.TryParse(context.Request.Headers["X-AgentDock-Workspace"], out var workspace) || workspace == Guid.Empty)
            return Results.BadRequest();

        var db = services.GetRequiredService<AgentDockDbContext>();
        var ct = context.RequestAborted;
        var agent = await db.Agents.AsNoTracking().SingleOrDefaultAsync(a => a.Id == agentId && a.DeletedUtc == null && a.Status == "Enabled", ct);
        if (agent is null) return Results.StatusCode(503);

        context.Items[typeof(HostedCaller)] = new HostedCaller(agent, user, workspace, mcpUrl);
        return await next(invocation);
    }

    private static async ValueTask<object?> LoadLegacySessionAsync(EndpointFilterInvocationContext invocation, EndpointFilterDelegate next)
    {
        var context = invocation.HttpContext;
        var services = context.RequestServices;
        var hosted = (HostedCaller)context.Items[typeof(HostedCaller)]!;
        var (agent, user, workspace, mcpUrl) = hosted;
        var agentId = agent.Id;
        var db = services.GetRequiredService<AgentDockDbContext>();
        var ct = context.RequestAborted;
        var identity = $"inventory:{user:N}:{workspace:N}";
        var session = await db.VisitorSessions.AsNoTracking().SingleOrDefaultAsync(s =>
            s.AgentId == agentId && s.Mode == "Signed" && s.ExternalUserId == identity, ct);
        if (session is null)
        {
            var now = services.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime;
            var candidate = new VisitorSession
            {
                AccountId = agent.AccountId, AgentId = agent.Id, Mode = "Signed",
                ExternalUserId = identity, ExternalSessionId = workspace,
                HostOrigin = mcpUrl.GetLeftPart(UriPartial.Authority),
                TokenHash = RandomNumberGenerator.GetBytes(32), IpHash = VisitorSessionService.Hash(user.ToString()),
                CreatedUtc = now, LastSeenUtc = now, ExpiresUtc = now
            };
            db.VisitorSessions.Add(candidate);
            try
            {
                await db.SaveChangesAsync(ct);
                session = candidate;
            }
            catch (DbUpdateException)
            {
                // A simultaneous request may have created the stable history identity first.
                db.Entry(candidate).State = EntityState.Detached;
                session = await db.VisitorSessions.AsNoTracking().SingleOrDefaultAsync(s =>
                    s.AgentId == agentId && s.Mode == "Signed" && s.ExternalUserId == identity, ct);
                if (session is null) throw;
            }
        }

        context.Items[VisitorAuth.ItemKey] = session;
        return await next(invocation);
    }

    private static async Task<IResult> TurnAsync(Guid id, TurnBody body, HttpContext context,
        IConversationService conversations, IChatTurnService turns, CancellationToken ct)
    {
        var session = context.Session();
        var conversation = await conversations.GetOwnedAsync(session, id, ct);
        if (conversation is null) return Results.NotFound();

        var token = context.Request.Headers["X-AgentDock-Mcp-Token"].ToString();
        if (token.Length is < 32 or > 4096) return Results.BadRequest();

        var hosted = (HostedCaller)context.Items[typeof(HostedCaller)]!;
        var toolContext = new HostedMcpTurn(hosted.McpUrl, token, hosted.Workspace);
        var prepared = await turns.PrepareAsync(new TurnRequest(hosted.Agent, session, conversation, body.Text ?? "",
            null, session.ExternalUserId, toolContext), ct);
        if (prepared.Rejection is { } rejected)
            return Results.Json(new { error = rejected.Message }, statusCode: rejected.Status);

        var handle = prepared.Handle!;
        using var cancellation = ct.Register(handle.Cancel);
        var failed = false;
        await foreach (var message in handle.Events.ReadAllAsync(ct))
            failed |= message.Name == "error";
        await handle.Completion;
        if (failed) return Results.StatusCode(503);
        return Results.Ok(new { conversation.Id, messages = await conversations.MessagesAsync(conversation, ct) });
    }
}

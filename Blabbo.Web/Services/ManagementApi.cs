using System.Text.Json;
using System.Text.Json.Serialization;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Blabbo.Core.Runtime;
using Blabbo.Core.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace Blabbo.Web.Services;

public sealed class ManagementAuth(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger,
    UrlEncoder encoder, ManagementKeys keys, SlidingWindowLimiter limiter)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string NameOfScheme = "PersonalManagementKey";

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        Response.Headers.CacheControl = "no-store";
        Response.Headers["X-Request-Id"] = Context.TraceIdentifier;
        var header = Request.Headers.Authorization.ToString();
        if (!limiter.TryAcquire($"mgmt:{Context.Connection.RemoteIpAddress}", 120, TimeSpan.FromMinutes(1)))
        {
            Response.StatusCode = 429;
            return AuthenticateResult.Fail("Rate limited");
        }
        if (!Request.IsHttps || !header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
            || await keys.AuthenticateAsync(header[7..], Context.RequestAborted) is not Guid account)
            return AuthenticateResult.Fail("Invalid key");
        var identity = new ClaimsIdentity([new Claim("management_account", account.ToString()),
            new Claim("management_key", keys.AuthenticatedKey!.Value.ToString())], NameOfScheme);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), NameOfScheme));
    }

    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        var limited = Response.StatusCode == 429;
        if (!limited) Response.Headers.WWWAuthenticate = "Bearer";
        Response.StatusCode = limited ? 429 : 401;
        return Response.WriteAsJsonAsync(new { error = limited ? "rate_limited" : "invalid_key" });
    }
}

public static class ManagementApi
{
    static Guid Account(HttpContext ctx) => Guid.Parse(ctx.User.FindFirstValue("management_account")!);

    public static void MapManagement(this WebApplication app)
    {
        var api = app.MapGroup("/api/v1").WithMetadata(new ManagementRoute()).RequireAuthorization(ManagementAuth.NameOfScheme);
        api.MapAgentWrites();
        api.MapKnowledge();
        api.MapToolManagement();
        api.MapHostedManagement();
        api.MapGet("/agents/{id:guid}/bindings", (Guid id, HttpContext ctx) => ManagementBindings.ReadAsync(Account(ctx), id, ctx));
        api.MapGet("/agents/{id:guid}/preview", async (Guid id, HttpContext ctx, ManagementAgents agents, CancellationToken ct) =>
        {
            if (await agents.GetAsync(Account(ctx), id, ct) is not { } agent) return Results.NotFound(new { error = "not_found" });
            ctx.Response.Headers.ETag = agent.Tag;
            return Results.Ok(new { url = $"/Agents/Preview/{id}", requiresSignIn = true, settings = agent.Effective });
        });
        api.MapGet("/agents/{id:guid}/embed", async (Guid id, HttpContext ctx, ManagementAgents agents, IConfiguration config, CancellationToken ct) =>
        {
            if (await agents.GetAsync(Account(ctx), id, ct) is not { } agent) return Results.NotFound(new { error = "not_found" });
            ctx.Response.Headers.ETag = agent.Tag;
            var site = config.BlabboValue("BLABBO_PUBLIC_BASE_URL")?.TrimEnd('/') ?? "https://blabbo.dev";
            return Results.Ok(new { url = $"/Agents/Embed/{id}", agent.Enabled, published = agent.Published != null,
                origins = agent.Published?.Origins ?? [], snippet = $"<script src=\"{site}/widget/v1/blabbo.js\" data-agent-id=\"{id}\" async></script>" });
        });
        api.MapGet("/auth/check", () => Results.NoContent());
        api.MapGet("/agents", async (HttpContext ctx, ManagementAgents agents, int? page, int? size, CancellationToken ct) =>
        {
            var number = page ?? 1;
            var length = size ?? 50;
            if (number is < 1 or > 1000000 || length is < 1 or > 100) return Results.BadRequest(new { error = "invalid_page" });
            var rows = await agents.ListAsync(Account(ctx), ct);
            return Results.Ok(new { total = rows.Length, items = rows.OrderBy(a => a.Id).Skip((number - 1) * length).Take(length) });
        });
        api.MapGet("/agents/{id:guid}", (Guid id, HttpContext ctx, ManagementAgents agents, CancellationToken ct) =>
            ReadAsync(id, ctx, agents, false, ct));
        api.MapGet("/agents/{id:guid}/changes", (Guid id, HttpContext ctx, ManagementAgents agents, CancellationToken ct) =>
            ReadAsync(id, ctx, agents, true, ct));
    }

    static async Task<IResult> ReadAsync(Guid id, HttpContext ctx, ManagementAgents agents, bool changes, CancellationToken ct)
    {
        var result = await agents.GetAsync(Account(ctx), id, ct);
        if (result == null) return Results.NotFound(new { error = "not_found" });
        ctx.Response.Headers.ETag = result.Tag;
        return changes ? Results.Ok(result.Changes()) : Results.Ok(result);
    }
}

internal static class ManagementJson
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, MaxDepth = 8, AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true, RespectNullableAnnotations = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    internal static T Parse<T>(ReadOnlySpan<byte> bytes) where T : class =>
        JsonSerializer.Deserialize<T>(bytes, Json) ?? throw new JsonException();
}

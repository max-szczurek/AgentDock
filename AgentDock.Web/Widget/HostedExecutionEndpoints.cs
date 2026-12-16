using System.Text.Json;
using AgentDock.Core.Mcp;
using AgentDock.Core.Runtime;
using AgentDock.Core.Services;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;

namespace AgentDock.Web.Widget;

public static class HostedExecutionEndpoints
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static void MapHostedExecution(this WebApplication app) =>
        app.MapPost("/api/hosted-execution/v1/turns", ExecuteAsync)
            .WithMetadata(new RequestSizeLimitAttribute(262_144))
            .AllowAnonymous()
            .AddEndpointFilter(HostedChatEndpoints.AuthorizeHostAsync);

    public sealed record ExecuteBody(ExecutionMessage[] Messages);

    private static async Task<IResult> ExecuteAsync(ExecuteBody body, HttpContext ctx, HostedExecutionService execution, CancellationToken ct)
    {
        var hosted = (HostedCaller)ctx.Items[typeof(HostedCaller)]!;
        var token = ctx.Request.Headers["X-AgentDock-Mcp-Token"].ToString();
        var messages = body.Messages;
        if (token.Length is < 32 or > 4096 ||
            messages is not { Length: > 0 and <= HostedExecutionService.MaxMessages } ||
            messages.Any(m => m is null || m.Role is not ("user" or "assistant") || string.IsNullOrWhiteSpace(m.Text)
                || m.Text.Length > HostedExecutionService.MaxContextLength) ||
            messages.Sum(m => m.Text.Length) > HostedExecutionService.MaxContextLength ||
            messages[^1].Role != "user" ||
            messages[^1].Text.Length > AgentLimits.FromJson(hosted.Agent.LimitsJson).MaxMessageChars)
            return Results.BadRequest();

        ctx.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
        ctx.Response.ContentType = "text/event-stream";
        ctx.Response.Headers.CacheControl = "no-store";
        ctx.Response.Headers["X-Accel-Buffering"] = "no";
        await ctx.Response.StartAsync(ct);

        async Task Emit(ExecutionEvent message, CancellationToken cancellation)
        {
            await ctx.Response.WriteAsync($"data: {JsonSerializer.Serialize(message, Json)}\n\n", cancellation);
            await ctx.Response.Body.FlushAsync(cancellation);
        }

        var tools = new HostedMcpTurn(hosted.McpUrl, token, hosted.Workspace);
        await execution.RunAsync(hosted.Agent, hosted.User, hosted.Workspace, tools, messages, Emit, ct);
        return Results.Empty;
    }
}

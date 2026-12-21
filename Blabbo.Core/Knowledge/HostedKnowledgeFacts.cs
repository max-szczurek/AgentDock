using System.Text.Json.Nodes;
using Blabbo.Core.Mcp;
using Blabbo.Core.Runtime;
using Microsoft.Extensions.Logging;

namespace Blabbo.Core.Knowledge;

public sealed record HostedFactResult(IReadOnlyList<string> Facts, int InputTokens, int OutputTokens, int ToolCalls);

/// <summary>Plans read-only lookups from the authenticated host's existing tool allowlist, with no document context.</summary>
public sealed class HostedKnowledgeFacts(IMcpGateway mcp, IClaudeGateway claude, ILogger<HostedKnowledgeFacts> log)
{
    public async Task<HostedFactResult> ReadAsync(HostedMcpTurn hosted, string question, string model, string apiKey,
        Func<CancellationToken, Task<bool>> authorized, CancellationToken ct)
    {
        var registry = await hosted.AsReadOnly().BuildAsync(mcp, ct);
        if (hosted.Access is not { } access || !registry.Tools.Any()) return new([], 0, 0, 0);
        var request = new ClaudeRequest(model, 512,
            [new JsonObject { ["type"] = "text", ["text"] = """
                Use a read-only tool only when the user's question needs current records. Request at most two appropriate lookups.
                End without a tool call when the question asks only about documentation or the intended record is ambiguous.
                """ }],
            [new JsonObject { ["role"] = "user", ["content"] = question }], registry.ClaudeToolDefinitions().ToList());
        var plan = new StreamingContentAccumulator();
        await foreach (var e in claude.StreamAsync(request, apiKey, ct))
        {
            plan.Apply(e);
            if (plan.ErrorType != null) break;
        }

        var facts = new List<string>();
        var calls = 0;
        if (plan.ErrorType == null && plan.StopReason == "tool_use")
        {
            foreach (var call in plan.ClientToolUses().Take(2))
            {
                if (!await authorized(ct)) break;
                var name = call["name"]?.GetValue<string>() ?? "";
                if (!registry.TryGet(name, out var tool) || !tool.IsHosted || tool.IsHostedWrite || tool.RequiresConfirmation
                    || call["input"] is not JsonObject args || args.ToJsonString().Length > ToolExecutor.MaxInputJsonChars
                    || ToolExecutor.Validate(tool, args) is not null)
                    continue;

                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
                deadline.CancelAfter(TimeSpan.FromSeconds(Math.Min(access.TimeoutSeconds, 10)));
                try
                {
                    calls++;
                    var result = await mcp.CallToolAsync(access, tool.UpstreamName, hosted.Bind(args), deadline.Token);
                    if (!result.IsError && !string.IsNullOrWhiteSpace(result.Text))
                        facts.Add(result.Text[..Math.Min(result.Text.Length, 2000)]);
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    log.LogWarning("Read-only knowledge lookup failed ({ErrorType}).", ex.GetType().Name);
                }
            }
        }
        return new(facts, plan.InputTokens, plan.OutputTokens, calls);
    }
}

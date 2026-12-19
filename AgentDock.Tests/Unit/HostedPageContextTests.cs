using System.Text.Json;
using System.Text.Json.Nodes;
using AgentDock.Core.Mcp;
using AgentDock.Core.Runtime;

namespace AgentDock.Tests.Unit;

[TestClass]
public sealed class HostedPageContextTests
{
    private const string Snapshot = """
        {"version":1,"page":{"id":"purchase-order","title":"Purchase order"},
        "entity":{"type":"PurchaseOrder","id":"test-1042","label":"PO-1042"}}
        """;

    [TestMethod]
    public void RequiresOptInAndRejectsUnsupportedVersionsUnknownFieldsAndOversizeSnapshots()
    {
        Assert.IsTrue(HostedPageContext.TryRead(null, false, out var absent));
        Assert.IsNull(absent);
        Assert.IsFalse(HostedPageContext.TryRead(Parse(Snapshot), false, out _));
        Assert.IsTrue(HostedPageContext.TryRead(Parse(Snapshot), true, out var accepted));
        StringAssert.Contains(accepted!, "PO-1042");
        Assert.IsFalse(HostedPageContext.TryRead(Parse(Snapshot.Replace("version", "unknownVersion")), true, out _));
        Assert.IsFalse(HostedPageContext.TryRead(Parse(Snapshot.Replace("entity", "visibleText")), true, out _));
        Assert.IsFalse(HostedPageContext.TryRead(Parse(Snapshot.Replace("PO-1042", new string('x', 8192))), true, out _));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void AddsSeparateContentBlockToCurrentUserMessageInEitherHistoryMode(bool managed)
    {
        JsonNode current = managed
            ? JsonNode.Parse("""{"role":"user","content":[{"type":"text","text":"What about this order?"}]}""")!
            : JsonNode.Parse("""{"role":"user","content":"What about this order?"}""")!;
        var previous = JsonNode.Parse("""{"role":"user","content":"What about the last one?"}""")!;
        var result = JsonNode.Parse("""{"role":"user","content":[{"type":"tool_result","tool_use_id":"test"}]}""")!;
        var original = current.ToJsonString();

        var history = HostedPageContext.Attach([previous, current, result], Snapshot);

        Assert.AreSame(previous, history[0]);
        Assert.AreSame(result, history[2]);
        StringAssert.Contains(history[1]["content"]![0]!["text"]!.GetValue<string>(), "PO-1042");
        Assert.AreEqual("What about this order?", history[1]["content"]![1]!["text"]!.GetValue<string>());
        Assert.AreEqual(original, current.ToJsonString());
    }

    [TestMethod]
    public async Task ReadOnlySnapshotKeepsReadToolsAndExcludesApprovedWrites()
    {
        var workspace = Guid.NewGuid();
        var access = new ConnectionAccess(Guid.NewGuid(), new Uri("https://inventory.example.test/mcp"), null,
            new Dictionary<string, string>(), 20);
        var turn = new HostedMcpTurn(access, workspace, null,
            new HashSet<string> { "get_stock", "write:update_stock" });
        var unrestricted = await turn.BuildAsync(new ToolDiscovery(), CancellationToken.None);
        var restricted = await turn.AsReadOnly().BuildAsync(new ToolDiscovery(), CancellationToken.None);

        Assert.IsTrue(unrestricted.TryGet("hosted__update_stock", out _));
        Assert.IsFalse(restricted.TryGet("hosted__update_stock", out _));
        Assert.IsTrue(restricted.TryGet("hosted__get_stock", out _));
    }

    [TestMethod]
    public async Task TurnToolAllowlistOnlyNarrowsConfiguredToolsAndSurvivesReadOnlyMode()
    {
        var access = new ConnectionAccess(Guid.NewGuid(), new Uri("https://inventory.example.test/mcp"), null,
            new Dictionary<string, string>(), 20);
        var turn = new HostedMcpTurn(access, Guid.NewGuid(), null,
            new HashSet<string> { "get_stock", "write:update_stock" });
        var gateway = new ToolDiscovery();

        var narrowed = turn.Narrow(["get_stock", "get_receipt"])!;
        var readTools = await narrowed.BuildAsync(gateway, CancellationToken.None);
        Assert.AreEqual("get_stock", readTools.Tools.Single().UpstreamName);

        var differentTurn = turn.Narrow(["update_stock"])!;
        Assert.AreEqual("update_stock", (await differentTurn.BuildAsync(gateway, CancellationToken.None)).Tools.Single().UpstreamName);
        Assert.HasCount(0, (await differentTurn.AsReadOnly().BuildAsync(gateway, CancellationToken.None)).Tools);
        Assert.HasCount(0, (await narrowed.Narrow(["update_stock"])!.BuildAsync(gateway, CancellationToken.None)).Tools);
        Assert.HasCount(0, (await turn.Narrow([])!.BuildAsync(gateway, CancellationToken.None)).Tools);
        Assert.AreSame(turn, turn.Narrow(null));
        Assert.IsNull(turn.Narrow([null!]));
        Assert.IsNull(turn.Narrow([new string('x', 129)]));
        Assert.IsNull(turn.Narrow(Enumerable.Repeat("get_stock", 101).ToArray()));
    }

    private static JsonElement Parse(string text)
    {
        using var doc = JsonDocument.Parse(text);
        return doc.RootElement.Clone();
    }

    private sealed class ToolDiscovery : IMcpGateway
    {
        public Task<IReadOnlyList<McpToolInfo>> ListToolsAsync(ConnectionAccess access, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<McpToolInfo>>([
                new("get_stock", "Stock", "Get stock", """{"type":"object"}""", """{"readOnlyHint":true}"""),
                new("get_receipt", "Receipt", "Get receipt", """{"type":"object"}""", """{"readOnlyHint":true}"""),
                new("update_stock", "Update", "Update stock", """{"type":"object"}""", """{"readOnlyHint":false}""")
            ]);

        public Task<McpCallResult> CallToolAsync(ConnectionAccess access, string toolName, JsonObject arguments, CancellationToken ct) =>
            throw new InvalidOperationException("Tool discovery must not call a tool.");
    }
}

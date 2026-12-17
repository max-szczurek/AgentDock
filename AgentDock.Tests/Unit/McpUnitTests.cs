using System.Text.Json.Nodes;
using AgentDock.Core.Mcp;

namespace AgentDock.Tests.Unit;

[TestClass]
public class McpUnitTests
{
    [TestMethod]
    public void ExposedName_JoinsAliasAndTool_AndTruncatesLongNamesWithStableHash()
    {
        Assert.AreEqual("gh__issue_read", ToolRegistryFactory.ExposedName("gh", "issue_read"));
        var tool = new string('t', 200);
        var a = ToolRegistryFactory.ExposedName("gh", tool);
        Assert.AreEqual(128, a.Length);
        Assert.AreEqual(a, ToolRegistryFactory.ExposedName("gh", tool));
        Assert.AreNotEqual(a, ToolRegistryFactory.ExposedName("gh", tool + "x"));
    }

    [TestMethod]
    public void SchemaHash_IgnoresKeyOrder_ButChangesWithDescriptionOrSchema()
    {
        var h1 = ConnectionRules.SchemaHash("t", "d", """{"type":"object","properties":{"a":{"type":"string"},"b":{"type":"number"}}}""");
        var h2 = ConnectionRules.SchemaHash("t", "d", """{"properties":{"b":{"type":"number"},"a":{"type":"string"}},"type":"object"}""");
        CollectionAssert.AreEqual(h1, h2);
        CollectionAssert.AreNotEqual(h1, ConnectionRules.SchemaHash("t", "d2", """{"type":"object","properties":{"a":{"type":"string"},"b":{"type":"number"}}}"""));
        CollectionAssert.AreNotEqual(h1, ConnectionRules.SchemaHash("t", "d", """{"type":"object","properties":{"a":{"type":"string"}}}"""));
    }

    [TestMethod]
    [DataRow("X-MCP-Toolsets", "repos,issues", true)]
    [DataRow("Authorization", "Bearer x", false)]
    [DataRow("X-Api-Key", "k", false)]
    [DataRow("X-Auth-Thing", "k", false)]
    [DataRow("Host", "evil", false)]
    [DataRow("X-Ok", "a\r\nInjected: 1", false)]
    public void HeaderValidation(string name, string value, bool ok) =>
        Assert.AreEqual(ok, ConnectionRules.TryValidateHeader(name, value, out _));

    [TestMethod]
    [DataRow(null, true)]
    [DataRow("""{"readOnlyHint":true}""", false)]
    [DataRow("""{"readOnlyHint":true,"destructiveHint":true}""", true)]
    [DataRow("""{"readOnlyHint":false}""", true)]
    [DataRow("not json", true)]
    public void DefaultConfirmation_OnUnlessReadOnly(string? annotations, bool expected) =>
        Assert.AreEqual(expected, McpAnnotations.DefaultRequiresConfirmation(annotations));

    [TestMethod]
    [DataRow("delete_part", false)]
    [DataRow("write:delete_part", true)]
    public async Task HostedWritesRequireExplicitOptIn(string entry, bool enabled)
    {
        var workspace = Guid.NewGuid();
        var access = new ConnectionAccess(Guid.NewGuid(), new Uri("https://example.test/mcp"), null,
            new Dictionary<string, string>(), 10);
        var turn = new HostedMcpTurn(access, workspace, "organization", new HashSet<string> { entry });
        var registry = await turn.BuildAsync(new WriteToolGateway(), CancellationToken.None);
        Assert.AreEqual(enabled, registry.TryGet("hosted__delete_part", out var tool));
        if (enabled)
        {
            Assert.IsTrue(tool.IsHostedWrite);
            Assert.IsNull(tool.InputSchema["properties"]!["organization"]);
            var bound = turn.Bind(new JsonObject { ["organization"] = Guid.NewGuid().ToString() });
            Assert.AreEqual(workspace.ToString(), bound["organization"]!.GetValue<string>());
        }
    }

    private sealed class WriteToolGateway : IMcpGateway
    {
        public Task<IReadOnlyList<McpToolInfo>> ListToolsAsync(ConnectionAccess access, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<McpToolInfo>>([
                new("delete_part", "Delete part", "Delete a part",
                    """{"type":"object","properties":{"organization":{"type":"string"}}}""",
                    """{"readOnlyHint":false}""")
            ]);

        public Task<McpCallResult> CallToolAsync(ConnectionAccess access, string toolName, JsonObject arguments, CancellationToken ct) =>
            throw new NotSupportedException();
    }
}

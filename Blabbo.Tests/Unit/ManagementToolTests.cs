using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Blabbo.Core.Data;
using Blabbo.Core.Mcp;
using Blabbo.Core.HttpTools;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Blabbo.Core.Services;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Blabbo.Tests.Unit;

public sealed partial class ManagementWriteTests
{
    [TestMethod]
    public async Task ToolBindingsRequirePublicationAndProtectSecrets()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=False");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<BlabboDbContext>().UseSqlite(connection).Options;
        await using var db = new FixtureDb(options);
        await db.Database.EnsureCreatedAsync();
        var a = new Account { OwnerUserId = "a" };
        var b = new Account { OwnerUserId = "b" };
        var root = new Agent { Name = "demo", AccountId = a.Id, Status = "Enabled" };
        db.AddRange(a, b, root);
        var keys = new ManagementKeys(db, TimeProvider.System);
        var key = await keys.CreateAsync(a, "writer", 7, default);
        var other = await keys.CreateAsync(b, "writer", 7, default);
        await using var app = await StartAsync(options, a.Id, b.Id);
        using var client = app.GetTestClient();
        client.BaseAddress = new Uri("https://localhost/api/v1/");

        string? tag = null;
        async Task<JsonElement> Call(string method, string path, int status, object? data = null,
            string? revision = null, string? credential = null, Guid? nonce = null)
        {
            using var req = new HttpRequestMessage(new HttpMethod(method), path);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", credential ?? key.Secret);
            if (revision != null) req.Headers.Add("If-Match", revision);
            req.Headers.Add("Idempotency-Key", (nonce ?? Guid.NewGuid()).ToString());
            if (data != null) req.Content = data as HttpContent ?? JsonContent.Create(data);
            using var res = await client.SendAsync(req);
            var text = await res.Content.ReadAsStringAsync();
            Assert.AreEqual(status, (int)res.StatusCode, $"{method} {path} {text}");
            Assert.IsFalse(text.Contains("hidden-"));
            tag = res.Headers.ETag?.ToString();
            return status == 204 ? default : JsonSerializer.Deserialize<JsonElement>(text);
        }
        var agent = $"agents/{root.Id}";
        var binding = agent + "/bindings";
        var nonce = Guid.NewGuid();
        var create = new { fileName = "policy.md", content = "Use **green**." };
        var skill = (await Call("POST", "skills", 201, create, nonce: nonce)).GetProperty("id").GetGuid();
        Assert.AreEqual(skill, (await Call("POST", "skills", 201, create, nonce: nonce)).GetProperty("id").GetGuid());
        await Call("POST", "skills", 409, create);
        await Call("GET", $"skills/{skill}", 404, credential: other.Secret);
        var info = await Call("GET", $"skills/{skill}", 200);
        StringAssert.Contains(info.GetProperty("previewHtml").GetString(), "<strong>green</strong>");
        var original = tag;
        await Call("PATCH", $"skills/{skill}", 428, new { content = "Edited" });
        await Call("PATCH", $"skills/{skill}", 200, new { content = "Edited" }, original);
        await Call("PATCH", $"skills/{skill}", 412, new { content = "Stale" }, original);
        using var file = new MultipartFormDataContent();
        file.Add(new StringContent("Another skill"), "file", "other.md");
        var second = (await Call("POST", "skills", 201, file)).GetProperty("id").GetGuid();

        var config = new { name = "sample", kind = "Http", baseUrl = "https://example.org", authType = "Bearer",
            bearerToken = "hidden-bearer-value", staticHeaders = new Dictionary<string,string> { ["X-Sample"] = "hidden-header-value" } };
        var conn = (await Call("POST", "connections", 201, config)).GetProperty("id").GetGuid();
        await Call("GET", "connections", 200);
        await Call("GET", $"connections/{conn}", 404, credential: other.Secret);
        await Call("GET", $"connections/{conn}", 200);
        var connTag = tag;
        await Call("PUT", $"connections/{conn}", 422, new { config.name, config.kind, config.authType, baseUrl = "https://other.example.org" }, connTag);
        await Call("PUT", $"connections/{conn}", 200, config with { bearerToken = "hidden-bearer-next" }, connTag);
        await Call("GET", $"connections/{conn}", 200);
        await Call("POST", $"connections/{conn}/test", 200, revision: tag);
        var toolInput = new { name = "lookup", displayName = "Lookup", description = "Find items", connectionId = conn,
            inputSchema = new { type = "object" }, execution = new { method = "GET", urlTemplate = "/items" } };
        await Call("POST", "http-tools", 422, toolInput, credential: other.Secret);
        var tool = (await Call("POST", "http-tools", 201, toolInput)).GetProperty("id").GetGuid();
        await Call("GET", $"http-tools/{tool}", 404, credential: other.Secret);
        await Call("GET", $"http-tools/{tool}", 200);
        await Call("PUT", $"http-tools/{tool}", 200, toolInput with { description = "Updated" }, tag);
        await Call("GET", $"http-tools/{tool}", 200);
        var toolTag = tag;
        await Call("GET", $"http-tools/{tool}/usage", 404, credential: other.Secret);
        Assert.AreEqual(0, (await Call("GET", $"http-tools/{tool}/usage", 200)).GetProperty("started").GetInt32());
        var probe = Guid.NewGuid();
        var result = await Call("POST", $"http-tools/{tool}/test", 200, new {}, toolTag, nonce: probe);
        Assert.IsTrue(result.GetProperty("ran").GetBoolean());
        await Call("POST", $"http-tools/{tool}/test", 409, new {}, toolTag, nonce: probe);
        Assert.AreEqual(1, app.Services.GetRequiredService<ProbeRunner>().Calls);
        var mcp = (await Call("POST", "connections", 201, new { name = "mcp", kind = "Mcp", baseUrl = "https://example.org/mcp", authType = "None" })).GetProperty("id").GetGuid();
        await Call("GET", $"connections/{mcp}", 200);
        await Call("POST", $"connections/{mcp}/discover", 200, revision: tag);
        var hash = (await Call("GET", $"connections/{mcp}", 200)).GetProperty("tools")[0].GetProperty("schemaHash").GetString()!;
        object Assign(Guid http, string schema) => new { skills = new[] { second, skill },
            mcp = new[] { new { connectionId = mcp, alias = "shop", enabled = true,
                tools = new[] { new { toolName = "find", requiresConfirmation = true, schemaHash = schema } } } },
            httpTools = new[] { new { httpToolId = http, enabled = true, requiresConfirmation = false } } };
        await Call("GET", binding, 404, credential: other.Secret);
        await Call("GET", binding, 200);
        var before = tag;
        await Call("PUT", binding, 400, new { skills = new[] { skill } }, before);
        await Call("PUT", binding, 422, Assign(tool, "old"), before);
        await Call("PUT", binding, 422, Assign(Guid.NewGuid(), hash), before);
        Assert.AreEqual(0, await db.AgentSkills.CountAsync());
        Assert.AreEqual(0, await db.AgentConnections.CountAsync());
        await Call("PUT", binding, 200, Assign(tool, hash), before);
        await Call("PUT", binding, 412, Assign(tool, hash), before);
        var view = await Call("GET", binding, 200);
        Assert.AreEqual(second, view.GetProperty("effective").GetProperty("skills")[0].GetGuid());
        var registry = new ToolRegistryFactory(db);
        async Task<TurnToolRegistry> Live() => await registry.BuildAsync(a.Id, root.Id, default);
        Assert.AreEqual(0, (await Live()).Tools.Count);
        await Call("POST", agent + "/publish", 200, revision: tag);
        Assert.AreEqual(2, (await Live()).Tools.Count);
        Assert.IsTrue((await Live()).Tools.Single(t => t.Kind == "Mcp").RequiresConfirmation);
        db.ToolExecutions.Add(new ToolExecution { AccountId = a.Id, AgentId = root.Id, HttpToolId = tool,
            Kind = "Http", StartedUtc = DateTime.UtcNow, Status = "Succeeded" });
        await db.SaveChangesAsync();
        Assert.AreEqual(1, (await Call("GET", $"http-tools/{tool}/usage", 200)).GetProperty("succeeded").GetInt32());
        await Call("DELETE", $"http-tools/{tool}", 409, revision: toolTag);
        await Call("GET", binding, 200);
        await Call("PUT", binding, 200, new { skills = new[] { skill }, mcp = Array.Empty<object>(), httpTools = Array.Empty<object>() }, tag);
        Assert.AreEqual(2, (await Live()).Tools.Count);
        await Call("POST", agent + "/publish", 200, revision: tag);
        Assert.AreEqual(0, (await Live()).Tools.Count);
        Assert.AreEqual(skill, (await new SkillService(db, TimeProvider.System).ForAgentAsync(a.Id, root.Id)).Single().Id);
        foreach (var path in new[] { $"http-tools/{tool}", $"connections/{conn}", $"connections/{mcp}", $"skills/{second}" })
        {
            await Call("GET", path, 200);
            await Call("DELETE", path, 204, revision: tag);
            await Call("GET", path, 404);
        }
    }

    private sealed class Discovery : IMcpGateway
    {
        public Task<IReadOnlyList<McpToolInfo>> ListToolsAsync(ConnectionAccess access, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<McpToolInfo>>([new("find", "Find", "Lookup", """{"type":"object"}""", null)]);
        public Task<McpCallResult> CallToolAsync(ConnectionAccess access, string toolName, JsonObject arguments, CancellationToken ct) =>
            throw new NotSupportedException();
    }

    private sealed class ProbeRunner : IHttpToolRunner
    {
        internal int Calls;
        public Task<HttpToolResult> RunAsync(ConnectionAccess access, HttpToolExecution exec, JsonObject args, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(new HttpToolResult(false, "hidden-response", "Succeeded", 200, 15, null, null, 1, "hidden-url"));
        }
        public Task<(bool Ok, string Message)> PingAsync(ConnectionAccess access, CancellationToken ct) => Task.FromResult((true, "OK"));
    }
}

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using AgentDock.Core.Data;
using Microsoft.EntityFrameworkCore;
using System.Text.Json.Nodes;
using AgentDock.Core.Mcp;
using AgentDock.Core.Outbound;
using AgentDock.Core.Security;
using AgentDock.Tests.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AgentDock.Tests.Integration;

public partial class McpToolTests
{
    [TestMethod]
    public async Task HostedChatResumesOnlyForTheSameUserAndWorkspaceAndBindsToolArguments()
    {
        HostMcp? mcp = null;
        await using var env = await Env.StartAsync(services =>
        {
            services.RemoveAll<IMcpGateway>();
            services.AddScoped<IMcpGateway>(sp => mcp ??= new HostMcp(sp.GetRequiredService<IOutboundHttpClientFactory>()));
        });
        const string hostKey = "synthetic-test-host-key-pdjf3529zfm";
        var config = env.Factory.Services.GetRequiredService<IConfiguration>();
        config["AgentDock:HostedChat:HostKey"] = hostKey;
        config["AgentDock:HostedChat:AgentId"] = env.Agent.Id.ToString();
        config["AgentDock:HostedChat:McpUrl"] = "https://inventory.example.test/mcp";

        var actor = Guid.NewGuid();
        var workspace = Guid.NewGuid();
        const string endpoint = "/api/hosted-chat/v1/conversations";
        HttpClient Client(Guid user, Guid org, string? key = hostKey)
        {
            var client = env.Factory.CreateClient(new() { AllowAutoRedirect = false, HandleCookies = false });
            if (key is not null) client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
            client.DefaultRequestHeaders.Add("X-AgentDock-User", user.ToString());
            client.DefaultRequestHeaders.Add("X-AgentDock-Workspace", org.ToString());
            client.DefaultRequestHeaders.Add("X-AgentDock-Mcp-Token", "synthetic-per-turn-inventory-token");
            return client;
        }

        using var unauthorized = Client(actor, workspace, null);
        Assert.AreEqual(HttpStatusCode.Unauthorized, (await unauthorized.GetAsync(endpoint)).StatusCode);
        Assert.AreEqual(HttpStatusCode.Forbidden, (await RawSessionAsync(env, env.Agent.Id, workspace.ToString())).StatusCode);
        using var first = Client(actor, workspace);
        using var same = Client(actor, workspace);
        using var otherWorkspace = Client(actor, Guid.NewGuid());
        using var otherUser = Client(Guid.NewGuid(), workspace);

        var create = await first.PostAsync(endpoint, null);
        Assert.AreEqual(HttpStatusCode.Created, create.StatusCode);
        var created = (await create.Content.ReadFromJsonAsync<JsonObject>())!;
        var path = $"{endpoint}/{created["id"]!.GetValue<Guid>()}";
        env.Claude.Script = CallThenAnswer("inventory__get_stock", """{"sku":"QA"}""");
        using var turn = await first.PostAsJsonAsync(path + "/turns", new { text = "Find the QA part" });
        Assert.AreEqual(HttpStatusCode.OK, turn.StatusCode);
        Assert.AreEqual(workspace.ToString(), mcp!.LastArguments!["organization"]!.GetValue<string>());
        Assert.AreEqual("QA", mcp.LastArguments["sku"]!.GetValue<string>());
        var tool = env.Claude.Requests[0].Tools!.Single();
        Assert.AreEqual("inventory__get_stock", tool["name"]!.GetValue<string>());
        Assert.IsNull(tool["input_schema"]!["properties"]!["organization"]);
        Assert.AreEqual("scoped stock result", LastToolResultText(env.Claude.Requests[1]));

        var before = env.Claude.Requests.Count;
        env.Claude.Script = (_, _) => Infrastructure.FakeClaudeGateway.Text("I remember the QA part.");
        using var followup = await same.PostAsJsonAsync(path + "/turns", new { text = "What did I ask?" });
        Assert.AreEqual(HttpStatusCode.OK, followup.StatusCode);
        StringAssert.Contains(env.Claude.Requests[before].Messages[0].ToJsonString(), "Find the QA part");
        Assert.AreEqual(1, (await same.GetFromJsonAsync<JsonArray>(endpoint))!.Count);
        Assert.AreEqual(HttpStatusCode.OK, (await same.GetAsync(path)).StatusCode);
        foreach (var client in new[] { otherWorkspace, otherUser })
        {
            Assert.AreEqual(0, (await client.GetFromJsonAsync<JsonArray>(endpoint))!.Count);
            Assert.AreEqual(HttpStatusCode.NotFound, (await client.GetAsync(path)).StatusCode);
            Assert.AreEqual(HttpStatusCode.NotFound, (await client.PostAsJsonAsync(path + "/turns", new { text = "Read it" })).StatusCode);
        }
    }

    [TestMethod]
    public async Task HostOwnedExecutionStreamsBeforeCompletionWithoutCreatingStoredHistory()
    {
        HostMcp? mcp = null;
        await using var env = await Env.StartAsync(services =>
        {
            services.RemoveAll<IMcpGateway>();
            services.AddScoped<IMcpGateway>(sp => mcp ??= new HostMcp(sp.GetRequiredService<IOutboundHttpClientFactory>()));
        });
        const string hostKey = "test-host-key-for-streamed-execution";
        var config = env.Factory.Services.GetRequiredService<IConfiguration>();
        config["AgentDock:HostedChat:HostKey"] = hostKey;
        config["AgentDock:HostedChat:AgentId"] = env.Agent.Id.ToString();
        config["AgentDock:HostedChat:McpUrl"] = "https://inventory.example.test/mcp";
        config["AgentDock:HostedChat:HistoryMode"] = "ReadOnly";

        var actor = Guid.NewGuid();
        var workspace = Guid.NewGuid();
        using var client = env.Factory.CreateClient(new() { AllowAutoRedirect = false, HandleCookies = false });
        using var unauthenticated = await client.PostAsJsonAsync("/api/hosted-execution/v1/turns", new
        {
            messages = new[] { new { role = "user", text = "Check QA stock." } }
        });
        Assert.AreEqual(HttpStatusCode.Unauthorized, unauthenticated.StatusCode);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", hostKey);
        client.DefaultRequestHeaders.Add("X-AgentDock-User", actor.ToString());
        client.DefaultRequestHeaders.Add("X-AgentDock-Workspace", workspace.ToString());

        using var legacy = await client.PostAsync("/api/hosted-chat/v1/conversations", null);
        Assert.AreEqual(HttpStatusCode.NotFound, legacy.StatusCode);

        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/hosted-execution/v1/turns")
        {
            Content = JsonContent.Create(new
            {
                messages = new[]
                {
                    new { role = "user", text = "Remember part QA." },
                    new { role = "assistant", text = "I’ll remember QA." },
                    new { role = "user", text = "Check its stock." }
                }
            })
        };
        request.Headers.Add("X-AgentDock-Mcp-Token", "synthetic-per-turn-inventory-token");
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var model = CallThenAnswer("inventory__get_stock", """{"sku":"QA"}""");
        env.Claude.Script = (req, ct) =>
            req.Messages.Last()?["content"] is JsonArray ? Infrastructure.FakeClaudeGateway.Gated(gate.Task, ct) : model(req, ct);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.AreEqual("text/event-stream", response.Content.Headers.ContentType?.MediaType);
        await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
        using var lines = new StreamReader(stream);
        var events = new List<string>();
        var receivedBeforeCompletion = false;
        var keptAlive = false;
        try
        {
            while (await lines.ReadLineAsync(timeout.Token) is { } line)
            {
                if (line == ": keepalive" && receivedBeforeCompletion)
                {
                    keptAlive = true;
                    gate.TrySetResult();
                }
                if (!line.StartsWith("data: ", StringComparison.Ordinal))
                    continue;
                var value = JsonNode.Parse(line[6..])!;
                var type = value["type"]!.GetValue<string>();
                events.Add(type);
                if (type == "delta" && !gate.Task.IsCompleted)
                {
                    Assert.AreEqual("Hel", value["text"]?.GetValue<string>());
                    receivedBeforeCompletion = true;
                }
            }
        }
        finally { gate.TrySetResult(); }

        Assert.IsTrue(receivedBeforeCompletion);
        Assert.IsTrue(keptAlive, "The SSE connection should stay active while the model is blocked.");
        Assert.AreEqual("done", events.Last());
        Assert.AreEqual(workspace.ToString(), mcp!.LastArguments!["organization"]!.GetValue<string>());
        Assert.AreEqual("Remember part QA.", env.Claude.Requests[0].Messages[0]["content"]!.GetValue<string>());

        using var scope = env.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AgentDockDbContext>();
        Assert.IsFalse(await db.VisitorSessions.AnyAsync(s => s.AgentId == env.Agent.Id));
        Assert.IsFalse(await db.Conversations.AnyAsync(c => c.AgentId == env.Agent.Id));
        Assert.IsFalse(await db.ToolExecutions.AnyAsync(t => t.AgentId == env.Agent.Id));
    }

    [TestMethod]
    public async Task HealthWaitsForHostedAgentWarmup()
    {
        await using var env = await Env.StartAsync();
        var wrapper = new DelayedUnwrap(env.Factory.Services.GetRequiredService<IKeyWrapper>());
        await using var warming = new AppFactory("Staging", new()
        {
            ["WEBSITE_HOSTNAME"] = "agentdock.example.test",
            ["AGENTDOCK_KEYVAULT_KEY_ID"] = "https://unused.invalid/keys/x",
            ["AgentDock:HostedChat:AgentId"] = env.Agent.Id.ToString()
        }, services =>
        {
            services.RemoveAll<IKeyWrapper>();
            services.AddSingleton<IKeyWrapper>(wrapper);
        });
        using var client = warming.NewClient();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        try
        {
            await wrapper.Started.Task.WaitAsync(timeout.Token);
            using var notReady = await client.GetAsync("/health", timeout.Token);
            Assert.AreEqual(HttpStatusCode.ServiceUnavailable, notReady.StatusCode);
        }
        finally { wrapper.Continue.TrySetResult(); }

        while (true)
        {
            using var response = await client.GetAsync("/health", timeout.Token);
            if (response.StatusCode == HttpStatusCode.OK)
            {
                var health = await response.Content.ReadFromJsonAsync<JsonObject>(timeout.Token);
                Assert.AreEqual("ok", health!["status"]!.GetValue<string>());
                Assert.IsFalse(string.IsNullOrWhiteSpace(health["revision"]!.GetValue<string>()));
                break;
            }
            Assert.AreEqual(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            await Task.Delay(50, timeout.Token);
        }
    }

    private sealed class DelayedUnwrap(IKeyWrapper inner) : IKeyWrapper
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Continue { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<(byte[] WrappedDek, string KekId)> WrapAsync(byte[] dek, CancellationToken ct) => inner.WrapAsync(dek, ct);

        public async Task<byte[]> UnwrapAsync(byte[] wrappedDek, string kekId, CancellationToken ct)
        {
            Started.TrySetResult();
            await Continue.Task.WaitAsync(ct);
            return await inner.UnwrapAsync(wrappedDek, kekId, ct);
        }
    }

    private sealed class HostMcp(IOutboundHttpClientFactory outbound) : IMcpGateway
    {
        private const string Schema = """
            {"type":"object","properties":{"organization":{"type":"string"},"sku":{"type":"string"}},
                "required":["organization","sku"]}
            """;
        private readonly McpGateway ordinary = new(outbound);
        public JsonObject? LastArguments { get; private set; }
        public string? LastToolName { get; private set; }

        public Task<IReadOnlyList<McpToolInfo>> ListToolsAsync(ConnectionAccess access, CancellationToken ct) =>
            access.BaseUrl.Host == "inventory.example.test" ? Task.FromResult<IReadOnlyList<McpToolInfo>>([
                new("get_stock", "Stock", "Find stock", Schema, """{"readOnlyHint":true}"""),
                new("delete_part", "Delete", "Delete a part", Schema, """{"readOnlyHint":false}""")
            ]) : ordinary.ListToolsAsync(access, ct);

        public Task<McpCallResult> CallToolAsync(ConnectionAccess access, string toolName, JsonObject arguments, CancellationToken ct)
        {
            Assert.AreEqual("Bearer synthetic-per-turn-inventory-token", access.Credential?.Value);
            LastToolName = toolName;
            LastArguments = arguments;
            return Task.FromResult(new McpCallResult(false, "scoped stock result", 19));
        }
    }
}

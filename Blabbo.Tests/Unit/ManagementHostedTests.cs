using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Blabbo.Core.Data;
using Blabbo.Core.Services;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Blabbo.Tests.Unit;

public sealed partial class ManagementWriteTests
{
    [TestMethod]
    public async Task HostedKeysAreOneTimeAndScopedToTheIntegration()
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
            Assert.AreEqual(status, (int)res.StatusCode, $"{method} {path}");
            Assert.IsFalse(text.Contains("hidden-") || text.Contains("keyHash"));
            if (status != 201) Assert.IsFalse(text.Contains("ad_host_"));
            if (status == 201 && path.EndsWith("/keys")) Assert.IsTrue(res.Headers.CacheControl!.NoStore);
            tag = res.Headers.ETag?.ToString();
            return string.IsNullOrEmpty(text) ? default : JsonSerializer.Deserialize<JsonElement>(text);
        }
        const string path = "hosted-integrations";
        var definition = new { name = "test", agentId = root.Id, historyMode = "Host", enabled = true };
        await Call("POST", path, 422, definition, credential: other.Secret);
        await Call("POST", path, 422, new { definition.name, definition.agentId, definition.historyMode, definition.enabled,
            allowedTools = new[] { "a,write:b" } });
        var nonce = Guid.NewGuid();
        var id = (await Call("POST", path, 201, definition, nonce: nonce)).GetProperty("id").GetGuid();
        var item = path + "/" + id;
        Assert.AreEqual(id, (await Call("POST", path, 201, definition, nonce: nonce)).GetProperty("id").GetGuid());
        Assert.AreEqual(0, (await Call("GET", path, 200, credential: other.Secret)).GetArrayLength());
        await Call("GET", item, 404, credential: other.Secret);
        await Call("GET", item + "/keys", 404, credential: other.Secret);
        await Call("GET", item, 200);
        var original = tag;
        await Call("PUT", item, 422, definition with { historyMode = "Blabbo" }, original);
        await Call("PUT", item, 422, definition with { agentId = Guid.NewGuid() }, original);
        var body = new { name = "backend" };
        var issue = Guid.NewGuid();
        var route = item + "/keys";
        await Call("POST", route, 428, body);
        await Call("POST", route, 404, body, original, other.Secret);
        var created = await Call("POST", route, 201, body, original, nonce: issue);
        var secret = created.GetProperty("secret").GetString()!;
        var firstId = created.GetProperty("id").GetGuid();
        var replay = await Call("POST", route, 200, body, original, nonce: issue);
        Assert.AreEqual(firstId, replay.GetProperty("id").GetGuid());
        Assert.IsTrue(replay.GetProperty("secretUnavailable").GetBoolean());
        Assert.IsFalse(replay.TryGetProperty("secret", out _));
        await Call("POST", route, 409, new { name = "changed" }, original, nonce: issue);
        await Call("POST", route, 412, body, original);
        await Call("GET", path, 401, credential: secret);
        Assert.AreEqual(1, (await Call("GET", route, 200)).GetArrayLength());
        var scoped = Guid.NewGuid().ToString();
        async Task Policy(Guid integration, string token, int status, bool scope = true)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/hosted-integrations/v1/{integration}/attachment-policy");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            if (scope)
            {
                request.Headers.Add("X-Blabbo-User", scoped);
                request.Headers.Add("X-Blabbo-Workspace", scoped);
            }
            using var result = await client.SendAsync(request);
            Assert.AreEqual(status, (int)result.StatusCode);
        }
        await Policy(id, key.Secret, 401);
        await Policy(id, secret, 400, false);
        await Policy(id, secret, 200);
        var rotated = await Call("POST", route, 201, new { name = "next" }, tag);
        var nextSecret = rotated.GetProperty("secret").GetString()!;
        await Call("GET", item, 200);
        var revision = tag;
        await Call("DELETE", route + "/" + firstId, 404, revision: revision, credential: other.Secret);
        await Call("DELETE", route + "/" + firstId, 204, revision: revision);
        await Policy(id, secret, 401);
        await Policy(id, nextSecret, 200);
        await Call("GET", item, 200);
        await Call("DELETE", item, 409, revision: tag);
        var second = (await Call("POST", path, 201, definition with { historyMode = "Blabbo" })).GetProperty("id").GetGuid();
        await Policy(second, nextSecret, 401);
        var managed = await Call("GET", path + "/" + second, 200);
        Assert.AreEqual("Blabbo", managed.GetProperty("historyMode").GetString());
        await Call("DELETE", path + "/" + second + "/keys/" + rotated.GetProperty("id").GetGuid(), 404, revision: tag);
        var managedPath = path + "/" + second;
        await Call("GET", managedPath, 200);
        var managedKey = await Call("POST", managedPath + "/keys", 201, body, tag);
        using (var request = new HttpRequestMessage(HttpMethod.Post, $"/api/hosted-integrations/v1/{second}/conversations"))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", managedKey.GetProperty("secret").GetString());
            request.Headers.Add("X-Blabbo-User", scoped);
            request.Headers.Add("X-Blabbo-Workspace", scoped);
            using var result = await client.SendAsync(request);
            Assert.AreEqual(201, (int)result.StatusCode);
        }
        await Call("GET", managedPath, 200);
        await Call("DELETE", managedPath + "/keys/" + managedKey.GetProperty("id").GetGuid(), 204, revision: tag);
        await Call("GET", managedPath, 200);
        await Call("PUT", managedPath, 200, definition with { enabled = false, historyMode = "Blabbo" }, tag);
        await Call("GET", managedPath, 200);
        await Call("DELETE", managedPath, 409, revision: tag);
        await Call("GET", item, 200);
        await Call("PUT", item, 200, definition with { enabled = false }, tag);
        await Policy(id, nextSecret, 401);
        await Call("GET", item, 200);
        await Call("DELETE", route + "/" + rotated.GetProperty("id").GetGuid(), 204, revision: tag);
        await Call("GET", item, 200);
        await Call("DELETE", item, 204, revision: tag);
        await Call("GET", item, 404);

        var chat = new Conversation { AgentId = root.Id, AccountId = a.Id };
        var msg = new ConversationMessage { AccountId = a.Id, ConversationId = chat.Id, ContentJson = "hidden-raw", DisplayText = "Hello" };
        db.AddRange(chat, msg);
        await db.SaveChangesAsync();
        var agent = $"agents/{root.Id}";
        var history = agent + "/transcripts";
        Assert.AreEqual(2, (await Call("GET", history, 200)).GetProperty("total").GetInt32());
        await Call("GET", history + "/" + chat.Id, 404, credential: other.Secret);
        var messages = await Call("GET", history + "/" + chat.Id, 200);
        Assert.AreEqual("Hello", messages.GetProperty("items")[0].GetProperty("text").GetString());
        await Call("GET", agent, 200);
        await Call("POST", agent + "/test-search", 200, revision: tag);
        await Call("GET", "provider", 200);
        var empty = tag;
        var provider = new { apiKey = "hidden-fake-anthropic-credential" };
        await Call("PUT", "provider", 204, provider, empty);
        await Call("PUT", "provider", 412, provider, empty);
        Assert.IsTrue((await Call("GET", "provider", 200)).GetProperty("configured").GetBoolean());
        await Call("POST", "provider/refresh", 200, revision: tag);
        Assert.IsFalse((await Call("GET", "provider", 200, credential: other.Secret)).GetProperty("configured").GetBoolean());
        await Call("GET", "provider", 200);
        await Call("DELETE", "provider", 204, revision: tag);
        Assert.IsFalse((await Call("GET", "provider", 200)).GetProperty("configured").GetBoolean());
    }

    private sealed class Models : IAnthropicModelsClient
    {
        public Task<ModelsFetchResult> ListModelsAsync(string apiKey, CancellationToken ct) =>
            Task.FromResult(new ModelsFetchResult(ModelsFetchStatus.Ok, []));
    }
}

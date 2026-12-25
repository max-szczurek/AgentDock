using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Blabbo.Core.Data;
using Blabbo.Core.Knowledge;
using Blabbo.Core.Runtime;
using Blabbo.Core.Services;
using Blabbo.Tests.Infrastructure;
using Blabbo.Web.Help;
using Blabbo.Web.Widget;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Blabbo.Tests.Unit;

public sealed partial class ManagementWriteTests
{
    private sealed class HelpClock : TimeProvider
    {
        public TimeSpan Offset;
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow + Offset;
    }

    private sealed class HelpMeter : IUsageService
    {
        public int Turns;
        public long Tokens;
        public Task<bool> TryReserveTurnAsync(Guid accountId, Guid agentId, int dailyCap, CancellationToken ct) =>
            Task.FromResult(++Turns <= 2);
        public Task AddTokensAsync(Guid agentId, long input, long output, int searches, int calls, CancellationToken ct)
        {
            Tokens += input + output;
            return Task.CompletedTask;
        }
        public Task RecordRejectedAsync(Guid accountId, Guid agentId, CancellationToken ct) => Task.CompletedTask;
    }

    [TestMethod]
    public async Task PrivateHelpRequiresBothIdentitiesAndReadsOnlyTheSelectedOwnersSettings()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=False");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<BlabboDbContext>().UseSqlite(connection).Options;
        await using var db = new FixtureDb(options);
        await db.Database.EnsureCreatedAsync();
        var a = new Account { OwnerUserId = "a" };
        var b = new Account { OwnerUserId = "b" };
        var site = new Agent { AccountId = b.Id, Name = "Site Help", Status = "Enabled" };
        var own = new Agent { AccountId = a.Id, Name = "Owned", SystemPrompt = "private instruction", Description = "private description" };
        var draft = new Agent { AccountId = a.Id, Name = "Revision", DraftOfId = own.Id, HasPublished = false, DefaultModelFamily = "opus", LockModelFamily = true, SystemPrompt = "draft instructions" };
        var other = new Agent { AccountId = b.Id, Name = "Foreign" };
        db.AddRange(a, b, site, own, draft, other);
        await db.SaveChangesAsync();
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration["Blabbo:Help:Enabled"] = "true";
        builder.Configuration["Blabbo:Help:AgentId"] = site.Id.ToString();
        var services = builder.Services;
        services.AddScoped<BlabboDbContext>(_ => new FixtureDb(options));
        Blabbo.Core.ServiceCollectionExtensions.AddBlabboCore(services);
        var clock = new HelpClock();
        services.AddSingleton<TimeProvider>(clock);
        services.AddSingleton<Blabbo.Core.Security.IKeyWrapper, Blabbo.Core.Security.LocalKeyWrapper>();
        services.AddScoped<ManagementAgents>();
        services.AddScoped<KnowledgeAssignments>();
        services.AddSingleton(new KnowledgeOptions());
        services.AddScoped<AccountHelp>();
        services.AddSingleton<HelpSessions>();
        services.AddSingleton<IAnthropicModelsClient, FakeModelsClient>();
        var gateway = new FakeClaudeGateway();
        var meter = new HelpMeter();
        services.AddSingleton<IClaudeGateway>(gateway);
        services.AddSingleton<IUsageService>(meter);
        var scheme = IdentityConstants.ApplicationScheme;
        services.AddAuthentication(scheme).AddCookie(scheme)
            .AddScheme<AuthenticationSchemeOptions, VisitorTokenHandler>(VisitorAuth.Scheme, null);
        services.AddAuthorization(o => o.AddPolicy(VisitorAuth.Policy, p =>
            p.AddAuthenticationSchemes(VisitorAuth.Scheme).RequireAuthenticatedUser()));
        await using var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapGet("/login/{user}", async (HttpContext context, string user) =>
            await context.SignInAsync(scheme, new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, user)], scheme))));
        AccountHelp.Map(app.MapGroup("/api/widget/v1").RequireAuthorization(VisitorAuth.Policy));
        await app.StartAsync();
        using var scope = app.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var token = (await sp.GetRequiredService<IVisitorSessionService>()
            .CreateAsync(site, "Public", "https://localhost", "localhost")).Token;
        var credentials = sp.GetRequiredService<IAnthropicCredentialService>();
        Assert.IsTrue((await credentials.SaveKeyAsync(b.Id, "example-credential-site-only")).Success);
        using var client = app.GetTestClient();
        client.BaseAddress = new Uri("https://localhost");
        async Task<string> Login(string user) => (await client.GetAsync("/login/" + user))
            .Headers.GetValues("Set-Cookie").First().Split(';')[0];
        var cookie = await Login("a");
        var second = await Login("b");
        var browser = new DefaultHttpContext();
        var nonce = "__Host-Blabbo.Help=" + new string('A', 64);
        browser.Request.Headers.Cookie = nonce;
        var cache = sp.GetRequiredService<HelpSessions>();
        string Reference(Guid agent) => "Help " + cache.Add(new(agent, HelpSessions.Viewer(browser)!, token));
        var guest = Reference(site.Id);
        browser.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "a")], scheme));
        var auth = Reference(site.Id);
        async Task<string> Request(int status, string header, string login, Guid? id = null, string origin = "same-origin",
            bool inspect = false, bool includeText = false)
        {
            using var req = new HttpRequestMessage(id == null || inspect ? HttpMethod.Get : HttpMethod.Post,
                "/api/widget/v1/help/agents" + (id == null ? "" : inspect ? $"/{id}/settings" : $"/{id}/ask"));
            req.Headers.Add("Cookie", nonce + "; " + login);
            req.Headers.Add("Sec-Fetch-Site", origin);
            req.Headers.Add("Authorization", header);
            if (id != null && !inspect) req.Content = JsonContent.Create(new { includeText, text = "Compare my models", accountId = b.Id, model = "opus" });
            using var res = await client.SendAsync(req);
            var body = await res.Content.ReadAsStringAsync();
            Assert.AreEqual(status, (int)res.StatusCode, body);
            if (status == 200) Assert.IsTrue(res.Headers.CacheControl?.NoStore == true);
            return body;
        }
        await Request(403, guest, "");
        await Request(401, auth, "");
        await Request(401, auth, second);
        await Request(401, auth, cookie, origin: "cross-site");
        await Request(401, Reference(other.Id), cookie);
        await Request(403, "Bearer " + token, cookie);
        var listing = JsonDocument.Parse(await Request(200, auth, cookie)).RootElement.GetProperty("items");
        Assert.AreEqual(1, listing.GetArrayLength());
        Assert.AreEqual(own.Id, listing[0].GetProperty("id").GetGuid());
        await Request(404, auth, cookie, other.Id);
        await Request(404, auth, cookie, draft.Id);
        Assert.AreEqual(0, gateway.Requests.Count);
        StringAssert.Contains(await Request(200, auth, cookie, own.Id), "text.delta");
        var call = gateway.Requests.Single();
        Assert.AreEqual("propose_draft", call.Tools!.Single()["name"]!.ToString());
        StringAssert.Contains(call.ModelId, "haiku");
        var payload = call.Messages.Single().ToString();
        foreach (var expected in new[] { "Owned", "Revision", "sonnet", "opus" }) StringAssert.Contains(payload, expected);
        foreach (var secret in new[] { "private instruction", "private description", "Foreign", "example-credential", a.Id.ToString() })
            Assert.IsFalse(payload.Contains(secret));
        StringAssert.Contains(await Request(200, auth, cookie), "Hello");
        await Request(200, auth, cookie, own.Id);
        Assert.AreEqual(3, gateway.Requests.Last().Messages.Count);
        await Request(429, auth, cookie, own.Id);
        Assert.IsTrue(meter.Tokens > 0);
        Assert.AreEqual(0, await db.Conversations.CountAsync());
        // Exercise real streamed tool input, cookie authentication, revision checks and SQL writes.
        meter.Turns = -20;
        async IAsyncEnumerable<System.Text.Json.Nodes.JsonObject> Propose(string patch)
        {
            await foreach (var ev in FakeClaudeGateway.ToolUse("review"))
            {
                if (ev["content_block"] is System.Text.Json.Nodes.JsonObject block)
                {
                    block["name"] = "propose_draft";
                    block["input"] = System.Text.Json.Nodes.JsonNode.Parse(patch);
                }
                yield return ev;
            }
        }
        gateway.Script = (_, _) => Propose("""{"systemPrompt":"disallowed"}""");
        StringAssert.Contains(await Request(200, auth, cookie, own.Id), "No changes saved");
        gateway.Script = (_, _) => Propose("""{"appearance.title":"New label","maxOutputTokens":1200}""");
        async Task<Guid> Review()
        {
            var output = await Request(200, auth, cookie, own.Id);
            StringAssert.Contains(output, "event: draft.review");
            var card = JsonDocument.Parse(await Request(200, auth, cookie)).RootElement.GetProperty("proposal");
            Assert.AreEqual(2, card.GetProperty("changes").GetArrayLength());
            StringAssert.Contains(card.ToString(), "Ask us");
            StringAssert.Contains(card.ToString(), "New label");
            Assert.IsFalse(card.ToString().Contains("private instruction"));
            return card.GetProperty("id").GetGuid();
        }
        async Task Decide(Guid proposal, bool approve, int expected, Guid? agent = null, string? login = null,
            string? reference = null, bool tamper = false)
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, $"/api/widget/v1/help/agents/{agent ?? own.Id}/decision");
            req.Headers.Add("Cookie", nonce + "; " + (login ?? cookie));
            req.Headers.Add("Sec-Fetch-Site", "same-origin");
            req.Headers.Add("Authorization", reference ?? auth);
            req.Content = tamper ? JsonContent.Create(new { proposalId = proposal, approve, patch = "replace" })
                : JsonContent.Create(new { proposalId = proposal, approve });
            using var response = await client.SendAsync(req);
            Assert.AreEqual(expected, (int)response.StatusCode, await response.Content.ReadAsStringAsync());
        }
        var rejected = await Review();
        await Decide(rejected, false, 200);
        await Decide(rejected, true, 409);
        var expired = await Review();
        clock.Offset = TimeSpan.FromMinutes(11);
        await Decide(expired, true, 412);
        var stale = await Review();
        draft.WebSearchMaxUses++;
        await db.SaveChangesAsync();
        await Decide(stale, true, 412);
        var superseded = await Review();
        var current = await Review();
        await Decide(superseded, true, 409);
        await Decide(current, true, 409, other.Id);
        await Decide(current, true, 401, login: second);
        await Decide(current, true, 409, reference: Reference(site.Id));
        await Decide(current, true, 400, tamper: true);
        Assert.AreEqual(4096, (await db.Agents.AsNoTracking().SingleAsync(x => x.Id == draft.Id)).MaxOutputTokens);
        Assert.AreEqual(0, await db.ManagementEvents.CountAsync());
        await Decide(current, true, 200);
        await Decide(current, true, 409);
        var updated = await db.Agents.AsNoTracking().SingleAsync(x => x.Id == draft.Id);
        Assert.AreEqual(1200, updated.MaxOutputTokens);
        Assert.AreEqual("New label", AppearanceSettings.FromJson(updated.AppearanceJson).Title);
        Assert.AreEqual(6, updated.WebSearchMaxUses);
        Assert.AreEqual(4096, (await db.Agents.AsNoTracking().SingleAsync(x => x.Id == own.Id)).MaxOutputTokens);
        Assert.AreEqual(1, await db.ManagementEvents.CountAsync(x => x.Operation == "help.draft.approved" && x.ActorId == "a"));
        await Request(404, auth, cookie, other.Id, inspect: true);
        await Request(403, guest, "", own.Id, inspect: true);
        var original = await Request(200, auth, cookie, own.Id, inspect: true);
        Assert.IsFalse(gateway.Requests.Last().Messages.Last().ToString().Contains("draft instructions"));
        const string fullEdit = """
            {
              "name":"Test assistant","description":" A sample ","systemPrompt":"Be helpful.\nUse short sentences.",
              "defaultModel":"haiku","allowedModelFamilies":["sonnet","haiku"],"pinnedModelId":"claude-test",
              "lockModelFamily":false,"showModelSelector":true,"maxOutputTokens":2048,
              "webSearchEnabled":true,"webSearchMaxUses":3,"webSearchDomainMode":"Allow","webSearchDomains":["Example.COM"],
              "origins":["https://EXAMPLE.com:443"],"allowExternalSessionId":false,
              "appearance.title":"Test title","appearance.primaryColor":"#102030","appearance.textOnPrimary":"#FFFFEE",
              "appearance.panelBackground":"#EEEEEE","appearance.iconPreset":"sparkle","appearance.position":"bottom-left",
              "appearance.panelWidth":420,"appearance.panelHeight":680,"appearance.welcomeMessage":"Hello","appearance.placeholder":"Ask",
              "limits.turnsPerSessionPerHour":11,"limits.turnsPerIpPerHour":22,"limits.turnsPerDay":333,"limits.maxMessageChars":6000,
              "limits.attachments.enabled":true,"limits.attachments.allowedTypes":["pdf","md"],"limits.attachments.maxFileMiB":4,
              "limits.attachments.maxTotalMiB":8,"limits.attachments.maxFiles":2,"limits.attachments.retentionDays":7,
              "limits.attachments.allowPageOverrides":false
            }
            """;
        gateway.Script = (_, _) => Propose(fullEdit);
        var full = await Request(200, auth, cookie, own.Id, includeText: true);
        StringAssert.Contains(full, "draft.review");
        var context = gateway.Requests.Last().Messages.Last().ToString();
        StringAssert.Contains(context, "draft instructions");
        Assert.IsFalse(context.Contains("private instruction"));
        var proposal = JsonDocument.Parse(await Request(200, auth, cookie)).RootElement.GetProperty("proposal");
        var changes = proposal.GetProperty("changes");
        Assert.AreEqual(36, changes.GetArrayLength());
        Assert.AreEqual(original, await Request(200, auth, cookie, own.Id, inspect: true));
        await Decide(proposal.GetProperty("id").GetGuid(), true, 200);
        var saved = JsonDocument.Parse(await Request(200, auth, cookie, own.Id, inspect: true)).RootElement.GetProperty("settings");
        Assert.AreEqual(36, saved.GetArrayLength());
        foreach (var change in changes.EnumerateArray())
        {
            var label = change.GetProperty("field").GetString();
            var row = saved.EnumerateArray().Single(r => r.GetProperty("field").GetString() == label);
            Assert.AreEqual(change.GetProperty("after").GetString(), row.GetProperty("after").GetString(), label);
        }
        Assert.AreEqual("private instruction", (await db.Agents.AsNoTracking().SingleAsync(x => x.Id == own.Id)).SystemPrompt);
        gateway.Script = (_, _) => Propose("""{"limits.attachments.maxFiles":9,"origins":["https://example.org"]}""");
        StringAssert.Contains(await Request(200, auth, cookie, own.Id), "No changes saved");
        var calls = gateway.Requests.Count;
        a.Status = "Suspended";
        await db.SaveChangesAsync();
        await Request(403, auth, cookie);
        Assert.AreEqual(calls, gateway.Requests.Count);
    }
}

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
        var draft = new Agent { AccountId = a.Id, Name = "Revision", DraftOfId = own.Id, HasPublished = false, DefaultModelFamily = "opus" };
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
        services.AddSingleton(TimeProvider.System);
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
        async Task<string> Request(int status, string header, string login, Guid? id = null, string origin = "same-origin")
        {
            using var req = new HttpRequestMessage(id == null ? HttpMethod.Get : HttpMethod.Post,
                "/api/widget/v1/help/agents" + (id == null ? "" : $"/{id}/ask"));
            req.Headers.Add("Cookie", nonce + "; " + login);
            req.Headers.Add("Sec-Fetch-Site", origin);
            req.Headers.Add("Authorization", header);
            if (id != null) req.Content = JsonContent.Create(new { text = "Compare my models", accountId = b.Id, model = "opus" });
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
        Assert.IsNull(call.Tools);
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
        a.Status = "Suspended";
        await db.SaveChangesAsync();
        await Request(403, auth, cookie);
        Assert.AreEqual(2, gateway.Requests.Count);
    }
}

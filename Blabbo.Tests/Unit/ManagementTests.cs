using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Json;
using System.Text.RegularExpressions;
using Blabbo.Core.Data;
using Blabbo.Core.Knowledge;
using Blabbo.Core.Runtime;
using Blabbo.Core.Services;
using Blabbo.Web.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Blabbo.Tests.Unit;

[TestClass]
public sealed class ManagementTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [TestMethod]
    public async Task DigestsExpirationOwnershipAndRotation()
    {
        await using var db = new BlabboDbContext(new DbContextOptionsBuilder<BlabboDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var a = new Account { OwnerUserId = "a" };
        var b = new Account { OwnerUserId = "b" };
        db.AddRange(a, b);
        var clock = new Clock();
        var keys = new ManagementKeys(db, clock);
        var first = await keys.CreateAsync(a, "ci", 7, default);
        var next = await keys.CreateAsync(a, "rotation", 0, default);
        Assert.AreEqual(0, (await keys.ListAsync(b, default)).Count);
        Assert.IsFalse(await keys.RevokeAsync(b, first.Id, default));
        Assert.AreEqual(a.Id, await keys.AuthenticateAsync(first.Secret, default));
        Assert.IsNull(await keys.AuthenticateAsync(first.Secret[..^1] + "Z", default));
        Assert.IsFalse(JsonSerializer.Serialize(await keys.ListAsync(a, default)).Contains(first.Secret));
        Assert.AreEqual(32, db.ManagementKeys.Single(k => k.Id == first.Id).Digest.Length);
        clock.Now = clock.Now.AddDays(7);
        Assert.IsNull(await keys.AuthenticateAsync(first.Secret, default));
        Assert.AreEqual(a.Id, await keys.AuthenticateAsync(next.Secret, default));
        a.Status = "Suspended";
        await db.SaveChangesAsync();
        Assert.IsNull(await keys.AuthenticateAsync(next.Secret, default));
    }

    [TestMethod]
    public async Task PageAndApiEnforceSessionAndAccountBoundaries()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(ManagementAuth).Assembly.GetName().Name
        });
        builder.WebHost.UseTestServer();
        var services = builder.Services;
        var database = Guid.NewGuid().ToString();
        services.AddDbContext<BlabboDbContext>(o => o.UseInMemoryDatabase(database));
        services.AddRazorPages();
        services.AddHttpContextAccessor();
        services.AddScoped<ICurrentAccountAccessor, CurrentAccountAccessor>();
        services.AddScoped<AccessGate>();
        services.AddSingleton<KnowledgeOptions>();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<SlidingWindowLimiter>();
        services.AddScoped<ManagementKeys>();
        services.AddScoped<ManagementAgents>();
        services.AddScoped<IAgentService, AgentService>();
        services.AddScoped<AgentDraftService>();
        services.AddAuthentication(IdentityConstants.ApplicationScheme)
            .AddCookie(IdentityConstants.ApplicationScheme)
            .AddScheme<AuthenticationSchemeOptions, ManagementAuth>(ManagementAuth.NameOfScheme, null);
        services.AddAuthorization(o => o.AddPolicy(ManagementAuth.NameOfScheme, p =>
            p.AddAuthenticationSchemes(ManagementAuth.NameOfScheme).RequireClaim("management_account")));
        await using var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapRazorPages();
        app.MapManagement();
        app.MapGet("/fixture/{user}/{age:int}", async (HttpContext ctx, string user, int age) =>
        {
            var identity = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, user)], "fixture");
            var props = new AuthenticationProperties();
            props.Items["blabbo.login"] = DateTimeOffset.UtcNow.AddSeconds(-age).ToUnixTimeSeconds().ToString();
            await ctx.SignInAsync(IdentityConstants.ApplicationScheme, new ClaimsPrincipal(identity), props);
        });
        await app.StartAsync();
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<BlabboDbContext>();
        var a = new Account { OwnerUserId = "a" };
        var b = new Account { OwnerUserId = "b" };
        var own = new Agent { AccountId = a.Id, Name = "same", SystemPrompt = "private-a" };
        var other = new Agent { AccountId = b.Id, Name = "same", SystemPrompt = "private-b" };
        var draft = new Agent { AccountId = a.Id, Name = "same", DraftOfId = own.Id,
            AppearanceJson = new AppearanceSettings { Title = "draft" }.ToJson() };
        db.AddRange(a, b, own, other, draft);
        await db.SaveChangesAsync();
        const string page = "/Settings/ApiKeys";
        using var ui = app.GetTestClient();
        ui.BaseAddress = new Uri("https://localhost");
        Assert.AreEqual(HttpStatusCode.Redirect, (await ui.GetAsync(page)).StatusCode);
        static string Cookie(HttpResponseMessage r) => r.Headers.GetValues("Set-Cookie").First().Split(';')[0];
        async Task<string> Login(string user, int age)
        {
            ui.DefaultRequestHeaders.Remove("Cookie");
            var auth = Cookie(await ui.GetAsync($"/fixture/{user}/{age}"));
            ui.DefaultRequestHeaders.Add("Cookie", auth);
            var list = await ui.GetAsync(page);
            Assert.AreEqual(HttpStatusCode.OK, list.StatusCode);
            var html = await list.Content.ReadAsStringAsync();
            ui.DefaultRequestHeaders.Remove("Cookie");
            ui.DefaultRequestHeaders.Add("Cookie", auth + "; " + Cookie(list));
            return Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]+value=\"([^\"]+)").Groups[1].Value;
        }
        async Task<HttpResponseMessage> Post(string action, string csrf, Guid id = default)
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, page + "?handler=" + action);
            req.Headers.Add("X-Blabbo-Key", action.ToLowerInvariant());
            req.Content = new FormUrlEncodedContent(new Dictionary<string,string>
            {
                ["label"] = "fixture", ["days"] = "30", ["id"] = id.ToString(), ["__RequestVerificationToken"] = csrf
            });
            return await ui.SendAsync(req);
        }
        Assert.AreEqual(HttpStatusCode.Forbidden, (await Post("Create", await Login("a", 601))).StatusCode);
        var csrf = await Login("a", 0);
        Assert.AreEqual(HttpStatusCode.BadRequest, (await Post("Create", "")).StatusCode);
        var issued = await Post("Create", csrf);
        Assert.AreEqual(HttpStatusCode.OK, issued.StatusCode);
        Assert.IsTrue(issued.Headers.CacheControl?.NoStore);
        using var json = JsonDocument.Parse(await issued.Content.ReadAsStringAsync());
        var secret = json.RootElement.GetProperty("secret").GetString()!;
        var keyId = json.RootElement.GetProperty("id").GetGuid();
        var html = await ui.GetStringAsync(page);
        Assert.IsTrue(html.Contains(secret[^6..]) && !html.Contains(secret));
        Assert.AreEqual(HttpStatusCode.Unauthorized, (await ui.GetAsync("/api/v1/agents")).StatusCode);
        using var api = app.GetTestClient();
        api.BaseAddress = ui.BaseAddress;
        foreach (var wrong in new[] { "adv_" + new string('a',43), $"ad_host_{Guid.NewGuid():N}." + new string('B',64), "bad", secret[..^1] + "Z" })
        {
            api.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", wrong);
            Assert.AreEqual(HttpStatusCode.Unauthorized, (await api.GetAsync("/api/v1/agents")).StatusCode);
        }
        api.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", secret);
        Assert.AreEqual(HttpStatusCode.Unauthorized, (await api.GetAsync("http://localhost/api/v1/agents")).StatusCode);
        var list = await api.GetStringAsync("/api/v1/agents");
        Assert.IsTrue(list.Contains(own.Id.ToString()) && !list.Contains(other.Id.ToString()) && !list.Contains(draft.Id.ToString()));
        var detail = await api.GetStringAsync($"/api/v1/agents/{own.Id}");
        Assert.IsTrue(detail.Contains("draft") && !detail.Contains("private-a"));
        Assert.AreEqual("[\"systemPrompt\",\"appearance\"]", await api.GetStringAsync($"/api/v1/agents/{own.Id}/changes"));
        foreach (var id in new[] { other.Id, draft.Id, Guid.NewGuid() })
        {
            Assert.AreEqual(HttpStatusCode.NotFound, (await api.GetAsync($"/api/v1/agents/{id}")).StatusCode);
            Assert.AreEqual(HttpStatusCode.NotFound, (await api.GetAsync($"/api/v1/agents/{id}/changes")).StatusCode);
        }
        Assert.AreEqual(HttpStatusCode.NotFound, (await Post("Revoke", await Login("b", 0), keyId)).StatusCode);
        Assert.AreEqual(HttpStatusCode.NoContent, (await api.GetAsync("/api/v1/auth/check")).StatusCode);
        var replacement = await new ManagementKeys(db, TimeProvider.System).CreateAsync(a, "replacement", 7, default);
        Assert.AreEqual(HttpStatusCode.NoContent, (await Post("Revoke", await Login("a", 0), keyId)).StatusCode);
        Assert.AreEqual(HttpStatusCode.Unauthorized, (await api.GetAsync("/api/v1/auth/check")).StatusCode);
        api.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", replacement.Secret);
        Assert.AreEqual(HttpStatusCode.NoContent, (await api.GetAsync("/api/v1/auth/check")).StatusCode);
        Assert.AreEqual(2, db.ManagementEvents.Count(e => e.ResourceId == keyId));
        Assert.IsNull(await new VisitorSessionService(db, TimeProvider.System).AuthenticateAsync(secret));
        Assert.AreEqual(HttpStatusCode.BadRequest, (await api.GetAsync("/api/v1/agents?size=101")).StatusCode);
        Assert.IsTrue((await api.GetStringAsync("/api/v1/agents?page=2&size=1")).Contains("\"items\":[]"));
        var limiter = app.Services.GetRequiredService<SlidingWindowLimiter>();
        for (var i = 0; i < 120; ++i) limiter.TryAcquire("mgmt:", 120, TimeSpan.FromMinutes(1));
        Assert.AreEqual(HttpStatusCode.TooManyRequests, (await api.GetAsync("/api/v1/auth/check")).StatusCode);
    }
}

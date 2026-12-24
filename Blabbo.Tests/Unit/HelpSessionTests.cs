using System.Security.Claims;
using Blabbo.Web.Help;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;

namespace Blabbo.Tests.Unit;

[TestClass]
public sealed class HelpSessionTests
{
    static readonly Guid Agent = Guid.NewGuid();
    static readonly IConfiguration Config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>
    {
        ["Blabbo:Help:Enabled"] = "true",
        ["Blabbo:Help:AgentId"] = Agent.ToString()
    }).Build();

    static DefaultHttpContext Browser(string? user, char nonce = 'A')
    {
        var ctx = new DefaultHttpContext();
        ctx.Request.IsHttps = true;
        ctx.Request.Headers.Cookie = "__Host-Blabbo.Help=" + new string(nonce, 64);
        ctx.Request.Headers["Sec-Fetch-Site"] = "same-origin";
        if (user != null) ctx.User = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, user)], "cookie"));
        return ctx;
    }

    [TestMethod]
    public void TabReferenceRequiresSameUserBrowserOriginAndConfiguredAgent()
    {
        using var cache = new HelpSessions(Config);
        var viewer = HelpSessions.Viewer(Browser("A"))!;
        var key = cache.Add(new(Agent, viewer, "secret") { ConversationId = "original" });
        Assert.AreEqual("original", cache.Resolve(Browser("A"), key)?.ConversationId);
        Assert.IsNull(cache.Resolve(Browser("B"), key));
        Assert.IsNull(cache.Resolve(Browser(null), key));
        Assert.IsNull(cache.Resolve(Browser("A", 'B'), key));
        var other = Browser("A");
        other.Request.Headers["Sec-Fetch-Site"] = "cross-site";
        Assert.IsNull(cache.Resolve(other, key));
        Assert.IsNull(cache.Resolve(Browser("A"), cache.Add(new(Guid.NewGuid(), viewer, "secret"))));
        using var restarted = new HelpSessions(Config);
        Assert.IsNull(restarted.Resolve(Browser("A"), key));
    }

    [TestMethod]
    public async Task SignInAndCookieRotationSeparateAnonymousSessions()
    {
        using var cache = new HelpSessions(Config);
        var guest = Browser(null);
        var key = cache.Add(new(Agent, HelpSessions.Viewer(guest)!, "token"));
        Assert.IsNotNull(cache.Resolve(Browser(null), key));
        Assert.IsNull(cache.Resolve(Browser("A"), key));
        await HelpSessions.Rotate(guest);
        StringAssert.Contains(guest.Response.Headers.SetCookie.ToString(), "expires=");
        Assert.IsNull(cache.Resolve(Browser(null, 'B'), key));
        guest.Request.Headers.Remove("Cookie");
        Assert.IsNull(cache.Resolve(guest, key));
        Assert.IsNotNull(HelpSessions.Viewer(guest, issue: true));
        StringAssert.Contains(guest.Response.Headers.SetCookie.ToString(), "httponly");
    }
}

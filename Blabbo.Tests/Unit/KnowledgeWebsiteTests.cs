using Blabbo.Core.Data;
using Blabbo.Core.Knowledge;

namespace Blabbo.Tests.Unit;

[TestClass]
public sealed class KnowledgeWebsiteTests
{
    [TestMethod]
    public void OnlyExplicitlyApprovedPublicHttpsHostsAreAccepted()
    {
        string[] allowed = ["docs.example.com"];
        Assert.IsNotNull(KnowledgeWebsite.Parse("https://docs.example.com/guide", allowed));
        foreach (var url in new[] { "https://docs.example.com.evil.test", "https://docs.example.com@evil.test",
                     "https://docs.example.com:8012", "http://docs.example.com", "https://docs.example.com?token=secret",
                     "https://127.0.0.1", "https://host.internal", "https://docs.example.com/guide#toc" })
            Assert.IsNull(KnowledgeWebsite.Parse(url, allowed), url);
    }

    [TestMethod]
    public void OnlyEvidenceInsideTheConfiguredPathCanBeDisplayed()
    {
        var source = new KnowledgeLibrary { SeedUrl = "https://docs.example.com/guide" };
        Assert.IsTrue(KnowledgeWebsite.IsInScope(source, "https://docs.example.com/guide/"));
        Assert.IsFalse(KnowledgeWebsite.IsInScope(source, "https://docs.example.com/guide/install"));
        source.CrawlDepth = 1;
        Assert.IsTrue(KnowledgeWebsite.IsInScope(source, "https://docs.example.com/guide/install"));
        Assert.IsFalse(KnowledgeWebsite.IsInScope(source, "https://docs.example.com/guides"));
        Assert.IsFalse(KnowledgeWebsite.IsInScope(source, "https://other.example.com/guide"));
    }
}

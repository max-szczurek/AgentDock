using Blabbo.Web.Services;
using Microsoft.Extensions.Configuration;

namespace Blabbo.Tests.Unit;

[TestClass]
public class BlabboSettingsTests
{
    [TestMethod]
    public void PreferNewValuesAndFallBackToMatchingOldSections()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["AGENTDOCK_PUBLIC_BASE_URL"] = "https://old.example.test",
            ["BLABBO_PUBLIC_BASE_URL"] = "https://new.example.test",
            ["AgentDock:Outbound:AllowedPorts:0"] = "8443",
            ["Blabbo:Outbound:AllowHttpForDevelopment"] = "false",
            ["AgentDock:DevLogin:Disabled"] = "true",
        }).Build();

        Assert.AreEqual("https://new.example.test", config.BlabboValue("BLABBO_PUBLIC_BASE_URL"));
        Assert.AreEqual("true", config.BlabboValue("Blabbo:DevLogin:Disabled"));
        CollectionAssert.AreEqual(new[] { 8443 }, config.BlabboSection("Blabbo:Outbound:AllowedPorts").Get<int[]>());
        Assert.AreEqual("false", config.BlabboValue("Blabbo:Outbound:AllowHttpForDevelopment"));
    }
}

using Blabbo.Core.Data;
using Blabbo.Core.Models;
using Blabbo.Core.Runtime;
using Blabbo.Core.Services;

namespace Blabbo.Tests.Unit;

[TestClass]
public class ModelFamilyLockTests
{
    [TestMethod]
    public void LockedAgentUsesHaikuDespiteVisitorRequestOrStalePin()
    {
        var agent = new Agent
        {
            DefaultModelFamily = "haiku",
            LockModelFamily = true,
            ShowModelSelector = true,
            PinnedModelId = "claude-opus-fixture",
        };
        var catalog = Catalog(ModelFamily.Haiku, ModelFamily.Sonnet, ModelFamily.Opus);

        var actual = ChatTurnService.ResolveModel(agent, "opus", catalog);

        Assert.AreEqual(ModelFamily.Haiku, actual?.Family);
        Assert.AreEqual("claude-haiku-fixture", actual?.ModelId);
    }

    [TestMethod]
    public void LockedAgentFailsClosedWhenHaikuIsMissing()
    {
        var agent = new Agent { DefaultModelFamily = "haiku", LockModelFamily = true };
        var catalog = Catalog(ModelFamily.Sonnet, ModelFamily.Opus);

        Assert.IsNull(ChatTurnService.ResolveModel(agent, "sonnet", catalog));

        agent.LockModelFamily = false;
        Assert.AreEqual(ModelFamily.Sonnet, ChatTurnService.ResolveModel(agent, null, catalog)?.Family);
    }

    [TestMethod]
    public void EditorRejectsVisitorChoiceAndPinsWhenFamilyIsLocked()
    {
        var input = new AgentInput { Name = "Help", DefaultModelFamily = ModelFamily.Haiku, LockModelFamily = true };
        Assert.IsEmpty(AgentService.Validate(input, out _, out _));

        input.ShowModelSelector = true;
        Assert.IsNotEmpty(AgentService.Validate(input, out _, out _));

        input.ShowModelSelector = false;
        input.PinnedModelId = "claude-opus-fixture";
        Assert.IsNotEmpty(AgentService.Validate(input, out _, out _));
    }

    private static CatalogView Catalog(params ModelFamily[] families)
    {
        var models = families.Select(f => new ModelInfoDto($"claude-{f.ToString().ToLowerInvariant()}-fixture",
            f.ToString(), null, "active", f.ToString().ToLowerInvariant(), 4096, null, null, false, false)).ToArray();
        return new CatalogView(true, null, false, null, ModelResolver.ResolveFamilies(models, DateTimeOffset.UtcNow), models);
    }
}

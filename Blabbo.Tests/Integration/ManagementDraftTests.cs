using Blabbo.Core.Services;
using Blabbo.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Blabbo.Tests.Integration;

[TestClass]
public class ManagementDraftTests
{
    [TestMethod]
    public async Task AppearanceRevisionPublishAndDiscard()
    {
        TestDb.RequireSql();
        await using var h = await AccountHarness.StartAsync();
        var owner = await h.Db.Accounts.SingleAsync(a => a.Id == h.AccountId);
        var agents = new AgentService(h.Db, TimeProvider.System);
        var drafts = new AgentDraftService(h.Db, agents, TimeProvider.System);
        var operations = new ManagementAgents(agents, drafts);
        var root = (await agents.CreateAsync(owner.Id, new AgentInput
        {
            Name = "Support", SystemPrompt = "Help.", Origins = ["https://example.com"]
        })).Agent!;
        var revision = root.ConcurrencyStamp;
        var edit = await operations.UpdateAppearanceAsync(owner, root.Id, revision, "  Private  ", null, default);
        Assert.IsTrue(edit.Success);
        Assert.AreEqual("Private", edit.AppearanceChange!.After.Title);
        Assert.AreEqual(edit.AppearanceChange.Before.WelcomeMessage, edit.AppearanceChange.After.WelcomeMessage);
        Assert.IsTrue((await operations.UpdateAppearanceAsync(owner, root.Id, revision, "Stale", null, default)).Conflict);
        var state = (await operations.GetAsync(owner.Id, root.Id, default))!;
        Assert.AreEqual("Ask us", state.Published!.Appearance.Title);
        Assert.AreEqual("Private", state.Effective.Appearance.Title);
        Assert.IsTrue((await drafts.PublishAsync(owner.Id, root.Id, Convert.FromBase64String(state.Effective.Revision), default)).Success);
        var published = (await operations.GetAsync(owner.Id, root.Id, default))!;
        Assert.AreEqual("Private", published.Published!.Appearance.Title);
        var clear = await operations.UpdateAppearanceAsync(owner, root.Id,
            Convert.FromBase64String(published.Effective.Revision), null, "", default);
        Assert.AreEqual("", clear.AppearanceChange!.After.WelcomeMessage);
        var draft = await drafts.FindAsync(owner.Id, root.Id, default);
        Assert.IsTrue((await drafts.DiscardAsync(owner.Id, root.Id, draft!.ConcurrencyStamp, default)).Success);
        Assert.AreEqual(published.Published.Appearance, (await operations.GetAsync(owner.Id, root.Id, default))!.Effective.Appearance);
        Assert.AreEqual(2, await h.Db.ManagementEvents.CountAsync(e => e.AccountId == owner.Id));
    }
}

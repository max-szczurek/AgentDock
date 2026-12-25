using Blabbo.Core.Data;
using Blabbo.Core.Knowledge;
using Microsoft.AspNetCore.DataProtection;

namespace Blabbo.Tests.Unit;

[TestClass]
public class AnswerReferenceTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static KnowledgeTurn Hosted() => new(
        new Agent { AccountId = Guid.NewGuid(), ConcurrencyStamp = [1] }, "Explain the second one",
        Hosted: new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "Host", DateTime.UtcNow),
        ThreadId: Guid.NewGuid());

    [TestMethod]
    public void ReferenceIsOpaqueScopedAndExpires()
    {
        var clock = new Clock();
        var memory = new AnswerReferences(new EphemeralDataProtectionProvider(), clock);
        var request = Hosted();
        var read = new KnowledgeRead(Guid.NewGuid(), null, Guid.NewGuid(), Guid.NewGuid(), 2);
        var token = memory.Issue(request, "1. **Shipping**: do not retain this detail\n2. Returns: other detail", [read]);
        Assert.IsNotNull(token);
        Assert.IsFalse(token.Contains("Shipping"));
        var opened = memory.Open(request, token);
        Assert.IsNotNull(opened);
        CollectionAssert.AreEqual(new[] { "Shipping", "Returns" }, opened.Labels);
        Assert.AreEqual(read, opened.Reads.Single());
        var scope = request.Hosted!;
        foreach (var wrong in new[]
        {
            request with { ThreadId = Guid.NewGuid() },
            request with { Agent = new Agent { AccountId = request.Agent.AccountId, ConcurrencyStamp = [1] } },
            request with { Hosted = scope with { User = Guid.NewGuid() } },
            request with { Hosted = scope with { Workspace = Guid.NewGuid() } },
            request with { Hosted = scope with { IntegrationId = Guid.NewGuid() } },
            request with { Hosted = scope with { UpdatedUtc = DateTime.UtcNow.AddHours(1) } },
            request with { Conversation = new Conversation { Id = request.ThreadId!.Value } }
        }) Assert.IsNull(memory.Open(wrong, token));
        Assert.IsNull(memory.Open(request, "invalid"));
        Assert.IsNull(memory.Open(request, token[..^15]));
        Assert.IsNull(memory.Issue(request with { ThreadId = null }, "1. Foo\n2. Bar", [read]));
        request.Agent.ConcurrencyStamp = [2];
        Assert.IsNull(memory.Open(request, token));
        request.Agent.ConcurrencyStamp = [1];
        clock.Now = clock.Now.AddMinutes(30);
        Assert.IsNull(memory.Open(request, token));
    }

    [TestMethod]
    public void ResolveOnlyUnambiguousPositions()
    {
        Assert.AreEqual(2, AnswerReferences.Position("You mentioned three options. Can you explain the second one?"));
        Assert.AreEqual(2, AnswerReferences.Position("What about option #2?"));
        Assert.AreEqual(-1, AnswerReferences.Position("Tell me about the last step"));
        Assert.AreEqual(0, AnswerReferences.Position("Compare the first option and the second option"));
        Assert.IsNull(AnswerReferences.Position("What is the first step to configure an integration?"));
        Assert.IsNull(AnswerReferences.Position("Can I invite another user?"));
        Assert.IsEmpty(AnswerReferences.Labels("١. Alpha\n٢. Beta"));
        Assert.IsEmpty(AnswerReferences.Labels("1. Alpha\n3. Gamma"));
        Assert.IsEmpty(AnswerReferences.Labels("1. Alpha\n2. Alpha"));
        Assert.IsEmpty(AnswerReferences.Labels("1. Alpha\n2. Beta\n1. Gamma"));
        Assert.IsEmpty(AnswerReferences.Labels("1. Alpha\n2. https://example.com"));
        CollectionAssert.AreEqual(new[] { "One", "Two" }, AnswerReferences.Labels("- One: details\n- Two: more"));
    }
}

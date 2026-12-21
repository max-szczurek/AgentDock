using System.Text.Json;
using Blabbo.Core.Knowledge;

namespace Blabbo.Tests.Unit;

[TestClass]
public class KnowledgeScopeTests
{
    private const string Account = "123456789012";
    private const string Region = "us-east-1";
    private const string Prefix = "arn:aws:bedrock:us-east-1:123456789012:knowledge-base/";
    private readonly KnowledgeAssignment primary = new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Prefix + "A123456789");

    private string Scope(params KnowledgeAssignment[] bindings) =>
        KnowledgeScope.CreateRetrievePolicy(primary.AccountId, primary.AgentId, primary.ReleaseId, Account, Region, bindings);

    [TestMethod]
    public void ScopeGrantsOnlyRetrievalOfAssignedLibraries()
    {
        var second = primary with { KnowledgeBaseArn = Prefix + "B123456789" };
        using var doc = JsonDocument.Parse(Scope(primary, second, primary));
        var rule = doc.RootElement.GetProperty("Statement").EnumerateArray().Single();
        Assert.AreEqual("Allow", rule.GetProperty("Effect").GetString());
        Assert.AreEqual("bedrock:Retrieve", rule.GetProperty("Action").GetString());
        CollectionAssert.AreEquivalent(new[] { primary.KnowledgeBaseArn, second.KnowledgeBaseArn },
            rule.GetProperty("Resource").EnumerateArray().Select(v => v.GetString()).ToArray());
    }

    [TestMethod]
    public void ScopeRejectsMissingAndMixedAssignments()
    {
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => Scope());
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => Scope(primary, primary with { AccountId = Guid.NewGuid() }));
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => Scope(primary, primary with { AgentId = Guid.NewGuid() }));
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => Scope(primary, primary with { ReleaseId = Guid.NewGuid() }));
    }

    [TestMethod]
    public void ScopeRejectsWildcardsAndForeignAwsResources()
    {
        foreach (var arn in new[] { Prefix + "*", primary.KnowledgeBaseArn.Replace(Region, "us-west-2"),
                     primary.KnowledgeBaseArn.Replace(Account, "210987654321") })
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => Scope(primary with { KnowledgeBaseArn = arn }));
    }
}

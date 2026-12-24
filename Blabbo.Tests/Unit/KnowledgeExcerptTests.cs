using Blabbo.Core.Knowledge;

namespace Blabbo.Tests.Unit;

[TestClass]
public class KnowledgeExcerptTests
{
    [TestMethod]
    public void RelevantInstructionsCanBeNearTheEndOfALongBedrockPassage()
    {
        var passage = string.Concat(Enumerable.Repeat("General configuration guidance. ", 220))
            + "Open Model options. Enable Use only the default model family to keep chat on Haiku. "
            + "Clear the model pin and turn off visitor model selection.";
        var excerpt = KnowledgeExcerpt.ForQuery(passage, "How can I lock the model family to Haiku?");

        StringAssert.Contains(excerpt, "Enable Use only the default model family to keep chat on Haiku.");
        Assert.IsTrue(excerpt.Length <= 1600);
    }

    [TestMethod]
    public void ShortEvidenceIsPreservedVerbatim()
    {
        const string passage = "Reviewed copy. Select Save knowledge to draft.";
        Assert.AreEqual(passage, KnowledgeExcerpt.ForQuery(passage, "How can I save a draft?"));
    }
}

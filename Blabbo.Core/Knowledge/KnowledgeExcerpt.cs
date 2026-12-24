using System.Text.RegularExpressions;

namespace Blabbo.Core.Knowledge;

internal static partial class KnowledgeExcerpt
{
    private const int MaxLength = 1600;
    private const int Step = MaxLength / 4;

    private static readonly HashSet<string> CommonTerms = new(StringComparer.OrdinalIgnoreCase)
    {
        "about", "after", "agent", "also", "and", "are", "blabbo", "can", "could", "does", "for", "from",
        "have", "how", "into", "know", "manual", "need", "only", "should", "tell", "that", "the", "their",
        "them", "then", "this", "through", "want", "what", "when", "where", "which", "who", "why", "will",
        "with", "without", "would", "you", "your"
    };

    // Keep Bedrock's result order and provenance. Select a bounded excerpt within each result.
    public static string ForQuery(string passage, string question)
    {
        if (passage.Length <= MaxLength) return passage;

        var terms = Tokens().Matches(question).Select(match => match.Value)
            .Where(word => !CommonTerms.Contains(word)).Select(Normalize)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (terms.Count == 0) return Slice(passage, 0);
        var matches = Tokens().Matches(passage).Select(match => (match.Index, Term: Normalize(match.Value)))
            .Where(match => terms.Contains(match.Term)).ToArray();
        if (matches.Length == 0) return Slice(passage, 0);

        var bestStart = 0;
        var bestScore = 0;
        var lastStart = passage.Length - MaxLength;
        for (var start = 0; ; start = Math.Min(start + Step, lastStart))
        {
            var termsInWindow = matches.Where(match => match.Index >= start && match.Index < start + MaxLength)
                .Select(match => match.Term).Distinct(StringComparer.OrdinalIgnoreCase).Count();
            var termsNearStart = matches.Where(match => match.Index >= start && match.Index < start + Step)
                .Select(match => match.Term).Distinct(StringComparer.OrdinalIgnoreCase).Count();
            var score = termsInWindow * (terms.Count + 1) + termsNearStart;
            if (score > bestScore) (bestStart, bestScore) = (start, score);
            if (start == lastStart) break;
        }

        return Slice(passage, bestStart);
    }

    private static string Normalize(string term) =>
        term.Length > 3 && term.EndsWith('s') ? term[..^1].ToLowerInvariant() : term.ToLowerInvariant();

    private static string Slice(string text, int start)
    {
        // Avoid starting or ending halfway through a word when there is a nearby boundary.
        while (start > 0 && start < text.Length && !char.IsWhiteSpace(text[start - 1]) && !char.IsWhiteSpace(text[start]))
            start++;
        var end = Math.Min(start + MaxLength, text.Length);
        while (end > start && end < text.Length && !char.IsWhiteSpace(text[end - 1]) && !char.IsWhiteSpace(text[end]))
            end--;
        return text[start..end].Trim();
    }

    [GeneratedRegex(@"[\p{L}\p{N}]{3,}", RegexOptions.CultureInvariant)]
    private static partial Regex Tokens();
}

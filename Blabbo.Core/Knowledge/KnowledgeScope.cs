using System.Text.Json;
using System.Text.RegularExpressions;

namespace Blabbo.Core.Knowledge;

// Both the authenticated agent and its assignments must come from server-side records.
public sealed record KnowledgeAssignment(Guid AccountId, Guid AgentId, Guid ReleaseId, string KnowledgeBaseArn);

public static class KnowledgeScope
{
    // A missing scope must never turn into AssumeRole without a session policy.
    public static string CreateRetrievePolicy(Guid accountId, Guid agentId, Guid releaseId,
        string awsAccount, string region, IEnumerable<KnowledgeAssignment> assignments)
    {
        if (accountId == Guid.Empty || agentId == Guid.Empty || releaseId == Guid.Empty ||
            !Regex.IsMatch(awsAccount, @"\A[0-9]{12}\z") || !Regex.IsMatch(region, @"\A[a-z0-9-]+\z"))
            throw new UnauthorizedAccessException();

        var prefix = $"arn:aws:bedrock:{region}:{awsAccount}:knowledge-base/";
        var resources = new HashSet<string>(StringComparer.Ordinal);
        foreach (var binding in assignments)
        {
            var arn = binding.KnowledgeBaseArn;
            if (binding.AccountId != accountId || binding.AgentId != agentId || binding.ReleaseId != releaseId ||
                string.IsNullOrEmpty(arn) || !arn.StartsWith(prefix, StringComparison.Ordinal) ||
                !Regex.IsMatch(arn[prefix.Length..], @"\A[A-Za-z0-9]{10}\z"))
                throw new UnauthorizedAccessException();
            resources.Add(arn);
        }
        if (resources.Count == 0) throw new UnauthorizedAccessException();

        var policy = JsonSerializer.Serialize(new
        {
            Version = "2012-10-17",
            Statement = new[] { new { Effect = "Allow", Action = "bedrock:Retrieve", Resource = resources } }
        });
        if (policy.Length > 2048) throw new InvalidOperationException("Scope exceeds the STS session policy limit.");
        return policy;
    }
}

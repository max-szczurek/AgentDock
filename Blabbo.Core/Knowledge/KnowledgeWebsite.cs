using Blabbo.Core.Data;
using Blabbo.Core.Outbound;

namespace Blabbo.Core.Knowledge;

public static class KnowledgeWebsite
{
    public static Uri? Parse(string? url, IReadOnlyCollection<string> allowedHosts)
    {
        if (url is not { Length: > 0 and <= 1024 } || !Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || OutboundUrlValidator.Validate(uri, new OutboundOptions()) is not null
            || uri.AbsoluteUri.Length > 1024 || uri.Scheme != "https" || !uri.IsDefaultPort || uri.Query.Length != 0 || uri.Fragment.Length != 0
            || !allowedHosts.Contains(uri.IdnHost, StringComparer.OrdinalIgnoreCase))
            return null;
        return uri;
    }

    public static bool IsInScope(KnowledgeSource source, string? resultUrl)
    {
        if (source.Kind != KnowledgeSource.Website) return false;
        var seed = new Uri(source.SeedUrl);
        var uri = Parse(resultUrl, [seed.IdnHost]);
        if (uri is null || !OutboundUrlValidator.SameOrigin(seed, uri)) return false;
        var path = seed.AbsolutePath.TrimEnd('/');
        return uri.AbsolutePath.TrimEnd('/') == path
            || source.CrawlDepth > 0 && uri.AbsolutePath.StartsWith(path + "/", StringComparison.Ordinal);
    }
}

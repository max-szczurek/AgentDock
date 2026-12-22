using Blabbo.Core.Data;
using Blabbo.Core.Outbound;

namespace Blabbo.Core.Knowledge;

public static class KnowledgeWebsite
{
    public static Uri? Parse(string? url, IReadOnlyCollection<string> allowedHosts, bool allowPublic = false)
    {
        var uri = ParsePublicUrl(url);
        return uri is not null && (allowPublic || allowedHosts.Contains(uri.IdnHost, StringComparer.OrdinalIgnoreCase)) ? uri : null;
    }

    internal static Uri? ParsePublicUrl(string? url)
    {
        if (url is not { Length: > 0 and <= 1024 } || !Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || OutboundUrlValidator.Validate(uri, new OutboundOptions()) is not null
            || uri.AbsoluteUri.Length > 1024 || uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort
            || uri.Query.Length != 0 || uri.Fragment.Length != 0
            || uri.AbsolutePath.Contains("%2f", StringComparison.OrdinalIgnoreCase)
            || uri.AbsolutePath.Contains("%5c", StringComparison.OrdinalIgnoreCase))
            return null;
        return uri;
    }

    public static bool IsInScope(KnowledgeSource source, string? resultUrl)
    {
        if (source.Kind != KnowledgeSource.Website) return false;
        var seed = new Uri(source.SeedUrl);
        var uri = Parse(resultUrl, [seed.IdnHost]);
        if (uri is null || !OutboundUrlValidator.SameOrigin(seed, uri)) return false;
        if (source.CrawlHost && source.CrawlDepth > 0) return true;
        var path = seed.AbsolutePath.TrimEnd('/');
        return uri.AbsolutePath.TrimEnd('/') == path
            || source.CrawlDepth > 0 && uri.AbsolutePath.StartsWith(path + "/", StringComparison.Ordinal);
    }
}

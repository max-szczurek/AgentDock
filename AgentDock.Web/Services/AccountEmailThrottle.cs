using Microsoft.Extensions.Caching.Memory;

namespace AgentDock.Web.Services;

// Bounded per-process throttling. Identity separately tracks failed credential checks in SQL.
public sealed class AccountEmailThrottle : IDisposable
{
    private readonly MemoryCache _counts = new(new MemoryCacheOptions { SizeLimit = 20_000 });
    private readonly object _gate = new();

    public bool Allow(HttpContext context, string normalizedEmail, string category = "mail")
    {
        lock (_gate)
            return Take($"{category}:ip:{context.Connection.RemoteIpAddress}", 30)
                && (category != "mail" || Take("mail:email:" + normalizedEmail, 5));
    }

    private bool Take(string key, int limit)
    {
        if (!_counts.TryGetValue<int[]>(key, out var count))
        {
            if (_counts.Count >= 20_000) return false;
            _counts.Set(key, new[] { 1 }, new MemoryCacheEntryOptions()
                .SetSize(1).SetAbsoluteExpiration(TimeSpan.FromMinutes(15)));
            return true;
        }
        if (count![0] >= limit) return false;
        count[0]++;
        return true;
    }

    public void Dispose() => _counts.Dispose();
}

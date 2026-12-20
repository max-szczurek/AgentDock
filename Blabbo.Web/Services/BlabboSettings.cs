namespace Blabbo.Web.Services;

/// <summary>Read settings under the new name and accept the former keys during the staging cutover.</summary>
public static class BlabboSettings
{
    public static string? BlabboValue(this IConfiguration config, string key) =>
        config[key] ?? config[FormerKey(key)];

    public static IConfigurationSection BlabboSection(this IConfiguration config, string key)
    {
        var current = config.GetSection(key);
        return current.Exists() ? current : config.GetSection(FormerKey(key));
    }

    private static string FormerKey(string key) => key switch
    {
        _ when key.StartsWith("BLABBO_", StringComparison.Ordinal) => "AGENTDOCK_" + key["BLABBO_".Length..],
        _ when key.StartsWith("Blabbo:", StringComparison.Ordinal) => "AgentDock:" + key["Blabbo:".Length..],
        "AZURE_CREDENTIALS_BLABBO" => "AZURE_CREDENTIALS_AGENTDOCK",
        _ => key
    };
}

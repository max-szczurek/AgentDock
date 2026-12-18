namespace AgentDock.Core.Runtime;

public sealed record AttachmentPolicy
{
    public const int MiB = 1024 * 1024;
    public const int RequestBytes = 22 * MiB;
    public static readonly string[] Supported = ["pdf", "md", "txt", "csv", "docx", "xlsx", "jpg", "jpeg", "png", "webp", "gif"];

    public bool Enabled { get; init; }
    public string[] AllowedTypes { get; init; } = [.. Supported];
    public int MaxFileMiB { get; init; } = 10;
    public int MaxTotalMiB { get; init; } = 20;
    public int MaxFiles { get; init; } = 5;
    public int RetentionDays { get; init; } = 30;
    public bool AllowPageOverrides { get; init; } = true;

    public bool IsValid() => AllowedTypes is { Length: > 0 and <= 11 } &&
        AllowedTypes.All(Supported.Contains) && MaxFileMiB is >= 1 and <= 10 &&
        MaxTotalMiB is >= 1 and <= 20 && MaxFiles is >= 1 and <= 5 && RetentionDays is >= 1 and <= 90;

    public AttachmentPolicy Narrow(AttachmentOverride? page)
    {
        if (!IsValid()) return new AttachmentPolicy();
        if (!AllowPageOverrides || page is null) return this;
        return this with
        {
            Enabled = Enabled && page.Enabled != false,
            AllowedTypes = AllowedTypes.Intersect(page.AllowedTypes ?? AllowedTypes, StringComparer.Ordinal).ToArray(),
            MaxFileMiB = Math.Clamp(page.MaxFileMiB ?? MaxFileMiB, 0, MaxFileMiB),
            MaxTotalMiB = Math.Clamp(page.MaxTotalMiB ?? MaxTotalMiB, 0, MaxTotalMiB),
            MaxFiles = Math.Clamp(page.MaxFiles ?? MaxFiles, 0, MaxFiles)
        };
    }

    public bool Accepts(string kind, long length) =>
        Enabled && length > 0 && length <= MaxFileMiB * (long)MiB && AllowedTypes.Contains(kind);
}

/// <summary>Optional constraints supplied by the authenticated host for its active page.</summary>
public sealed record AttachmentOverride(bool? Enabled = null, string[]? AllowedTypes = null,
    int? MaxFileMiB = null, int? MaxTotalMiB = null, int? MaxFiles = null);

namespace AgentDock.Core.Data;

public sealed class AccountLink
{
    public required string Purpose { get; init; }
    public required string NormalizedEmail { get; init; }
    public required string Email { get; init; }
    public required string TokenDigest { get; init; }
    public string? Binding { get; init; }
    public DateTimeOffset ExpiresAt { get; init; }
}

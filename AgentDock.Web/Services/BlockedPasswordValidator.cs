using Microsoft.AspNetCore.Identity;

namespace AgentDock.Web.Services;

public sealed class BlockedPasswordValidator : IPasswordValidator<IdentityUser>
{
    private static readonly HashSet<string> Blocked = new(
        File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Data", "common-passwords.txt")),
        StringComparer.OrdinalIgnoreCase);

    public Task<IdentityResult> ValidateAsync(UserManager<IdentityUser> manager, IdentityUser user, string? password)
    {
        var candidate = password?.Trim() ?? "";
        var blocked = Blocked.Contains(candidate) || candidate.Equals(user.Email, StringComparison.OrdinalIgnoreCase)
            || (candidate.Length >= 3 && candidate.All(c => c == candidate[0]));
        return Task.FromResult(blocked
            ? IdentityResult.Failed(new IdentityError { Code = "CommonPassword", Description = "Choose a less common password." })
            : IdentityResult.Success);
    }
}

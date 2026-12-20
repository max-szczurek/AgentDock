using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using System.Text;
using AgentDock.Core.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;

namespace AgentDock.Web.Services;

public sealed class AccountLinks(AgentDockDbContext db, ILookupNormalizer normalizer, TimeProvider time, IAccountEmail email)
{
    public const string Register = "register";
    public const string Reset = "reset";
    public const string VerifyGoogle = "verify-google";
    public const string AddPassword = "add-password";

    public static string? ValidEmail(string? input)
    {
        var value = input?.Trim();
        return value is { Length: > 0 and <= 200 } && new EmailAddressAttribute().IsValid(value) ? value : null;
    }

    public async Task<bool> SendAsync(string purpose, string address, string? binding, CancellationToken ct)
    {
        if (!email.Available) return false;
        var token = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        var digest = Digest(token);
        var normalized = normalizer.NormalizeEmail(address);
        var now = time.GetUtcNow();
        var expires = now.AddMinutes(20);

        await db.AccountLinks.Where(x => x.ExpiresAt <= now).ExecuteDeleteAsync(ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            MERGE dbo.AccountLink WITH (HOLDLOCK) AS target
            USING (SELECT {purpose} AS Purpose, {normalized} AS NormalizedEmail) AS source
            ON target.Purpose = source.Purpose AND target.NormalizedEmail = source.NormalizedEmail
            WHEN MATCHED THEN UPDATE SET Email = {address}, TokenDigest = {digest}, Binding = {binding}, ExpiresAt = {expires}
            WHEN NOT MATCHED THEN INSERT (Purpose, NormalizedEmail, Email, TokenDigest, Binding, ExpiresAt)
                VALUES ({purpose}, {normalized}, {address}, {digest}, {binding}, {expires});
            """, ct);

        var (subject, message, action) = purpose switch
        {
            Register => ("Verify your AgentDock email", "Verify your email to finish setting up your account.", "Verify email"),
            Reset => ("Reset your AgentDock password", "Use this link to choose a new password. If you did not request a reset, you can ignore this email.", "Reset password"),
            AddPassword => ("Add a password to AgentDock", "Open this link in the browser where you started with Google to verify your email and add a password.", "Add password"),
            VerifyGoogle => ("Verify your AgentDock email", "Open this link in the browser where you started with Google to verify this email address.", "Verify email"),
            _ => throw new ArgumentOutOfRangeException(nameof(purpose))
        };
        return await email.SendAsync(address, subject, message, $"/Account/Complete?purpose={purpose}&token={token}", action, ct);
    }

    public Task<AccountLink?> FindAsync(string? purpose, string? token, CancellationToken ct)
    {
        if (token?.Length != 43 || purpose is not (Register or Reset or VerifyGoogle or AddPassword))
            return Task.FromResult<AccountLink?>(null);
        var digest = Digest(token);
        var now = time.GetUtcNow();
        return db.AccountLinks.AsNoTracking().SingleOrDefaultAsync(
            x => x.TokenDigest == digest && x.Purpose == purpose && x.ExpiresAt > now, ct);
    }

    // The caller commits this deletion with the credential change.
    public async Task<bool> ConsumeAsync(AccountLink link, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        return await db.AccountLinks.Where(x => x.TokenDigest == link.TokenDigest && x.ExpiresAt > now)
            .ExecuteDeleteAsync(ct) == 1;
    }

    private static string Digest(string token) => Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(token)));
}

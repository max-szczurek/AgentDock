using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using AgentDock.Core.Data;
using Microsoft.AspNetCore.Identity;

namespace AgentDock.Web.Services;

public sealed record GoogleAccount(ExternalLoginInfo Login, string Email, string Nonce, bool AddPassword, string? OwnerId)
{
    public const string Provider = "Google";
    public const string NonceKey = "agentdock.google.nonce";
    public const string IntentKey = "agentdock.google.intent";
    public const string OwnerKey = "agentdock.google.owner";
    public const string VerifiedClaim = "agentdock:google:email_verified";
    public const string HostedDomainClaim = "agentdock:google:hd";

    public bool GoogleVerifiesMailbox =>
        string.Equals(Login.Principal.FindFirstValue(VerifiedClaim), "true", StringComparison.OrdinalIgnoreCase)
        && (Email.EndsWith("@gmail.com", StringComparison.OrdinalIgnoreCase)
            || !string.IsNullOrWhiteSpace(Login.Principal.FindFirstValue(HostedDomainClaim)));

    public static GoogleAccount? From(ExternalLoginInfo? info)
    {
        if (info?.LoginProvider != Provider || string.IsNullOrEmpty(info.ProviderKey)
            || info.AuthenticationProperties?.Items.TryGetValue(NonceKey, out var nonce) != true
            || string.IsNullOrEmpty(nonce)
            || AccountLinks.ValidEmail(info.Principal.FindFirstValue(ClaimTypes.Email)) is not { } email)
            return null;

        var items = info.AuthenticationProperties.Items;
        items.TryGetValue(IntentKey, out var intent);
        items.TryGetValue(OwnerKey, out var owner);
        return new(info, email, nonce, intent == "password", owner);
    }
}

public sealed class AccountCredentials(
    AgentDockDbContext db,
    UserManager<IdentityUser> users,
    SignInManager<IdentityUser> signIn,
    AccountProvisioner provisioner,
    AccessGate gate)
{
    // This token-table entry records mailbox ownership established through SendGrid.
    private const string GoogleMailbox = "VerifiedMailbox";
    public static bool EnrollmentEnabled(IConfiguration config) =>
        !string.Equals(config["AGENTDOCK_EMAIL_ENROLLMENT_ENABLED"], "false", StringComparison.OrdinalIgnoreCase);

    public const string GoogleMailboxThisChallenge = "agentdock.google.mailbox";

    public async Task<bool> CanUseAsync(IdentityUser user) =>
        gate.IsEmailAllowed(user.Email) && await signIn.CanSignInAsync(user)
        && !await users.IsLockedOutAsync(user);

    public async Task<bool> MailboxVerifiedAsync(GoogleAccount google, IdentityUser? linked)
    {
        if (google.GoogleVerifiesMailbox || google.Login.AuthenticationProperties!.Items.ContainsKey(GoogleMailboxThisChallenge))
            return true;
        return linked != null && users.NormalizeEmail(google.Email) ==
            await users.GetAuthenticationTokenAsync(linked, GoogleAccount.Provider, MailboxKey(google));
    }

    public async Task<IdentityResult> SaveGoogleMailboxAsync(IdentityUser user, GoogleAccount google)
    {
        if (!google.GoogleVerifiesMailbox)
            return await users.SetAuthenticationTokenAsync(user, GoogleAccount.Provider, MailboxKey(google), users.NormalizeEmail(google.Email));
        if (await users.GetAuthenticationTokenAsync(user, GoogleAccount.Provider, MailboxKey(google)) != null)
            return await users.RemoveAuthenticationTokenAsync(user, GoogleAccount.Provider, MailboxKey(google));
        return IdentityResult.Success;
    }

    public async Task<IdentityResult> CreateAsync(string email, string? password, GoogleAccount? google, CancellationToken ct)
    {
        var user = new IdentityUser { UserName = email, Email = email, EmailConfirmed = true };
        var result = password == null ? await users.CreateAsync(user) : await users.CreateAsync(user, password);
        if (!result.Succeeded) return result;
        if (google != null)
        {
            result = await users.AddLoginAsync(user, google.Login);
            if (!result.Succeeded) return result;
            result = await SaveGoogleMailboxAsync(user, google);
            if (!result.Succeeded) return result;
        }

        // The user is new and the caller owns the transaction.
        db.Accounts.Add(new Account { OwnerUserId = user.Id, DisplayName = email });
        await db.SaveChangesAsync(ct);
        return IdentityResult.Success;
    }

    public async Task<IdentityResult> UpdateGoogleEmailAsync(IdentityUser user, GoogleAccount google)
    {
        // A linked provider must not silently move an independently verified password recovery address.
        if (users.NormalizeEmail(user.Email) != users.NormalizeEmail(google.Email) && !await users.HasPasswordAsync(user))
        {
            user.Email = google.Email;
            user.UserName = google.Email;
            user.EmailConfirmed = true;
            var result = await users.UpdateSecurityStampAsync(user);
            if (!result.Succeeded) return result;
        }
        return await SaveGoogleMailboxAsync(user, google);
    }

    private static string MailboxKey(GoogleAccount google) =>
        GoogleMailbox + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(google.Login.ProviderKey)));

    public async Task<bool> SignInWithGoogleAsync(GoogleAccount google, IdentityUser user, CancellationToken ct)
    {
        var result = await signIn.ExternalLoginSignInAsync(GoogleAccount.Provider, google.Login.ProviderKey,
            isPersistent: false, bypassTwoFactor: false);
        if (result.Succeeded) await provisioner.EnsureAccountAsync(user, ct);
        return result.Succeeded;
    }
}

using System.Security.Claims;
using System.Security.Cryptography;
using AgentDock.Core.Data;
using AgentDock.Web.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace AgentDock.Web.Pages.Account;

[ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
public class LoginModel(
    AgentDockDbContext db,
    SignInManager<IdentityUser> signIn,
    UserManager<IdentityUser> users,
    AccountCredentials credentials,
    AccountLinks links,
    AccountEmailThrottle throttle,
    AccessGate gate,
    IAccountEmail sender,
    IConfiguration configuration,
    IAuthenticationSchemeProvider schemes) : PageModel
{
    private const string ReturnKey = "agentdock.google.return";
    private const string GoogleFailure = "We couldn't complete Google sign-in. Start again or use your existing sign-in method.";

    public string? ErrorMessage { get; private set; }
    public string? StatusMessage { get; private set; }
    public bool GoogleEnabled { get; private set; }
    public bool EmailAvailable => sender.Available;
    public bool Enrollment => sender.Available && AccountCredentials.EnrollmentEnabled(configuration);
    public string? GoogleStep { get; private set; }
    public string ReturnUrl { get; private set; } = "/";
    private bool IsDev => User.HasClaim(ClaimTypes.AuthenticationMethod, AccessGate.DevLoginAuthMethod);

    public Task OnGetAsync(string? returnUrl) => LoadAsync(returnUrl);

    public async Task<IActionResult> OnPostAsync(string? returnUrl = null) => await OnPostGoogleAsync(returnUrl, null);

    public async Task<IActionResult> OnPostGoogleAsync(string? returnUrl, string? intent)
    {
        await LoadAsync(returnUrl);
        if (!GoogleEnabled || IsDev || (intent == "password" && !Enrollment))
            return Fail(GoogleFailure);

        await HttpContext.SignOutAsync(IdentityConstants.ExternalScheme);
        var redirect = Url.Page("/Account/Login", pageHandler: "Callback");
        var props = signIn.ConfigureExternalAuthenticationProperties(GoogleAccount.Provider, redirect);
        props.Items[GoogleAccount.NonceKey] = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        props.Items[ReturnKey] = ReturnUrl;
        if (intent == "password")
        {
            props.Items[GoogleAccount.IntentKey] = "password";
            if (users.GetUserId(User) is { } owner) props.Items[GoogleAccount.OwnerKey] = owner;
        }
        return Challenge(props, GoogleAccount.Provider);
    }

    public async Task<IActionResult> OnPostPasswordAsync(string? email, string? password, string? returnUrl)
    {
        await LoadAsync(returnUrl);
        if (throttle.Allow(HttpContext, "", "sign-in")
            && AccountLinks.ValidEmail(email) is { } address && gate.IsEmailAllowed(address)
            && password is { Length: > 0 and <= 1024 }
            && await users.FindByEmailAsync(address) is { EmailConfirmed: true } user
            && await users.HasPasswordAsync(user))
        {
            var result = await signIn.PasswordSignInAsync(user, password, isPersistent: false, lockoutOnFailure: true);
            if (result.Succeeded) return LocalRedirect(ReturnUrl);
        }
        return Fail("The email or password didn't work.");
    }

    public async Task<IActionResult> OnGetCallbackAsync(string? remoteError, CancellationToken ct)
    {
        await LoadAsync(null);
        if (remoteError != null || await GetGoogleAsync() is not { } google)
            return Fail(GoogleFailure);

        var linked = await users.FindByLoginAsync(GoogleAccount.Provider, google.Login.ProviderKey);
        if (linked != null && !await credentials.CanUseAsync(linked))
            return Fail(GoogleFailure);
        var emailOwner = await users.FindByEmailAsync(google.Email);
        if (linked != null && emailOwner != null && emailOwner.Id != linked.Id)
            return Fail(GoogleFailure);

        if (google.AddPassword)
        {
            if (!Enrollment || linked == null || linked.Id != emailOwner?.Id || await users.HasPasswordAsync(linked))
                return Fail(GoogleFailure);
            GoogleStep = AccountLinks.AddPassword;
            return Page();
        }

        if (!await credentials.MailboxVerifiedAsync(google, linked))
        {
            if (!EmailAvailable) return Fail("Email verification is temporarily unavailable. Please try again later.");
            GoogleStep = AccountLinks.VerifyGoogle;
            return Page();
        }

        try
        {
            if (linked != null)
            {
                if (!string.Equals(linked.Email, google.Email, StringComparison.OrdinalIgnoreCase)
                    || google.Login.AuthenticationProperties!.Items.ContainsKey(AccountCredentials.GoogleMailboxThisChallenge))
                {
                    await using var updateTransaction = await db.Database.BeginTransactionAsync(ct);
                    var update = await credentials.UpdateGoogleEmailAsync(linked, google);
                    if (!update.Succeeded) return Fail(GoogleFailure);
                    await updateTransaction.CommitAsync(ct);
                }
                return await FinishGoogleAsync(google, linked, ct);
            }

            if (emailOwner != null)
            {
                if (!Enrollment || !emailOwner.EmailConfirmed || !await credentials.CanUseAsync(emailOwner)
                    || !await users.HasPasswordAsync(emailOwner)
                    || (await users.GetLoginsAsync(emailOwner)).Any(l => l.LoginProvider == GoogleAccount.Provider))
                    return Fail(GoogleFailure);
                GoogleStep = "link";
                return Page();
            }

            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var result = await credentials.CreateAsync(google.Email, null, google, ct);
            if (!result.Succeeded) return Fail(GoogleFailure);
            await transaction.CommitAsync(ct);
            var created = await users.FindByLoginAsync(GoogleAccount.Provider, google.Login.ProviderKey);
            return created == null ? Fail(GoogleFailure) : await FinishGoogleAsync(google, created, ct);
        }
        catch (DbUpdateException)
        {
            return Fail(GoogleFailure);
        }
    }

    public async Task<IActionResult> OnPostSendAsync(CancellationToken ct)
    {
        await LoadAsync(null);
        if (await GetGoogleAsync() is not { } google || !EmailAvailable)
            return Fail(GoogleFailure);

        var linked = await users.FindByLoginAsync(GoogleAccount.Provider, google.Login.ProviderKey);
        if (linked != null && !await credentials.CanUseAsync(linked)) return Fail(GoogleFailure);
        if (google.AddPassword && (!Enrollment || linked == null
            || users.NormalizeEmail(linked.Email) != users.NormalizeEmail(google.Email)
            || await users.HasPasswordAsync(linked)))
            return Fail(GoogleFailure);
        if (!google.AddPassword && await credentials.MailboxVerifiedAsync(google, linked))
            return RedirectToPage("/Account/Login", "Callback");

        GoogleStep = google.AddPassword ? AccountLinks.AddPassword : AccountLinks.VerifyGoogle;
        if (!throttle.Allow(HttpContext, users.NormalizeEmail(google.Email)!))
            return Fail("Too many email requests. Wait a few minutes and try again.");

        var sent = await links.SendAsync(GoogleStep, google.Email, google.Nonce, ct);
        if (!sent) return Fail("We couldn't send the email. Please try again.");
        StatusMessage = "Check your inbox. Open the verification link in this browser.";
        return Page();
    }

    public async Task<IActionResult> OnPostLinkAsync(string? password, CancellationToken ct)
    {
        await LoadAsync(null);
        if (!Enrollment || !throttle.Allow(HttpContext, "", "sign-in")
            || password is not { Length: > 0 and <= 1024 }
            || await GetGoogleAsync() is not { AddPassword: false } google
            || !await credentials.MailboxVerifiedAsync(google, null))
            return Fail(GoogleFailure);

        var user = await users.FindByEmailAsync(google.Email);
        if (user is not { EmailConfirmed: true } || !await credentials.CanUseAsync(user)
            || await users.GetTwoFactorEnabledAsync(user)
            || (await users.GetLoginsAsync(user)).Any(l => l.LoginProvider == GoogleAccount.Provider)
            || await users.FindByLoginAsync(GoogleAccount.Provider, google.Login.ProviderKey) != null)
            return Fail(GoogleFailure);

        GoogleStep = "link";
        var check = await signIn.CheckPasswordSignInAsync(user, password, lockoutOnFailure: true);
        if (!check.Succeeded) return Fail("We couldn't confirm your password. Try again or use password recovery.");

        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var added = await users.AddLoginAsync(user, google.Login);
            if (!added.Succeeded || !(await credentials.SaveGoogleMailboxAsync(user, google)).Succeeded)
                return Fail(GoogleFailure);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateException)
        {
            return Fail(GoogleFailure);
        }

        await sender.SendAsync(user.Email!, "Google connected to AgentDock",
            "Google was added as a sign-in method for your AgentDock account. Contact support if this was unexpected.",
            null, null, ct);
        return await FinishGoogleAsync(google, user, ct);
    }

    private async Task<GoogleAccount?> GetGoogleAsync()
    {
        var google = GoogleAccount.From(await signIn.GetExternalLoginInfoAsync());
        if (IsDev || google == null || !gate.IsEmailAllowed(google.Email)
            || (google.OwnerId != null && google.OwnerId != users.GetUserId(User)))
            return null;
        google.Login.AuthenticationProperties!.Items.TryGetValue(ReturnKey, out var returnUrl);
        ReturnUrl = SafeReturn(returnUrl);
        return google;
    }

    private async Task<IActionResult> FinishGoogleAsync(GoogleAccount google, IdentityUser user, CancellationToken ct) =>
        await credentials.SignInWithGoogleAsync(google, user, ct) ? LocalRedirect(ReturnUrl) : Fail(GoogleFailure);

    private async Task LoadAsync(string? returnUrl)
    {
        ReturnUrl = SafeReturn(returnUrl);
        GoogleEnabled = await schemes.GetSchemeAsync(GoogleAccount.Provider) != null;
        Response.Headers["Referrer-Policy"] = "no-referrer";
    }

    private string SafeReturn(string? url) => Url.IsLocalUrl(url) ? url! : "/";

    private PageResult Fail(string message)
    {
        ErrorMessage = message;
        return Page();
    }
}

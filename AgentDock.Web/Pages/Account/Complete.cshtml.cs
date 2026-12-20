using System.Security.Claims;
using AgentDock.Core.Data;
using AgentDock.Web.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace AgentDock.Web.Pages.Account;

[ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
public class CompleteModel(
    AgentDockDbContext db,
    AccountLinks links,
    AccountCredentials credentials,
    UserManager<IdentityUser> users,
    SignInManager<IdentityUser> signIn,
    AccessGate gate,
    IAccountEmail sender,
    IConfiguration configuration) : PageModel
{
    public string? Purpose { get; private set; }
    public string? Token { get; private set; }
    public bool Valid { get; private set; }
    public bool Done { get; private set; }
    public bool NeedsPassword => Purpose != AccountLinks.VerifyGoogle;

    public async Task OnGetAsync(string? purpose, string? token, CancellationToken ct) =>
        Valid = await GetLinkAsync(purpose, token, ct) != null;

    public async Task<IActionResult> OnPostAsync(string? purpose, string? token, string? password, CancellationToken ct)
    {
        var link = await GetLinkAsync(purpose, token, ct);
        if (link == null) return Page();
        Valid = true;
        if (NeedsPassword && password is not { Length: >= 15 and <= 1024 })
        {
            ModelState.AddModelError("", "Use a password between 15 and 1,024 characters.");
            return Page();
        }

        var google = purpose is AccountLinks.AddPassword or AccountLinks.VerifyGoogle ? await GetGoogleAsync(link) : null;
        var user = await users.FindByEmailAsync(link.Email);
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            if (!await links.ConsumeAsync(link, ct)) return InvalidLink();

            IdentityResult result;
            switch (purpose)
            {
                case AccountLinks.Register when user == null:
                    result = await credentials.CreateAsync(link.Email, password!, null, ct);
                    break;
                case AccountLinks.Reset when user is { EmailConfirmed: true } && await users.HasPasswordAsync(user)
                    && link.Binding == await users.GetSecurityStampAsync(user):
                    // Exchange the one-time database link for Identity's reset operation within the transaction.
                    result = await users.ResetPasswordAsync(user, await users.GeneratePasswordResetTokenAsync(user), password!);
                    break;
                case AccountLinks.AddPassword when google is { AddPassword: true } && user != null
                    && await credentials.CanUseAsync(user) && !await users.HasPasswordAsync(user)
                    && (await users.FindByLoginAsync(GoogleAccount.Provider, google.Login.ProviderKey))?.Id == user.Id:
                    user.EmailConfirmed = true;
                    result = await users.AddPasswordAsync(user, password!);
                    if (result.Succeeded) result = await credentials.SaveGoogleMailboxAsync(user, google);
                    break;
                case AccountLinks.VerifyGoogle when google is { AddPassword: false }:
                    await transaction.CommitAsync(ct);
                    var ticket = await HttpContext.AuthenticateAsync(IdentityConstants.ExternalScheme);
                    if (!ticket.Succeeded) return InvalidLink();
                    ticket.Properties!.Items[AccountCredentials.GoogleMailboxThisChallenge] = "true";
                    await HttpContext.SignInAsync(IdentityConstants.ExternalScheme, ticket.Principal!, ticket.Properties);
                    return RedirectToPage("/Account/Login", "Callback");
                default:
                    return InvalidLink();
            }

            if (!result.Succeeded)
            {
                foreach (var error in result.Errors)
                    ModelState.AddModelError("", error.Code is "CommonPassword" or "PasswordTooShort"
                        ? error.Description : "We couldn't save the password. Restart the request and try again.");
                return Page();
            }
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateException)
        {
            return InvalidLink();
        }

        if (purpose == AccountLinks.Reset || purpose == AccountLinks.AddPassword)
        {
            await HttpContext.SignOutAsync(IdentityConstants.ExternalScheme);
            if (user?.Id == users.GetUserId(User)) await signIn.SignOutAsync();
            await sender.SendAsync(link.Email, "AgentDock password updated",
                "A password was set or changed for your AgentDock account. Contact support if this was unexpected.",
                null, null, ct);
        }
        Done = true;
        return Page();
    }

    private async Task<AccountLink?> GetLinkAsync(string? purpose, string? token, CancellationToken ct)
    {
        Response.Headers["Referrer-Policy"] = "no-referrer";
        Purpose = purpose;
        Token = token;
        if (User.HasClaim(ClaimTypes.AuthenticationMethod, AccessGate.DevLoginAuthMethod)) return null;
        if (purpose is AccountLinks.AddPassword or AccountLinks.Register && !AccountCredentials.EnrollmentEnabled(configuration))
            return null;
        var link = await links.FindAsync(purpose, token, ct);
        if (link == null || !gate.IsEmailAllowed(link.Email)) return null;
        if (purpose is AccountLinks.VerifyGoogle or AccountLinks.AddPassword && await GetGoogleAsync(link) == null)
            return null;
        return link;
    }

    private async Task<GoogleAccount?> GetGoogleAsync(AccountLink link)
    {
        var google = GoogleAccount.From(await signIn.GetExternalLoginInfoAsync());
        return google != null && google.Nonce == link.Binding && users.NormalizeEmail(google.Email) == link.NormalizedEmail
            && (google.OwnerId == null || google.OwnerId == users.GetUserId(User))
            ? google : null;
    }

    private PageResult InvalidLink()
    {
        Valid = false;
        return Page();
    }
}

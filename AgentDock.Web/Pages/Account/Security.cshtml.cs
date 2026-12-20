using System.Security.Claims;
using AgentDock.Web.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace AgentDock.Web.Pages.Account;

[ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
public class SecurityModel(UserManager<IdentityUser> users, IAccountEmail sender, IConfiguration configuration) : PageModel
{
    public bool HasPassword { get; private set; }
    public bool HasGoogle { get; private set; }
    public bool EmailAvailable => sender.Available;
    public bool CanAddPassword => EmailAvailable && AccountCredentials.EnrollmentEnabled(configuration);

    public async Task<IActionResult> OnGetAsync()
    {
        if (User.HasClaim(ClaimTypes.AuthenticationMethod, AccessGate.DevLoginAuthMethod)) return Forbid();
        var user = await users.GetUserAsync(User);
        if (user == null) return Challenge();
        HasPassword = await users.HasPasswordAsync(user);
        HasGoogle = (await users.GetLoginsAsync(user)).Any(x => x.LoginProvider == GoogleAccount.Provider);
        return Page();
    }
}

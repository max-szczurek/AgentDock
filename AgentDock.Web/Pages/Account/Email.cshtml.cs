using AgentDock.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace AgentDock.Web.Pages.Account;

[ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
public class EmailModel(
    IAccountEmail sender,
    AccessGate gate,
    AccountEmailThrottle throttle,
    AccountEmailQueue queue,
    IConfiguration configuration) : PageModel
{
    public bool Reset { get; private set; }
    public bool Sent { get; private set; }
    public bool Available => sender.Available && (Reset || AccountCredentials.EnrollmentEnabled(configuration));

    public void OnGet(string? mode) => Reset = mode == AccountLinks.Reset;

    public IActionResult OnPost(string? mode, string? email)
    {
        Reset = mode == AccountLinks.Reset;
        if (AccountLinks.ValidEmail(email) is not { } address)
        {
            ModelState.AddModelError("", "Enter a valid email address.");
            return Page();
        }

        if (Available && throttle.Allow(HttpContext, address.ToUpperInvariant()) && gate.IsEmailAllowed(address))
            queue.Request(Reset ? AccountLinks.Reset : AccountLinks.Register, address);

        Sent = true;
        return Page();
    }
}

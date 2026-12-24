using System.Security.Claims;
using Blabbo.Core.Runtime;
using Blabbo.Core.Services;
using Blabbo.Web.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Blabbo.Web.Pages.Settings;

[Authorize]
[ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
public sealed class ApiKeysModel(ICurrentAccountAccessor accounts, ManagementKeys keys, SlidingWindowLimiter limiter,
    TimeProvider clock, Blabbo.Core.Knowledge.KnowledgeOptions knowledge) : PageModel
{
    public List<KeySummary> Keys { get; private set; } = [];
    public bool KnowledgePilot { get; private set; }
    public bool Fresh { get; private set; }
    public DateTime Now => clock.GetUtcNow().UtcDateTime;

    private async Task<bool> RecentLoginAsync()
    {
        var cookie = await HttpContext.AuthenticateAsync(IdentityConstants.ApplicationScheme);
        return Request.IsHttps && !User.HasClaim(ClaimTypes.AuthenticationMethod, AccessGate.DevLoginAuthMethod)
            && cookie.Succeeded && cookie.Properties?.Items.TryGetValue("blabbo.login", out var stamp) == true
            && long.TryParse(stamp, out var seconds) && clock.GetUtcNow().ToUnixTimeSeconds() - seconds is >= 0 and < 600;
    }

    public async Task<IActionResult> OnGetAsync(CancellationToken ct)
    {
        if (await accounts.GetAsync(ct) is not { } owner) return Forbid();
        Keys = await keys.ListAsync(owner, ct);
        Fresh = await RecentLoginAsync();
        KnowledgePilot = knowledge.DocumentsConfigured && knowledge.Allows(owner.Id);
        return Page();
    }

    public async Task<IActionResult> OnPostCreateAsync(string? label, int? days, CancellationToken ct)
    {
        if (Request.Headers["X-Blabbo-Key"] != "create" || !await RecentLoginAsync()
            || await accounts.GetAsync(ct) is not { } owner) return StatusCode(403);
        if (!limiter.TryAcquire($"issue:{owner.Id}", 10, TimeSpan.FromMinutes(10))) return StatusCode(429);
        if (!ModelState.IsValid || days == null || label == null) return BadRequest();
        try
        {
            var issued = await keys.CreateAsync(owner, label, days.Value, ct);
            return new JsonResult(new { id = issued.Id, secret = issued.Secret });
        }
        catch (ArgumentException) { return BadRequest(); }
    }

    public async Task<IActionResult> OnPostRevokeAsync(Guid id, CancellationToken ct)
    {
        if (!Request.IsHttps || await accounts.GetAsync(ct) is not { } owner) return Forbid();
        if (!await keys.RevokeAsync(owner, id, ct)) return NotFound();
        if (Request.Headers["X-Blabbo-Key"] == "revoke") return new NoContentResult();
        return RedirectToPage();
    }
}

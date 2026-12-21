using System.Security.Claims;
using System.Text.Encodings.Web;
using Blabbo.Core.Data;
using Blabbo.Core.Runtime;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Blabbo.Web.Widget;

public static class VisitorAuth
{
    public const string Scheme = "Visitor";
    public const string Policy = "Visitor";
    public const string ItemKey = "blabbo.visitor";

    private const string PreviewOwnerKey = "blabbo.preview.owner";

    public static string? PreviewOwner(this HttpContext ctx) => ctx.Items[PreviewOwnerKey] as string;

    public static async Task<bool> VerifyPreviewOwnerAsync(HttpContext ctx, VisitorSession session, BlabboDbContext db)
    {
        var cookie = await ctx.AuthenticateAsync(IdentityConstants.ApplicationScheme);
        var user = cookie.Principal?.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!cookie.Succeeded || string.IsNullOrEmpty(user)
            || !await db.Accounts.AnyAsync(a => a.Id == session.AccountId && a.OwnerUserId == user && a.Status == "Active",
                ctx.RequestAborted))
            return false;
        ctx.Items[PreviewOwnerKey] = user;
        return true;
    }

    public static VisitorSession Session(this HttpContext ctx) => (VisitorSession)ctx.Items[ItemKey]!;
}

/// <summary>Bearer-token authentication for widget API calls. Cookies are never used for visitors.</summary>
public sealed class VisitorTokenHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder,
    IVisitorSessionService sessions, BlabboDbContext db) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var header = Request.Headers.Authorization.ToString();
        if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return AuthenticateResult.NoResult();
        var session = await sessions.AuthenticateAsync(header["Bearer ".Length..].Trim(), Context.RequestAborted);
        if (session == null) return AuthenticateResult.Fail("Invalid or expired visitor token.");
        if (session.Mode == "Preview" && !await VisitorAuth.VerifyPreviewOwnerAsync(Context, session, db))
            return AuthenticateResult.Fail("An authenticated owner is required for this preview.");

        Context.Items[VisitorAuth.ItemKey] = session;
        var identity = new ClaimsIdentity(
            [new Claim("sid", session.Id.ToString()), new Claim("agent", session.AgentId.ToString()), new Claim("mode", session.Mode)],
            VisitorAuth.Scheme);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), VisitorAuth.Scheme));
    }
}

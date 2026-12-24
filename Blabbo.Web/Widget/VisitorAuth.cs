using Blabbo.Web.Help;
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

/// <summary>Bearer-token authentication for widget API calls. Site Help requires an additional browser and identity binding.</summary>
public sealed class VisitorTokenHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder,
    IVisitorSessionService sessions, BlabboDbContext db) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var header = Request.Headers.Authorization.ToString();
        HelpSessions.Entry? help = null;
        string token;
        if (header.StartsWith("Help ", StringComparison.Ordinal))
        {
            Context.Response.Headers.CacheControl = "no-store";
            help = Context.RequestServices.GetRequiredService<HelpSessions>().Resolve(Context, header[5..]);
            if (help == null) return AuthenticateResult.Fail("Help session expired.");
            Context.Items[typeof(HelpSessions.Entry)] = help;
            token = help.Token;
        }
        else if (header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) token = header[7..].Trim();
        else return AuthenticateResult.NoResult();
        var session = await sessions.AuthenticateAsync(token, Context.RequestAborted);
        if (help != null && (session?.AgentId != help.Agent || session.Mode != "Public"))
            return AuthenticateResult.Fail("Invalid Help session.");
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

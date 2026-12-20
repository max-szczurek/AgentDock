using System.Security.Claims;
using Microsoft.AspNetCore.Identity;

namespace Blabbo.Web.Services;

/// <summary>
/// Rejects sessions established through dev sign-in after it has been disabled.
/// </summary>
public class DevLoginSessionMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext ctx, AccessGate gate, SignInManager<IdentityUser> signIn)
    {
        if (!gate.DevLoginEnabled
            && ctx.User.Identity?.IsAuthenticated == true
            && ctx.User.HasClaim(ClaimTypes.AuthenticationMethod, AccessGate.DevLoginAuthMethod)
            && !ctx.Request.Path.StartsWithSegments("/Account/Denied"))
        {
            await signIn.SignOutAsync();
            ctx.Response.Redirect("/Account/Denied");
            return;
        }
        await next(ctx);
    }
}

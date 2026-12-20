using System.Threading.Channels;
using Microsoft.AspNetCore.Identity;

namespace AgentDock.Web.Services;

public sealed class AccountEmailQueue(IServiceScopeFactory scopes, ILogger<AccountEmailQueue> logger) : BackgroundService
{
    private readonly Channel<(string Purpose, string Email)> _requests = Channel.CreateBounded<(string, string)>(100);

    public void Request(string purpose, string address)
    {
        if (!_requests.Writer.TryWrite((purpose, address)))
            logger.LogWarning("Account email queue is full.");
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var (purpose, address) in _requests.Reader.ReadAllAsync(stoppingToken))
        {
            try
            {
                await SendAsync(purpose, address, stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning("Account email request failed with {ErrorType}.", ex.GetType().Name);
            }
        }
    }

    private async Task SendAsync(string purpose, string address, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var users = services.GetRequiredService<UserManager<IdentityUser>>();
        var sender = services.GetRequiredService<IAccountEmail>();
        var config = services.GetRequiredService<IConfiguration>();
        var gate = services.GetRequiredService<AccessGate>();
        if (!sender.Available || !gate.IsEmailAllowed(address)) return;

        var user = await users.FindByEmailAsync(address);
        var links = services.GetRequiredService<AccountLinks>();
        if (purpose == AccountLinks.Register && user == null && AccountCredentials.EnrollmentEnabled(config))
        {
            await links.SendAsync(purpose, address, null, ct);
            return;
        }

        if (user?.Email == null || !user.EmailConfirmed) return;
        if (await users.HasPasswordAsync(user))
        {
            if (purpose == AccountLinks.Reset)
                await links.SendAsync(purpose, user.Email, await users.GetSecurityStampAsync(user), ct);
            return;
        }

        if ((await users.GetLoginsAsync(user)).Any(l => l.LoginProvider == GoogleAccount.Provider))
            await sender.SendAsync(user.Email, "Sign in to AgentDock with Google",
                "Your account uses Google. Sign in with Google, then choose Security to add a password if you want one.",
                "/Account/Login", "Sign in with Google", ct);
    }
}

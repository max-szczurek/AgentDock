using System.Diagnostics;
using AgentDock.Core.Data;
using AgentDock.Core.Services;
using Microsoft.EntityFrameworkCore;

namespace AgentDock.Web.Services;

internal sealed class HostedAgentWarmup(IServiceScopeFactory scopes, IConfiguration config,
    ILogger<HostedAgentWarmup> logger) : BackgroundService
{
    private volatile bool _finished;
    public bool Finished => _finished;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var elapsed = Stopwatch.StartNew();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(75));
        try
        {
            var agentId = config.GetValue<Guid>("AgentDock:HostedChat:AgentId");
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AgentDockDbContext>();
            var agent = await db.Agents.AsNoTracking().SingleOrDefaultAsync(
                a => a.Id == agentId && a.DeletedUtc == null && a.Status == "Enabled", deadline.Token);
            if (agent is not null)
            {
                var credentials = scope.ServiceProvider.GetRequiredService<IAnthropicCredentialService>();
                var access = await credentials.GetChatModelAccessAsync(agent.AccountId, deadline.Token);
                if (access is not null)
                {
                    logger.LogInformation("Hosted agent warmup completed in {ElapsedMs} ms.", elapsed.ElapsedMilliseconds);
                    return;
                }
            }

            logger.LogWarning("Hosted agent warmup could not resolve a model in {ElapsedMs} ms.", elapsed.ElapsedMilliseconds);
        }
        catch (Exception error)
        {
            if (!stoppingToken.IsCancellationRequested)
                logger.LogWarning("Hosted agent warmup failed ({ErrorType}) after {ElapsedMs} ms.",
                    error.GetType().Name, elapsed.ElapsedMilliseconds);
        }
        finally
        {
            // A credential failure should still leave the management UI available.
            _finished = true;
        }
    }
}

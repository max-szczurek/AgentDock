using AgentDock.Core.Data;
using AgentDock.Core.Runtime;
using Microsoft.EntityFrameworkCore;

namespace AgentDock.Web.Services;

internal sealed class AttachmentCleanup(AttachmentBlobs storage, IServiceScopeFactory scopes, ILogger<AttachmentCleanup> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!storage.Enabled) return;
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(15));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<AgentDockDbContext>();
                var files = await db.ChatAttachments.Where(f => !f.Purged && (f.Deleted || f.ExpiresUtc <= DateTime.UtcNow))
                    .OrderBy(f => f.ExpiresUtc).Take(100).Select(f => f.Id).ToArrayAsync(stoppingToken);
                foreach (var id in files)
                {
                    await storage.Delete(id, stoppingToken);
                    await db.ChatAttachments.Where(f => f.Id == id)
                        .ExecuteUpdateAsync(update => update.SetProperty(f => f.Purged, true), stoppingToken);
                }
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning("Attachment cleanup failed ({ErrorType}).", ex.GetType().Name);
            }
        }
    }
}

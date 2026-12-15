using Azure.Core;
using Azure.Identity;

namespace AgentDock.Web.Services;

internal sealed class KeyVaultTokenWarmup(TokenCredential credential, ILogger<KeyVaultTokenWarmup> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            await credential.GetTokenAsync(new TokenRequestContext(["https://vault.azure.net/.default"]), deadline.Token);
        }
        catch (Exception error) when (error is AuthenticationFailedException or OperationCanceledException)
        {
            if (!stoppingToken.IsCancellationRequested)
                logger.LogWarning("Key Vault token warmup did not complete ({ErrorType}).", error.GetType().Name);
        }
    }
}

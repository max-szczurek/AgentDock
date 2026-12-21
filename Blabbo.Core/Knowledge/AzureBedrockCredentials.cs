using Amazon;
using Amazon.Runtime;
using Amazon.SecurityToken;
using Azure.Core;

namespace Blabbo.Core.Knowledge;

/// <summary>Exchanges the Azure workload identity token for renewable AWS STS credentials.</summary>
public sealed class AzureBedrockCredentials : RefreshingAWSCredentials, IDisposable
{
    private readonly TokenCredential _identity;
    private readonly TokenRequestContext _request;
    private readonly string _roleArn;
    private readonly AmazonSecurityTokenServiceClient _exchange;

    public AzureBedrockCredentials(TokenCredential identity, string scope, string roleArn, string region)
    {
        _identity = identity;
        _request = new TokenRequestContext([scope]);
        _roleArn = roleArn;
        _exchange = new AmazonSecurityTokenServiceClient(new AnonymousAWSCredentials(),
            new AmazonSecurityTokenServiceConfig
            {
                RegionEndpoint = RegionEndpoint.GetBySystemName(region),
                Timeout = TimeSpan.FromSeconds(12),
                MaxErrorRetry = 1
            });
        PreemptExpiryTime = TimeSpan.FromMinutes(2);
    }

    protected override CredentialsRefreshState GenerateNewCredentials() =>
        GenerateNewCredentialsAsync().GetAwaiter().GetResult();

    protected override async Task<CredentialsRefreshState> GenerateNewCredentialsAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var token = await _identity.GetTokenAsync(_request, timeout.Token).ConfigureAwait(false);
        var response = await _exchange.AssumeRoleWithWebIdentityAsync(new()
        {
            RoleArn = _roleArn, RoleSessionName = "blabbo-app-service", WebIdentityToken = token.Token, DurationSeconds = 900
        }, timeout.Token).ConfigureAwait(false);
        var c = response.Credentials;
        return new CredentialsRefreshState(new ImmutableCredentials(c.AccessKeyId, c.SecretAccessKey, c.SessionToken),
            c.Expiration ?? throw new AmazonClientException("AWS STS returned credentials without an expiration."));
    }

    public void Dispose() => _exchange.Dispose();
}

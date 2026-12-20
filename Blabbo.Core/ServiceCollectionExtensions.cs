using Blabbo.Core.Outbound;
using Blabbo.Core.Runtime;
using Blabbo.Core.Security;
using Blabbo.Core.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Blabbo.Core;

public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registers secret storage, credential and model services. The IKeyWrapper (Key Vault in the app,
    /// a local wrapper in unit tests) is registered by the host.
    /// </summary>
    public static IServiceCollection AddBlabboCore(this IServiceCollection services)
    {
        services.AddMemoryCache();
        services.AddSingleton<ISecretProtector>(sp => new EnvelopeSecretProtector(sp.GetRequiredService<IKeyWrapper>()));
        services.AddScoped<SecretStore>();
        services.AddScoped<ISecretStore>(sp => sp.GetRequiredService<SecretStore>());
        services.AddHttpClient<IAnthropicModelsClient, AnthropicModelsClient>(c =>
        {
            c.BaseAddress = new Uri("https://api.anthropic.com");
            c.Timeout = TimeSpan.FromSeconds(30);
        });
        services.AddScoped<IAnthropicCredentialService, AnthropicCredentialService>();
        services.AddScoped<IAgentService, AgentService>();
        services.AddScoped<AgentDraftService>();
        services.AddScoped<ISkillService, SkillService>();
        services.AddHttpClient<IClaudeGateway, ClaudeGateway>(c =>
        {
            c.BaseAddress = new Uri("https://api.anthropic.com");
            c.Timeout = Timeout.InfiniteTimeSpan;
        });
        services.AddSingleton<SlidingWindowLimiter>();
        services.AddSingleton<ActiveTurnRegistry>();
        services.AddScoped<IVisitorSessionService, VisitorSessionService>();
        services.AddScoped<IConversationService, ConversationService>();
        services.AddScoped<IUsageService, UsageService>();
        services.AddScoped<IChatTurnService, ChatTurnService>();
        services.AddScoped<HostedExecutionService>();
        services.AddScoped<HostedIntegrationService>();
        services.AddScoped<Blabbo.Core.Mcp.IMcpGateway, Blabbo.Core.Mcp.McpGateway>();
        services.AddScoped<Blabbo.Core.Mcp.IConnectionService, Blabbo.Core.Mcp.ConnectionService>();
        services.AddScoped<Blabbo.Core.HttpTools.IHttpToolRunner, Blabbo.Core.HttpTools.HttpToolRunner>();
        services.AddScoped<Blabbo.Core.HttpTools.IHttpToolService, Blabbo.Core.HttpTools.HttpToolService>();
        services.AddScoped<Blabbo.Core.Mcp.IAgentToolService, Blabbo.Core.Mcp.AgentToolService>();
        services.AddScoped<Blabbo.Core.Mcp.IToolRegistryFactory, Blabbo.Core.Mcp.ToolRegistryFactory>();
        services.AddScoped<Blabbo.Core.Mcp.IToolExecutor, Blabbo.Core.Mcp.ToolExecutor>();
        services.AddScoped<Blabbo.Core.Mcp.IApprovalService, Blabbo.Core.Mcp.ApprovalService>();
        services.AddScoped<IWebSearchProbe, WebSearchProbe>();
        Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions.TryAddSingleton(services, new OutboundOptions());
        services.AddSingleton<IDnsResolver, SystemDnsResolver>();
        services.AddSingleton<IIpPolicy, DefaultIpPolicy>();
        services.AddSingleton<IOutboundHttpClientFactory>(sp => new OutboundHttpClientFactory(
            sp.GetRequiredService<OutboundOptions>(), sp.GetRequiredService<IDnsResolver>(), sp.GetRequiredService<IIpPolicy>(),
            sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<OutboundClient>>()));
        return services;
    }
}

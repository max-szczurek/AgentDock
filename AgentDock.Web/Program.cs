using System.Reflection;
using System.Security.Claims;
using AgentDock.Core;
using AgentDock.Core.Data;
using AgentDock.Core.Runtime;
using AgentDock.Core.Security;
using AgentDock.Web.Services;
using AgentDock.Web.Widget;
using Azure.Extensions.AspNetCore.DataProtection.Keys;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;
// The framework's request-start event includes query strings, including emailed account tokens.
builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Warning);

var connectionString = config["AGENTDOCK_SQL_CONNECTION_STRING"]
    ?? throw new InvalidOperationException("AGENTDOCK_SQL_CONNECTION_STRING is not configured.");
var csb = new SqlConnectionStringBuilder(connectionString);
if (csb.IntegratedSecurity && !OperatingSystem.IsWindows())
    throw new InvalidOperationException(
        "AGENTDOCK_SQL_CONNECTION_STRING enables Integrated Security (Trusted_Connection=True), which is not supported on this host. Set Trusted_Connection=False.");

builder.Services.AddRazorPages(o =>
{
    o.Conventions.AllowAnonymousToPage("/Account/Login");
    o.Conventions.AllowAnonymousToPage("/Account/Denied");
    o.Conventions.AllowAnonymousToPage("/Account/Email");
    o.Conventions.AllowAnonymousToPage("/Account/Complete");
    o.Conventions.AllowAnonymousToPage("/Error");
    o.Conventions.AllowAnonymousToPage("/Dev/Login");
});
builder.Services.AddAuthorization(o =>
{
    o.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build();
    o.AddPolicy(VisitorAuth.Policy, p => p.AddAuthenticationSchemes(VisitorAuth.Scheme).RequireAuthenticatedUser());
});

builder.Services.AddDbContext<AgentDockDbContext>(o => o.UseSqlServer(connectionString));
builder.Services.AddSingleton(sp => new SchemaMigrator(connectionString, sp.GetRequiredService<ILogger<SchemaMigrator>>()));

builder.Services.AddIdentity<IdentityUser, IdentityRole>(o =>
{
    o.User.RequireUniqueEmail = true;
    o.Password.RequiredLength = 15;
    o.Password.RequireDigit = false;
    o.Password.RequireLowercase = false;
    o.Password.RequireUppercase = false;
    o.Password.RequireNonAlphanumeric = false;
    o.Password.RequiredUniqueChars = 1;
})
    .AddEntityFrameworkStores<AgentDockDbContext>()
    .AddDefaultTokenProviders()
    .AddPasswordValidator<BlockedPasswordValidator>();

builder.Services.ConfigureExternalCookie(o => o.ExpireTimeSpan = TimeSpan.FromMinutes(20));
builder.Services.Configure<SecurityStampValidatorOptions>(o =>
{
    o.ValidationInterval = TimeSpan.Zero;
    o.OnRefreshingPrincipal = context =>
    {
        if (context.CurrentPrincipal?.FindFirst(ClaimTypes.AuthenticationMethod) is { } method
            && context.NewPrincipal?.Identity is ClaimsIdentity identity)
            identity.AddClaim(method);
        return Task.CompletedTask;
    };
});
builder.Services.AddHttpClient<IAccountEmail, SendGridAccountEmail>(client => client.Timeout = TimeSpan.FromSeconds(10));
builder.Services.AddScoped<AccountLinks>();
builder.Services.AddScoped<AccountCredentials>();
builder.Services.AddSingleton<AccountEmailThrottle>();
builder.Services.AddSingleton<AccountEmailQueue>();
builder.Services.AddHostedService(services => services.GetRequiredService<AccountEmailQueue>());

var auth = builder.Services.AddAuthentication();
auth.AddScheme<Microsoft.AspNetCore.Authentication.AuthenticationSchemeOptions, VisitorTokenHandler>(VisitorAuth.Scheme, null);
var googleId = config["AGENTDOCK_GOOGLE_CLIENT_ID"];
var googleSecret = config["AGENTDOCK_GOOGLE_CLIENT_SECRET"];
if (!string.IsNullOrWhiteSpace(googleId) && !string.IsNullOrWhiteSpace(googleSecret))
    auth.AddGoogle(o =>
    {
        o.ClientId = googleId;
        o.ClientSecret = googleSecret;
        o.ClaimActions.MapJsonKey(GoogleAccount.VerifiedClaim, "verified_email");
        o.ClaimActions.MapJsonKey(GoogleAccount.VerifiedClaim, "email_verified");
        o.ClaimActions.MapJsonKey(GoogleAccount.HostedDomainClaim, "hd");
        o.Events.OnRedirectToAuthorizationEndpoint = context =>
        {
            var url = context.Properties.Items.ContainsKey(GoogleAccount.IntentKey)
                ? QueryHelpers.AddQueryString(context.RedirectUri, "prompt", "select_account")
                : context.RedirectUri;
            context.Response.Redirect(url);
            return Task.CompletedTask;
        };
    });

builder.Services.ConfigureApplicationCookie(o =>
{
    o.LoginPath = "/Account/Login";
    o.AccessDeniedPath = "/Account/Denied";
    o.Cookie.Name = "AgentDock.Auth";
});

var vaultCredential = new Lazy<Azure.Core.TokenCredential>(() => CredentialFactory.Create(builder.Environment, config));
builder.Services.AddSingleton(_ => vaultCredential.Value);
builder.Services.AddSingleton(sp => new AttachmentBlobs(
    Uri.TryCreate(config["AgentDock:Attachments:ContainerUri"], UriKind.Absolute, out var attachmentUri) &&
    attachmentUri.Scheme == "https" && attachmentUri.UserInfo.Length == 0 && attachmentUri.Query.Length == 0
        ? new Azure.Storage.Blobs.BlobContainerClient(attachmentUri, sp.GetRequiredService<Azure.Core.TokenCredential>())
        : null));
builder.Services.AddScoped<ManagedAttachments>();
builder.Services.AddHostedService<AgentDock.Web.Services.AttachmentCleanup>();
if (!builder.Environment.IsDevelopment() &&
    !string.IsNullOrWhiteSpace(config["WEBSITE_HOSTNAME"]) &&
    !string.IsNullOrWhiteSpace(config["AGENTDOCK_KEYVAULT_KEY_ID"]) &&
    Guid.TryParse(config["AgentDock:HostedChat:AgentId"], out var hostedAgentId) &&
    hostedAgentId != Guid.Empty)
{
    builder.Services.AddSingleton<HostedAgentWarmup>();
    builder.Services.AddHostedService(services => services.GetRequiredService<HostedAgentWarmup>());
}

var dp = builder.Services.AddDataProtection().SetApplicationName("AgentDock").PersistKeysToDbContext<AgentDockDbContext>();
var dpKey = config["AGENTDOCK_DATAPROTECTION_KEY_ID"];
if (!string.IsNullOrWhiteSpace(dpKey))
    dp.ProtectKeysWithAzureKeyVault(new Uri(dpKey), vaultCredential.Value);

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(sp =>
{
    var o = new AgentDock.Core.Outbound.OutboundOptions { IsDevelopment = builder.Environment.IsDevelopment() };
    var section = builder.Configuration.GetSection("AgentDock:Outbound");
    o.AllowHttpForDevelopment = section.GetValue<bool>("AllowHttpForDevelopment");
    if (section.GetSection("AllowedPorts").Get<int[]>() is { Length: > 0 } ports) o.AllowedPorts = [.. ports];
    o.SelfHosts = [.. (section.GetSection("SelfHosts").Get<string[]>() ?? [])];
    if (builder.Configuration["WEBSITE_HOSTNAME"] is { Length: > 0 } self) o.SelfHosts.Add(self);
    return o;
});
builder.Services.AddAgentDockCore();
builder.Services.AddSingleton<IKeyWrapper>(sp =>
{
    var kek = config["AGENTDOCK_KEYVAULT_KEY_ID"];
    if (string.IsNullOrWhiteSpace(kek))
        throw new InvalidOperationException("AGENTDOCK_KEYVAULT_KEY_ID is not configured; secrets cannot be protected.");
    return new KeyVaultKeyWrapper(new Uri(kek), sp.GetRequiredService<Azure.Core.TokenCredential>());
});
builder.Services.AddScoped<ICurrentAccountAccessor, CurrentAccountAccessor>();
builder.Services.AddSingleton<AttemptLimiter>();
builder.Services.AddScoped<AccessGate>();
builder.Services.AddScoped<AccountProvisioner>();
builder.Services.AddHttpContextAccessor();
builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    o.KnownIPNetworks.Clear();
    o.KnownProxies.Clear();
});

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    await scope.ServiceProvider.GetRequiredService<SchemaMigrator>().MigrateAsync();
    var gate = scope.ServiceProvider.GetRequiredService<AccessGate>();
    if (gate.DevLoginEnabled)
        app.Logger.LogWarning("DEV LOGIN IS ENABLED (/dev/login). Remove AGENTDOCK_DEV_LOGIN_SECRET to disable it.");
}

app.UseForwardedHeaders();
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error");
    app.UseHsts();
}
app.UseHttpsRedirection();
app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = c =>
    {
        if (c.Context.Request.Path.StartsWithSegments("/widget"))
            c.Context.Response.Headers.CacheControl = "public, max-age=300";
    },
});
app.UseRouting();
app.UseAuthentication();
app.UseMiddleware<AllowlistMiddleware>();
app.UseAuthorization();

app.MapRazorPages();
app.MapWidget();
app.MapHostedChat();
app.MapHostedExecution();
app.MapHostedIntegrations();
var buildRevision = typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
app.MapGet("/health", async (HttpContext context, AgentDockDbContext db, CancellationToken ct) =>
{
    if (context.RequestServices.GetService<HostedAgentWarmup>() is { Finished: false })
        return Results.StatusCode(503);
    return await db.Database.CanConnectAsync(ct)
        ? Results.Ok(new { status = "ok", revision = buildRevision })
        : Results.StatusCode(503);
})
    .AllowAnonymous();

app.Run();

public partial class Program;

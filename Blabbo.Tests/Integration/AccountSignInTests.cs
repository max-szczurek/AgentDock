using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using Blabbo.Core.Data;
using Blabbo.Tests.Infrastructure;
using Blabbo.Web.Services;
using Microsoft.AspNetCore.Authentication.Google;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.EntityFrameworkCore;

namespace Blabbo.Tests.Integration;

[TestClass]
public class AccountSignInTests
{
    private const string Password = "Blue orbit above the quiet harbor!";
    private const string Replacement = "A second quiet harbor after sunrise!";

    [TestMethod]
    public async Task PasswordFirst_VerifiesLinksAndRecoversTheSameWorkspace()
    {
        TestDb.RequireSql();
        var address = $"test-{Guid.NewGuid():N}@gmail.com";
        var mail = new CapturedMail();
        await using var app = Factory(address, mail);
        using var browser = Browser(app);
        try
        {
            await Post(browser, "/Account/Email", new() { ["email"] = address });
            var signup = (await mail.Next()).Path!;
            Assert.AreEqual(0, await TestDb.CountUsersAsync(address));
            await browser.GetStringAsync(signup);
            Assert.AreEqual(0, await TestDb.CountAccountsAsync(address), "Link scanners must not activate an account.");
            StringAssert.Contains(await Complete(browser, signup, Password), "Password saved");
            StringAssert.Contains(await Complete(browser, signup, Password), "Verification link unavailable");
            var owner = await Owner(app, address);

            using var initialLogin = await Post(browser, "/Account/Login?handler=Password",
                new() { ["email"] = address, ["password"] = Password, ["returnUrl"] = "//example.invalid" });
            Assert.AreEqual("/", initialLogin.Headers.Location?.OriginalString);
            using var fresh = Browser(app);
            var google = await Google(fresh);
            StringAssert.Contains(google, "Connect Google");
            var linkHtml = await Post(fresh, "/Account/Login?handler=Link", new() { ["password"] = Password }, google);
            Assert.AreEqual(HttpStatusCode.Redirect, linkHtml.StatusCode);
            Assert.AreEqual(owner, await Owner(app, address));
            Assert.AreEqual("Google connected to Blabbo", (await mail.Next()).Subject);

            using var returning = Browser(app);
            StringAssert.Contains(await Google(returning), "Agents");
            using var resetBrowser = Browser(app);
            await Post(resetBrowser, "/Account/Email?mode=reset", new() { ["mode"] = "reset", ["email"] = address });
            var reset = (await mail.Next()).Path!;
            StringAssert.Contains(await Complete(resetBrowser, reset, Replacement), "Password saved");
            Assert.AreEqual("Blabbo password updated", (await mail.Next()).Subject);
            Assert.AreEqual(HttpStatusCode.Redirect, (await browser.GetAsync("/Account/Security")).StatusCode);
            using var oldPassword = await Post(resetBrowser, "/Account/Login?handler=Password",
                new() { ["email"] = address, ["password"] = Password });
            StringAssert.Contains(await oldPassword.Content.ReadAsStringAsync(), "didn&#x27;t work");
            using var newPassword = await Post(resetBrowser, "/Account/Login?handler=Password",
                new() { ["email"] = address, ["password"] = Replacement });
            Assert.AreEqual(HttpStatusCode.Redirect, newPassword.StatusCode);
            Assert.AreEqual(owner, await Owner(app, address));
        }
        finally { await TestDb.DeleteUserAsync(address); }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task GoogleFirst_AddPasswordRequiresGoogleAndEmail(bool settings)
    {
        TestDb.RequireSql();
        var address = $"test-{Guid.NewGuid():N}@gmail.com";
        var mail = new CapturedMail();
        await using var app = Factory(address, mail);
        using var browser = Browser(app);
        try
        {
            await Post(browser, "/Account/Email", new() { ["email"] = address });
            var staleSignup = (await mail.Next()).Path!;
            StringAssert.Contains(await Google(browser), "Agents");
            var owner = await Owner(app, address);
            using var anonymous = Browser(app);
            StringAssert.Contains(await Complete(anonymous, staleSignup, Password), "Verification link unavailable");

            var recover = await Post(anonymous, "/Account/Email?mode=reset", new() { ["mode"] = "reset", ["email"] = address });
            StringAssert.Contains(await recover.Content.ReadAsStringAsync(), "If an account exists for this email address");
            var recovery = await mail.Next();
            Assert.AreEqual("/Account/Login", recovery.Path);

            var addBrowser = settings ? browser : anonymous;
            var prompt = await Google(addBrowser, "password", settings ? "/Account/Security" : "/Account/Email");
            StringAssert.Contains(prompt, "Verify your email");
            await Post(addBrowser, "/Account/Login?handler=Send", new(), prompt);
            var add = (await mail.Next()).Path!;
            using var otherBrowser = Browser(app);
            StringAssert.Contains(await otherBrowser.GetStringAsync(add), "Verification link unavailable");
            StringAssert.Contains(await Complete(addBrowser, add, Password), "Password saved");
            Assert.AreEqual(owner, await Owner(app, address));
            using var passwordLogin = await Post(otherBrowser, "/Account/Login?handler=Password",
                new() { ["email"] = address, ["password"] = Password });
            Assert.AreEqual(HttpStatusCode.Redirect, passwordLogin.StatusCode);
        }
        finally { await TestDb.DeleteUserAsync(address); }
    }

    [TestMethod]
    public async Task ThirdPartyGoogleMailbox_RequiresVerificationOnFirstUseAndAfterChange()
    {
        TestDb.RequireSql();
        var address = TestDb.NewTestEmail();
        var changed = TestDb.NewTestEmail();
        var identity = new GoogleBackchannel(address);
        var mail = new CapturedMail();
        await using var app = Factory(address, mail, identity);
        using var browser = Browser(app);
        try
        {
            var prompt = await Google(browser);
            StringAssert.Contains(prompt, "Verify your email");
            Assert.AreEqual(0, await TestDb.CountUsersAsync(address));
            await Post(browser, "/Account/Login?handler=Send", new(), prompt);
            await VerifyGoogle(browser, (await mail.Next()).Path!);
            var owner = await Owner(app, address);
            using var returning = Browser(app);
            StringAssert.Contains(await Google(returning), "Agents");
            identity.Email = changed;
            using var changedBrowser = Browser(app);
            var changedPrompt = await Google(changedBrowser);
            StringAssert.Contains(changedPrompt, "Verify your email");
            await Post(changedBrowser, "/Account/Login?handler=Send", new(), changedPrompt);
            await VerifyGoogle(changedBrowser, (await mail.Next()).Path!);
            Assert.AreEqual(owner, await Owner(app, changed));
            Assert.AreEqual(0, await TestDb.CountUsersAsync(address));
        }
        finally
        {
            await TestDb.DeleteUserAsync(address);
            await TestDb.DeleteUserAsync(changed);
        }
    }

    [TestMethod]
    public async Task ConcurrentVerification_ConsumesOneLinkAndKeepsOneWorkspace()
    {
        TestDb.RequireSql();
        var address = TestDb.NewTestEmail();
        var mail = new CapturedMail();
        await using var app = Factory(address, mail);
        using var first = Browser(app);
        using var second = Browser(app);
        try
        {
            await Post(first, "/Account/Email", new() { ["email"] = address });
            var abandoned = (await mail.Next()).Path!;
            await Post(second, "/Account/Email", new() { ["email"] = address });
            var active = (await mail.Next()).Path!;
            StringAssert.Contains(await first.GetStringAsync(abandoned), "Verification link unavailable");
            StringAssert.Contains(await first.GetStringAsync(active.Replace("purpose=register", "purpose=reset")),
                "Verification link unavailable");

            var pages = await Task.WhenAll(Complete(first, active, Password), Complete(second, active, Replacement));
            Assert.AreEqual(1, pages.Count(html => html.Contains("Password saved")));
            Assert.AreEqual(1, await TestDb.CountUsersAsync(address));
            Assert.AreEqual(1, await TestDb.CountAccountsAsync(address));

            await Post(first, "/Account/Email?mode=reset", new() { ["mode"] = "reset", ["email"] = address });
            var reset = (await mail.Next()).Path!;
            await using var scope = app.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<BlabboDbContext>();
            await db.AccountLinks.Where(x => x.Email == address && x.Purpose == AccountLinks.Reset)
                .ExecuteUpdateAsync(update => update.SetProperty(x => x.ExpiresAt, DateTimeOffset.UtcNow.AddMinutes(-1)));
            StringAssert.Contains(await first.GetStringAsync(reset), "Verification link unavailable");
        }
        finally { await TestDb.DeleteUserAsync(address); }
    }

    [TestMethod]
    public async Task LockedGoogleUser_CannotSignIn()
    {
        TestDb.RequireSql();
        var address = $"test-{Guid.NewGuid():N}@gmail.com";
        await using var app = Factory(address, new CapturedMail());
        using var first = Browser(app);
        using var second = Browser(app);
        try
        {
            StringAssert.Contains(await Google(first), "Agents");
            await using var scope = app.Services.CreateAsyncScope();
            var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
            var user = await users.FindByEmailAsync(address);
            Assert.IsNotNull(user);
            Assert.IsTrue((await users.SetLockoutEndDateAsync(user, DateTimeOffset.UtcNow.AddMinutes(5))).Succeeded);
            var response = await Google(second);
            StringAssert.Contains(response, "couldn&#x27;t complete Google sign-in");
            Assert.AreEqual(HttpStatusCode.Redirect, (await second.GetAsync("/Account/Security")).StatusCode);
        }
        finally { await TestDb.DeleteUserAsync(address); }
    }

    private static AppFactory Factory(string address, CapturedMail mail, GoogleBackchannel? google = null) =>
        new("Production", new()
        {
            // A stale private-beta setting must not affect public enrollment.
            ["BLABBO_ALLOWED_EMAILS"] = "former-beta-user@example.test",
            ["BLABBO_GOOGLE_CLIENT_ID"] = "test",
            ["BLABBO_GOOGLE_CLIENT_SECRET"] = "test"
        }, services =>
        {
            services.RemoveAll<Blabbo.Core.Security.IKeyWrapper>();
            services.AddSingleton<Blabbo.Core.Security.IKeyWrapper>(new Blabbo.Core.Security.LocalKeyWrapper());
            services.RemoveAll<Blabbo.Core.Services.IAnthropicModelsClient>();
            services.AddSingleton<Blabbo.Core.Services.IAnthropicModelsClient>(new FakeModelsClient());
            services.RemoveAll<IAccountEmail>();
            services.AddSingleton<IAccountEmail>(mail);
            services.PostConfigure<GoogleOptions>(GoogleAccount.Provider, o =>
                o.Backchannel = new HttpClient(google ?? new GoogleBackchannel(address)));
        });

    private static HttpClient Browser(AppFactory app) => app.CreateClient(new WebApplicationFactoryClientOptions
    {
        AllowAutoRedirect = false, HandleCookies = true, BaseAddress = new Uri("https://localhost")
    });

    private static async Task<HttpResponseMessage> Post(HttpClient browser, string path, Dictionary<string, string> fields, string? form = null) =>
        await WebHelpers.PostAsync(browser, path, WebHelpers.Token(form ?? await browser.GetStringAsync(path.Split("?handler=")[0])), fields);

    private static async Task<string> Complete(HttpClient browser, string path, string password)
    {
        var html = await browser.GetStringAsync(path);
        var token = QueryHelpers.ParseQuery(new Uri("https://localhost" + path).Query);
        var fields = new Dictionary<string, string>
        {
            ["token"] = token["token"].ToString(), ["purpose"] = token["purpose"].ToString(), ["password"] = password
        };
        if (html.Contains("Verification link unavailable")) return html;
        using var response = await Post(browser, "/Account/Complete", fields, html);
        return await response.Content.ReadAsStringAsync();
    }

    private static async Task VerifyGoogle(HttpClient browser, string path)
    {
        var parameters = QueryHelpers.ParseQuery(new Uri("https://localhost" + path).Query);
        using var verified = await Post(browser, "/Account/Complete", new()
        {
            ["token"] = parameters["token"].ToString(), ["purpose"] = parameters["purpose"].ToString()
        }, await browser.GetStringAsync(path));
        Assert.AreEqual(HttpStatusCode.Redirect, verified.StatusCode);
        using var signedIn = await browser.GetAsync(verified.Headers.Location);
        Assert.AreEqual("/", signedIn.Headers.Location?.OriginalString);
    }

    private static async Task<string> Google(HttpClient browser, string? intent = null, string start = "/Account/Login")
    {
        using var challenge = await Post(browser, "/Account/Login?handler=Google",
            intent == null ? new() : new() { ["intent"] = intent }, await browser.GetStringAsync(start));
        Assert.AreEqual(HttpStatusCode.Redirect, challenge.StatusCode);
        var parameters = QueryHelpers.ParseQuery(challenge.Headers.Location!.Query);
        CollectionAssert.AreEquivalent(new[] { "openid", "email" }, parameters["scope"].ToString().Split(' '));
        var state = parameters["state"].ToString();
        using var external = await browser.GetAsync(QueryHelpers.AddQueryString("/signin-google", new Dictionary<string, string?>
        {
            ["state"] = state, ["code"] = "test-code"
        }));
        Assert.AreEqual(HttpStatusCode.Redirect, external.StatusCode, await external.Content.ReadAsStringAsync());
        using var callback = await browser.GetAsync(external.Headers.Location);
        return callback.StatusCode == HttpStatusCode.Redirect
            ? await browser.GetStringAsync(callback.Headers.Location)
            : await callback.Content.ReadAsStringAsync();
    }

    private static async Task<Guid> Owner(AppFactory app, string address)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BlabboDbContext>();
        return await (from workspace in db.Accounts join user in db.Users on workspace.OwnerUserId equals user.Id
                      where user.Email == address select workspace.Id).SingleAsync();
    }

    private sealed class CapturedMail : IAccountEmail
    {
        private readonly ConcurrentQueue<(string Subject, string? Path)> _messages = new();
        private readonly SemaphoreSlim _ready = new(0);
        public bool Available => true;

        public Task<bool> SendAsync(string to, string subject, string message, string? path, string? action, CancellationToken ct)
        {
            _messages.Enqueue((subject, path));
            _ready.Release();
            return Task.FromResult(true);
        }

        public async Task<(string Subject, string? Path)> Next()
        {
            Assert.IsTrue(await _ready.WaitAsync(TimeSpan.FromSeconds(15)), "Expected an account email.");
            Assert.IsTrue(_messages.TryDequeue(out var mail));
            return mail;
        }
    }

    private sealed class GoogleBackchannel(string address) : HttpMessageHandler
    {
        private readonly string _subject = Guid.NewGuid().ToString("N");
        public string Email { get; set; } = address;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = request.Method == HttpMethod.Post
                    ? JsonContent.Create(new { access_token = "test-access", token_type = "Bearer" })
                    : JsonContent.Create(new { id = _subject, sub = _subject, email = Email, verified_email = true, email_verified = true })
            };
            return Task.FromResult(response);
        }
    }
}

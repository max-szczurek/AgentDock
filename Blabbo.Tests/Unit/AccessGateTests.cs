using Blabbo.Web.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;

namespace Blabbo.Tests.Unit;

[TestClass]
public class AccessGateTests
{
    private sealed class Env(string name) : IWebHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "t";
        public string ContentRootPath { get; set; } = "";
        public IFileProvider ContentRootFileProvider { get; set; } = null!;
        public string WebRootPath { get; set; } = "";
        public IFileProvider WebRootFileProvider { get; set; } = null!;
    }

    private static AccessGate Gate(string env, params (string, string?)[] settings) =>
        new(new ConfigurationBuilder().AddInMemoryCollection(settings.ToDictionary(s => s.Item1, s => s.Item2)).Build(), new Env(env));

    private static readonly string Secret = new('s', 40);

    [TestMethod]
    [DataRow("Production", true, false)]
    [DataRow("Staging", true, true)]
    [DataRow("Development", true, true)]
    [DataRow("Staging", false, false)]
    public void DevLogin_EnabledMatrix(string env, bool hasSecret, bool expected)
    {
        var g = Gate(env, ("BLABBO_DEV_LOGIN_SECRET", hasSecret ? Secret : null));
        Assert.AreEqual(expected, g.DevLoginEnabled);
    }

    [TestMethod]
    public void DevLogin_RequiresLongSecretAndHonoursKillSwitch()
    {
        Assert.IsFalse(Gate("Staging", ("BLABBO_DEV_LOGIN_SECRET", "short")).DevLoginEnabled);
        Assert.IsFalse(Gate("Staging", ("BLABBO_DEV_LOGIN_SECRET", Secret), ("Blabbo:DevLogin:Disabled", "true")).DevLoginEnabled);
    }

    [TestMethod]
    public void SecretMatches_ComparesExactly()
    {
        var g = Gate("Staging", ("BLABBO_DEV_LOGIN_SECRET", Secret));
        Assert.IsTrue(g.SecretMatches(Secret));
        Assert.IsFalse(g.SecretMatches(Secret + "x"));
        Assert.IsFalse(g.SecretMatches(null));
    }

    [TestMethod]
    public void AttemptLimiter_BlocksAfterMaxThenRecovers()
    {
        var time = new FakeTime();
        var l = new AttemptLimiter(time) { Max = 3, Window = TimeSpan.FromMinutes(15) };
        Assert.IsTrue(l.TryAcquire("ip") && l.TryAcquire("ip") && l.TryAcquire("ip"));
        Assert.IsFalse(l.TryAcquire("ip"));
        Assert.IsTrue(l.TryAcquire("other"));
        time.Now += TimeSpan.FromMinutes(16);
        Assert.IsTrue(l.TryAcquire("ip"));
    }

    private sealed class FakeTime : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}

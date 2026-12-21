using System.Net;
using Amazon;
using Amazon.BedrockAgentRuntime;
using Amazon.Runtime;
using Amazon.SecurityToken;
using Blabbo.Core.Data;
using Blabbo.Core.Knowledge;
using Blabbo.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Blabbo.Tests.Integration;

[TestClass]
public sealed class LiveSourceImportTests
{
    [TestMethod]
    public async Task PublicDocumentPastedTextAndWebsiteSectionAreRetrievable()
    {
        TestDb.RequireSql();
        var service = Environment.GetEnvironmentVariable("BLABBO_TEST_UPLOAD_SERVICE");
        var retrieval = Environment.GetEnvironmentVariable("BLABBO_TEST_UPLOAD_RETRIEVAL");
        var link = Environment.GetEnvironmentVariable("BLABBO_TEST_IMPORT_LINK");
        var site = Environment.GetEnvironmentVariable("BLABBO_TEST_IMPORT_SITE");
        if (!Guid.TryParse(Environment.GetEnvironmentVariable("BLABBO_TEST_UPLOAD_LIBRARY"), out var id)
            || string.IsNullOrEmpty(service) || string.IsNullOrEmpty(retrieval)
            || string.IsNullOrEmpty(link) || string.IsNullOrEmpty(site))
            Assert.Inconclusive("Configure disposable AWS roles, a library ID, and public Azure link and crawl fixtures.");

        await using var owner = await AccountHarness.StartAsync();
        await using var other = await AccountHarness.StartAsync();
        var library = new KnowledgeLibrary { Id = id, AccountId = owner.AccountId, Name = "Import fixtures" };
        var agent = new Agent { AccountId = owner.AccountId, Name = "Import agent" };
        owner.Db.KnowledgeLibraries.Add(library);
        owner.Db.Agents.Add(agent);
        owner.Db.AgentKnowledgeLibraries.Add(new() { AccountId = owner.AccountId, AgentId = agent.Id, LibraryId = id });
        await owner.Db.SaveChangesAsync();

        var account = service!.Split(':')[4];
        var bucket = $"blabbo-knowledge-{account}-us-east-1-an";
        var secret = WebHelpers.NewSecret();
        await using var app = new AppFactory("Staging", new()
        {
            ["BLABBO_DEV_LOGIN_SECRET"] = secret,
            ["BLABBO_DEV_LOGIN_EMAILS"] = owner.Email + "," + other.Email
        }, services => services.AddSingleton(new KnowledgeOptions
        {
            AwsAccountId = account, ServiceRoleArn = service, RetrievalRoleArn = retrieval!,
            DocumentBucket = bucket, AllowPublicWebsites = true, PilotAccounts = [owner.AccountId, other.AccountId]
        }));
        try
        {
            using var client = app.NewClient();
            using var outsider = app.NewClient();
            await WebHelpers.LoginAsync(client, owner.Email, secret);
            await WebHelpers.LoginAsync(outsider, other.Email, secret);
            var token = WebHelpers.Token(await client.GetStringAsync("/Knowledge"));
            var outsiderToken = WebHelpers.Token(await outsider.GetStringAsync("/Knowledge"));
            var fields = new Dictionary<string, string> { ["libraryId"] = id.ToString(), ["permission"] = "true" };
            await Check(outsider, outsiderToken, "ImportDocument", new(fields) { ["documentUrl"] = link! }, HttpStatusCode.NotFound);
            var badLink = await Check(client, token, "ImportDocument", new(fields) { ["documentUrl"] = link! + "?sv=fixture" }, HttpStatusCode.OK);
            StringAssert.Contains(badLink, "without a query or fragment");

            await Check(client, token, "ImportDocument", new(fields) { ["documentUrl"] = link! }, HttpStatusCode.Redirect);
            await Check(client, token, "SavePastedText", new(fields)
            {
                ["title"] = "Warehouse opening procedure",
                ["text"] = "To open the warehouse loading dock for receiving, the verification phrase is VIOLET-OTTER-235."
            }, HttpStatusCode.Redirect);
            await Check(client, token, "AddWebsite", new(fields)
            {
                ["seedUrl"] = site!, ["scope"] = "section"
            }, HttpStatusCode.Redirect);
            var sources = await owner.Db.KnowledgeSources.AsNoTracking().Where(x => x.LibraryId == id).ToListAsync();
            Assert.HasCount(3, sources);
            Assert.AreEqual(link, sources.Single(x => x.PublicDocumentUrl != null).PublicDocumentUrl);
            Assert.AreEqual("Warehouse opening procedure", sources.Single(x => x.IsPastedText).DocumentName);
            var web = sources.Single(x => x.Kind == KnowledgeSource.Website);
            Assert.AreEqual(2, web.CrawlDepth);
            Assert.IsFalse(web.CrawlHost);

            await Check(client, token, "Sync", fields, HttpStatusCode.Redirect);
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(13));
            string kb;
            while (true)
            {
                var current = await owner.Db.KnowledgeLibraries.AsNoTracking().SingleAsync(x => x.Id == id, timeout.Token);
                if (current.State == "Ready")
                {
                    kb = current.KnowledgeBaseId!;
                    break;
                }
                Assert.AreEqual("Syncing", current.State, current.Failure);
                await Task.Delay(TimeSpan.FromSeconds(5), timeout.Token);
                await Check(client, token, "Refresh", fields, HttpStatusCode.Redirect);
            }

            var docResult = await Search("What is the public shipment verification phrase?");
            StringAssert.Contains(docResult, "GLASS-IBIS-702");
            StringAssert.Contains(docResult, $"href=\"{link}\"");
            Assert.IsFalse(docResult.Contains("s3.amazonaws.com") || docResult.Contains("s3://"));

            var pasteResult = await Search("What is the warehouse opening procedure for receiving?");
            StringAssert.Contains(pasteResult, "VIOLET-OTTER-235");
            StringAssert.Contains(pasteResult, "Warehouse opening procedure");

            var websiteResult = await Search("What is the website shipment verification phrase?");
            StringAssert.Contains(websiteResult, "AMBER-KITE-856");
            StringAssert.Contains(websiteResult, site! + "inside.html");

            var evidence = await RawRetrieve(kb, account, retrieval!, agent.Id);
            Assert.IsTrue(evidence.Any(h => h.Location?.WebLocation?.Url == site + "inside.html"));
            Assert.IsFalse(evidence.Any(h => h.Content?.Text?.Contains("OUTSIDE-DOVE-932") == true
                || (h.Location?.WebLocation?.Url is { } url && !url.StartsWith(site!, StringComparison.Ordinal))));
            Console.WriteLine("Live retrieval verified the Azure Blob file, private pasted text, and the website section boundary.");

            Task<string> Search(string query) => Check(client, token, "Search", new(fields)
                { ["agentId"] = agent.Id.ToString(), ["query"] = query }, HttpStatusCode.OK);
        }
        finally
        {
            await owner.Db.KnowledgeLibraries.Where(x => x.AccountId == owner.AccountId).ExecuteDeleteAsync();
        }
    }

    private static async Task<string> Check(HttpClient client, string token, string handler,
        Dictionary<string, string> fields, HttpStatusCode expected)
    {
        using var response = await WebHelpers.PostAsync(client, "/Knowledge?handler=" + handler, token, fields);
        var body = await response.Content.ReadAsStringAsync();
        Assert.AreEqual(expected, response.StatusCode, handler + ": " + body);
        return body;
    }

    private static async Task<IReadOnlyList<Amazon.BedrockAgentRuntime.Model.KnowledgeBaseRetrievalResult>> RawRetrieve(
        string kb, string account, string role, Guid agent)
    {
        using var sts = new AmazonSecurityTokenServiceClient(RegionEndpoint.USEast1);
        var policy = KnowledgeScope.CreateRetrievePolicy(agent, agent, agent, account, "us-east-1",
            [new(agent, agent, agent, $"arn:aws:bedrock:us-east-1:{account}:knowledge-base/{kb}")]);
        var session = (await sts.AssumeRoleAsync(new()
            { RoleArn = role, RoleSessionName = "blabbo-import-verification", Policy = policy, DurationSeconds = 900 })).Credentials;
        using var runtime = new AmazonBedrockAgentRuntimeClient(
            new SessionAWSCredentials(session.AccessKeyId, session.SecretAccessKey, session.SessionToken), RegionEndpoint.USEast1);
        var result = await runtime.RetrieveAsync(new()
        {
            KnowledgeBaseId = kb, RetrievalQuery = new() { Text = "What are the website parcel shipping verification phrases?" },
            RetrievalConfiguration = new() { ManagedSearchConfiguration = new() { NumberOfResults = 10, RerankingModelType = "NONE" } }
        });
        return result.RetrievalResults ?? [];
    }
}

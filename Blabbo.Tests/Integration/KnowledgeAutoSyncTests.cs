using System.Net;
using System.Text;
using Blabbo.Core.Data;
using Blabbo.Core.Knowledge;
using Blabbo.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Blabbo.Tests.Integration;

[TestClass]
public sealed class KnowledgeAutoSyncTests
{
    [TestMethod]
    public async Task UploadedDocumentsReachReadyAfterRestartWithoutProgressPosts()
    {
        TestDb.RequireSql();
        await using var owner = await AccountHarness.StartAsync();
        await using var outsider = await AccountHarness.StartAsync();
        var library = new KnowledgeLibrary { AccountId = owner.AccountId, Name = "Auto-sync documents" };
        owner.Db.KnowledgeLibraries.Add(library);
        await owner.Db.SaveChangesAsync();
        var provider = new SyncProvider();
        var secret = WebHelpers.NewSecret();

        try
        {
            await using (var initial = Factory(worker: false))
            {
                using var console = initial.NewClient();
                await WebHelpers.LoginAsync(console, owner.Email, secret);
                await Upload(console, "first-guide.md");
                var queued = await CurrentLibrary();
                Assert.IsTrue(queued.Sources.Single().SyncQueued);
                Assert.AreEqual("Stored", queued.Sources.Single().DocumentState);
                var page = await console.GetStringAsync("/Knowledge");
                StringAssert.Contains(page, "Queued for indexing");
                StringAssert.Contains(page, "data-track-sync=\"true\"");
            }

            await using var restarted = Factory(worker: true);
            using var client = restarted.NewClient();
            using var other = restarted.NewClient();
            await WebHelpers.LoginAsync(client, owner.Email, secret);
            await WebHelpers.LoginAsync(other, outsider.Email, secret);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(55));
            await provider.Started.Task.WaitAsync(timeout.Token);
            var syncing = await WaitForLibrary(l => l.State == "Syncing" && l.LeaseUntilUtc == null, timeout.Token);
            Assert.AreEqual(syncing.Sources.Single().Id, syncing.SyncSourceId);
            Assert.IsFalse(syncing.Sources.Single().SyncQueued);
            StringAssert.Contains(WebUtility.HtmlDecode(await client.GetStringAsync("/Knowledge", timeout.Token)), "Indexing…");
            Assert.IsFalse((await other.GetStringAsync("/Knowledge", timeout.Token)).Contains("first-guide.md"));

            await Upload(client, "second-guide.md");
            var appended = await CurrentLibrary();
            Assert.AreEqual(syncing.SyncRequestId, appended.SyncRequestId);
            Assert.IsTrue(appended.Sources.Single(s => s.DocumentName == "second-guide.md").SyncQueued);
            provider.CanComplete = true;
            var ready = await WaitForLibrary(l => l.State == "Ready", timeout.Token);
            Assert.IsTrue(ready.Sources.All(s => s.LastSuccessfulSyncUtc != null && !s.SyncQueued && !s.VisitorEligible));
            Assert.AreEqual(2, provider.StartCount);

            var complete = await client.GetStringAsync("/Knowledge", timeout.Token);
            StringAssert.Contains(complete, ">Ready</span>");
            StringAssert.Contains(complete, "Last indexed");
            Assert.IsFalse(complete.Contains("data-track-sync=\"true\""));
        }
        finally
        {
            await owner.Db.KnowledgeLibraries.Where(x => x.AccountId == owner.AccountId).ExecuteDeleteAsync();
        }

        AppFactory Factory(bool worker) => new("Staging", new()
        {
            ["BLABBO_DEV_LOGIN_SECRET"] = secret,
            ["BLABBO_DEV_LOGIN_EMAILS"] = owner.Email + "," + outsider.Email
        }, s =>
        {
            s.AddSingleton<IKnowledgeProvider>(provider);
            s.AddSingleton<IKnowledgeDocumentStore, DocumentStore>();
            s.AddSingleton(new KnowledgeOptions
            {
                AwsAccountId = "123456789012", ServiceRoleArn = "arn:aws:iam::123456789012:role/service",
                RetrievalRoleArn = "arn:aws:iam::123456789012:role/retrieval",
                DocumentBucket = "blabbo-knowledge-123456789012-us-east-1-an", PilotAccounts = [owner.AccountId, outsider.AccountId]
            });
        }, runKnowledgeWorker: worker);

        async Task Upload(HttpClient client, string name)
        {
            using var content = new MultipartFormDataContent();
            content.Add(new StringContent(WebHelpers.Token(await client.GetStringAsync("/Knowledge"))), "__RequestVerificationToken");
            content.Add(new StringContent(library.Id.ToString()), "libraryId");
            content.Add(new StringContent("true"), "permission");
            content.Add(new ByteArrayContent(Encoding.UTF8.GetBytes("A synthetic document.")), "file", name);
            using var response = await client.PostAsync("/Knowledge?handler=UploadDocument", content);
            Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode, await response.Content.ReadAsStringAsync());
        }

        Task<KnowledgeLibrary> CurrentLibrary(CancellationToken ct = default) => owner.Db.KnowledgeLibraries.AsNoTracking()
            .Include(l => l.Sources).SingleAsync(l => l.AccountId == owner.AccountId && l.Id == library.Id, ct);

        async Task<KnowledgeLibrary> WaitForLibrary(Func<KnowledgeLibrary, bool> condition, CancellationToken ct)
        {
            while (true)
            {
                var current = await CurrentLibrary(ct);
                if (condition(current)) return current;
                await Task.Delay(250, ct);
            }
        }
    }

    private sealed class DocumentStore : IKnowledgeDocumentStore
    {
        public Task PutAsync(string key, Stream content, string contentType, CancellationToken ct) => Task.CompletedTask;
        public Task DeleteAsync(string key, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class SyncProvider : IKnowledgeProvider
    {
        private int starts;
        public int StartCount => Volatile.Read(ref starts);
        public volatile bool CanComplete;
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<string> CreateLibraryAsync(KnowledgeLibrary library, CancellationToken ct) => Task.FromResult("LIBRARY001");
        public Task<string?> FindLibraryAsync(KnowledgeLibrary library, CancellationToken ct) => throw new NotSupportedException();
        public Task<string?> LibraryStateAsync(string id, CancellationToken ct) => Task.FromResult<string?>("ACTIVE");
        public Task<string> CreateSourceAsync(KnowledgeLibrary library, KnowledgeSource source, CancellationToken ct) =>
            Task.FromResult(source.Id.ToString("N")[^10..]);
        public Task<string> SourceStateAsync(KnowledgeLibrary library, KnowledgeSource source, CancellationToken ct) =>
            Task.FromResult("AVAILABLE");
        public Task<string> StartAsync(KnowledgeLibrary library, KnowledgeSource source, CancellationToken ct)
        {
            var count = Interlocked.Increment(ref starts);
            Started.TrySetResult();
            return Task.FromResult($"JOB{count:D7}");
        }
        public Task<KnowledgeSync> SyncStateAsync(KnowledgeLibrary library, KnowledgeSource source, CancellationToken ct) =>
            Task.FromResult(CanComplete ? new KnowledgeSync("COMPLETE", 1, 0) : new KnowledgeSync("IN_PROGRESS", 0, 0));
        public Task DeleteAsync(string id, CancellationToken ct) => throw new NotSupportedException();
        public Task DeleteSourceAsync(KnowledgeLibrary library, KnowledgeSource source, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<KnowledgeHit>> SearchAsync(KnowledgeLibrary library, Guid agentId, Guid revisionId,
            string query, CancellationToken ct, bool forVisitors = false) => throw new NotSupportedException();
    }
}

using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Nodes;
using Blabbo.Core.Data;
using Blabbo.Core.Knowledge;
using Blabbo.Core.Runtime;
using Blabbo.Core.Security;
using Blabbo.Core.Services;
using Blabbo.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Blabbo.Tests.Integration;

public sealed partial class KnowledgePreviewTests
{
    [TestMethod]
    public async Task ReplacementRechecksInFlightEvidenceAndKeepsUntouchedSourceAfterFailure()
    {
        TestDb.RequireSql();
        await using var owner = await AccountHarness.StartAsync();
        var library = new KnowledgeLibrary
        {
            AccountId = owner.AccountId, Name = "Equipment documents", State = "Ready", KnowledgeBaseId = "KNOWLEDG01",
            SyncRequestId = Guid.NewGuid(), LastSuccessfulSyncUtc = DateTime.UtcNow
        };
        var old = Document("old-shipping.md", "SOURCE0001");
        var untouched = Document("sorting.md", "SOURCE0002");
        library.Sources.AddRange([old, untouched]);
        var agent = new Agent { AccountId = owner.AccountId, Name = "Equipment agent", Status = "Enabled" };
        agent.Origins.Add(new() { AccountId = owner.AccountId, AgentId = agent.Id, Origin = Origin });
        owner.Db.AddRange(library, agent);
        await owner.Db.SaveChangesAsync();

        var secret = WebHelpers.NewSecret();
        var provider = new FailedReplacementProvider(old.Id, untouched.Id);
        var store = new ReplacementStore();
        var model = new FakeClaudeGateway { Script = (request, _) => PublishedAnswer(request) };
        await using var app = new AppFactory("Staging", new()
        {
            ["BLABBO_DEV_LOGIN_SECRET"] = secret, ["BLABBO_DEV_LOGIN_EMAILS"] = owner.Email,
            ["BLABBO_KEYVAULT_KEY_ID"] = "https://unused.invalid/keys/test"
        }, services =>
        {
            services.RemoveAll<IKeyWrapper>();
            services.AddSingleton<IKeyWrapper>(new LocalKeyWrapper());
            services.RemoveAll<IAnthropicModelsClient>();
            services.AddSingleton<IAnthropicModelsClient>(new FakeModelsClient());
            services.RemoveAll<IClaudeGateway>();
            services.AddSingleton<IClaudeGateway>(model);
            services.AddSingleton<IKnowledgeDocumentStore>(store);
            services.AddSingleton<IKnowledgeProvider>(provider);
            services.AddSingleton(new KnowledgeOptions
            {
                AwsAccountId = "123456789012", ServiceRoleArn = "arn:aws:iam::123456789012:role/service",
                RetrievalRoleArn = "arn:aws:iam::123456789012:role/retrieve", PilotAccounts = [owner.AccountId],
                DocumentBucket = "blabbo-knowledge-123456789012-us-east-1-an"
            });
        });

        using var editor = app.NewClient();
        using var visitor = app.NewClient();
        await WebHelpers.LoginAsync(editor, owner.Email, secret);
        await using var scope = app.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            Assert.IsTrue((await services.GetRequiredService<IAnthropicCredentialService>()
                .SaveKeyAsync(owner.AccountId, "sk-ant-api03-REPLACEMENTTEST-aaaaaaaaaaaaaaaaaaaa")).Success);
            await Assign(editor, agent.Id, [library.Id], [library.Id]);
            await WebHelpers.PublishAgentDraftAsync(editor, agent.Id);
            await WidgetToken(visitor, agent.Id);

            await Assert.ThrowsExactlyAsync<KnowledgeInputException>(() => Upload("rejected.md", "Invalid Markdown\0"));
            StringAssert.Contains(await Ask(visitor, await ConversationAsync(visitor), "shipping"), "old-shipping.md");

            model.Script = (request, ct) => HoldAnswer(request, entered, release, ct);
            var pending = Ask(visitor, await ConversationAsync(visitor), "shipping");
            try
            {
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(15));
                model.Script = (request, _) => PublishedAnswer(request);
                var uploading = Upload("revised-shipping.md", "Updated shipment guidance.");
                try
                {
                    await store.Writing.Task.WaitAsync(TimeSpan.FromSeconds(15));
                    await CheckUntouched(); // The replacement is accepted and the S3 write is still in progress.
                }
                finally
                {
                    store.Finish.TrySetResult();
                    await uploading;
                }
            }
            finally { release.TrySetResult(); }
            var withdrawn = await pending;
            Assert.IsFalse(withdrawn.Contains("OLD-SHIPPING-PASSAGE") || withdrawn.Contains("event: citation"), withdrawn);

            await CheckUntouched(); // Accepted replacement is still queued.
            await Advance(synchronize: true);
            await CheckUntouched(); // Only the target is indexing.
            await Advance(synchronize: false);
            Assert.AreEqual("Failed", await owner.Db.KnowledgeLibraries.AsNoTracking().Where(l => l.Id == library.Id)
                .Select(l => l.State).SingleAsync());
            await CheckUntouched();
            var unavailable = await Ask(visitor, await ConversationAsync(visitor), "shipping");
            Assert.IsFalse(unavailable.Contains("OLD-SHIPPING-PASSAGE") || unavailable.Contains("event: citation"), unavailable);
        }
        finally
        {
            release.TrySetResult();
            await owner.Db.KnowledgeLibraries.Where(l => l.Id == library.Id && l.AccountId == owner.AccountId).ExecuteDeleteAsync();
        }

        KnowledgeSource Document(string name, string providerId) => new()
        {
            DocumentName = name, DocumentKey = $"fixtures/{name}", Kind = KnowledgeSource.Document, DocumentState = "Stored",
            DataSourceId = providerId, LastSuccessfulSyncUtc = library.LastSuccessfulSyncUtc,
            CompletedSyncRequestId = library.SyncRequestId, VisitorEligible = true
        };

        async Task Upload(string name, string body)
        {
            await using var request = app.Services.CreateAsyncScope();
            await using var bytes = new MemoryStream(Encoding.UTF8.GetBytes(body));
            await request.ServiceProvider.GetRequiredService<KnowledgeLibraries>().UploadDocumentAsync(owner.AccountId,
                library.Id, old.Id, name, bytes, true, CancellationToken.None);
        }

        async Task Advance(bool synchronize)
        {
            await using var request = app.Services.CreateAsyncScope();
            await request.ServiceProvider.GetRequiredService<KnowledgeLibraries>().AdvanceAsync(owner.AccountId,
                library.Id, synchronize, delete: false, CancellationToken.None);
        }

        async Task CheckUntouched()
        {
            var answer = await Ask(visitor, await ConversationAsync(visitor), "sorting");
            StringAssert.Contains(answer, "sorting.md");
            Assert.IsFalse(answer.Contains("OLD-SHIPPING-PASSAGE") || answer.Contains("revised-shipping.md"), answer);
        }
    }

    private static async IAsyncEnumerable<JsonObject> HoldAnswer(ClaudeRequest request, TaskCompletionSource entered,
        TaskCompletionSource release, [EnumeratorCancellation] CancellationToken ct)
    {
        StringAssert.Contains(request.Messages.Single().ToJsonString(), "OLD-SHIPPING-PASSAGE");
        entered.TrySetResult();
        await release.Task.WaitAsync(ct);
        await foreach (var delta in PublishedAnswer(request)) yield return delta;
    }

    private sealed class ReplacementStore : IKnowledgeDocumentStore
    {
        public TaskCompletionSource Writing { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Finish { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task PutAsync(string key, Stream content, string contentType, CancellationToken ct)
        {
            Writing.TrySetResult();
            await Finish.Task.WaitAsync(ct);
        }
        public Task DeleteAsync(string key, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class FailedReplacementProvider(Guid originalId, Guid untouchedId) : IKnowledgeProvider
    {
        public Task<IReadOnlyList<KnowledgeHit>> SearchAsync(KnowledgeLibrary library, Guid agentId, Guid revisionId, string query,
            CancellationToken ct, bool forVisitors = false)
        {
            Assert.IsTrue(forVisitors);
            if (library.State != "Ready") Assert.AreEqual(untouchedId, library.Sources.Single().Id);
            // Simulate an obsolete response from the connector so the application also exercises its own filtering.
            var hit = query == "sorting" ? new KnowledgeHit("UNTOUCHED-SORTING-PASSAGE", "", untouchedId, "sorting.md", untouchedId)
                : new KnowledgeHit("OLD-SHIPPING-PASSAGE", "", originalId, "old-shipping.md", originalId);
            return Task.FromResult<IReadOnlyList<KnowledgeHit>>([hit]);
        }
        public Task<string> CreateLibraryAsync(KnowledgeLibrary library, CancellationToken ct) => throw new NotSupportedException();
        public Task<string?> FindLibraryAsync(KnowledgeLibrary library, CancellationToken ct) => throw new NotSupportedException();
        public Task<string?> LibraryStateAsync(string id, CancellationToken ct) => Task.FromResult<string?>("ACTIVE");
        public Task<string> CreateSourceAsync(KnowledgeLibrary library, KnowledgeSource source, CancellationToken ct) => throw new NotSupportedException();
        public Task<string> SourceStateAsync(KnowledgeLibrary library, KnowledgeSource source, CancellationToken ct) => Task.FromResult("AVAILABLE");
        public Task<string> StartAsync(KnowledgeLibrary library, KnowledgeSource source, CancellationToken ct)
        {
            Assert.AreEqual(originalId, source.Id);
            return Task.FromResult("JOB0000001");
        }
        public Task<KnowledgeSync> SyncStateAsync(KnowledgeLibrary library, KnowledgeSource source, CancellationToken ct) =>
            Task.FromResult(new KnowledgeSync("FAILED", 0, 1));
        public Task DeleteSourceAsync(KnowledgeLibrary library, KnowledgeSource source, CancellationToken ct) => throw new NotSupportedException();
        public Task DeleteAsync(string id, CancellationToken ct) => throw new NotSupportedException();
    }
}

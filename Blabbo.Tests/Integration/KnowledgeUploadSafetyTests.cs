using System.Text;
using Amazon.Runtime;
using Blabbo.Core.Data;
using Blabbo.Core.Knowledge;
using Blabbo.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace Blabbo.Tests.Integration;

[TestClass]
public sealed class KnowledgeUploadSafetyTests
{
    [TestMethod]
    public async Task FailedUploadsRemainUnavailableAndCanBeRetriedOrRemoved()
    {
        TestDb.RequireSql();
        await using var owner = await AccountHarness.StartAsync();
        var options = new KnowledgeOptions
        {
            AwsAccountId = "123456789012", ServiceRoleArn = "arn:aws:iam::123456789012:role/service",
            RetrievalRoleArn = "arn:aws:iam::123456789012:role/retrieve",
            DocumentBucket = "blabbo-knowledge-123456789012-us-east-1-an", PilotAccounts = [owner.AccountId]
        };
        var store = new DocumentStore();
        var libraries = new KnowledgeLibraries(owner.Db, options, null!, null!, TimeProvider.System,
            NullLogger<KnowledgeLibraries>.Instance, store);
        try
        {
            var library = await libraries.CreateDocumentLibraryAsync(owner.AccountId, "Product docs", default);
            await Assert.ThrowsExactlyAsync<KnowledgeInputException>(() =>
                Upload("unsupported.pdf", "%PDF-1.7", null), "A rich file cannot skip its scan.");
            await Assert.ThrowsExactlyAsync<KnowledgeInputException>(() =>
                Upload("binary.txt", "ASCII followed by a null byte\0", null));
            Assert.HasCount(0, store.Objects);

            store.FailWrite = true;
            await Assert.ThrowsExactlyAsync<KnowledgeInputException>(() => Upload("guide.txt", "Interrupted write", null));
            var pending = await owner.Db.KnowledgeSources.AsNoTracking().SingleAsync(x => x.LibraryId == library);
            Assert.AreEqual("Uploading", pending.DocumentState);
            await Assert.ThrowsExactlyAsync<KnowledgeInputException>(() =>
                libraries.AdvanceAsync(owner.AccountId, library, synchronize: true, delete: false, default));
            Assert.HasCount(1, store.Objects);

            store.FailWrite = false;
            await Upload("guide.txt", "Retried write", pending.Id);
            var completed = await owner.Db.KnowledgeSources.AsNoTracking().SingleAsync(x => x.LibraryId == library);
            Assert.AreEqual("Stored", completed.DocumentState);
            Assert.AreEqual(pending.DocumentKey, completed.DocumentKey);
            Assert.AreEqual("Retried write", store.Objects[completed.DocumentKey!]);

            store.FailDelete = true;
            await Assert.ThrowsExactlyAsync<KnowledgeInputException>(() =>
                libraries.DeleteDocumentAsync(owner.AccountId, library, completed.Id, default));
            Assert.AreEqual("Removing", await owner.Db.KnowledgeSources.AsNoTracking().Where(x => x.LibraryId == library)
                .Select(x => x.DocumentState).SingleAsync());
            store.FailDelete = false;
            await libraries.DeleteDocumentAsync(owner.AccountId, library, completed.Id, default);
            Assert.HasCount(0, store.Objects);
            Assert.IsFalse(await owner.Db.KnowledgeSources.AnyAsync(x => x.LibraryId == library));

            async Task Upload(string name, string body, Guid? source)
            {
                await using var stream = new MemoryStream(Encoding.UTF8.GetBytes(body));
                await libraries.UploadDocumentAsync(owner.AccountId, library, source, name, stream, true, default);
            }
        }
        finally
        {
            await owner.Db.KnowledgeLibraries.Where(x => x.AccountId == owner.AccountId).ExecuteDeleteAsync();
        }
    }

    private sealed class DocumentStore : IKnowledgeDocumentStore
    {
        public Dictionary<string, string> Objects { get; } = [];
        public bool FailWrite { get; set; }
        public bool FailDelete { get; set; }

        public async Task PutAsync(string key, Stream content, string contentType, CancellationToken ct)
        {
            using var reader = new StreamReader(content);
            Objects[key] = await reader.ReadToEndAsync(ct);
            if (FailWrite) throw new AmazonServiceException("Simulated failure after saving the object");
        }

        public Task DeleteAsync(string key, CancellationToken ct)
        {
            if (FailDelete) throw new AmazonServiceException("Simulated deletion failure");
            Objects.Remove(key);
            return Task.CompletedTask;
        }
    }
}

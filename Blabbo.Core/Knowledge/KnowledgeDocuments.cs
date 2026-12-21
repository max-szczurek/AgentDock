using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using Amazon.S3;
using Amazon.S3.Model;
using Blabbo.Core.Data;

namespace Blabbo.Core.Knowledge;

public interface IKnowledgeDocumentStore
{
    Task PutAsync(string key, Stream content, string contentType, CancellationToken ct);
    Task DeleteAsync(string key, CancellationToken ct);
}

public sealed class S3KnowledgeDocumentStore(Func<IAmazonS3> s3, KnowledgeOptions options) : IKnowledgeDocumentStore
{
    public Task PutAsync(string key, Stream content, string contentType, CancellationToken ct) =>
        s3().PutObjectAsync(new PutObjectRequest
        {
            BucketName = options.DocumentBucket,
            ExpectedBucketOwner = options.AwsAccountId,
            Key = key,
            InputStream = content,
            AutoCloseStream = false,
            ContentType = contentType,
            ServerSideEncryptionMethod = ServerSideEncryptionMethod.AES256
        }, ct);

    public Task DeleteAsync(string key, CancellationToken ct) =>
        s3().DeleteObjectAsync(new DeleteObjectRequest
        {
            BucketName = options.DocumentBucket,
            ExpectedBucketOwner = options.AwsAccountId,
            Key = key
        }, ct);
}

internal sealed record ValidatedKnowledgeDocument(string Name, string Extension, string ContentType, byte[] Bytes);

internal static class KnowledgeDocuments
{
    internal const int MaxBytes = 10 * 1024 * 1024;

    internal static string Prefix(KnowledgeSource source) =>
        $"documents/{source.AccountId:N}/{source.LibraryId:N}/{source.Id:N}/";

    internal static bool HasCurrentObject(KnowledgeSource source, string bucket, string? location)
    {
        if (source.Kind != KnowledgeSource.Document || source.DocumentState != "Stored"
            || source.DocumentKey is not { } key || !key.StartsWith(Prefix(source), StringComparison.Ordinal)
            || !Uri.TryCreate(location, UriKind.Absolute, out var uri) || !uri.IsDefaultPort
            || uri.UserInfo.Length > 0 || uri.Query.Length > 0 || uri.Fragment.Length > 0)
            return false;

        var expectedPath = "/" + key;
        if (uri.AbsolutePath != expectedPath) return false;
        return uri.Scheme == "s3" && uri.Host == bucket
            || uri.Scheme == "https" && (uri.Host == $"{bucket}.s3.amazonaws.com"
                || uri.Host == $"{bucket}.s3.us-east-1.amazonaws.com");
    }

    internal static async Task<ValidatedKnowledgeDocument> ReadAsync(string name, Stream content,
        string scannerPath, CancellationToken ct)
    {
        name = Path.GetFileName(name.Replace('\\', '/')).Trim();
        if (name is not { Length: > 0 and <= 200 } || name.Any(c => char.IsControl(c) || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format))
            throw new KnowledgeInputException("Use a document name of up to 200 characters.");
        var extension = Path.GetExtension(name).ToLowerInvariant();
        var contentType = extension switch
        {
            ".pdf" => "application/pdf",
            ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            ".md" => "text/markdown",
            ".txt" => "text/plain",
            ".html" => "text/html",
            _ => throw new KnowledgeInputException("Choose a PDF, Word (.docx), Markdown, plain text, or HTML file.")
        };

        using var buffer = new MemoryStream();
        var chunk = new byte[64 * 1024];
        int read;
        while ((read = await content.ReadAsync(chunk, ct)) != 0)
        {
            if (buffer.Length + read > MaxBytes) throw new KnowledgeInputException("Choose a document up to 10 MB.");
            buffer.Write(chunk, 0, read);
        }
        if (buffer.Length == 0) throw new KnowledgeInputException("Choose a file with content.");
        var bytes = buffer.ToArray();

        switch (extension)
        {
            case ".pdf" when !bytes.AsSpan().StartsWith("%PDF-"u8):
                throw new KnowledgeInputException("Choose a valid PDF document.");
            case ".docx":
                ValidateWord(buffer);
                break;
            case ".md" or ".txt" or ".html":
                ValidateText(bytes);
                break;
        }
        // Rich files go to a separate malware scanner before Bedrock receives the original bytes.
        if (extension is ".pdf" or ".docx" or ".html" || scannerPath.Length != 0)
            await ScanAsync(bytes, scannerPath, ct);
        return new(name, extension, contentType, bytes);
    }

    private static void ValidateText(byte[] bytes)
    {
        try
        {
            var text = new UTF8Encoding(false, true).GetString(bytes);
            if (string.IsNullOrWhiteSpace(text.TrimStart('\uFEFF'))
                || text.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t')))
                throw new KnowledgeInputException("Choose a nonempty UTF-8 text document.");
        }
        catch (DecoderFallbackException)
        {
            throw new KnowledgeInputException("Text documents must use UTF-8 encoding.");
        }
    }

    private static void ValidateWord(MemoryStream buffer)
    {
        try
        {
            buffer.Position = 0;
            using var archive = new ZipArchive(buffer, ZipArchiveMode.Read, leaveOpen: true);
            if (archive.Entries.Count > 1_000
                || archive.Entries.Any(entry => entry.Length > 40L * 1024 * 1024)
                || archive.Entries.Sum(entry => entry.Length) > 40L * 1024 * 1024
                || archive.GetEntry("[Content_Types].xml") is null || archive.GetEntry("word/document.xml") is null
                || archive.Entries.Any(entry => entry.FullName.EndsWith("vbaProject.bin", StringComparison.OrdinalIgnoreCase)))
                throw new KnowledgeInputException("Choose a supported Word (.docx) document without macros.");
        }
        catch (InvalidDataException)
        {
            throw new KnowledgeInputException("Choose a valid Word (.docx) document.");
        }
    }

    private static async Task ScanAsync(byte[] content, string executable, CancellationToken ct)
    {
        if (!Path.IsPathFullyQualified(executable))
            throw new KnowledgeInputException("File scanning is unavailable. Try a UTF-8 text or Markdown file.");
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        start.ArgumentList.Add("--no-summary");
        start.ArgumentList.Add("--alert-encrypted=yes");
        start.ArgumentList.Add("--alert-exceeds-max=yes");
        start.ArgumentList.Add("-");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        using var process = new Process { StartInfo = start };
        var started = false;
        try
        {
            started = process.Start();
            if (!started) throw new KnowledgeInputException("File scanning is temporarily unavailable.");
            var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.StandardInput.BaseStream.WriteAsync(content, timeout.Token);
            process.StandardInput.Close();
            await process.WaitForExitAsync(timeout.Token);
            await Task.WhenAll(stdout, stderr);
            if (process.ExitCode == 1) throw new KnowledgeInputException("The document did not pass the malware scan.");
            if (process.ExitCode != 0) throw new KnowledgeInputException("File scanning is temporarily unavailable.");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException
            || ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            throw new KnowledgeInputException("File scanning is temporarily unavailable.");
        }
        finally
        {
            if (started && !process.HasExited)
            {
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
            }
        }
    }
}

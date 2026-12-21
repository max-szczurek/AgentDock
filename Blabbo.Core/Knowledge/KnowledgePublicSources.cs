using System.Net.Sockets;
using Blabbo.Core.Outbound;

namespace Blabbo.Core.Knowledge;

public sealed class KnowledgePublicSources(IOutboundHttpClientFactory outbound, IDnsResolver dns, IIpPolicy ipPolicy,
    OutboundOptions outboundOptions)
{
    internal async Task VerifyHostAsync(Uri url, CancellationToken ct)
    {
        if (OutboundUrlValidator.Validate(url, outboundOptions) is not null)
            throw new KnowledgeInputException("Enter an external public HTTPS host.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            var addresses = await dns.ResolveAsync(url.IdnHost, timeout.Token);
            if (addresses.Length == 0 || addresses.Any(ipPolicy.IsBlocked))
                throw new KnowledgeInputException("The website must resolve to public addresses.");
        }
        catch (Exception ex) when (ex is SocketException or ArgumentException
            || ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            throw new KnowledgeInputException("The website host could not be resolved.");
        }
    }

    internal async Task<ValidatedKnowledgeDocument> ReadDocumentAsync(Uri url, string scannerPath, CancellationToken ct)
    {
        var fileName = Uri.UnescapeDataString(url.Segments.LastOrDefault() ?? "");
        var extension = Path.GetExtension(fileName).ToLowerInvariant();
        if (extension is not (".txt" or ".md" or ".pdf" or ".docx" or ".html"))
            throw new KnowledgeInputException("Use a direct URL ending in .txt, .md, .pdf, .docx, or .html.");
        OutboundResponse response;
        try
        {
            response = await outbound.Create().SendAsync(new() { Url = url }, new()
            {
                // A direct URL avoids following signed redirects or access gateways.
                MaxRedirects = 0, MaxBytes = KnowledgeDocuments.MaxBytes, Timeout = TimeSpan.FromSeconds(30)
            }, ct);
        }
        catch (OutboundException ex)
        {
            throw new KnowledgeInputException(ex.Code == OutboundErrors.ResponseTooLarge
                ? "Choose a document up to 10 MB."
                : "Blabbo could not fetch the public document. Use a direct HTTPS link that opens without signing in.");
        }
        if (response.StatusCode != 200)
            throw new KnowledgeInputException("The document link must return a file without signing in.");
        if (extension != ".html" && response.Headers.TryGetValue("Content-Type", out var contentType)
            && contentType.StartsWith("text/html", StringComparison.OrdinalIgnoreCase))
            throw new KnowledgeInputException("The link returned a web page. Use the direct link to the document.");

        using var bytes = new MemoryStream(response.Body, writable: false);
        return await KnowledgeDocuments.ReadAsync(fileName, bytes, scannerPath, ct);
    }
}

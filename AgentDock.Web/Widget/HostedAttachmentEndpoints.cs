using System.Text.Json;
using AgentDock.Core.Runtime;
using AgentDock.Core.Services;
using Microsoft.VisualBasic.FileIO;

namespace AgentDock.Web.Widget;

internal static class HostedAttachmentEndpoints
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private sealed record Envelope(HostedExecutionEndpoints.ExecuteBody Turn, AttachmentOverride? Policy);

    public static async Task<IResult> Run(HttpContext ctx, HostedExecutionService execution, CancellationToken ct)
    {
        if (!ctx.Request.HasFormContentType) return Results.StatusCode(415);
        if (AgentLimits.FromJson(ctx.Hosted().Agent.LimitsJson).Attachments?.Enabled != true)
            return Results.StatusCode(403);
        try
        {
            var form = await ctx.Request.ReadFormAsync(ct);
            var value = form["request"];
            if (value.Count != 1 || value[0] is not { Length: <= 262_144 } json ||
                JsonSerializer.Deserialize<Envelope>(json, Json) is not { Turn: not null } envelope)
                return Results.BadRequest(new { error = "Supply a valid attachment turn." });

            var configured = AgentLimits.FromJson(ctx.Hosted().Agent.LimitsJson).Attachments ?? new();
            var policy = configured.Narrow(envelope.Policy);
            if (!policy.Enabled || form.Files.Count is < 1 || form.Files.Count > policy.MaxFiles ||
                form.Files.Sum(file => file.Length) > policy.MaxTotalMiB * (long)AttachmentPolicy.MiB)
                return Results.BadRequest(new { error = "These files exceed the agent or page attachment policy." });

            var ids = new HashSet<Guid>();
            var documents = new List<AttachmentDocument>();
            foreach (var part in form.Files)
            {
                var name = Path.GetFileName(part.FileName.Replace('\\', '/'));
                if (!Guid.TryParseExact(part.Name, "D", out var id) || id == Guid.Empty || !ids.Add(id) ||
                    name.Length is < 1 or > 255 || name.Any(char.IsControl) ||
                    !policy.Accepts(Path.GetExtension(name).TrimStart('.').ToLowerInvariant(), part.Length))
                    return Results.BadRequest(new { error = "Invalid attachment or unsupported file type." });
                using var content = new MemoryStream((int)part.Length);
                await part.CopyToAsync(content, ct);
                documents.Add(AttachmentDocument.Read(new(id, name, content.ToArray())));
            }
            if (documents.Sum(document => document.Pages) > 50)
                return Results.BadRequest(new { error = "A turn can analyze up to 50 PDF pages across all attachments." });
            return await HostedExecutionEndpoints.ExecuteTurn(envelope.Turn, ctx, execution, new(documents), ct);
        }
        catch (Exception error) when (error is InvalidDataException or JsonException or FormatException or
            System.Xml.XmlException or System.Text.DecoderFallbackException or MalformedLineException or ArgumentException)
        {
            return Results.BadRequest(new { error = error is InvalidDataException && error.Message.Length <= 200
                ? error.Message : "A file could not be read." });
        }
    }
}

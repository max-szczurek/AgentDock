using AgentDock.Core.Data;
using AgentDock.Core.Runtime;
using AgentDock.Core.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AgentDock.Web.Widget;

internal static class ManagedAttachmentEndpoints
{
    internal static void Map(RouteGroupBuilder group, string conversationPath)
    {
        group.MapPost(conversationPath + "/attachments", Upload)
            .WithMetadata(new RequestSizeLimitAttribute(11 * AttachmentPolicy.MiB));
        group.MapGet(conversationPath + "/attachments/{file:guid}", Status);
        group.MapGet(conversationPath + "/attachments/{file:guid}/content", Content);
        group.MapDelete(conversationPath + "/attachments/{file:guid}", Delete);
    }

    private static async Task<IResult> Upload(Guid id, HttpContext ctx, IConversationService conversations,
        AgentDockDbContext db, ManagedAttachments attachments, AttachmentBlobs storage, CancellationToken ct)
    {
        var chat = await conversations.GetOwnedAsync(ctx.Session(), id, ct);
        if (chat is null) return Results.NotFound();
        var agent = await db.Agents.AsNoTracking().SingleAsync(agent => agent.Id == chat.AgentId, ct);
        var policy = (AgentLimits.FromJson(agent.LimitsJson).Attachments ?? new()).Narrow(null);
        if (!storage.Enabled || !policy.Enabled) return Results.StatusCode(403);
        if (!ctx.Request.HasFormContentType) return Results.StatusCode(415);
        ChatAttachment? row = null;
        try
        {
            var body = await ctx.Request.ReadFormAsync(ct);
            if (body.Files.Count != 1) return Results.BadRequest(new { error = "Choose one attachment." });
            var file = body.Files[0];
            var name = Path.GetFileName(file.FileName.Replace('\\', '/'));
            var kind = Path.GetExtension(name).TrimStart('.').ToLowerInvariant();
            if (name.Length is < 1 or > 255 || name.Any(char.IsControl) || !policy.Accepts(kind, file.Length))
                return Results.BadRequest(new { error = "This file type or size is outside the agent’s policy." });
            row = await attachments.Reserve(chat, name, kind, file.Length, ct);
            await using var source = file.OpenReadStream();
            await storage.Upload(row.Id, source, ct);
            return Results.Json(ManagedAttachments.View(row), statusCode: 201);
        }
        catch (InvalidDataException ex) { return Results.BadRequest(new { error = ex.Message }); }
        catch (Exception)
        {
            if (row is not null) await attachments.Delete(chat, row.Id, CancellationToken.None);
            throw;
        }
    }

    private static async Task<IResult> Status(Guid id, Guid file, HttpContext ctx, IConversationService conversations,
        ManagedAttachments attachments, AttachmentBlobs storage, CancellationToken ct)
    {
        var chat = await conversations.GetOwnedAsync(ctx.Session(), id, ct);
        if (chat is null || !storage.Enabled || await attachments.Get(chat, file, ct) is null) return Results.NotFound();
        ctx.Response.Headers.CacheControl = "no-store";
        return Results.Ok(new { status = await storage.Scan(file, ct) });
    }

    private static async Task<IResult> Content(Guid id, Guid file, HttpContext ctx, IConversationService conversations,
        ManagedAttachments attachments, AttachmentBlobs storage, CancellationToken ct)
    {
        var chat = await conversations.GetOwnedAsync(ctx.Session(), id, ct);
        if (chat is null || await attachments.Get(chat, file, ct) is not { } row) return Results.NotFound();
        ctx.Response.Headers.CacheControl = "no-store";
        ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
        try { return Results.File(await storage.Open(row, ct), "application/octet-stream", row.Name); }
        catch (InvalidDataException) { return Results.NotFound(); }
    }

    private static async Task<IResult> Delete(Guid id, Guid file, HttpContext ctx, IConversationService conversations,
        ManagedAttachments attachments, CancellationToken ct)
    {
        var chat = await conversations.GetOwnedAsync(ctx.Session(), id, ct);
        return chat is not null && await attachments.Delete(chat, file, ct) ? Results.NoContent() : Results.NotFound();
    }
}

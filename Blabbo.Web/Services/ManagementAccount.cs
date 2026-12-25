using System.Text.Json;
using Blabbo.Core.Data;
using Blabbo.Core.Models;
using Blabbo.Core.Runtime;
using Blabbo.Core.Services;
using Microsoft.EntityFrameworkCore;

namespace Blabbo.Web.Services;

internal static partial class ManagementHosted
{
    private sealed record ProviderInput(string ApiKey);

    private sealed partial class Request
    {
        private IAnthropicCredentialService Provider => ctx.RequestServices.GetRequiredService<IAnthropicCredentialService>();

        private Task<ProviderCredential?> ActiveAsync() => db.ProviderCredentials.AsNoTracking()
            .SingleOrDefaultAsync(p => p.AccountId == owner && p.Provider == "Anthropic" && p.ReplacedUtc == null, ct);

        private string ProviderTag(ProviderCredential? active) => Tag(new { owner, active = active?.Id });

        public async Task<IResult> ProviderAsync()
        {
            var active = await ActiveAsync();
            ctx.Response.Headers.ETag = ProviderTag(active);
            var snapshot = active == null ? null : await db.ModelCatalogSnapshots.AsNoTracking()
                .SingleOrDefaultAsync(s => s.ProviderCredentialId == active.Id, ct);
            return Results.Ok(new
            {
                provider = "Anthropic", configured = active != null, status = active?.Status,
                lastVerifiedUtc = active?.LastVerifiedUtc, fetchedUtc = snapshot?.FetchedUtc,
                models = snapshot == null ? [] : JsonSerializer.Deserialize<ModelInfoDto[]>(snapshot.ModelsJson, JsonSerializerOptions.Web)
            });
        }

        private async Task<IResult?> PrepareAccountWriteAsync(string op, Guid? id, string match, ReadOnlyMemory<byte> body)
        {
            if (op == "test-search")
            {
                var agent = await ctx.RequestServices.GetRequiredService<ManagementAgents>().GetAsync(owner, id!.Value, ct);
                if (agent == null) return Error(404, "not_found");
                return match == agent.Tag ? null : Error(412, "stale_revision");
            }
            var active = await ActiveAsync();
            if (match != ProviderTag(active)) return Error(412, "stale_revision");
            if (op == "provider.save")
            {
                var input = ManagementJson.Parse<ProviderInput>(body.Span);
                if (input.ApiKey.Length > 4096) return Error(422, "invalid_provider_key");
                var saved = await Provider.SaveKeyAsync(owner, input.ApiKey, ct);
                if (!saved.Success) return Error(422, "invalid_provider_key");
            }
            else if (active == null) return Error(404, "not_found");
            else if (op == "provider.remove") await Provider.RemoveAsync(owner, ct);
            return null;
        }

        private async Task<IResult> ProbeAsync() =>
            Results.Ok(await ctx.RequestServices.GetRequiredService<IWebSearchProbe>().RunAsync(owner, ct));

        private async Task<IResult> RefreshAsync()
        {
            var result = await Provider.GetCatalogAsync(owner, true, ct);
            return Results.Ok(new { result.Available, result.FromSnapshot, result.FetchedUtc, result.Models });
        }

        public async Task<IResult> TranscriptsAsync(Guid agent, Guid? conversation, int page, int size)
        {
            if (page is < 1 or > 1000000 || size is < 1 or > 100) return Error(400, "invalid_page");
            if (!await db.Agents.AnyAsync(a => a.AccountId == owner && a.Id == agent && a.DraftOfId == null && a.DeletedUtc == null, ct))
                return Error(404, "not_found");
            var revisions = db.Agents.Where(a => a.AccountId == owner && (a.Id == agent || a.DraftOfId == agent)).Select(a => a.Id);
            var chats = db.Conversations.AsNoTracking().Where(c => c.AccountId == owner && revisions.Contains(c.AgentId) && c.DeletedUtc == null);
            var offset = (page - 1) * size;
            if (conversation == null)
            {
                var items = await chats.OrderByDescending(c => c.UpdatedUtc).ThenBy(c => c.Id).Skip(offset).Take(size)
                    .Select(c => new { c.Id, c.Title, c.UpdatedUtc, c.MessageCount, preview = db.VisitorSessions.Any(s =>
                        s.AccountId == owner && s.Id == c.VisitorSessionId && s.Mode == "Preview") }).ToArrayAsync(ct);
                return Results.Ok(new { total = await chats.CountAsync(ct), items });
            }
            if (!await chats.AnyAsync(c => c.Id == conversation, ct)) return Error(404, "not_found");
            // Return only the text shown in the owner console, never raw model blocks or tool I/O.
            var messages = db.ConversationMessages.AsNoTracking().Where(m => m.AccountId == owner &&
                m.ConversationId == conversation && m.DisplayText != "" && (m.Role == "assistant" || m.Role == "user"));
            return Results.Ok(new
            {
                total = await messages.CountAsync(ct),
                items = await messages.OrderBy(m => m.Sequence).Skip(offset).Take(size)
                    .Select(m => new { m.Sequence, m.Role, text = m.DisplayText }).ToArrayAsync(ct)
            });
        }
    }
}

using System.Data;
using System.Text.Json;
using System.Text.Json.Nodes;
using Blabbo.Core.Data;
using Blabbo.Core.Services;
using Microsoft.EntityFrameworkCore;

namespace Blabbo.Web.Help;

// The model can describe an edit. It cannot address an account, select an agent,
// decide a proposal, publish, or dispatch a management tool.
internal sealed record DraftProposal(Guid Owner, string Version, JsonElement Patch, DraftProposal.Review Card)
{
    internal sealed record Change(string Field, string Before, string After);
    internal sealed record Review(Guid Id, Guid AgentId, string AgentName, DateTimeOffset Expires, Change[] Changes);

    private static readonly Dictionary<string, (string Label, string Type)> Fields = new()
    {
        ["name"] = ("Agent name", "string"),
        ["maxOutputTokens"] = ("Max output tokens", "integer"),
        ["defaultModel"] = ("Default model family", "string"),
        ["showModelSelector"] = ("Let visitors choose a model", "boolean"),
        ["lockModelFamily"] = ("Use only the default model family", "boolean"),
        ["appearance.title"] = ("Widget title", "string"),
        ["appearance.welcomeMessage"] = ("Welcome message", "string"),
        ["appearance.placeholder"] = ("Message placeholder", "string"),
        ["appearance.primaryColor"] = ("Primary color", "string"),
        ["appearance.textOnPrimary"] = ("Text on primary", "string"),
        ["appearance.panelBackground"] = ("Panel background", "string"),
        ["appearance.position"] = ("Launcher position", "string"),
        ["appearance.iconPreset"] = ("Launcher icon", "string"),
        ["appearance.panelWidth"] = ("Panel width (px)", "integer"),
        ["appearance.panelHeight"] = ("Panel height (px)", "integer"),
        ["limits.turnsPerSessionPerHour"] = ("Turns per session per hour", "integer"),
        ["limits.turnsPerIpPerHour"] = ("Turns per IP per hour", "integer"),
        ["limits.turnsPerDay"] = ("Turns per day", "integer"),
        ["limits.maxMessageChars"] = ("Max characters per message", "integer")
    };

    internal static JsonObject Tool()
    {
        var props = new JsonObject();
        foreach (var (key, field) in Fields)
            props[key] = new JsonObject { ["type"] = field.Type, ["description"] = field.Label };
        return new JsonObject
        {
            ["name"] = "propose_draft",
            ["description"] = "Prepare one private draft review for an explicitly requested edit. Only include changed keys. Use literal dotted property names. Colors #RRGGBB, position bottom-left or bottom-right, icon chat/sparkle/help, defaultModel haiku/sonnet/opus within allowed families. Never executes a change.",
            ["input_schema"] = new JsonObject { ["type"] = "object", ["properties"] = props, ["additionalProperties"] = false }
        };
    }

    private static JsonObject Values(AgentInput input) => new()
    {
        ["name"] = input.Name, ["defaultModel"] = input.DefaultModelFamily.ToString().ToLowerInvariant(),
        ["maxOutputTokens"] = input.MaxOutputTokens, ["showModelSelector"] = input.ShowModelSelector,
        ["lockModelFamily"] = input.LockModelFamily,
        ["appearance"] = JsonSerializer.SerializeToNode(input.Appearance, JsonSerializerOptions.Web),
        ["limits"] = JsonSerializer.SerializeToNode(input.Limits, JsonSerializerOptions.Web)
    };

    internal static DraftProposal? Create(Agent root, Agent working, JsonObject block, DateTimeOffset now)
    {
        if (block["name"]?.ToString() != "propose_draft" || block["input"] is not JsonObject args ||
            args.Count is < 1 or > 10) return null;
        var patch = new JsonObject();
        foreach (var (path, value) in args)
        {
            if (!Fields.TryGetValue(path, out var field) || value is not JsonValue scalar) return null;
            if (field.Type == "integer" && !scalar.TryGetValue<int>(out _) ||
                field.Type == "boolean" && !scalar.TryGetValue<bool>(out _) ||
                field.Type == "string" && (!scalar.TryGetValue<string>(out var text) || text.Length > 500 ||
                    text.Any(c => char.IsControl(c) && c != '\n' || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format)))
                return null;
            if (path == "defaultModel" && scalar.ToString() is not ("haiku" or "sonnet" or "opus")) return null;
            var parts = path.Split('.');
            var parent = parts.Length == 1 ? patch : (patch[parts[0]] ??= new JsonObject()).AsObject();
            parent[parts[^1]] = scalar.DeepClone();
        }
        var json = JsonSerializer.SerializeToElement(patch);
        var before = AgentService.ToInput(working);
        var after = Apply(working, json);
        if (AgentService.Validate(after, out _, out _).Count != 0) return null;
        var oldValues = Values(before);
        var newValues = Values(after);
        var changes = new List<Change>();
        foreach (var (path, field) in Fields)
        {
            string Get(JsonObject source) => path.Split('.').Aggregate((JsonNode)source, (n, key) => n[key]!).ToString();
            string old = Get(oldValues), next = Get(newValues);
            if (old != next) changes.Add(new(field.Label, old, next));
        }
        return changes.Count == 0 ? null : new(root.AccountId, AgentDetail.VersionTag(working, root), json,
            new(Guid.NewGuid(), root.Id, root.Name, now.AddMinutes(10), changes.ToArray()));
    }

    private static AgentInput Apply(Agent working, JsonElement patch)
    {
        var input = AgentSettingsPatch.Apply(AgentService.ToInput(working), patch);
        input.Name = input.Name.Trim();
        return input;
    }

    internal async Task<IResult> SaveAsync(BlabboDbContext db, AgentDraftService drafts, string user,
        TimeProvider clock, CancellationToken ct)
    {
        var id = Card.AgentId;
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        if (db.Database.IsSqlServer())
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT Id FROM dbo.Agent WITH (UPDLOCK) WHERE Id={id} AND AccountId={Owner}", ct);
        if (!await db.Accounts.AnyAsync(a => a.Id == Owner && a.OwnerUserId == user && a.Status == "Active", ct))
            return Results.StatusCode(403);
        var root = await db.Agents.AsNoTracking().Include(a => a.Origins).SingleOrDefaultAsync(a =>
            a.Id == id && a.AccountId == Owner && a.DeletedUtc == null && a.DraftOfId == null, ct);
        if (root == null) return Results.NotFound();
        var working = await drafts.FindAsync(Owner, id, ct) ?? root;
        if (Card.Expires <= clock.GetUtcNow() || Version != AgentDetail.VersionTag(working, root))
            return Results.StatusCode(412);

        var result = await drafts.SaveAsync(Owner, id, Apply(working, Patch), ct, user);
        if (!result.Success) return Results.StatusCode(result.Conflict ? 412 : 422);
        db.ManagementEvents.Add(new ManagementEvent { AccountId = Owner, ActorId = user, ResourceId = id,
            CreatedUtc = clock.GetUtcNow().UtcDateTime, Operation = "help.draft.approved", RequestId = Card.Id });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(new { saved = true });
    }
}

using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Blabbo.Core.Models;

namespace Blabbo.Core.Services;

/// <summary>Apply only editor fields. Arrays replace, nested objects merge, and the caller owns the revision.</summary>
public static class AgentSettingsPatch
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter<ModelFamily>(JsonNamingPolicy.CamelCase, allowIntegerValues: false) }
    };

    public static AgentInput Apply(AgentInput current, JsonElement patch)
    {
        var target = JsonSerializer.SerializeToNode(current, Json)!.AsObject();
        Merge(target, patch, true);
        var result = target.Deserialize<AgentInput>(Json)!;
        result.Appearance = result.Appearance with { Title = result.Appearance.Title.Trim() };
        return result;
    }

    private static void Merge(JsonObject target, JsonElement patch, bool root)
    {
        if (patch.ValueKind != JsonValueKind.Object) throw new JsonException();
        var seen = new HashSet<string>();
        foreach (var field in patch.EnumerateObject())
        {
            if (root && field.Name is not ("name" or "description" or "systemPrompt" or "defaultModel"
                or "pinnedModelId" or "lockModelFamily" or "showModelSelector" or "allowedModelFamilies"
                or "maxOutputTokens" or "appearance" or "limits" or "origins" or "allowExternalSessionId"
                or "webSearchEnabled" or "webSearchMaxUses" or "webSearchDomainMode" or "webSearchDomains"))
                throw new JsonException();
            var name = root && field.Name == "defaultModel" ? "defaultModelFamily" : field.Name;
            if (!seen.Add(name) || !target.TryGetPropertyValue(name, out var original)) throw new JsonException();
            if (original is JsonObject child)
            {
                Merge(child, field.Value, false);
                continue;
            }
            if (field.Value.ValueKind == JsonValueKind.Null && name is not ("description" or "pinnedModelId"))
                throw new JsonException();
            if (original is JsonArray && (field.Value.ValueKind != JsonValueKind.Array ||
                field.Value.EnumerateArray().Any(x => x.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(x.GetString()))))
                throw new JsonException();
            target[name] = JsonNode.Parse(field.Value.GetRawText());
        }
        if (seen.Count == 0) throw new JsonException();
    }
}

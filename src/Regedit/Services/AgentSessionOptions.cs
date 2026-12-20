// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.Text.Json;

namespace JPSoftworks.Regedit.Services;

internal sealed record AgentChoice(string Id, string Name, string? Detail = null)
{
    public override string ToString() => this.Detail is { Length: > 0 } ? $"{this.Name} ({this.Detail})" : this.Name;
}

internal sealed record AgentSessionOptions(string ConfigId, string? CurrentId, AgentChoice[] Choices, string? LegacyMethod = null)
{
    internal AgentChoice? Current => this.Find(this.CurrentId);

    internal AgentChoice? Find(string? id) => Array.Find(this.Choices, choice => choice.Id == id);

    internal AgentChoice? InitialModelToSet(string? preferredId, AgentProviderSettings settings, bool confirmReportedModel)
    {
        var model = this.Find(preferredId) ?? this.Find(settings.Model) ?? this.Find(settings.LastModelId);
        if (confirmReportedModel)
        {
            return model ?? this.Current;
        }

        return model?.Id != this.CurrentId ? model : null;
    }

    internal static AgentSessionOptions? Read(JsonElement result, string category = "model")
    {
        var propertyName = category == "thought_level" ? "reasoning_effort" : category;
        foreach (var option in ReadArray(result, "configOptions"))
        {
            if (ReadText(option, "type") != "select"
                || ReadText(option, "id") is not { Length: > 0 } id
                || (ReadText(option, "category") != category && id != propertyName && id != category))
            {
                continue;
            }

            var choices = ReadArray(option, "options")
                .SelectMany(item => item.TryGetProperty("options", out _) ? ReadArray(item, "options") : new[] { item })
                .Select(item => ReadChoice(item, "value")).OfType<AgentChoice>().DistinctBy(choice => choice.Id).ToArray();
            return new AgentSessionOptions(id, ReadText(option, "currentValue"), choices);
        }

        return category switch
        {
            "model" => ReadLegacy(result, "models", "availableModels", "modelId", "currentModelId", "session/set_model"),
            "mode" => ReadLegacy(result, "modes", "availableModes", "id", "currentModeId", "session/set_mode"),
            _ => null
        };
    }

    internal static string? ReadUnavailableModel(string message)
    {
        const string prefix = "Model \"";
        const string suffix = "\" is not available.";
        message = message.Trim();
        if (message.StartsWith("Error: Execution failed: ", StringComparison.Ordinal))
        {
            message = message["Error: Execution failed: ".Length..];
        }
        else if (message.StartsWith("Execution failed: ", StringComparison.Ordinal))
        {
            message = message["Execution failed: ".Length..];
        }

        return message.Length > prefix.Length + suffix.Length
               && message.StartsWith(prefix, StringComparison.Ordinal)
               && message.EndsWith(suffix, StringComparison.Ordinal)
            ? message[prefix.Length..^suffix.Length]
            : null;
    }

    private static AgentSessionOptions? ReadLegacy(
        JsonElement element,
        string property,
        string items,
        string id,
        string current,
        string method)
    {
        if (element.ValueKind != JsonValueKind.Object
            || !element.TryGetProperty(property, out var state)
            || state.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        return new AgentSessionOptions(
            id == "id" ? "modeId" : id, ReadText(state, current),
            ReadArray(state, items).Select(item => ReadChoice(item, id)).OfType<AgentChoice>().DistinctBy(choice => choice.Id).ToArray(),
            method);
    }

    private static AgentChoice? ReadChoice(JsonElement choice, string property)
    {
        if (ReadText(choice, property) is not { Length: > 0 } id)
        {
            return null;
        }

        var name = ReadText(choice, "name");
        choice.TryGetProperty("_meta", out var meta);
        return ReadText(meta, "copilotEnablement") is null or "enabled"
            ? new AgentChoice(id, string.IsNullOrWhiteSpace(name) ? id : name, ReadText(meta, "copilotUsage"))
            : null;
    }

    private static IEnumerable<JsonElement> ReadArray(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(property, out var value)
        && value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.Object)
            : Array.Empty<JsonElement>();

    internal static string? ReadText(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(property, out var value)
        && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}

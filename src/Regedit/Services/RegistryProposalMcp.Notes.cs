// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.Text.Json;
using System.Text.Json.Nodes;
using JPSoftworks.Regedit.Core.Import;
using JPSoftworks.Regedit.Core.Registry;
using JPSoftworks.Regedit.Core.Workspaces;

namespace JPSoftworks.Regedit.Services;

internal sealed partial class RegistryProposalMcp
{
    private const int NotesPageSize = 12;
    private const int NoteTextPageLength = 2048;

    private static JsonObject ReadNotes(JsonElement arguments, Turn turn)
    {
        CheckProperties(arguments, "key", "valueName", "offset", "textOffset");
        var notes = GetNotes(turn);
        var key = ResolveNotesKey(GetArgument(arguments, "key"), turn);
        var name = ReadOptionalValueName(arguments);
        var matching = notes.Where(note => note.AppliesAt(key)
                                           && (name is null || string.Equals(note.ValueName, name, StringComparison.OrdinalIgnoreCase)));
        return DescribeNotes(matching, turn, ReadOffset(arguments), ReadOffset(arguments, "textOffset"));
    }

    private static JsonObject SearchNotes(JsonElement arguments, Turn turn)
    {
        CheckProperties(arguments, "query", "key", "offset");
        var notes = GetNotes(turn);
        if (GetArgument(arguments, "query") is not { ValueKind: JsonValueKind.String } text
            || text.GetString()?.Trim() is not { Length: > 0 and <= 256 } query)
        {
            throw new ArgumentException("Enter a note search query of 1 to 256 characters.");
        }

        var descriptor = GetArgument(arguments, "key");
        if (descriptor.ValueKind != JsonValueKind.Undefined)
        {
            var key = ResolveNotesKey(descriptor, turn);
            notes = turn.ProposalTarget is { } selected && key.IsAtOrBelow(selected)
                ? notes.Where(note => note.Location.IsAtOrBelow(key))
                : notes.Where(note => note.Matches(key));
        }

        const StringComparison comparison = StringComparison.OrdinalIgnoreCase;
        return DescribeNotes(
            notes.Where(note =>
                note.Text.Contains(query, comparison)
                || note.Location.Path.Contains(query, comparison)
                || note.ValueName?.Contains(query, comparison) == true), turn, ReadOffset(arguments), textOffset: 0, query);
    }

    private static JsonObject DraftNote(JsonElement arguments, Turn turn)
    {
        CheckProperties(arguments, "key", "valueName", "text", "replace");
        var notes = GetNotes(turn);
        var selected = turn.ProposalTarget ?? throw new UnauthorizedAccessException("Select a current-user branch to draft a note.");
        var key = ResolveNotesKey(GetArgument(arguments, "key"), turn, allowAttachment: false);
        var text = GetArgument(arguments, "text");
        if (text.ValueKind != JsonValueKind.String
            || text.GetString() is not { Length: > 0 and <= AgentNoteDraft.MaximumDraftLength } body
            || string.IsNullOrWhiteSpace(body))
        {
            throw new ArgumentException($"Write a note of 1 to {AgentNoteDraft.MaximumDraftLength} characters.");
        }

        var replace = GetArgument(arguments, "replace");
        var proposed = new KeyNote(key, body) { ValueName = ReadOptionalValueName(arguments) };
        var original = notes.FirstOrDefault(proposed.HasSameTarget);
        var draft = new AgentNoteDraft(
            proposed, AgentNoteDraft.Hash(original?.Text), replace.ValueKind != JsonValueKind.Undefined && replace.GetBoolean(), selected);
        draft.Validate();
        turn.Token.ThrowIfCancellationRequested();
        if (Interlocked.CompareExchange(ref turn.NoteDraft, draft, null) is not null)
        {
            throw new InvalidOperationException("This turn already has a note draft for review.");
        }

        turn.AddReference(key);
        return ToolResult("Prepared a note draft. The user can review and save it in Registry Editor.");
    }

    private static IEnumerable<KeyNote> GetNotes(Turn turn) =>
        turn.Notes ?? throw new UnauthorizedAccessException("Enable Use registry notes in the chat's Context menu.");

    private static RegistryLocation ResolveNotesKey(JsonElement descriptor, Turn turn, bool allowAttachment = true)
    {
        var key = ResolveKey(descriptor, turn.ProposalTarget);
        if (RegistryProposal.SupportsReadTarget(key)
            && (turn.ProposalTarget is { } selected && key.IsAtOrBelow(selected)
                || allowAttachment && turn.AttachedKeys.Any(attachment => key.IsSameLocation(attachment.Key))))
        {
            return key;
        }

        throw new UnauthorizedAccessException("Choose a key in the selected notes branch or an exact attachment for reading notes.");
    }

    private static string? ReadOptionalValueName(JsonElement arguments)
    {
        var name = GetArgument(arguments, "valueName");
        return name.ValueKind == JsonValueKind.Undefined ? null : name.GetString();
    }

    private static JsonObject DescribeNotes(IEnumerable<KeyNote> notes, Turn turn, int offset, int textOffset, string? query = null)
    {
        var page = notes.OrderBy(note => note.Location.Address, StringComparer.OrdinalIgnoreCase)
            .ThenBy(note => note.ValueName, StringComparer.OrdinalIgnoreCase).ThenBy(note => note.MatchRule is not null).Skip(offset)
            .Take(NotesPageSize + 1).ToArray();
        var items = new JsonArray();
        foreach (var note in page.Take(NotesPageSize))
        {
            turn.Token.ThrowIfCancellationRequested();
            var start = query is null
                ? Math.Min(textOffset, note.Text.Length)
                : Math.Max(0, note.Text.IndexOf(query, StringComparison.OrdinalIgnoreCase) - 120);
            var length = Math.Min(NoteTextPageLength, note.Text.Length - start);
            var item = new JsonObject
            {
                ["key"] = DescribeKey(note.Location),
                ["valueName"] = note.ValueName,
                ["text"] = note.Text.Substring(start, length),
                ["textOffset"] = start
            };
            if (note.MatchRule is { } rule)
            {
                item["matchingRule"] = new JsonObject
                {
                    ["type"] = rule.Type is { } type ? RegistryValue.FormatType(type) : null, ["byteLength"] = rule.ByteLength
                };
            }

            if (start + length < note.Text.Length)
            {
                item["nextTextOffset"] = start + length;
            }

            items.Add((JsonNode)item);
            turn.AddReference(note.Location);
        }

        var result = new JsonObject { ["notes"] = items };
        if (page.Length > NotesPageSize)
        {
            result["nextOffset"] = offset + NotesPageSize;
        }

        return ToolResult(result.ToJsonString());
    }
}

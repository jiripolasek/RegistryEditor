// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.Globalization;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using JPSoftworks.Regedit.Core.Import;
using JPSoftworks.Regedit.Core.Registry;
using JPSoftworks.Regedit.Core.Workspaces;
using Microsoft.Win32;

namespace JPSoftworks.Regedit.Services;

internal sealed record RegistryReadScope(RegistryLocation Key, bool IncludeSubkeys = false, bool IncludeBothViews = false)
{
    internal RegistryLocation[] KeyViews => this.IncludeBothViews
        ? [this.Key, this.Key with { View = this.Key.View == RegistryView.Registry32 ? RegistryView.Registry64 : RegistryView.Registry32 }]
        : [this.Key];

    internal bool Covers(RegistryLocation key, bool includeSubkeys = false)
    {
        if (this.IncludeBothViews)
        {
            key = key with { View = this.Key.View };
        }

        return this.IncludeSubkeys ? key.IsAtOrBelow(this.Key) : !includeSubkeys && key.IsSameLocation(this.Key);
    }

    internal bool Covers(RegistryReadScope scope) =>
        (!scope.IncludeBothViews || this.IncludeBothViews) && this.Covers(scope.Key, scope.IncludeSubkeys);
}

internal sealed record RegistryReadDecision(RegistryReadScope[] Grants, bool Remember = false)
{
    internal static RegistryReadDecision Deny { get; } = new([]);
}

internal sealed record RegistryReadRequest(RegistryReadScope[] Scopes, string Reason, RegistryLocation[] KeyOnly)
{
    internal TaskCompletionSource<RegistryReadDecision> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal bool CanIncludeSubkeys(RegistryLocation key) => !this.KeyOnly.Any(key.IsSameLocation);

    internal RegistryReadScope[] ApprovedGrants(RegistryReadDecision decision) => decision.Grants
        .Where(grant => this.Scopes.Any(scope => grant.Key.IsSameLocation(scope.Key))
                        && (!grant.IncludeSubkeys || this.CanIncludeSubkeys(grant.Key)))
        .Select(grant => grant with { IncludeBothViews = true }).ToArray();
}

internal sealed partial class RegistryProposalMcp(
    RegistryService registry,
    Func<RegistryLocation, int, CancellationToken, RegistryProposal.ValuePage> readValues)
{
    internal const string Name = "regedit";

    private const string ToolList = """
                                    {
                                      "tools": [
                                        {
                                          "name": "request_registry_access",
                                          "description": "Ask for local registry read access in a single batch of paths and numeric views. Approval covers both views of each approved path. Set includeSubkeys to true when the task needs the entire branch, including when summarizing a key and its contents. Default scope is the key itself and listing its immediate subkey names. The user can change or skip each scope. Use the returned allowed scopes for subsequent reads.",
                                          "annotations": { "readOnlyHint": false, "destructiveHint": false, "openWorldHint": false },
                                          "inputSchema": {
                                            "type": "object",
                                            "properties": {
                                              "reason": { "type": "string", "minLength": 1, "maxLength": 200 },
                                              "keys": {
                                                "type": "array", "minItems": 1, "maxItems": 16,
                                                "items": { "type": "object", "properties": { "path": { "type": "string" }, "view": { "enum": [32, 64] }, "includeSubkeys": { "type": "boolean" } }, "required": ["path", "view"], "additionalProperties": false }
                                              }
                                            },
                                            "required": ["keys", "reason"], "additionalProperties": false
                                          }
                                        },
                                        {
                                          "name": "read_key",
                                          "description": "Read values at a local key in the chat's registry scope. Omit key to read the selected key, or pass an exact path and numeric view. sharedAcrossViews means both views access the same values. Only reads in proposalView can supply values for proposals. canPropose does not check Windows write permissions. Pass nextOffset as offset for the next page. Native symbolic-link keys are skipped. A REG_LINK value in a successful read is stored data on an ordinary key. Values marked dataOmitted have metadata only. REG_MULTI_SZ data is an array and numbers are decimal unless dataFormat is hex.",
                                          "annotations": { "readOnlyHint": true, "openWorldHint": false },
                                          "inputSchema": {
                                            "type": "object",
                                            "properties": {
                                              "offset": { "type": "integer", "minimum": 0 },
                                              "key": { "type": "object", "properties": { "path": { "type": "string" }, "view": { "enum": [32, 64] } }, "additionalProperties": false }
                                            },
                                            "additionalProperties": false
                                          }
                                        },
                                        {
                                          "name": "list_subkeys",
                                          "description": "List immediate subkey names of a local key in the chat's registry scope. To open those subkeys, use a branch in scope or the entire local registry if the user enabled it. Pass nextOffset as offset for the next page.",
                                          "annotations": { "readOnlyHint": true, "openWorldHint": false },
                                          "inputSchema": {
                                            "type": "object",
                                            "properties": {
                                              "offset": { "type": "integer", "minimum": 0 },
                                              "key": { "type": "object", "properties": { "path": { "type": "string" }, "view": { "enum": [32, 64] } }, "additionalProperties": false }
                                            },
                                            "additionalProperties": false
                                          }
                                        },
                                        {
                                          "name": "search_registry",
                                          "description": "Find key and value names by literal text in a readable branch. Specify its local key path and numeric view, or omit key to use the selected branch if readable. Set includeData to search value data as well. Results indicate incomplete scans.",
                                          "annotations": { "readOnlyHint": true, "openWorldHint": false },
                                          "inputSchema": {
                                            "type": "object",
                                            "properties": {
                                              "query": { "type": "string", "minLength": 1, "maxLength": 256 },
                                              "includeData": { "type": "boolean" },
                                              "key": { "type": "object", "properties": { "path": { "type": "string" }, "view": { "enum": [32, 64] } }, "additionalProperties": false }
                                            },
                                            "required": ["query"],
                                            "additionalProperties": false
                                          }
                                        },
                                        {
                                          "name": "find_anomalies",
                                          "description": "Run Find anomalies in Registry Editor for unusual names, malformed values, missing targets of accessible registry links, and VirtualStore copies. When several keys are available, pass the exact key path and numeric view. A readable branch includes subkeys by default. Set includeSubkeys to false to check one key. Report any truncated, timed out, or skipped checks and unchecked link targets.",
                                          "annotations": { "readOnlyHint": true, "openWorldHint": false },
                                          "inputSchema": {
                                            "type": "object",
                                            "properties": {
                                              "key": { "type": "object", "properties": { "path": { "type": "string" }, "view": { "enum": [32, 64] } }, "additionalProperties": false },
                                              "includeSubkeys": { "type": "boolean" }
                                            },
                                            "additionalProperties": false
                                          }
                                        },
                                        {
                                          "name": "compare_keys",
                                          "description": "Compare the immediate values of two local keys in the chat's registry scope. Omit left to use the selected key, or give each key as a path and numeric view to compare different keys or views.",
                                          "annotations": { "readOnlyHint": true, "openWorldHint": false },
                                          "inputSchema": {
                                            "type": "object",
                                            "properties": {
                                              "left": { "type": "object", "properties": { "path": { "type": "string" }, "view": { "enum": [32, 64] } }, "additionalProperties": false },
                                              "right": { "type": "object", "properties": { "path": { "type": "string" }, "view": { "enum": [32, 64] } }, "additionalProperties": false }
                                            },
                                            "required": ["right"],
                                            "additionalProperties": false
                                          }
                                        },
                                        {
                                          "name": "read_notes",
                                          "description": "Read saved key and value notes in the approved chat scope. Notes require the user's opt-in. Specify a value name to narrow the results. Follow nextOffset for more notes or nextTextOffset to read more of a long note.",
                                          "annotations": { "readOnlyHint": true, "openWorldHint": false },
                                          "inputSchema": {
                                            "type": "object",
                                            "properties": {
                                              "key": { "type": "object", "properties": { "path": { "type": "string" }, "view": { "enum": [32, 64] } }, "additionalProperties": false },
                                              "valueName": { "type": "string" },
                                              "offset": { "type": "integer", "minimum": 0 },
                                              "textOffset": { "type": "integer", "minimum": 0 }
                                            },
                                            "additionalProperties": false
                                          }
                                        },
                                        {
                                          "name": "search_notes",
                                          "description": "Search opted-in saved notes by literal text, key path, or value name. Omit key to search the approved branch and attached keys. Use read_notes to read more of a match.",
                                          "annotations": { "readOnlyHint": true, "openWorldHint": false },
                                          "inputSchema": {
                                            "type": "object",
                                            "properties": {
                                              "query": { "type": "string", "minLength": 1, "maxLength": 256 },
                                              "key": { "type": "object", "properties": { "path": { "type": "string" }, "view": { "enum": [32, 64] } }, "additionalProperties": false },
                                              "offset": { "type": "integer", "minimum": 0 }
                                            },
                                            "required": ["query"],
                                            "additionalProperties": false
                                          }
                                        },
                                        {
                                          "name": "draft_note",
                                          "description": "Prepare a key or value note for user review in the selected branch. A draft can create a note or append to an existing note. Set replace only if the user requests a replacement. Omit valueName for a key note, or use an empty name for the default value. The user saves the draft after review.",
                                          "annotations": { "readOnlyHint": true, "openWorldHint": false },
                                          "inputSchema": {
                                            "type": "object",
                                            "properties": {
                                              "key": { "type": "object", "properties": { "path": { "type": "string" }, "view": { "enum": [32, 64] } }, "additionalProperties": false },
                                              "valueName": { "type": "string" },
                                              "text": { "type": "string", "minLength": 1, "maxLength": 8192 },
                                              "replace": { "type": "boolean" }
                                            },
                                            "required": ["text"],
                                            "additionalProperties": false
                                          }
                                        },
                                        {
                                          "name": "submit_proposal",
                                          "description": "Stage value edits in the selected HKEY_CURRENT_USER branch for review. Each subkey edit needs its exact key path and numeric view from read_key. Use values marked canPropose, exact names and decimal numbers, and preserve the existing type. Include newName to rename the selected key after all value edits.",
                                          "annotations": { "readOnlyHint": true, "openWorldHint": false },
                                          "inputSchema": {
                                            "type": "object",
                                            "properties": {
                                              "reason": { "type": "string", "minLength": 1, "maxLength": 512 },
                                              "newName": { "type": "string", "minLength": 1, "maxLength": 255 },
                                              "edits": {
                                                "type": "array", "minItems": 1, "maxItems": 16,
                                                "items": {
                                                  "type": "object",
                                                  "properties": {
                                                    "name": { "type": "string" }, "data": { "type": "string" },
                                                    "key": { "type": "object", "properties": { "path": { "type": "string" }, "view": { "enum": [32, 64] } }, "required": ["path", "view"], "additionalProperties": false }
                                                  },
                                                  "required": ["name", "data"], "additionalProperties": false
                                                }
                                              }
                                            },
                                            "required": ["reason", "edits"], "additionalProperties": false
                                          }
                                        },
                                        {
                                          "name": "propose_key_rename",
                                          "description": "Prepare a rename-only proposal for the selected local key under HKEY_CURRENT_USER. Supply the new key name only. The key stays under the same parent and can be empty. For a rename with value edits, use submit_proposal with edits and newName together.",
                                          "annotations": { "readOnlyHint": true, "openWorldHint": false },
                                          "inputSchema": {
                                            "type": "object",
                                            "properties": { "newName": { "type": "string", "minLength": 1, "maxLength": 255 } },
                                            "required": ["newName"], "additionalProperties": false
                                          }
                                        }
                                      ]
                                    }
                                    """;

    private static readonly JsonNode ToolCatalog = JsonNode.Parse(ToolList)!;

    private static readonly string[]
        ToolNames = ToolCatalog["tools"]!.AsArray().Select(tool => tool!["name"]!.GetValue<string>()).ToArray();

    private readonly RegistryService _registry = registry;
    private readonly Func<RegistryLocation, int, CancellationToken, RegistryProposal.ValuePage> _readValues = readValues;

    private Turn? _turn;

    internal static string CopilotToolNames { get; } = string.Join(',', ToolNames.Select(tool => $"{Name}-{tool}"));

    internal static string ToolPermissions { get; } = string.Join(',', ToolNames.Select(tool => $"{Name}({tool})"));

    internal bool HasActiveTurn => Volatile.Read(ref this._turn) is { Token.IsCancellationRequested: false };

    internal static bool IsRegeditTool(string? name) =>
        name is not null && ToolNames.Any(tool => name == $"mcp__{Name}__{tool}");

    internal void BeginTurn(
        RegistryLocation? target,
        CancellationToken token,
        AgentAttachment[]? attachedKeys = null,
        IReadOnlyList<KeyNote>? savedNotes = null,
        bool allowFullRegistryRead = false,
        RegistryReadScope[]? grantedScopes = null,
        Func<RegistryReadRequest, Task<RegistryReadDecision>>? requestRead = null)
    {
        var keys = attachedKeys ?? [];
        var grants = grantedScopes ?? [];
        Volatile.Write(
            ref this._turn,
            target is not null || keys.Length > 0 || grants.Length > 0 || allowFullRegistryRead || requestRead is not null
                ? new Turn(target, token, keys, savedNotes, allowFullRegistryRead, grants, requestRead)
                : null);
    }

    internal (RegistryProposal? Proposal, RegistryLocation[] References, AgentNoteDraft? NoteDraft, RegistryReadReport? ReadReport)
        EndTurn()
    {
        var ended = Interlocked.Exchange(ref this._turn, null);
        return ended is null
            ? (null, [], null, null)
            : (Volatile.Read(ref ended.Proposal), ended.GetReferences(), Volatile.Read(ref ended.NoteDraft), ended.GetReadReport());
    }

    internal async Task ServeAsync(NamedPipeServerStream pipe, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            await pipe.WaitForConnectionAsync(token).ConfigureAwait(false);
            try
            {
                using var reader = new StreamReader(pipe, Encoding.UTF8, leaveOpen: true);
                await using var writer = new StreamWriter(pipe, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
                while (await reader.ReadLineAsync(token).ConfigureAwait(false) is { } line)
                {
                    if (await this.HandleAsync(line).ConfigureAwait(false) is { } response)
                    {
                        await writer.WriteLineAsync(response.ToJsonString().AsMemory(), token).ConfigureAwait(false);
                    }
                }
            }
            catch (IOException) when (!token.IsCancellationRequested)
            {
                // An adapter can restart the MCP relay without ending the chat session.
            }

            if (!token.IsCancellationRequested)
            {
                pipe.Disconnect();
            }
        }
    }

    internal async Task<JsonObject?> HandleAsync(string line)
    {
        if (line.Length > 128 * 1024)
        {
            return Error(null, -32600, "The MCP message is too large.");
        }

        JsonNode? id = null;
        try
        {
            using var document = JsonDocument.Parse(line);
            var request = document.RootElement;
            var method = request.GetProperty("method").GetString();
            if (!request.TryGetProperty("id", out var requestId))
            {
                return null;
            }

            id = JsonNode.Parse(requestId.GetRawText());
            JsonNode? result = method switch
            {
                "initialize" => Initialize(request.GetProperty("params").GetProperty("protocolVersion").GetString()),
                "ping" => new JsonObject(),
                "tools/list" => ToolCatalog.DeepClone(),
                "tools/call" => await this.CallToolAsync(request.GetProperty("params")).ConfigureAwait(false),
                _ => null
            };
            return result is null
                ? Error(id, -32601, "Unknown MCP method.")
                : new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result };
        }
        catch (JsonException)
        {
            return Error(id, -32700, "Invalid MCP message.");
        }
        catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException)
        {
            return Error(id, -32602, "Invalid MCP request parameters.");
        }
    }

    private static JsonObject Initialize(string? version) => new()
    {
        ["protocolVersion"] = version is "2024-11-05" or "2025-03-26" or "2025-06-18" ? version : "2025-11-25",
        ["capabilities"] = new JsonObject { ["tools"] = new JsonObject() },
        ["serverInfo"] = new JsonObject { ["name"] = Name, ["version"] = "1.0.0" }
    };

    private async Task<JsonObject> CallToolAsync(JsonElement parameters)
    {
        if (Volatile.Read(ref this._turn) is not { } turn || turn.Token.IsCancellationRequested)
        {
            return ToolResult("There is no active Registry Editor task.", error: true);
        }

        try
        {
            var name = parameters.GetProperty("name").GetString();
            var arguments = GetArgument(parameters, "arguments");
            return name switch
            {
                "request_registry_access" => await RequestReadAsync(arguments, turn).ConfigureAwait(false),
                "read_key" => this.ReadKey(arguments, turn),
                "list_subkeys" => this.ListSubkeys(arguments, turn),
                "search_registry" => this.Search(arguments, turn),
                "find_anomalies" => FindAnomalies(arguments, turn),
                "compare_keys" => this.CompareKeys(arguments, turn),
                "read_notes" => ReadNotes(arguments, turn),
                "search_notes" => SearchNotes(arguments, turn),
                "draft_note" => DraftNote(arguments, turn),
                "submit_proposal" => await this.SubmitAsync(arguments, turn).ConfigureAwait(false),
                "propose_key_rename" => this.ProposeKeyRename(arguments, turn),
                _ => ToolResult("Unknown Registry Editor tool.", error: true)
            };
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or IOException or UnauthorizedAccessException
                                       or System.ComponentModel.Win32Exception or System.Security.SecurityException
                                       or InvalidOperationException or KeyNotFoundException)
        {
            return ToolResult(ex.Message, error: true);
        }
        catch (OperationCanceledException)
        {
            return ToolResult("The Registry Editor task was cancelled.", error: true);
        }
    }

    private static async Task<JsonObject> RequestReadAsync(JsonElement arguments, Turn turn)
    {
        if (turn.RequestRead is not { } ask)
        {
            return ToolResult("Registry access requests are off for this chat. Use the current scope.", error: true);
        }

        CheckProperties(arguments, "keys", "reason");
        var descriptors = GetArgument(arguments, "keys");
        var reason = GetArgument(arguments, "reason").GetString();
        if (descriptors.ValueKind != JsonValueKind.Array
            || descriptors.GetArrayLength() is < 1 or > 16
            || reason is not { Length: > 0 and <= 200 })
        {
            throw new ArgumentException("Supply 1 to 16 local registry keys and a short reason for reading them.");
        }

        reason = string.Concat(reason.Select(c => char.IsControl(c) || char.GetUnicodeCategory(c) == UnicodeCategory.Format ? ' ' : c))
            .Trim();
        if (reason.Length == 0)
        {
            throw new ArgumentException("Supply a short reason for reading these keys.");
        }

        var requested = new List<RegistryReadScope>();
        foreach (var descriptor in descriptors.EnumerateArray())
        {
            CheckProperties(descriptor, "path", "view", "includeSubkeys");
            if (GetArgument(descriptor, "view").ValueKind != JsonValueKind.Number)
            {
                throw new ArgumentException("Specify view 32 or 64 for every requested key.");
            }

            var key = ResolveKey(descriptor, defaultKey: null, includesScope: true);
            if (!RegistryProposal.SupportsReadTarget(key))
            {
                throw new ArgumentException("Request only supported local registry keys.");
            }

            var subkeys = GetArgument(descriptor, "includeSubkeys");
            var includeSubkeys = subkeys.ValueKind != JsonValueKind.Undefined && subkeys.GetBoolean();
            var index = requested.FindIndex(scope => key.IsSameLocation(scope.Key));
            if (index < 0)
            {
                requested.Add(new(key, includeSubkeys));
            }
            else if (includeSubkeys)
            {
                requested[index] = new(key, IncludeSubkeys: true);
            }
        }

        var pendingViews = requested.Where(scope => !CanReadKey(scope.Key, turn, scope.IncludeSubkeys) && !WasDeclined(scope, turn))
            .ToArray();
        if (pendingViews.Length > 0)
        {
            var pending = pendingViews.GroupBy(scope => scope.Key.Path, StringComparer.OrdinalIgnoreCase).Select(group =>
                new RegistryReadScope(group.First().Key, group.Any(scope => scope.IncludeSubkeys), IncludeBothViews: true)).ToArray();
            var keyOnly = pending.Where(scope => WasDeclined(scope with { IncludeSubkeys = true }, turn)).Select(scope => scope.Key)
                .ToArray();
            var request = new RegistryReadRequest(pending, reason, keyOnly);
            var decision = await ask(request).WaitAsync(turn.Token).ConfigureAwait(false);
            turn.Token.ThrowIfCancellationRequested();
            turn.AddGrants(request.ApprovedGrants(decision));
            foreach (var scope in pendingViews.Where(scope => !CanReadKey(scope.Key, turn, scope.IncludeSubkeys)))
            {
                turn.DeclinedReads.Add(scope with { IncludeBothViews = true });
                turn.AddRead(
                    new(
                        scope.Key, RegistryReadOperation.Access, RegistryReadResult.Denied,
                        scope.IncludeSubkeys ? AppStrings.AgentRead_BranchDeclined : AppStrings.AgentRead_RequestDeclined,
                        scope.IncludeSubkeys));
            }
        }

        var allowed = new JsonArray();
        var denied = new JsonArray();
        foreach (var scope in requested)
        {
            if (CanReadKey(scope.Key, turn))
            {
                allowed.Add((JsonNode)DescribeReadScope(new(scope.Key, CanReadKey(scope.Key, turn, includeSubkeys: true))));
            }

            if (!CanReadKey(scope.Key, turn, scope.IncludeSubkeys))
            {
                denied.Add((JsonNode)DescribeReadScope(scope));
            }
        }

        return ToolResult(new JsonObject { ["allowed"] = allowed, ["denied"] = denied }.ToJsonString());
    }

    private JsonObject ReadKey(JsonElement arguments, Turn turn)
    {
        CheckProperties(arguments, "key", "offset");
        var key = ResolveReadableKey(GetArgument(arguments, "key"), turn, RegistryReadOperation.Values);
        var offset = ReadOffset(arguments);
        var page = ReadRegistry(turn, key, RegistryReadOperation.Values, () => this._readValues(key, offset, turn.Token));
        var observed = turn.ObserveProposalValues(key);
        var values = new JsonArray();
        foreach (var snapshot in page.Values)
        {
            turn.Token.ThrowIfCancellationRequested();
            var canPropose = false;
            if (observed is not null && snapshot.Value is { } value && RegistryProposal.CanProposeValue(value))
            {
                observed[value.Name] = value;
                canPropose = true;
            }
            else
            {
                observed?.Remove(snapshot.Name);
            }

            values.Add((JsonNode)DescribeValue(snapshot, canPropose));
        }

        var result = new JsonObject
        {
            ["path"] = key.Path, ["view"] = key.View == RegistryView.Registry32 ? "32-bit" : "64-bit", ["totalValues"] = page.TotalCount
        };
        // WOW64 redirects some HKCU\Software\Classes subtrees. Leave those and other hives unclassified.
        if (key.Hive == RegistryHive.CurrentUser && !key.SubKey.StartsWith(@"Software\Classes\", StringComparison.OrdinalIgnoreCase))
        {
            result["sharedAcrossViews"] = true;
        }

        if (turn.ProposalTarget is { } target && turn.CanProposeValueAt(key with { View = target.View }))
        {
            result["proposalView"] = target.View == RegistryView.Registry32 ? 32 : 64;
        }

        if (page.NextOffset is { } nextOffset)
        {
            result["nextOffset"] = nextOffset;
        }

        if (!key.IsSameLocation(turn.ProposalTarget))
        {
            turn.AddReference(key);
        }

        var omitted = page.Values.Count(snapshot => snapshot.Value is null);
        var detail = PageDetail(
            page.Values.Count, page.TotalCount, offset, page.NextOffset is not null, AppStrings.AgentRead_ValuesReturned);
        turn.AddRead(
            new(
                key, RegistryReadOperation.Values, omitted == 0 ? RegistryReadResult.Succeeded : RegistryReadResult.Incomplete,
                detail + (omitted > 0 ? " " + string.Format(AppStrings.AgentRead_DataUnavailable, omitted) : string.Empty),
                PageOffset: offset));
        result["values"] = values;
        return ToolResult(result.ToJsonString());
    }

    private static int ReadOffset(JsonElement arguments, string propertyName = "offset")
    {
        var value = GetArgument(arguments, propertyName);
        return value.ValueKind == JsonValueKind.Undefined ? 0 :
            value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var offset) && offset >= 0 ? offset :
            throw new ArgumentException($"Pass a nonnegative integer for {propertyName}.");
    }

    internal static JsonObject DescribeValue(RegistryProposal.ValueSnapshot snapshot, bool canPropose)
    {
        var entry = new JsonObject
        {
            ["name"] = snapshot.Name,
            ["type"] = RegistryValue.FormatType(snapshot.Type),
            ["size"] = snapshot.Size,
            ["canPropose"] = canPropose
        };
        if (snapshot.Value is not { } value)
        {
            entry["dataOmitted"] = true;
            return entry;
        }

        var anomaly = value.GetAnomaly();
        switch (value.Type)
        {
            case RegistryValueType.MultiString when anomaly is null:
                var text = Encoding.Unicode.GetString(RegistryValue.TrimUtf16Nulls(value.Data));
                var items = new JsonArray();
                foreach (var item in text.Split('\0', StringSplitOptions.RemoveEmptyEntries))
                {
                    items.Add((JsonNode?)JsonValue.Create(item));
                }

                entry["data"] = items;
                break;
            case RegistryValueType.String or RegistryValueType.ExpandString or RegistryValueType.DWord or RegistryValueType.DWordBigEndian
                or RegistryValueType.QWord when anomaly is null:
                entry["data"] = value.EditText(hex: false);
                break;
            default:
                entry["dataFormat"] = "hex";
                entry["data"] = Convert.ToHexString(value.Data);
                if (anomaly is not null)
                {
                    entry["warning"] = anomaly;
                }

                break;
        }

        return entry;
    }

    private async Task<JsonObject> SubmitAsync(JsonElement arguments, Turn turn)
    {
        if (turn.ProposalTarget is not { } target)
        {
            return ToolResult("Select a supported current-user key to prepare a change proposal.", error: true);
        }

        CheckProperties(arguments, "edits", "reason", "newName");

        var edits = arguments.GetProperty("edits");
        if (edits.GetArrayLength() is < 1 or > RegistryProposal.MaximumEdits)
        {
            return ToolResult($"Propose between 1 and {RegistryProposal.MaximumEdits} edits.", error: true);
        }

        var replacements = new List<RegistryProposal.ValueReplacement>();
        foreach (var edit in edits.EnumerateArray())
        {
            CheckProperties(edit, "name", "data", "key");
            if (edit.GetProperty("name").GetString() is not { } name || edit.GetProperty("data").GetString() is not { } data)
            {
                return ToolResult("Provide one name and new data string per value.", error: true);
            }

            var descriptor = GetArgument(edit, "key");
            if (descriptor.ValueKind != JsonValueKind.Undefined
                && (GetArgument(descriptor, "path").ValueKind != JsonValueKind.String
                    || GetArgument(descriptor, "view").ValueKind != JsonValueKind.Number))
            {
                return ToolResult("Provide the exact path and numeric view in each edit's key argument.", error: true);
            }

            var key = ResolveKey(descriptor, target);
            if (!turn.CanProposeValueAt(key))
            {
                return ToolResult("Propose value edits only in the selected registry branch and view.", error: true);
            }

            if (turn.GetObservedValue(key, name) is not { } before)
            {
                return ToolResult(
                    $"Call read_key for {key.Address} in the selected registry view and use values marked canPropose.", error: true);
            }

            replacements.Add(new(key, before, data));
        }

        var reason = arguments.GetProperty("reason").GetString() ?? string.Empty;
        var proposal = await RegistryProposal.CreateAsync(target, replacements, reason, turn.Token).ConfigureAwait(false);
        if (arguments.TryGetProperty("newName", out var nameArgument))
        {
            var rename = RegistryProposal.ProposeRename(this._registry, target, nameArgument.GetString() ?? string.Empty, turn.Token);
            proposal = proposal.WithRename(rename);
        }

        StageProposal(turn, proposal);
        var changes = proposal.RenameDestination is { } destination
            ? $"{proposal.Edits.Count} value edit(s), followed by renaming {target.Address} to {destination.Address}"
            : $"{proposal.Edits.Count} value edit(s)";
        return ToolResult($"Prepared one proposal for {changes}. The user can review and apply it in Registry Editor.");
    }

    private JsonObject ProposeKeyRename(JsonElement arguments, Turn turn)
    {
        if (turn.ProposalTarget is not { } target)
        {
            return ToolResult("Select a local key under HKEY_CURRENT_USER to propose a rename.", error: true);
        }

        CheckProperties(arguments, "newName");
        var newName = GetArgument(arguments, "newName").GetString() ?? string.Empty;
        var proposal = RegistryProposal.ProposeRename(this._registry, target, newName, turn.Token);
        StageProposal(turn, proposal);
        return ToolResult(
            $"Prepared a proposal to rename {target.Address} to {proposal.RenameDestination!.Address}. Review changes and Apply are in Registry Editor.");
    }

    private static void StageProposal(Turn turn, RegistryProposal proposal)
    {
        turn.Token.ThrowIfCancellationRequested();
        if (Volatile.Read(ref turn.Proposal) is { } previous
            && (previous.Rename is not null && proposal.Rename is null || previous.Edits.Count != 0 && proposal.Edits.Count == 0))
        {
            throw new InvalidOperationException(
                "To stage value edits and a key rename together, call submit_proposal with both edits and newName.");
        }

        Volatile.Write(ref turn.Proposal, proposal);
    }

    private static JsonObject ToolResult(string text, bool error = false) => new()
    {
        ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }), ["isError"] = error
    };

    private static JsonObject Error(JsonNode? id, int code, string message) => new()
    {
        ["jsonrpc"] = "2.0", ["id"] = id, ["error"] = new JsonObject { ["code"] = code, ["message"] = message }
    };

    private sealed class Turn(
        RegistryLocation? target,
        CancellationToken token,
        AgentAttachment[] attachedKeys,
        IReadOnlyList<KeyNote>? savedNotes,
        bool allowFullRegistryRead,
        RegistryReadScope[] grantedScopes,
        Func<RegistryReadRequest, Task<RegistryReadDecision>>? requestRead)
    {
        private readonly Lock _referenceLock = new();
        private readonly List<RegistryLocation> _references = [];
        private readonly List<RegistryReadEntry> _reads = [];
        private readonly Dictionary<string, Dictionary<string, RegistryValue>> _observedValues = new(StringComparer.OrdinalIgnoreCase);
        private bool _readsTruncated;
        internal RegistryProposal? Proposal;
        internal AgentNoteDraft? NoteDraft;

        internal RegistryLocation? DefaultKey { get; } = target ?? attachedKeys.FirstOrDefault()?.Key;

        internal RegistryReadScope[] ContextScopes { get; } =
        [
            .. (target is null ? [] : new[] { SelectedReadScope(target) }),
            .. attachedKeys.Select(attachment => attachment.ReadScope).OfType<RegistryReadScope>()
        ];

        internal RegistryLocation? ProposalTarget { get; } = RegistryProposal.SupportsTarget(target) ? target : null;

        internal AgentAttachment[] AttachedKeys { get; } = attachedKeys;

        internal bool AllowFullRegistryRead { get; } = allowFullRegistryRead;

        internal Func<RegistryReadRequest, Task<RegistryReadDecision>>? RequestRead { get; } = requestRead;

        internal List<RegistryReadScope> GrantedScopes { get; } = [..grantedScopes];

        internal List<RegistryReadScope> DeclinedReads { get; } = [];

        internal KeyNote[]? Notes { get; } = target is not null && RegistryProposal.SupportsTarget(target)
            ? savedNotes?.Where(note => RegistryProposal.SupportsTarget(note.Location)
                                        && (note.Location.IsAtOrBelow(target)
                                            || attachedKeys.Any(attachment => attachment.Key is { } key && note.Matches(key)))).ToArray()
            : null;

        internal CancellationToken Token { get; } = token;

        internal bool CanProposeValueAt(RegistryLocation key) => this.ProposalTarget is { } scope
                                                                 && RegistryProposal.SupportsValueTarget(scope, key)
                                                                 && (key.IsSameLocation(scope) || IncludesSelectedSubkeys(scope));

        internal Dictionary<string, RegistryValue>? ObserveProposalValues(RegistryLocation key)
        {
            if (!this.CanProposeValueAt(key))
            {
                return null;
            }

            if (!this._observedValues.TryGetValue(key.Path, out var values))
            {
                this._observedValues[key.Path] = values = new(StringComparer.OrdinalIgnoreCase);
            }

            return values;
        }

        internal RegistryValue? GetObservedValue(RegistryLocation key, string name) =>
            this._observedValues.TryGetValue(key.Path, out var values) ? values.GetValueOrDefault(name) : null;

        internal void AddGrants(RegistryReadScope[] grants)
        {
            lock (this._referenceLock)
            {
                this.GrantedScopes.AddRange(grants);
            }
        }

        internal void AddReference(RegistryLocation key)
        {
            lock (this._referenceLock)
            {
                if (this._references.Count < MaximumReferences && !this._references.Any(key.IsSameLocation))
                {
                    this._references.Add(key);
                }
            }
        }

        internal RegistryLocation[] GetReferences()
        {
            lock (this._referenceLock)
            {
                return this._references.ToArray();
            }
        }

        internal void AddRead(RegistryReadEntry entry)
        {
            lock (this._referenceLock)
            {
                var index = this._reads.FindIndex(item =>
                    item.Key.IsSameLocation(entry.Key)
                    && item.Operation == entry.Operation
                    && item.IncludeSubkeys == entry.IncludeSubkeys
                    && (item.PageOffset == entry.PageOffset || item.PageOffset is null && entry.PageOffset is not null));
                if (index >= 0)
                {
                    this._reads[index] = entry;
                }
                else if (this._reads.Count < MaximumReferences)
                {
                    this._reads.Add(entry);
                }
                else
                {
                    this._readsTruncated = true;
                }
            }
        }

        internal RegistryReadReport? GetReadReport()
        {
            lock (this._referenceLock)
            {
                if (this._reads.Count == 0)
                {
                    return null;
                }

                var branches = this.ContextScopes.Concat(this.GrantedScopes).Where(scope => scope.IncludeSubkeys)
                    .SelectMany(scope => scope.KeyViews);
                var used = this._reads.Select(read => read.Key).Concat(this._references).ToArray();
                var authorized = branches.Where(branch => used.Any(key => key.IsAtOrBelow(branch))).Distinct()
                    .OrderBy(branch => branch.SubKey.Length).Take(MaximumReferences).ToArray();
                return new(this._reads.ToArray(), this._readsTruncated, authorized, this.AllowFullRegistryRead);
            }
        }
    }
}

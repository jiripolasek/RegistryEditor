// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.Text.Json;
using System.Text.Json.Nodes;
using JPSoftworks.Regedit.Core.Import;
using JPSoftworks.Regedit.Core.Registry;
using JPSoftworks.Regedit.Core.Search;
using Microsoft.Win32;

namespace JPSoftworks.Regedit.Services;

internal enum RegistryReadOperation { Values, Subkeys, Comparison, Search, Anomalies, Access }

internal enum RegistryReadResult { Succeeded, Incomplete, Denied, Unavailable }

internal sealed record RegistryReadEntry(
    RegistryLocation Key,
    RegistryReadOperation Operation,
    RegistryReadResult Result,
    string Detail,
    bool IncludeSubkeys = false,
    int? PageOffset = null);

internal sealed record RegistryReadReport(
    RegistryReadEntry[] Entries,
    bool Truncated,
    RegistryLocation[]? AuthorizedBranches = null,
    bool AllowFullRegistryRead = false);

internal sealed partial class RegistryProposalMcp
{
    internal const int MaximumReferences = 64;
    private const int PageSize = 24;
    private const int MaximumComparisonValues = 128;
    private static readonly TimeSpan ScanTimeout = TimeSpan.FromSeconds(4);

    private JsonObject ListSubkeys(JsonElement arguments, Turn turn)
    {
        CheckProperties(arguments, "key", "offset");
        var key = ResolveReadableKey(GetArgument(arguments, "key"), turn, RegistryReadOperation.Subkeys);
        var offset = ReadOffset(arguments);
        turn.Token.ThrowIfCancellationRequested();
        var children = ReadRegistry(turn, key, RegistryReadOperation.Subkeys, () => this._registry.SubKeys(key))
            .Where(name => name.Length > 0 && !name.Contains('\0')).Select(key.Child).Where(RegistryProposal.SupportsReadTarget).ToArray();
        turn.Token.ThrowIfCancellationRequested();

        var page = children.Skip(offset).Take(PageSize).ToArray();
        var items = new JsonArray();
        foreach (var child in page)
        {
            items.Add((JsonNode)DescribeKey(child));
        }

        if (!key.IsSameLocation(turn.DefaultKey))
        {
            turn.AddReference(key);
        }

        var result = new JsonObject { ["key"] = DescribeKey(key), ["subkeys"] = items, ["totalSubkeys"] = children.Length };
        if (offset < children.Length - page.Length)
        {
            result["nextOffset"] = offset + page.Length;
        }

        turn.AddRead(
            new(
                key, RegistryReadOperation.Subkeys, RegistryReadResult.Succeeded,
                PageDetail(page.Length, children.Length, offset, result["nextOffset"] is not null, AppStrings.AgentRead_NamesReturned),
                PageOffset: offset));
        return ToolResult(result.ToJsonString());
    }

    private JsonObject Search(JsonElement arguments, Turn turn)
    {
        CheckProperties(arguments, "key", "query", "includeData");
        var key = ResolveReadableKey(GetArgument(arguments, "key"), turn, RegistryReadOperation.Search, includeSubkeys: true);
        if (GetArgument(arguments, "query").GetString()?.Trim() is not { Length: > 0 and <= 256 } query)
        {
            throw new ArgumentException("Enter a search query of 1 to 256 characters.");
        }

        var data = GetArgument(arguments, "includeData");
        var search = new SavedSearch(
            "Agent search", [key], new SearchOptions(query, Data: data.ValueKind != JsonValueKind.Undefined && data.GetBoolean()));
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(turn.Token);
        budget.CancelAfter(ScanTimeout);
        var progress = new List<RegistrySearchMatch>();
        var timedOut = false;
        RegistrySearchResults results;
        try
        {
            results = RegistrySearch.FindAll(this._registry, search, budget.Token, limit: PageSize, progress: progress.AddRange);
        }
        catch (OperationCanceledException) when (!turn.Token.IsCancellationRequested)
        {
            results = new RegistrySearchResults(progress.ToArray(), 0, Truncated: true);
            timedOut = true;
        }

        turn.Token.ThrowIfCancellationRequested();
        var matches = new JsonArray();
        foreach (var match in results.Matches)
        {
            if (!match.CanNavigate || !match.Location.IsAtOrBelow(key) || !RegistryProposal.SupportsReadTarget(match.Location))
            {
                continue;
            }

            matches.Add(
                (JsonNode)new JsonObject
                {
                    ["key"] = DescribeKey(match.Location), ["valueName"] = match.ValueName, ["matched"] = match.Fields
                });
            turn.AddReference(match.Location);
        }

        RecordScan(
            turn, key, RegistryReadOperation.Search, includeSubkeys: true, matches.Count, AppStrings.AgentRead_ScanMatches, results,
            timedOut);
        return ToolResult(
            new JsonObject
            {
                ["key"] = DescribeKey(key),
                ["matches"] = matches,
                ["truncated"] = results.Truncated,
                ["timedOut"] = timedOut,
                ["skippedKeys"] = timedOut ? null : results.SkippedKeys,
                ["skippedKeyNameBranches"] = timedOut ? null : results.SkippedKeyNameBranches
            }.ToJsonString());
    }

    private static JsonObject FindAnomalies(JsonElement arguments, Turn turn)
    {
        CheckProperties(arguments, "key", "includeSubkeys");
        var descriptor = GetArgument(arguments, "key");
        if (turn.AttachedKeys.Any(attached => attached.Key is { } attachedKey && !attachedKey.IsSameLocation(turn.DefaultKey))
            && (GetArgument(descriptor, "path").ValueKind == JsonValueKind.Undefined
                || GetArgument(descriptor, "view").ValueKind == JsonValueKind.Undefined))
        {
            throw new ArgumentException(
                "More than one registry key is available. Pass key.path and key.view for the intended selected or attached key.");
        }

        var key = ResolveReadableKey(descriptor, turn, RegistryReadOperation.Anomalies);
        var subkeys = GetArgument(arguments, "includeSubkeys");
        var canScanSubkeys = CanReadKey(key, turn, includeSubkeys: true);
        var includeSubkeys = subkeys.ValueKind == JsonValueKind.Undefined ? canScanSubkeys : subkeys.GetBoolean();
        if (includeSubkeys && !canScanSubkeys)
        {
            throw MissingRegistryAccess(key, turn, RegistryReadOperation.Anomalies, includeSubkeys: true);
        }

        using var budget = CancellationTokenSource.CreateLinkedTokenSource(turn.Token);
        budget.CancelAfter(ScanTimeout);
        var progress = new List<RegistrySearchMatch>();
        RegistrySearchResults? result = null;
        try
        {
            result = RegistrySearch.FindScopedAnomalies(
                key, includeSubkeys, target => CanReadKey(target, turn), budget.Token, PageSize, progress.Add);
        }
        catch (OperationCanceledException) when (!turn.Token.IsCancellationRequested)
        {
            // Return the findings collected before the scan timed out.
        }

        turn.Token.ThrowIfCancellationRequested();
        IReadOnlyList<RegistrySearchMatch> matches = result is null ? progress : result.Matches;
        var findings = new JsonArray();
        foreach (var match in matches)
        {
            var canNavigate = match.CanNavigate && CanReadKey(match.Location, turn);
            var finding = new JsonObject
            {
                ["path"] = match.AnomalyDisplayPath,
                ["name"] = match.AnomalyDisplayName,
                ["kind"] = match.ValueName is null ? "key" : "value",
                ["detail"] = match.MatchedText,
                ["canNavigate"] = canNavigate
            };
            if (canNavigate)
            {
                finding["key"] = DescribeKey(match.Location);
                if (match.ValueName is not null)
                {
                    finding["valueName"] = match.ValueName;
                }

                turn.AddReference(match.Location);
            }

            if (match.AnomalousValueType is { } type)
            {
                finding["type"] = RegistryValue.FormatType(type);
            }

            findings.Add((JsonNode)finding);
        }

        RecordScan(
            turn, key, RegistryReadOperation.Anomalies, includeSubkeys, findings.Count, AppStrings.AgentRead_ScanFindings, result,
            timedOut: result is null);
        return ToolResult(
            new JsonObject
            {
                ["key"] = DescribeKey(key),
                ["includeSubkeys"] = includeSubkeys,
                ["findings"] = findings,
                ["truncated"] = result?.Truncated ?? true,
                ["timedOut"] = result is null,
                ["skippedKeys"] = result?.SkippedKeys,
                ["skippedKeyNameBranches"] = result?.SkippedKeyNameBranches,
                ["uncheckedLinkTargets"] = result?.UncheckedLinkTargets
            }.ToJsonString());
    }

    private JsonObject CompareKeys(JsonElement arguments, Turn turn)
    {
        CheckProperties(arguments, "left", "right");
        var right = GetArgument(arguments, "right");
        if (right.ValueKind == JsonValueKind.Undefined)
        {
            throw new ArgumentException("Specify the right-hand key to compare.");
        }

        var leftKey = ResolveReadableKey(GetArgument(arguments, "left"), turn, RegistryReadOperation.Comparison);
        var rightKey = ResolveReadableKey(right, turn, RegistryReadOperation.Comparison);
        var leftValues = this.ReadComparisonValues(leftKey, turn);
        var rightValues = this.ReadComparisonValues(rightKey, turn);
        var differences = new JsonArray();
        var differenceCount = 0;
        var unknownCount = 0;
        foreach (var name in leftValues.Values.Keys.Union(rightValues.Values.Keys, StringComparer.OrdinalIgnoreCase)
                     .Order(StringComparer.OrdinalIgnoreCase))
        {
            turn.Token.ThrowIfCancellationRequested();
            var hasLeft = leftValues.Values.TryGetValue(name, out var before);
            var hasRight = rightValues.Values.TryGetValue(name, out var after);
            if ((!hasLeft && !leftValues.Complete) || (!hasRight && !rightValues.Complete))
            {
                unknownCount++;
                continue;
            }

            if (hasLeft && hasRight && before.Type == after.Type && before.Size == after.Size)
            {
                if (before.Value is null || after.Value is null)
                {
                    unknownCount++;
                    continue;
                }

                if (before.Value.SameData(after.Value))
                {
                    continue;
                }
            }

            differenceCount++;
            if (differences.Count < PageSize)
            {
                differences.Add(
                    (JsonNode)new JsonObject
                    {
                        ["name"] = name,
                        ["change"] = !hasLeft ? "right_only" : !hasRight ? "left_only" : "changed",
                        ["left"] = hasLeft ? DescribeComparisonValue(before) : null,
                        ["right"] = hasRight ? DescribeComparisonValue(after) : null
                    });
            }
        }

        turn.AddReference(leftKey);
        turn.AddReference(rightKey);
        return ToolResult(
            new JsonObject
            {
                ["left"] = DescribeKey(leftKey),
                ["right"] = DescribeKey(rightKey),
                ["leftValueCount"] = leftValues.TotalCount,
                ["rightValueCount"] = rightValues.TotalCount,
                ["differences"] = differences,
                ["differenceCount"] = differenceCount,
                ["differencesTruncated"] = differences.Count < differenceCount,
                ["comparisonIncomplete"] = !leftValues.Complete || !rightValues.Complete || unknownCount > 0,
                ["observedValuesNotCompared"] = unknownCount
            }.ToJsonString());
    }

    private (Dictionary<string, RegistryProposal.ValueSnapshot> Values, int TotalCount, bool Complete) ReadComparisonValues(
        RegistryLocation key,
        Turn turn)
    {
        var values = new Dictionary<string, RegistryProposal.ValueSnapshot>(StringComparer.OrdinalIgnoreCase);
        var offset = 0;
        while (true)
        {
            turn.Token.ThrowIfCancellationRequested();
            var page = ReadRegistry(turn, key, RegistryReadOperation.Comparison, () => this._readValues(key, offset, turn.Token));
            foreach (var value in page.Values)
            {
                values[value.Name] = value;
            }

            if (page.NextOffset is not { } next || next >= MaximumComparisonValues)
            {
                var complete = page.NextOffset is null && values.Count == page.TotalCount;
                var omitted = values.Values.Count(value => value.Value is null);
                turn.AddRead(
                    new(
                        key, RegistryReadOperation.Comparison,
                        complete && omitted == 0 ? RegistryReadResult.Succeeded : RegistryReadResult.Incomplete,
                        string.Format(AppStrings.AgentRead_ComparisonValues, values.Count, page.TotalCount)
                        + (omitted > 0 ? " " + string.Format(AppStrings.AgentRead_DataUnavailable, omitted) : string.Empty)));
                return (values, page.TotalCount, complete);
            }

            offset = next;
        }
    }

    private static JsonObject DescribeComparisonValue(RegistryProposal.ValueSnapshot value) =>
        DescribeValue(value.Size > 256 ? value with { Value = null } : value, canPropose: false);

    private static RegistryLocation ResolveKey(JsonElement descriptor, RegistryLocation? defaultKey, bool includesScope = false)
    {
        if (!includesScope)
        {
            CheckProperties(descriptor, "path", "view");
        }

        var requestedView = GetArgument(descriptor, "view");
        var view = requestedView.ValueKind == JsonValueKind.Undefined
            ? defaultKey?.View ?? RegistryView.Registry64
            : requestedView.GetInt32() switch
            {
                32 => RegistryView.Registry32,
                64 => RegistryView.Registry64,
                _ => throw new ArgumentException("Registry view must be 32 or 64.")
            };
        var requestedPath = GetArgument(descriptor, "path");
        return requestedPath.ValueKind switch
        {
            JsonValueKind.Undefined when defaultKey is not null => defaultKey with { View = view },
            JsonValueKind.String when requestedPath.GetString() is { Length: > 0 and <= 4096 } path => RegistryLocation.Parse(path, view),
            _ => throw new ArgumentException("Specify a registry key path.")
        };
    }

    private static RegistryLocation ResolveReadableKey(
        JsonElement descriptor,
        Turn turn,
        RegistryReadOperation operation,
        bool includeSubkeys = false)
    {
        var key = ResolveKey(descriptor, turn.DefaultKey);
        if (!RegistryProposal.SupportsReadTarget(key))
        {
            throw new ArgumentException("Specify a supported local registry key and view.");
        }

        if (!CanReadKey(key, turn, includeSubkeys))
        {
            throw MissingRegistryAccess(key, turn, operation, includeSubkeys);
        }

        return key;
    }

    internal static bool IncludesSelectedSubkeys(RegistryLocation? key) =>
        key is { SubKey.Length: > 0 } && RegistryProposal.SupportsReadTarget(key);

    internal static RegistryReadScope SelectedReadScope(RegistryLocation key) =>
        new(key, IncludesSelectedSubkeys(key), IncludeBothViews: true);

    private static bool CanReadKey(RegistryLocation key, Turn turn, bool includeSubkeys = false) =>
        RegistryProposal.SupportsReadTarget(key)
        && (turn.AllowFullRegistryRead
            || turn.ContextScopes.Any(scope => scope.Covers(key, includeSubkeys))
            || turn.GrantedScopes.Any(scope => scope.Covers(key, includeSubkeys)));

    private static UnauthorizedAccessException MissingRegistryAccess(
        RegistryLocation key,
        Turn turn,
        RegistryReadOperation operation,
        bool includeSubkeys)
    {
        var view = key.View == RegistryView.Registry32 ? "32-bit" : "64-bit";
        var access = includeSubkeys ? "Subtree access" : "Read access";
        var guidance = WasDeclined(new(key, includeSubkeys), turn)
            ? "The user declined this read. Continue within the approved scope."
            :
            turn.RequestRead is not null
                ?
                "Use request_registry_access for the needed keys and set includeSubkeys when you need a branch."
                : "The user can attach the key or its branch using Add context.";
        turn.AddRead(new(key, operation, RegistryReadResult.Denied, AppStrings.AgentRead_OutsideScope, includeSubkeys));
        return new UnauthorizedAccessException($"{access} to {key.Path} ({view}) is outside this chat's scope. {guidance}");
    }

    private static T ReadRegistry<T>(Turn turn, RegistryLocation key, RegistryReadOperation operation, Func<T> read)
    {
        try
        {
            return read();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException
                                       or System.ComponentModel.Win32Exception)
        {
            var result = ex is System.Security.SecurityException or System.ComponentModel.Win32Exception { NativeErrorCode: 5 }
                ? RegistryReadResult.Denied
                : RegistryReadResult.Unavailable;
            turn.AddRead(new(key, operation, result, ex.Message));
            throw;
        }
    }

    private static string PageDetail(int returned, int total, int offset, bool hasNext, string format) =>
        string.Format(format, returned, total)
        + (offset > 0 ? " " + string.Format(AppStrings.AgentRead_PageOffset, offset) : string.Empty)
        + (hasNext ? " " + AppStrings.AgentRead_MoreAvailable : string.Empty);

    private static void RecordScan(
        Turn turn,
        RegistryLocation key,
        RegistryReadOperation operation,
        bool includeSubkeys,
        int count,
        string resultFormat,
        RegistrySearchResults? result,
        bool timedOut)
    {
        var details = new List<string> { string.Format(resultFormat, count) };
        if (timedOut)
        {
            details.Add(AppStrings.AgentRead_ScanTimedOut);
        }
        else if (result?.Truncated == true)
        {
            details.Add(AppStrings.AgentRead_ScanLimitReached);
        }

        if (result?.SkippedKeys is > 0 and var skipped)
        {
            details.Add(string.Format(AppStrings.AgentRead_KeysSkipped, skipped));
        }

        if (result?.SkippedKeyNameBranches is > 0 and var skippedBranches)
        {
            details.Add(string.Format(AppStrings.AgentRead_BranchesSkipped, skippedBranches));
        }

        if (result?.UncheckedLinkTargets is > 0 and var uncheckedLinks)
        {
            details.Add(string.Format(AppStrings.AgentRead_UncheckedLinks, uncheckedLinks));
        }

        turn.AddRead(
            new(
                key, operation, details.Count > 1 ? RegistryReadResult.Incomplete : RegistryReadResult.Succeeded, string.Join(' ', details),
                includeSubkeys));
    }

    internal static JsonObject DescribeKey(RegistryLocation key) => new()
    {
        ["path"] = key.Path, ["view"] = key.View == RegistryView.Registry32 ? 32 : 64
    };

    internal static JsonObject DescribeReadScope(RegistryReadScope scope)
    {
        var description = DescribeKey(scope.Key);
        description["includeSubkeys"] = scope.IncludeSubkeys;
        if (scope.IncludeBothViews)
        {
            description["includeBothViews"] = true;
        }

        return description;
    }

    private static bool WasDeclined(RegistryReadScope scope, Turn turn) =>
        turn.DeclinedReads.Any(declined => declined.Covers(scope.Key) || scope.Covers(declined.Key));

    private static void CheckProperties(JsonElement element, params string[] names)
    {
        if (element.ValueKind != JsonValueKind.Undefined
            && (element.ValueKind != JsonValueKind.Object
                || element.EnumerateObject().Any(property => !names.Contains(property.Name, StringComparer.Ordinal))))
        {
            throw new ArgumentException("Pass only the supported tool arguments.");
        }
    }

    private static JsonElement GetArgument(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) ? value : default;
}

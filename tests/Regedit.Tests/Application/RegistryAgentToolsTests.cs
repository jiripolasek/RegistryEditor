// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.Security.Principal;
using System.Text;
using System.Text.Json.Nodes;
using JPSoftworks.Regedit.Core.Import;
using JPSoftworks.Regedit.Core.Registry;
using JPSoftworks.Regedit.Core.Workspaces;
using JPSoftworks.Regedit.Persistence;
using JPSoftworks.Regedit.Services;
using Microsoft.Win32;

namespace JPSoftworks.Regedit.Tests.Application;

internal static class RegistryAgentToolsTests
{
    internal static async Task RunAsync(Action<bool, string> check, bool registry)
    {
        var root = RegistryLocation.Parse(@"HKCU\Software\Classes\CLSID\RegeditScope", RegistryView.Registry64);
        var otherView = root with { View = RegistryView.Registry32 };
        var child = root.Child("Settings");
        var outside = root.Parent!.Child("RegeditScopeOther");
        var large = new RegistryProposal.ValueSnapshot("Large", RegistryValueType.Binary, 8000, null);
        var partial = false;
        var scope = new RegistryService(followLinks: false);
        var tools = new RegistryProposalMcp(
            scope,
            (key, _, _) => key.IsSameLocation(root)
                ? new(3, null, [Value("Timeout", 5), Value("Left", 1), large])
                :
                key.IsSameLocation(otherView)
                    ?
                    new(partial ? 200 : 3, partial ? 128 : null, [Value("Timeout", 6), Value("Right", 2), large])
                    : key.IsSameLocation(child)
                        ? new(1, null, [Value("Timeout", 7)])
                        : throw new InvalidOperationException("The read escaped the intended scope."));

        var catalog = await tools.HandleAsync("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}""");
        check(
            catalog?["result"]?["tools"]?.AsArray().Any(tool =>
                tool?["name"]?.GetValue<string>() == "find_anomalies" && tool["annotations"]?["readOnlyHint"]?.GetValue<bool>() == true)
            == true
            && RegistryProposalMcp.IsRegeditTool("mcp__regedit__find_anomalies")
            && RegistryProposalMcp.CopilotToolNames.Split(',').Contains("regedit-find_anomalies"),
            "Find anomalies is advertised as a read-only Regedit tool for ACP and Copilot");

        var attachedKey = outside with { View = RegistryView.Registry32 };
        var instructions = RegistryAgentInstructions.RegistryContext(root, [new(Key: attachedKey)], useNotes: false);
        var selectedDescriptor = Key(root);
        selectedDescriptor["includeSubkeys"] = true;
        selectedDescriptor["includeBothViews"] = true;
        var attachmentDescriptor = Key(attachedKey);
        attachmentDescriptor["includeSubkeys"] = false;
        check(
            instructions.StartsWith("Refer to this app as Registry Editor.", StringComparison.Ordinal)
            && instructions.Contains(selectedDescriptor.ToJsonString(), StringComparison.Ordinal)
            && instructions.Contains(attachmentDescriptor.ToJsonString(), StringComparison.Ordinal)
            && instructions.Contains("already attached and available for live inspection", StringComparison.Ordinal)
            && instructions.Contains("use the sole attached registry key", StringComparison.Ordinal),
            "The agent receives the selected and live attached key descriptors and can prefer the sole attachment");
        check(
            instructions.Contains("sharedAcrossViews", StringComparison.Ordinal)
            && instructions.Contains("proposalView", StringComparison.Ordinal)
            && instructions.Contains("Windows write permissions", StringComparison.Ordinal),
            "The agent distinguishes shared values, proposal scope and Windows write permissions");
        check(
            instructions.Contains("&value=", StringComparison.Ordinal)
            && instructions.Contains("percent-encoded value name", StringComparison.Ordinal)
            && instructions.Contains("Never include value data in the link", StringComparison.Ordinal),
            "Agent value links identify the value by name without exposing its data");

        const string shared = "Moje pokyny";
        const string provider = "Pokyny pro agenta";
        const string request = "Zkontrolujte hodnotu {0}.\nKeep this line.";
        var prompt = RegistryAgentInstructions.BuildPrompt(
            request, shared, provider, root, [new(Key: attachedKey)], false, false, false, []);
        check(
            prompt.StartsWith(instructions, StringComparison.Ordinal)
            && prompt.IndexOf(shared, StringComparison.Ordinal) >= instructions.Length
            && prompt.IndexOf(provider, StringComparison.Ordinal) > prompt.IndexOf(shared, StringComparison.Ordinal)
            && prompt.EndsWith("The user's request follows:\n" + request, StringComparison.Ordinal),
            "Built-in rules precede shared instructions, agent instructions and the unchanged request");

        tools.BeginTurn(root, CancellationToken.None);
        var compare = new JsonObject { ["right"] = Key(otherView) };
        var alternateRead = await ReadAsync(tools, "read_key", new JsonObject { ["key"] = Key(otherView) });
        check(
            alternateRead["view"]?.GetValue<string>() == "32-bit"
            && alternateRead["sharedAcrossViews"] is null
            && alternateRead["proposalView"]?.GetValue<int>() == 64
            && alternateRead["values"]?[0]?["canPropose"]?.GetValue<bool>() == false
            && !await FailsAsync(tools, "compare_keys", compare),
            "A redirected CLSID key allows comparison without implying that the views share values");
        check(
            await FailsAsync(tools, "read_key", new JsonObject { ["key"] = Key(outside) })
            && await FailsAsync(tools, "search_registry", new JsonObject { ["query"] = "Timeout", ["key"] = Key(outside) })
            && await FailsAsync(tools, "find_anomalies", new JsonObject { ["key"] = Key(outside) }),
            "The agent cannot read or search a key with a matching prefix outside the selected branch");
        tools.EndTurn();

        tools.BeginTurn(root, CancellationToken.None, [new(Key: otherView)]);
        var read = await ReadAsync(tools, "read_key", new JsonObject { ["key"] = Key(child) });
        check(
            read["values"]?[0]?["canPropose"]?.GetValue<bool>() == true
            && await FailsAsync(
                tools, "submit_proposal",
                JsonNode.Parse("""{"reason":"Edit the inspected setting.","edits":[{"name":"Timeout","data":"8"}]}""")!.AsObject()),
            "Values read in a child key can be proposed by their exact key and cannot be mistaken for values at the selected key");

        JsonObject EditAt(RegistryLocation key) => new()
        {
            ["reason"] = "Edit the inspected setting.",
            ["edits"] = new JsonArray(new JsonObject { ["key"] = Key(key), ["name"] = "Timeout", ["data"] = "8" })
        };

        check(
            await FailsAsync(tools, "submit_proposal", EditAt(child with { View = otherView.View }))
            && await FailsAsync(tools, "submit_proposal", EditAt(outside))
            && !await FailsAsync(tools, "submit_proposal", EditAt(child)),
            "A proposal can use inspected subkey values in the selected branch and view");
        var result = await ReadAsync(tools, "compare_keys", compare);
        var changes = result["differences"]!.AsArray();
        check(
            result["comparisonIncomplete"]!.GetValue<bool>()
            && result["observedValuesNotCompared"]!.GetValue<int>() == 1
            && changes.Count == 3
            && changes[2]?["name"]?.GetValue<string>() == "Timeout"
            && changes[2]?["change"]?.GetValue<string>() == "changed",
            "A comparison reports known differences and leaves unreadable data undecided");
        partial = true;
        result = await ReadAsync(tools, "compare_keys", compare);
        check(
            result["comparisonIncomplete"]!.GetValue<bool>()
            && result["differences"]!.AsArray().All(item => item?["change"]?.GetValue<string>() != "left_only"),
            "A truncated comparison cannot mistake uncaptured values for missing values");
        var comparisonReport = tools.EndTurn();
        check(comparisonReport.Proposal?.Edits.Single().Key == child, "The proposal retains the exact subkey of the observed value");
        var references = comparisonReport.References;
        check(
            references.Length == 3
            && references.Any(root.IsSameLocation)
            && references.Any(otherView.IsSameLocation)
            && references.Any(child.IsSameLocation),
            "Only observed keys become references, with distinct registry views and no duplicates");
        check(
            comparisonReport.ReadReport?.Entries.Any(entry =>
                entry.Key.IsSameLocation(otherView)
                && entry.Operation == RegistryReadOperation.Comparison
                && entry.Result == RegistryReadResult.Incomplete)
            == true, "The activity report records incomplete comparison data in the exact alternate view");

        tools.BeginTurn(null, CancellationToken.None, [new(Key: root, IncludeBothViews: true)]);
        var attachedChild = new JsonObject { ["key"] = Key(otherView.Child("Settings")) };
        check(
            await FailsAsync(tools, "list_subkeys", attachedChild) && await FailsAsync(tools, "read_key", attachedChild),
            "Attaching one key in both views does not grant access to its children");
        tools.EndTurn();

        var readOnly = RegistryLocation.Parse(@"HKLM\SOFTWARE", RegistryView.Registry64);
        var readOnlyTools = new RegistryProposalMcp(
            scope,
            (key, _, _) => (key with { View = readOnly.View }).IsAtOrBelow(readOnly)
                ? new(1, null, [Value("Example", 1)])
                : throw new InvalidOperationException("The read escaped the selected key."));
        readOnlyTools.BeginTurn(readOnly, CancellationToken.None);
        var local = await ReadAsync(readOnlyTools, "read_key", new JsonObject());
        check(
            local["path"]?.GetValue<string>() == readOnly.Path
            && local["sharedAcrossViews"] is null
            && local["proposalView"] is null
            && local["values"]?[0]?["canPropose"]?.GetValue<bool>() == false
            && RegistryProposal.SupportsReadTarget(RegistryLocation.Parse("HKCU"))
            && !RegistryProposal.SupportsReadTarget(readOnly with { Machine = "remote" }),
            "The current local key is readable even when its values are outside the proposal scope");
        var readOnlyChild = await ReadAsync(readOnlyTools, "read_key", new JsonObject { ["key"] = Key(readOnly.Child("Other")) });
        var readOnlyAlternate = await ReadAsync(
            readOnlyTools, "read_key", new JsonObject { ["key"] = Key(readOnly with { View = RegistryView.Registry32 }) });
        check(
            readOnlyChild["values"]?[0]?["canPropose"]?.GetValue<bool>() == false
            && readOnlyAlternate["view"]?.GetValue<string>() == "32-bit"
            && await FailsAsync(readOnlyTools, "submit_proposal", new JsonObject()),
            "A selected local subkey allows both views and preserves the proposal boundary");
        readOnlyTools.EndTurn();
        await CheckReadScopesAsync(scope, check);
        await CheckReadRequestsAsync(scope, check);
        await CheckBranchReadRequestsAsync(scope, check);

        if (registry)
        {
            await SearchRegistryAsync(scope, check);
            await FindAnomaliesAsync(scope, check);
        }
    }

    private static async Task CheckReadRequestsAsync(RegistryService registry, Action<bool, string> check)
    {
        var one = RegistryLocation.Parse(@"HKCU\Software\RegeditLocalApproval");
        var oneAlternate = one with { View = RegistryView.Registry32 };
        var two = RegistryLocation.Parse(@"HKLM\Software\RegeditMachineApproval", RegistryView.Registry32);
        var tools = new RegistryProposalMcp(registry, (_, _, _) => new(1, null, [Value("Fixture", 1)]));
        var batch = new JsonObject
        {
            ["reason"] = "Read the two fixtures.", ["keys"] = new JsonArray(Key(one), Key(two), Key(oneAlternate), Key(one))
        };
        var decisions = 0;
        RegistryReadRequest? shown = null;
        var answer = new TaskCompletionSource<RegistryReadDecision>(TaskCreationOptions.RunContinuationsAsynchronously);
        tools.BeginTurn(
            null, CancellationToken.None, requestRead: request =>
            {
                decisions++;
                shown = request;
                return answer.Task;
            });
        var invalid = new JsonObject
        {
            ["reason"] = "Remote request.",
            ["keys"] = new JsonArray(new JsonObject { ["path"] = @"\\Remote\HKLM\Software", ["view"] = 64 })
        };
        check(
            await FailsAsync(tools, "request_registry_access", invalid) && decisions == 0,
            "The approval tool rejects remote requests before asking the user");
        var pending = ReadAsync(tools, "request_registry_access", batch);
        check(
            !pending.IsCompleted
            && shown?.Scopes is [var first, var second]
            && first.Key.IsSameLocation(one)
            && second.Key.IsSameLocation(two)
            && first.IncludeBothViews
            && second.IncludeBothViews
            && await FailsAsync(tools, "read_key", new JsonObject { ["key"] = Key(one) }),
            "Approval waits for the user's decision and presents one row per path, even when both views were requested");
        answer.SetResult(new RegistryReadDecision([new(one), new(two)]));
        var ruling = await pending;
        var left = await ReadAsync(tools, "read_key", new JsonObject { ["key"] = Key(one) });
        var right = await ReadAsync(tools, "read_key", new JsonObject { ["key"] = Key(two) });
        check(
            ruling["allowed"]?.AsArray().Count == 3
            && left["values"]?[0]?["canPropose"]?.GetValue<bool>() == false
            && right["view"]?.GetValue<string>() == "32-bit"
            && await FailsAsync(tools, "read_key", new JsonObject { ["key"] = Key(one.Child("Child")) })
            && !await FailsAsync(tools, "read_key", new JsonObject { ["key"] = Key(two with { View = RegistryView.Registry64 }) }),
            "Allow once opens the exact keys in both views for the active turn");
        var approvedReport = tools.EndTurn().ReadReport;
        check(
            approvedReport is { AuthorizedBranches.Length: 0, Entries: { } approved }
            && approved.Count(entry => entry.Key.IsSameLocation(one) && entry.Operation == RegistryReadOperation.Values) == 1
            && approved.Any(entry => entry.Key.IsSameLocation(one) && entry.Result == RegistryReadResult.Succeeded)
            && approved.Any(entry => entry.Key.IsSameLocation(two) && entry.Result == RegistryReadResult.Succeeded)
            && approved.Any(entry => entry.Key.IsSameLocation(one.Child("Child")) && entry.Result == RegistryReadResult.Denied),
            "The report reflects a successful retry after approval and records the separate blocked child read");

        tools.BeginTurn(RegistryLocation.Parse("HKCU"), CancellationToken.None);
        check(
            await FailsAsync(tools, "read_key", new JsonObject { ["key"] = Key(one) })
            && await FailsAsync(tools, "request_registry_access", batch)
            && decisions == 1, "Temporary grants expire and Stay within context disables new access requests");
        tools.EndTurn();

        tools.BeginTurn(
            null, CancellationToken.None, grantedScopes: [new(one)], requestRead: _ =>
            {
                decisions++;
                return Task.FromResult(RegistryReadDecision.Deny);
            });
        ruling = await ReadAsync(tools, "request_registry_access", batch);
        var repeated = await ReadAsync(tools, "request_registry_access", batch);
        check(
            ruling["allowed"]?.AsArray() is [{ } allowed]
            && allowed["path"]?.GetValue<string>() == one.Path
            && ruling["denied"]?.AsArray().Count == 2
            && repeated["denied"]?.AsArray().Count == 2
            && decisions == 2
            && await FailsAsync(tools, "read_key", new JsonObject { ["key"] = Key(two) }),
            "Declined keys remain blocked without repeated prompts and an older one-view grant retains its scope");
        tools.EndTurn();

        using var cancelled = new CancellationTokenSource();
        var unused = new TaskCompletionSource<RegistryReadDecision>(TaskCreationOptions.RunContinuationsAsynchronously);
        tools.BeginTurn(null, cancelled.Token, requestRead: _ => unused.Task);
        var stopping = FailsAsync(tools, "request_registry_access", batch);
        cancelled.Cancel();
        check(await stopping.WaitAsync(TimeSpan.FromSeconds(2)), "Stopping a turn cancels a pending registry access request");
        tools.EndTurn();
    }

    private static async Task CheckBranchReadRequestsAsync(RegistryService registry, Action<bool, string> check)
    {
        var root = RegistryLocation.Parse(@"HKCU\Software\RegeditBranchApproval");
        var child = root.Child("Settings");
        var other = RegistryLocation.Parse(@"HKLM\Software\RegeditOtherApproval");
        var tools = new RegistryProposalMcp(registry, (_, _, _) => new(1, null, [Value("Fixture", 1)]));
        var requests = 0;

        JsonObject Request(params RegistryReadScope[] scopes) => new()
        {
            ["reason"] = "Read the fixture branches.",
            ["keys"] = new JsonArray(scopes.Select(scope => (JsonNode)RegistryProposalMcp.DescribeReadScope(scope)).ToArray())
        };

        async Task<bool> Readable(RegistryLocation key) => !await FailsAsync(tools, "read_key", new JsonObject { ["key"] = Key(key) });
        var branchRequested = false;
        tools.BeginTurn(
            null, CancellationToken.None, requestRead: request =>
            {
                requests++;
                branchRequested = request.Scopes is [{ IncludeSubkeys: true }, { IncludeSubkeys: false }];
                return Task.FromResult(new RegistryReadDecision([new(root, IncludeSubkeys: true)]));
            });
        var decision = await ReadAsync(tools, "request_registry_access", Request(new(root, IncludeSubkeys: true), new(other)));
        check(
            branchRequested
            && decision["allowed"]?.AsArray() is [{ } allowed]
            && allowed["includeSubkeys"]?.GetValue<bool>() == true
            && decision["denied"]?.AsArray() is [{ } denied]
            && denied["path"]?.GetValue<string>() == other.Path
            && await Readable(child)
            && !await Readable(other)
            && await Readable(child with { View = RegistryView.Registry32 })
            && requests == 1, "One partial approval grants the requested subtree in both views and leaves the skipped location blocked");
        check(
            tools.EndTurn().ReadReport?.AuthorizedBranches is { Length: 2 } branches
            && branches.Any(root.IsSameLocation)
            && branches.Any((root with { View = RegistryView.Registry32 }).IsSameLocation),
            "A one-turn approval records the branch in both observed views for the read summary");

        tools.BeginTurn(
            null, CancellationToken.None, requestRead: _ =>
            {
                requests++;
                return Task.FromResult(new RegistryReadDecision([new(root)]));
            });
        decision = await ReadAsync(tools, "request_registry_access", Request(new RegistryReadScope(root, IncludeSubkeys: true)));
        var repeated = await ReadAsync(
            tools, "request_registry_access", Request(new RegistryReadScope(child with { View = RegistryView.Registry32 })));
        check(
            decision["allowed"]?[0]?["includeSubkeys"]?.GetValue<bool>() == false
            && decision["denied"]?[0]?["includeSubkeys"]?.GetValue<bool>() == true
            && repeated["denied"]?.AsArray().Count == 1
            && await Readable(root)
            && !await Readable(child)
            && requests == 2, "A key-only approval for a branch request leaves its descendants declined and avoids re-prompting");
        tools.EndTurn();

        var canExpand = true;
        tools.BeginTurn(
            null, CancellationToken.None, requestRead: request =>
            {
                if (request.Scopes[0].Key.IsSameLocation(child with { View = RegistryView.Registry32 }))
                {
                    return Task.FromResult(RegistryReadDecision.Deny);
                }

                canExpand = request.CanIncludeSubkeys(root);
                return Task.FromResult(new RegistryReadDecision([new(root, IncludeSubkeys: true)]));
            });
        await ReadAsync(tools, "request_registry_access", Request(new RegistryReadScope(child with { View = RegistryView.Registry32 })));
        decision = await ReadAsync(tools, "request_registry_access", Request(new RegistryReadScope(root)));
        check(
            !canExpand && decision["allowed"]?.AsArray().Count == 0 && !await Readable(child),
            "A later parent grant cannot bypass a declined child in either view");
        tools.EndTurn();
    }

    private static async Task CheckReadScopesAsync(RegistryService registry, Action<bool, string> check)
    {
        const string startup = @"Software\Microsoft\Windows\CurrentVersion\Run";
        var userHive = RegistryLocation.Parse("HKCU");
        var userRun = RegistryLocation.Parse(@"HKCU\" + startup);
        var userRunOnce = userRun.Parent!.Child("RunOnce");
        var userRun32 = userRun with { View = RegistryView.Registry32 };
        var userMicrosoft = RegistryLocation.Parse(@"HKCU\Software\Microsoft");
        var machineRun = RegistryLocation.Parse(@"HKLM\" + startup);
        var machine32 = machineRun with { View = RegistryView.Registry32 };
        var tools = new RegistryProposalMcp(
            registry, (key, _, _) => new(1, null, [Value("Startup fixture", key.View == RegistryView.Registry32 ? 32 : 64)]));
        const string edit = """{"reason":"Edit the inspected setting.","edits":[{"name":"Startup fixture","data":"12"}]}""";

        tools.BeginTurn(userHive, CancellationToken.None);
        var blocked = await InvokeAsync(tools, "read_key", new JsonObject { ["key"] = Key(userRun) });
        check(
            blocked?["result"]?["isError"]?.GetValue<bool>() == true
            && blocked["result"]?["content"]?[0]?["text"]?.GetValue<string>().Contains(userRun.Path, StringComparison.Ordinal) == true,
            "Selecting HKCU alone leaves the deeper Run key outside the default scope and reports the missing path");
        tools.EndTurn();

        var coveredBranch = new AgentAttachment(Key: userMicrosoft, IncludeSubkeys: true, IncludeBothViews: true);
        foreach (var implicitContext in new[] { true, false })
        {
            var requests = new List<RegistryReadRequest>();
            tools.BeginTurn(
                implicitContext ? userMicrosoft : userHive, CancellationToken.None, implicitContext ? [] : [coveredBranch],
                requestRead: request =>
                {
                    requests.Add(request);
                    return Task.FromResult(RegistryReadDecision.Deny);
                });
            var covered = await ReadAsync(
                tools, "request_registry_access",
                new JsonObject
                {
                    ["reason"] = "Read the current user's startup entries.", ["keys"] = new JsonArray(Key(userRun), Key(userRunOnce))
                });
            var mixed = await ReadAsync(
                tools, "request_registry_access",
                new JsonObject
                {
                    ["reason"] = "Check startup entries in multiple locations and views.",
                    ["keys"] = new JsonArray(Key(userRun), Key(userRunOnce), Key(machineRun), Key(userRun32))
                });
            check(
                covered["allowed"]?.AsArray().Count == 2
                && covered["denied"]?.AsArray().Count == 0
                && requests is [{ Scopes: [var outside] }]
                && outside.Key.IsSameLocation(machineRun)
                && mixed["allowed"]?.AsArray().Count == 3
                && mixed["denied"]?.AsArray().Count == 1,
                $"The {(implicitContext ? "selected" : "attached")} Microsoft branch skips approval for its covered startup keys in both views");
            tools.EndTurn();
        }

        var branch = new AgentAttachment(Key: userHive, IncludeSubkeys: true);
        tools.BeginTurn(null, CancellationToken.None, [branch]);
        var read = await ReadAsync(tools, "read_key", new JsonObject { ["key"] = Key(userRun) });
        check(
            read["path"]?.GetValue<string>() == userRun.Path
            && read["values"]?[0]?["canPropose"]?.GetValue<bool>() == false
            && await FailsAsync(tools, "read_key", new JsonObject { ["key"] = Key(userRun with { View = RegistryView.Registry32 }) })
            && await FailsAsync(tools, "read_key", new JsonObject { ["key"] = Key(machineRun) }),
            "A branch attachment reaches deeply nested keys in its own hive and view without a selection");
        tools.EndTurn();

        tools.BeginTurn(null, CancellationToken.None, allowFullRegistryRead: true);
        var comparison = await ReadAsync(tools, "compare_keys", new JsonObject { ["left"] = Key(machineRun), ["right"] = Key(machine32) });
        read = await ReadAsync(tools, "read_key", new JsonObject { ["key"] = Key(userRun) });
        check(
            read["path"]?.GetValue<string>() == userRun.Path
            && read["values"]?[0]?["canPropose"]?.GetValue<bool>() == false
            && comparison["differences"]?.AsArray().Count == 1
            && await FailsAsync(
                tools, "read_key", new JsonObject { ["key"] = new JsonObject { ["path"] = @"\\Remote\HKLM\" + startup, ["view"] = 64 } })
            && await FailsAsync(tools, "read_key", new JsonObject())
            && await FailsAsync(tools, "submit_proposal", JsonNode.Parse(edit)!.AsObject()),
            "Full local read access operates across hives and views without a selection, remote access or proposal rights");
        check(
            tools.EndTurn().ReadReport is { AllowFullRegistryRead: true, AuthorizedBranches.Length: 0 },
            "The read report records when the turn used the full-registry grant");

        tools.BeginTurn(userRun, CancellationToken.None, allowFullRegistryRead: true);
        var other = await ReadAsync(tools, "read_key", new JsonObject { ["key"] = Key(machineRun) });
        check(
            other["values"]?[0]?["canPropose"]?.GetValue<bool>() == false
            && await FailsAsync(tools, "submit_proposal", JsonNode.Parse(edit)!.AsObject()),
            "Broad reads cannot collect proposal values from outside the selected key");
        tools.EndTurn();
        tools.BeginTurn(userHive, CancellationToken.None);
        check(
            await FailsAsync(tools, "read_key", new JsonObject { ["key"] = Key(machineRun) }),
            "A new turn without the full-registry grant cannot keep using it");
        tools.EndTurn();

        var instructions = RegistryAgentInstructions.RegistryContext(null, [branch], useNotes: false, allowFullRegistryRead: true);
        check(
            instructions.Contains("the entire local registry in both views", StringComparison.Ordinal)
            && instructions.Contains("\"includeSubkeys\":true", StringComparison.Ordinal),
            "The agent receives explicit instructions for broader read scopes even without a selected key");
        var selectedInstructions = RegistryAgentInstructions.RegistryContext(userMicrosoft, [], useNotes: false, canRequestRead: true);
        check(
            selectedInstructions.Contains(
                RegistryProposalMcp.DescribeReadScope(new(userMicrosoft, IncludeSubkeys: true, IncludeBothViews: true)).ToJsonString(),
                StringComparison.Ordinal)
            && selectedInstructions.Contains("Each new approval covers both views", StringComparison.Ordinal),
            "The agent receives the selected branch's scope in both views before requesting any expansion");
    }

    internal static async Task RunNotesAsync(Action<bool, string> check)
    {
        var target = RegistryLocation.Parse(@"HKCU\Software\RegeditAgentNotes", RegistryView.Registry64);
        var child = target.Child("Options");
        var attached = target with { View = RegistryView.Registry32 };
        var longNote = new KeyNote(target, new string('x', 2200) + " fixture needle");
        var valueNote = new KeyNote(child, "Default value needle") { ValueName = string.Empty };
        var attachmentNote = new KeyNote(attached, "Attached view needle");
        var outside = new KeyNote(RegistryLocation.Parse(@"HKCU\Software\Other", RegistryView.Registry64), "Outside needle");
        var attachedChild = new KeyNote(attached.Child("Other"), "Unattached child needle");
        var tools = new RegistryProposalMcp(
            new RegistryService(), (_, _, _) => throw new InvalidOperationException("Note tools do not read registry data."));
        var query = new JsonObject { ["query"] = "needle" };
        var draftArguments = new JsonObject { ["key"] = Key(child), ["valueName"] = string.Empty, ["text"] = "Append to the note." };

        tools.BeginTurn(target, CancellationToken.None);
        check(
            await FailsAsync(tools, "read_notes", new JsonObject())
            && await FailsAsync(tools, "search_notes", query)
            && await FailsAsync(tools, "draft_note", draftArguments)
            && tools.EndTurn().NoteDraft is null, "Notes cannot be read, searched, or drafted before the user opts in");

        tools.BeginTurn(
            target, CancellationToken.None, [new(Key: attached, IncludeSubkeys: true)],
            [longNote, valueNote, attachmentNote, outside, attachedChild], allowFullRegistryRead: true);
        var matches = (await ReadAsync(tools, "search_notes", query))["notes"]!.AsArray();
        check(
            matches.Count == 3
            && matches.All(match => match?["text"]?.GetValue<string>().Contains("needle", StringComparison.Ordinal) == true),
            "Broader registry access preserves note reads for the selected branch and exact attachments");
        var first = (await ReadAsync(tools, "read_notes", new JsonObject()))["notes"]![0]!;
        var tail
            = (await ReadAsync(
                tools, "read_notes", new JsonObject { ["textOffset"] = first["nextTextOffset"]!.GetValue<int>() }))["notes"]![0]!;
        check(
            tail["text"]!.GetValue<string>().EndsWith("fixture needle", StringComparison.Ordinal) && tail["nextTextOffset"] is null,
            "Long notes are readable across text pages");
        check(
            await FailsAsync(tools, "read_notes", new JsonObject { ["key"] = Key(attached.Child("Other")) })
            && await FailsAsync(tools, "draft_note", new JsonObject { ["key"] = Key(attached), ["text"] = "Outside write." }),
            "Registry read permission cannot expand note reads or drafting");

        check(
            (await InvokeAsync(tools, "draft_note", draftArguments))?["result"]?["isError"]?.GetValue<bool>() == false,
            "The opted-in agent can stage a note draft");
        check(await FailsAsync(tools, "draft_note", draftArguments), "One turn produces one note draft to review");
        var draft = tools.EndTurn().NoteDraft ?? throw new InvalidOperationException("Missing note draft.");
        var settings = new AppSettings();
        settings.Notes.Add(valueNote);
        var saved = 0;
        using var store = NotesStoreTests.CreateStore(settings, _ => saved++);
        var reviewedText = draft.ReviewText(valueNote.Text);
        check(
            draft.Note.ValueName == string.Empty
            && reviewedText == valueNote.Text + "\n\nAppend to the note."
            && saved == 0
            && store.SavedNotes.Single().Text == valueNote.Text,
            "A staged draft preserves the existing default-value note and performs no save");

        var reviewed = draft.Note with { Text = reviewedText };
        store.SaveReviewedNote(reviewed, valueNote.Text);
        check(saved == 1 && store.SavedNotes.Single().Text == reviewedText, "Explicit review saves through the normal notes store");
        var staleRejected = false;
        try
        {
            store.SaveReviewedNote(reviewed with { Text = "A stale overwrite." }, valueNote.Text);
        }
        catch (InvalidOperationException)
        {
            staleRejected = true;
        }

        check(
            staleRejected && saved == 1 && store.SavedNotes.Single().Text == reviewedText,
            "A reviewed draft cannot overwrite a changed saved note");
        var manual = store.Get(reviewed);
        manual.Text = "Unsent manual edit.";
        var dirtyRejected = false;
        try
        {
            store.SaveReviewedNote(reviewed with { Text = "Overwrite the manual draft." }, reviewedText);
        }
        catch (InvalidOperationException)
        {
            dirtyRejected = true;
        }

        check(
            dirtyRejected && saved == 1 && manual.Text == "Unsent manual edit.",
            "A reviewed draft does not replace an unsaved manual edit");
    }

    private static async Task SearchRegistryAsync(RegistryService scope, Action<bool, string> check)
    {
        var branch = @"Software\Regedit.AgentSearch." + Guid.NewGuid().ToString("N");
        using var hive = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
        try
        {
            using var child = hive.CreateSubKey(branch + @"\Inside\Options");
            child.SetValue("TimeoutMs", 200, RegistryValueKind.DWord);
            child.SetValue("Marker", "fixture data");
            using var sibling = hive.CreateSubKey(branch + @"\Outside");
            sibling.SetValue("TimeoutMs", 500, RegistryValueKind.DWord);
            using var attachedChild = sibling.CreateSubKey("Child");
            var target = RegistryLocation.Parse(@"HKCU\" + branch + @"\Inside");
            var linkValue = new RegistryValue(
                "SymbolicLinkValue", RegistryValueType.Link, Encoding.Unicode.GetBytes(@"\Registry\Machine\System\CurrentControlSet"));
            new RegistryService().Write(target, linkValue, null);
            var tools = new RegistryProposalMcp(scope, (key, offset, token) => RegistryProposal.ReadValuePage(scope, key, offset, token));
            tools.BeginTurn(target, CancellationToken.None);

            var read = await ReadAsync(tools, "read_key", new JsonObject());
            check(
                read["values"]?.AsArray() is [{ } marker]
                && marker["name"]?.GetValue<string>() == linkValue.Name
                && marker["type"]?.GetValue<string>() == "REG_LINK"
                && marker["canPropose"]?.GetValue<bool>() == false,
                "A REG_LINK value named SymbolicLinkValue is readable on an ordinary key");
            var list = await ReadAsync(tools, "list_subkeys", new JsonObject());
            var result = await ReadAsync(tools, "search_registry", new JsonObject { ["query"] = "Timeout" });
            check(
                list["subkeys"]?.AsArray().Count == 1
                && result["matches"]?.AsArray() is [{ } match]
                && match["key"]?["path"]?.GetValue<string>() == target.Child("Options").Path
                && result["skippedKeys"]?.GetValue<int>() == 0,
                "The agent lists and searches an ordinary branch containing a REG_LINK value");
            var data = await ReadAsync(tools, "search_registry", new JsonObject { ["query"] = "fixture data", ["includeData"] = true });
            check(
                data["matches"]?.AsArray() is [{ } value] && value["valueName"]?.GetValue<string>() == "Marker",
                "Opting into data matching uses the existing registry search engine");
            var turnOutcome = tools.EndTurn();
            var observed = turnOutcome.References;
            check(
                observed.Length == 1 && observed[0].IsSameLocation(target.Child("Options")),
                "Browsing and repeated searches share one reference to the same key");
            check(
                turnOutcome.ReadReport?.Entries is { } entries
                && entries.Length == 3
                && entries.All(entry => entry.Key.IsSameLocation(target))
                && entries.Any(entry => entry.Operation == RegistryReadOperation.Subkeys)
                && entries.Any(entry => entry.Operation == RegistryReadOperation.Search && entry.IncludeSubkeys),
                "The report records the queried locations while keeping search hits as references");

            var options = target.Child("Options");
            var options32 = options with { View = RegistryView.Registry32 };
            foreach (var (selected, other, view) in new[] { (options, options32, 64), (options32, options, 32) })
            {
                tools.BeginTurn(selected.Parent, CancellationToken.None);
                var alternate = await ReadAsync(tools, "read_key", new JsonObject { ["key"] = Key(other) });
                var current = await ReadAsync(tools, "read_key", new JsonObject { ["key"] = Key(selected) });
                check(
                    alternate["sharedAcrossViews"]?.GetValue<bool>() == true
                    && current["sharedAcrossViews"]?.GetValue<bool>() == true
                    && alternate["proposalView"]?.GetValue<int>() == view
                    && current["proposalView"]?.GetValue<int>() == view
                    && alternate["values"]?.AsArray() is { Count: 2 } otherValues
                    && otherValues.All(v => v?["canPropose"]?.GetValue<bool>() == false)
                    && current["values"]?.AsArray() is { Count: 2 } selectedValues
                    && selectedValues.All(v => v?["canPropose"]?.GetValue<bool>() == true),
                    $"A shared HKCU subkey has one set of values and uses the selected {view}-bit view for proposals");
                tools.EndTurn();
            }

            var attached = target.Parent!.Child("Outside");
            var reference = new JsonObject { ["key"] = Key(attached) };
            var descendant = new JsonObject { ["key"] = Key(attached.Child("Child")) };
            tools.BeginTurn(target, CancellationToken.None, [new(Key: attached)]);
            list = await ReadAsync(tools, "list_subkeys", reference);
            check(
                list["subkeys"]?.AsArray() is [{ } item]
                && item["path"]?.GetValue<string>() == attached.Child("Child").Path
                && await FailsAsync(tools, "list_subkeys", descendant)
                && await FailsAsync(tools, "read_key", descendant),
                "An attached key returns its immediate subkey names without opening them to inspection");
            var listedKey = tools.EndTurn().References;
            check(
                listedKey.Length == 1 && listedKey[0].IsSameLocation(attached),
                "Listing subkey names links to the queried key without presenting its children as viewed keys");

            tools.BeginTurn(null, CancellationToken.None, [new(Key: attached)]);
            var values = await ReadAsync(tools, "read_key", reference);
            list = await ReadAsync(tools, "list_subkeys", reference);
            check(
                list["totalSubkeys"]?.GetValue<int>() == 1
                && values["values"]?[0]?["canPropose"]?.GetValue<bool>() == false
                && await FailsAsync(tools, "read_key", descendant)
                && await FailsAsync(tools, "submit_proposal", new JsonObject()),
                "An attachment is usable without a selected key and never becomes a proposal target");
            tools.EndTurn();

            tools.BeginTurn(null, CancellationToken.None, [new(Key: attached, IncludeSubkeys: true)]);
            var branchMatch = await ReadAsync(tools, "search_registry", new JsonObject { ["query"] = "Child", ["key"] = Key(attached) });
            check(
                branchMatch["matches"]?.AsArray() is [{ } matchItem]
                && matchItem["key"]?["path"]?.GetValue<string>() == attached.Child("Child").Path,
                "A branch attachment lets search reach its descendants without a selected key");
            tools.EndTurn();

            var nativeLink = RegistryLocation.Parse(@"HKLM\SYSTEM\CurrentControlSet", RegistryView.Registry64);
            foreach (var blocked in new[] { nativeLink, nativeLink.Child("Services") })
            {
                tools.BeginTurn(blocked, CancellationToken.None);
                check(
                    await FailsAsync(tools, "read_key", new JsonObject()) && await FailsAsync(tools, "list_subkeys", new JsonObject()),
                    $"The agent does not follow native symbolic links when reading {blocked.Path}");
                var anomalyScan = await ReadAsync(tools, "find_anomalies", new JsonObject());
                var selectedLink = blocked.IsSameLocation(nativeLink);
                check(
                    anomalyScan["findings"]?.AsArray().Count == 0
                    && anomalyScan["skippedKeys"]?.GetValue<int>() == (selectedLink ? 0 : 1)
                    && anomalyScan["uncheckedLinkTargets"]?.GetValue<int>() == (selectedLink ? 1 : 0),
                    $"Anomaly scans never follow a native symbolic link when checking {blocked.Path}");
                tools.EndTurn();
            }
        }
        finally
        {
            hive.DeleteSubKey(branch + @"\Inside\Options", throwOnMissingSubKey: false);
            hive.DeleteSubKey(branch + @"\Inside", throwOnMissingSubKey: false);
            hive.DeleteSubKey(branch + @"\Outside\Child", throwOnMissingSubKey: false);
            hive.DeleteSubKey(branch + @"\Outside", throwOnMissingSubKey: false);
            hive.DeleteSubKey(branch, throwOnMissingSubKey: false);
        }
    }

    private static async Task FindAnomaliesAsync(RegistryService scope, Action<bool, string> check)
    {
        var registry = new RegistryService();
        var owner = RegistryLocation.Parse(@"HKCU\Software");
        var fixture = owner.Child("Regedit.AgentAnomalies." + Guid.NewGuid().ToString("N"));
        var selected = fixture.Child("Selected");
        var child = selected.Child(" Child ");
        var attached = fixture.Child("Attached");
        var attachedChild = attached.Child(" Hidden child ");
        registry.CreateKey(owner, fixture.Name);
        try
        {
            registry.CreateKey(fixture, selected.Name);
            registry.CreateKey(selected, child.Name);
            registry.CreateKey(fixture, attached.Name);
            registry.CreateKey(attached, attachedChild.Name);
            using var identity = WindowsIdentity.GetCurrent();
            var nativeScope = $@"\Registry\User\{identity.User!.Value}\{fixture.SubKey}";
            registry.Write(selected, new RegistryValue(" ", RegistryValueType.Binary, []), null);
            registry.Write(selected, new RegistryValue("WrongSize", RegistryValueType.DWord, [1, 2]), null);
            registry.Write(
                selected,
                new RegistryValue(
                    "BrokenLink", RegistryValueType.Link, Encoding.Unicode.GetBytes(nativeScope + @"\Selected\Absent")), null);
            registry.Write(
                selected,
                new RegistryValue("ExternalLink", RegistryValueType.Link, Encoding.Unicode.GetBytes(nativeScope + @"\Attached\Absent")),
                null);
            registry.Write(attached, new RegistryValue("WrongSize", RegistryValueType.QWord, [1]), null);

            var tools = new RegistryProposalMcp(scope, (key, offset, token) => RegistryProposal.ReadValuePage(scope, key, offset, token));
            tools.BeginTurn(selected, CancellationToken.None, [new(Key: attached)]);
            check(
                await FailsAsync(tools, "find_anomalies", new JsonObject())
                && await FailsAsync(tools, "find_anomalies", new JsonObject { ["key"] = new JsonObject { ["path"] = attached.Path } }),
                "Find anomalies requires a path and view when the selected and attached keys differ");
            var result = await ReadAsync(tools, "find_anomalies", new JsonObject { ["key"] = Key(selected) });
            var findings = result["findings"]!.AsArray();
            check(
                result["includeSubkeys"]?.GetValue<bool>() == true
                && result["truncated"]?.GetValue<bool>() == false
                && result["skippedKeys"]?.GetValue<int>() == 0
                && result["uncheckedLinkTargets"]?.GetValue<int>() == 1
                && findings.Count == 4
                && findings.All(finding => finding?["data"] is null)
                && findings.Any(finding => finding?["name"]?.GetValue<string>() == @"\u0020")
                && findings.Any(finding => finding?["valueName"]?.GetValue<string>() == "WrongSize"
                                           && finding["type"]?.GetValue<string>() == "REG_DWORD")
                && findings.Any(finding => finding?["valueName"]?.GetValue<string>() == "BrokenLink"
                                           && finding["type"]?.GetValue<string>() == "REG_LINK")
                && findings.Any(finding => finding?["key"]?["path"]?.GetValue<string>() == child.Path),
                "Find anomalies returns scoped name, data, and missing link findings without their payloads");
            var selectedOnly = await ReadAsync(
                tools, "find_anomalies", new JsonObject { ["key"] = Key(selected), ["includeSubkeys"] = false });
            var attachment = await ReadAsync(tools, "find_anomalies", new JsonObject { ["key"] = Key(attached) });
            check(
                selectedOnly["findings"]?.AsArray().Count == 3
                && attachment["includeSubkeys"]?.GetValue<bool>() == false
                && attachment["findings"]?.AsArray() is [{ } finding]
                && finding["type"]?.GetValue<string>() == "REG_QWORD"
                && await FailsAsync(tools, "find_anomalies", new JsonObject { ["key"] = Key(attached), ["includeSubkeys"] = true })
                && await FailsAsync(tools, "find_anomalies", new JsonObject { ["key"] = Key(attachedChild) }),
                "Find anomalies can scan a key on its own and attachments do not grant subkey access");
            var turnOutcome = tools.EndTurn();
            var references = turnOutcome.References;
            check(
                references.Length == 3 && references.Any(child.IsSameLocation) && references.Any(attached.IsSameLocation),
                "Navigable anomaly locations are available as chat references");
            check(
                turnOutcome.ReadReport?.Entries.Any(entry =>
                    entry.Key.IsSameLocation(selected)
                    && entry.Operation == RegistryReadOperation.Anomalies
                    && entry.IncludeSubkeys
                    && entry.Result == RegistryReadResult.Incomplete
                    && entry.Detail.Contains("Unchecked link targets (1)", StringComparison.Ordinal))
                == true, "The anomaly summary retains actual subtree coverage and unchecked link targets");

            tools.BeginTurn(null, CancellationToken.None, [new(Key: attached)]);
            var attachmentOnly = await ReadAsync(tools, "find_anomalies", new JsonObject());
            check(
                attachmentOnly["key"]?["path"]?.GetValue<string>() == attached.Path
                && attachmentOnly["includeSubkeys"]?.GetValue<bool>() == false,
                "A sole attached key can be inspected without an explicit descriptor when no key is selected");
            tools.EndTurn();

            tools.BeginTurn(null, CancellationToken.None, [new(Key: attached, IncludeSubkeys: true)]);
            var attachedBranch = await ReadAsync(tools, "find_anomalies", new JsonObject());
            check(
                attachedBranch["includeSubkeys"]?.GetValue<bool>() == true && attachedBranch["skippedKeys"]?.GetValue<int>() == 0,
                "An attached branch can run the anomaly scanner across its subtree");
            tools.EndTurn();

            for (var index = 0; index < 25; index++)
            {
                registry.Write(child, new RegistryValue($" Value{index}", RegistryValueType.Binary, []), null);
            }

            tools.BeginTurn(selected, CancellationToken.None);
            var limited = await ReadAsync(tools, "find_anomalies", new JsonObject { ["key"] = Key(child) });
            check(
                limited["truncated"]?.GetValue<bool>() == true
                && limited["timedOut"]?.GetValue<bool>() == false
                && limited["findings"]?.AsArray().Count == 24, "Find anomalies reports when it reaches the result limit");
            tools.EndTurn();
        }
        finally
        {
            registry.DeleteKey(fixture);
        }
    }

    private static RegistryProposal.ValueSnapshot Value(string name, int data)
    {
        var value = new RegistryValue(name, RegistryValueType.DWord, BitConverter.GetBytes(data));
        return new(name, value.Type, (uint)value.Data.Length, value);
    }

    private static JsonObject Key(RegistryLocation key) => new()
    {
        ["path"] = key.Path, ["view"] = key.View == RegistryView.Registry32 ? 32 : 64
    };

    private static async Task<bool> FailsAsync(RegistryProposalMcp tools, string name, JsonObject arguments) =>
        (await InvokeAsync(tools, name, arguments))?["result"]?["isError"]?.GetValue<bool>() == true;

    private static async Task<JsonObject> ReadAsync(RegistryProposalMcp tools, string name, JsonObject arguments)
    {
        var result = (await InvokeAsync(tools, name, arguments))?["result"];
        var text = result?["content"]?[0]?["text"]?.GetValue<string>() ?? throw new InvalidOperationException("Missing tool result.");
        return result?["isError"]?.GetValue<bool>() == true ? throw new InvalidOperationException(text) : JsonNode.Parse(text)!.AsObject();
    }

    private static Task<JsonObject?> InvokeAsync(RegistryProposalMcp tools, string name, JsonObject arguments) =>
        tools.HandleAsync(
            new JsonObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = 1,
                ["method"] = "tools/call",
                ["params"] = new JsonObject { ["name"] = name, ["arguments"] = arguments.DeepClone() }
            }.ToJsonString());
}

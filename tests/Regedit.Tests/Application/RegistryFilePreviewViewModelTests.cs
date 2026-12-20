// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using JPSoftworks.Regedit.Core.Import;
using JPSoftworks.Regedit.Core.Journal;
using JPSoftworks.Regedit.Core.Registry;
using JPSoftworks.Regedit.Dialogs;
using JPSoftworks.Regedit.Models.Files;
using JPSoftworks.Regedit.Models.Settings;
using JPSoftworks.Regedit.Models.Tools;
using JPSoftworks.Regedit.Persistence;
using JPSoftworks.Regedit.Services;
using JPSoftworks.Regedit.ViewModels.Browser;
using JPSoftworks.Regedit.ViewModels.Files;
using JPSoftworks.Regedit.ViewModels.Shell;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Win32;

namespace JPSoftworks.Regedit.Tests.Application;

internal static class RegistryFilePreviewViewModelTests
{
    private const string Header = "Windows Registry Editor Version 5.00\r\n";
    private const string Key = "HKEY_CURRENT_USER\\Software\\RegistryFileViewModelFixture";
    private const string Source = Header + "[" + Key + "]\r\n\"Value\"=\"original\"\r\n";

    internal static async Task RunAsync(Action<bool, string> check)
    {
        var directory = Directory.CreateTempSubdirectory("Regedit.FileViewModel.");
        try
        {
            await DocumentAsync(directory.FullName, check);
            await FileCommandsAsync(directory.FullName, check);
            await DiagnosticsAsync(directory.FullName, check);
            await DiagnosticNoticeAsync(directory.FullName, check);
            await ImportAsync(directory.FullName, check);
            await CloseAsync(directory.FullName, check);
            await ShellCloseAsync(directory.FullName, check);
            await BatchCloseAsync(directory.FullName, check);
        }
        finally
        {
            directory.Delete(true);
        }
    }

    internal static async Task ProposalAsync(Action<bool, string> check, bool registry)
    {
        var target = RegistryLocation.Parse(Key, RegistryView.Registry32);
        var before = new RegistryValue(
            "TimeoutSeconds", RegistryValueType.DWord, RegistryValue.ParseData(RegistryValueType.DWord, "60", hex: false));
        var multi = new RegistryValue(
            "New Value #99", RegistryValueType.MultiString, Encoding.Unicode.GetBytes("first\0two\r\nlines\0 space \0\0"));
        var emptyMulti = new RegistryValue("New Value #999", RegistryValueType.MultiString, [0, 0]);
        var binary = new RegistryValue("Bytes", RegistryValueType.Binary, [0x00, 0xff]);
        var malformed = new RegistryValue("Malformed DWORD", RegistryValueType.DWord, [0x01]);
        var mcp = new RegistryProposalMcp(
            new RegistryService(), (location, offset, _) =>
            {
                check(location == target, "The active prompt supplies the observed key and view");
                return offset switch
                {
                    0 => new(6, 1, [Snapshot(before)]),
                    1 => new(
                        6, null, [
                            Snapshot(multi), Snapshot(emptyMulti), Snapshot(binary), Snapshot(malformed),
                            new("Large value", RegistryValueType.Binary, 4096, null)
                        ]),
                    _ => new(6, null, [])
                };
            });
        const string read = """
                            { "jsonrpc": "2.0", "id": 1, "method": "tools/call", "params": { "name": "read_key", "arguments": {} } }
                            """;
        const string submit = """
                              { "jsonrpc": "2.0", "id": 2, "method": "tools/call", "params": { "name": "submit_proposal", "arguments": {
                                "reason": "Restore the timeout.\r\n[-HKEY_CURRENT_USER\\Software]", "edits": [{ "name": "TimeoutSeconds", "data": "120" }]
                              } } }
                              """;
        check(IsError(await mcp.HandleAsync(read)), "Copilot registry tools reject calls outside an active prompt");
        mcp.BeginTurn(target, CancellationToken.None);
        check(IsError(await mcp.HandleAsync(submit)), "A proposal requires observed values");
        using var firstPage = ReadToolResult(await mcp.HandleAsync(read));
        check(
            firstPage.RootElement.GetProperty("totalValues").GetInt32() == 6
            && firstPage.RootElement.GetProperty("nextOffset").GetInt32() == 1,
            "The MCP tool reports the total value count and how to continue");
        check(
            IsError(await mcp.HandleAsync(read.Replace("{}", "{\"offset\": -1}", StringComparison.Ordinal)))
            && IsError(await mcp.HandleAsync(read.Replace("{}", "{\"path\": \"elsewhere\"}", StringComparison.Ordinal))),
            "The read tool rejects an invalid offset or a target override");
        using var lastPage = ReadToolResult(await mcp.HandleAsync(read.Replace("{}", "{\"offset\": 1}", StringComparison.Ordinal)));
        var values = lastPage.RootElement.GetProperty("values");
        check(
            !lastPage.RootElement.TryGetProperty("nextOffset", out _)
            && values[0].GetProperty("name").GetString() == multi.Name
            && values[0].GetProperty("type").GetString() == "REG_MULTI_SZ"
            && values[0].GetProperty("data").EnumerateArray().Select(item => item.GetString())
                .SequenceEqual(["first", "two\r\nlines", " space "])
            && values[1].GetProperty("name").GetString() == emptyMulti.Name
            && values[1].GetProperty("data").GetArrayLength() == 0,
            "The read tool exposes multi-strings as arrays and preserves item boundaries and whitespace");
        check(
            !values[2].GetProperty("canPropose").GetBoolean()
            && values[2].GetProperty("data").GetString() == "00FF"
            && values[3].GetProperty("dataFormat").GetString() == "hex"
            && values[3].TryGetProperty("warning", out _), "Binary and malformed data remain visible without granting proposal access");
        check(
            values[4].GetProperty("dataOmitted").GetBoolean()
            && values[4].GetProperty("size").GetInt32() == 4096
            && !values[4].TryGetProperty("data", out _), "Oversized values retain identifying metadata");
        check(
            IsError(await mcp.HandleAsync(submit.Replace("TimeoutSeconds", "Unknown", StringComparison.Ordinal))),
            "Copilot cannot stage an unobserved value");
        check(
            IsError(await mcp.HandleAsync(submit.Replace("TimeoutSeconds", multi.Name, StringComparison.Ordinal))),
            "Copilot cannot stage an edit to a read-only multi-string");
        check(
            IsError(await mcp.HandleAsync(submit.Replace("\"data\":", "\"path\": \"elsewhere\", \"data\":", StringComparison.Ordinal))),
            "The MCP tool rejects proposals that include a target override");
        check(!IsError(await mcp.HandleAsync(submit)), "A proposal can use a value observed on an earlier page");
        var proposal = mcp.EndTurn().Proposal ?? throw new InvalidOperationException("Missing staged proposal.");
        var exportFolder = Directory.CreateTempSubdirectory("Regedit.ProposalExport.");
        try
        {
            var exportPath = Path.Combine(exportFolder.FullName, "Proposal.reg");
            await File.WriteAllTextAsync(exportPath, "Previous file contents");
            await proposal.SaveAsync(exportPath);
            var exported = await File.ReadAllBytesAsync(exportPath);
            check(
                exported.AsSpan().StartsWith(Encoding.Unicode.GetPreamble())
                && Encoding.Unicode.GetString(
                    exported, Encoding.Unicode.GetPreamble().Length, exported.Length - Encoding.Unicode.GetPreamble().Length)
                == proposal.Source
                && exportFolder.GetFiles().Length == 1,
                "Saving a proposal writes the unchanged registry source with a UTF-16 BOM and cleans up the temporary file");
        }
        finally
        {
            exportFolder.Delete(recursive: true);
        }

        mcp.BeginTurn(target, CancellationToken.None);
        check(IsError(await mcp.HandleAsync(submit)) && mcp.EndTurn().Proposal is null, "A new prompt must observe the current key again");

        var dialogs = new Dialogs();
        var applied = 0;
        var outcome = new RegistryProposal.ApplyOutcome(RegistryProposal.ApplyStatus.Applied, proposal.Edits.Count, Guid.NewGuid());
        var model = new RegistryFilePreviewViewModel(
            RegistryView.Registry64, RegistryFileLayout.Split, dialogs,
            (_, _, _) => throw new InvalidOperationException("A proposal must use journaled writes."), NullLogger.Instance, proposal,
            appliedProposal =>
            {
                check(ReferenceEquals(appliedProposal, proposal), "Apply receives the exact reviewed proposal");
                applied++;
                return Task.FromResult(outcome);
            });
        await model.OpenProposalAsync();
        check(
            model.Document?.Metadata.Title == RegistryProposal.DisplayTitle && model.Metadata.Title == model.Title,
            "Generated proposal metadata uses the same localized title as the preview");
        model.SelectRegistry64Command.Execute(null);
        check(
            model.TargetRegistryView == RegistryView.Registry32
            && !model.SelectRegistry64Command.CanExecute(null)
            && !model.OpenCommand.CanExecute(null), "Proposal preview pins the captured registry view and source");
        check(
            model.Document?.Sections is [{ IsDeletion: false }]
            && model.Rows.Any(row =>
                row.PreviousData?.Contains("(60)", StringComparison.Ordinal) == true
                && row.Data.Contains("(120)", StringComparison.Ordinal)),
            "The .reg proposal displays its old and new values separately without injecting new sections");
        await model.ImportCommand.ExecuteAsync(null);
        check(applied == 0 && dialogs.ProposalCalls == 1, "Declining proposal confirmation prevents writes");
        dialogs.ImportConfirmed = true;
        await model.ImportCommand.ExecuteAsync(null);
        check(
            applied == 1 && dialogs.ImportCalls == 0 && proposal.Outcome == outcome && !model.ImportCommand.CanExecute(null),
            "An approved proposal applies once through the proposal path");
        var reopened = new RegistryFilePreviewViewModel(
            RegistryView.Registry64, RegistryFileLayout.Split, dialogs, (_, _, _) => Task.CompletedTask, NullLogger.Instance, proposal,
            _ => Task.FromResult(outcome));
        var reopenedNotices = CaptureNotices(reopened);
        await reopened.OpenProposalAsync();
        check(
            !reopened.ImportCommand.CanExecute(null) && reopenedNotices.Any(notice => notice.Title == "Proposal applied"),
            "Reviewing a completed proposal shows its outcome and disables apply");

        var linkedProposal = RegistryProposal.Restore(
            target, [before],
            proposal.Source.Replace(";Title=" + RegistryProposal.DisplayTitle, ";Title=Earlier title", StringComparison.Ordinal));
        var blockedOutcome = new RegistryProposal.ApplyOutcome(
            RegistryProposal.ApplyStatus.LinkedTarget, 0, Detail: "Open the destination key and ask for a new proposal there.");
        var linkedPreview = new RegistryFilePreviewViewModel(
            RegistryView.Registry32, RegistryFileLayout.Split, dialogs, (_, _, _) => Task.CompletedTask, NullLogger.Instance,
            linkedProposal, _ => Task.FromResult(blockedOutcome));
        var linkedNotices = CaptureNotices(linkedPreview);
        await linkedPreview.OpenProposalAsync();
        check(
            linkedPreview.Document?.Metadata.Title == "Earlier title" && linkedPreview.Metadata.Title == linkedPreview.Title,
            "A restored proposal shows the current title without rewriting saved source");
        await linkedPreview.ImportCommand.ExecuteAsync(null);
        check(
            linkedProposal.Outcome == blockedOutcome
            && !linkedPreview.ImportCommand.CanExecute(null)
            && linkedNotices.Any(notice =>
                notice.Title == AppStrings.AgentProposal_PathContainsLink && notice.Message == blockedOutcome.Detail)
            && AgentChat.CreateArtifact(linkedProposal, 1, DateTimeOffset.UtcNow).Action == "Review original proposal",
            "A proposal with a linked target remains reviewable and explains how to start a new proposal at the destination");

        var orion = target.Child("Orion");
        var connectivity = orion.Child("Connectivity");
        var branchEdits = await RegistryProposal.CreateAsync(
            target, [new(orion, before, "120"), new(connectivity, before, "180")], "Edit two keys", CancellationToken.None);
        var mixed = branchEdits.WithRename(RegistryProposal.RestoreRename(target, new("Fabrikam", target.Path, DateTimeOffset.UtcNow)));
        var mixedPreview = new RegistryFilePreviewViewModel(
            target.View, RegistryFileLayout.Preview, dialogs, (_, _, _) => Task.CompletedTask, NullLogger.Instance, mixed);
        await mixedPreview.OpenProposalAsync();
        check(mixedPreview.Rows is [{ Operation: "Rename key" }], "The proposal opens with only the changes directly on the selected key");
        mixedPreview.SelectedKeyPath = orion.Address;
        check(
            mixedPreview.Rows is [{ TargetKey: var editedKey }] && editedKey == orion,
            "Selecting a key shows only the edits directly on that key");
        check(mixedPreview.KeyColumnText(mixedPreview.Rows[0]) == "Orion", "By key shows the proposal-relative key name");
        mixedPreview.SelectedKeyPath = target.Parent!.Address;
        check(mixedPreview.Rows.Count == 0, "An ancestor with no changes of its own shows an empty list");
        mixedPreview.SelectedKeyPath = orion.Address;
        mixedPreview.Layout = RegistryFileLayout.AllChanges;
        var groups = RegistryFilePreviewGroup.GroupByKey(mixedPreview.Rows);
        check(
            groups.Select(group => group.Key).SequenceEqual([target, orion, connectivity])
            && groups.SelectMany(group => group).SequenceEqual(mixedPreview.Rows)
            && mixedPreview.Rows[0] is { Operation: "Rename key", PreviousData: var oldPath }
            && oldPath == target.Address, "All changes shows the renamed parent under its original path before its descendants");
        check(
            mixedPreview.Rows.Select(mixedPreview.KeyColumnText).SequenceEqual([target.Name, "Orion", @"Orion\Connectivity"]),
            "The Key column keeps the original name and distinguishes nested proposal paths");
        var opened = new List<RegistryLocation>();
        mixedPreview.OpenKeyRequested += opened.Add;
        check(!mixedPreview.OpenKeyCommand.CanExecute(null), "All changes ignores the hidden tree when no row is selected");
        mixedPreview.SelectedValue = groups[0][0];
        check(mixedPreview.OpenKeyCommand.CanExecute(null), "Selecting the rename enables opening its original key");
        mixedPreview.OpenKeyCommand.Execute(null);
        mixedPreview.SelectedValue = groups[2][0];
        mixedPreview.OpenKeyCommand.Execute(null);
        check(opened.SequenceEqual([target, connectivity]), "Open key follows each selected proposal change");
        mixedPreview.Layout = RegistryFileLayout.Preview;
        check(
            mixedPreview.SelectedKeyPath == orion.Address && mixedPreview.Rows is [{ TargetKey: var restoredKey }] && restoredKey == orion,
            "Switching back to By key restores the selected key");

        if (registry)
        {
            await ApplyProposalToRegistryAsync(check);
            await RenameProposalAsync(check);
            await MixedProposalAsync(check);
        }

        static RegistryProposal.ValueSnapshot Snapshot(RegistryValue value) => new(value.Name, value.Type, (uint)value.Data.Length, value);

        static bool IsError(JsonObject? response) => response?["result"]?["isError"]?.GetValue<bool>() == true;

        static JsonDocument ReadToolResult(JsonObject? response) => JsonDocument.Parse(
            response?["result"]?["content"]?[0]?["text"]?.GetValue<string>()
            ?? throw new InvalidOperationException("Missing tool result."));
    }

    private static async Task ApplyProposalToRegistryAsync(Action<bool, string> check)
    {
        var target = RegistryLocation.Parse(@"HKCU\Software\Regedit.Copilot.Tests." + Guid.NewGuid().ToString("N"));
        using var root = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, target.View);
        var folder = Directory.CreateTempSubdirectory("Regedit.Copilot.JournalTests.");
        var journal = new RegistryJournal(folder.FullName);
        var service = new RegistryService { Journal = journal };
        try
        {
            var linkedBranch = RegistryLocation.Parse(@"HKLM\SYSTEM\CurrentControlSet\Control");
            try
            {
                using var linkedKey = service.OpenProposalKey(linkedBranch);
                check(false, "The proposal handle rejects a registry link anywhere in the path");
            }
            catch (RegistryService.SymbolicLinkException)
            {
                check(true, "The proposal handle rejects a registry link anywhere in the path");
            }

            using var key = root.CreateSubKey(target.SubKey);
            key.SetValue("Timeout", 60, RegistryValueKind.DWord);
            key.SetValue("Label", "old", RegistryValueKind.String);
            key.SetValue("New Value #99", new[] { "first", "line 1\r\nline 2" }, RegistryValueKind.MultiString);
            key.SetValue("New Value #999", new[] { " second ", "third" }, RegistryValueKind.MultiString);
            key.SetValue("Large value", new byte[4096], RegistryValueKind.Binary);
            for (var index = 0; index < 32; index++)
            {
                key.SetValue($"Fixture {index:00}", index, RegistryValueKind.DWord);
            }

            var first = RegistryProposal.ReadValuePage(service, target, 0, CancellationToken.None);
            var last = RegistryProposal.ReadValuePage(
                service, target, first.NextOffset ?? throw new InvalidOperationException("Missing page continuation."),
                CancellationToken.None);
            var values = first.Values.Concat(last.Values).ToArray();
            check(
                first.TotalCount == key.ValueCount
                && last.NextOffset is null
                && values.Select(value => value.Name).SequenceEqual(key.GetValueNames().Order(StringComparer.OrdinalIgnoreCase)),
                "Paged reads include every value name in the selected key");
            check(
                last.Values.Count(value => value is { Type: RegistryValueType.MultiString, Value: not null }) == 2
                && values.Single(value => value.Name == "Large value") is { Type: RegistryValueType.Binary, Size: 4096, Value: null },
                "The registry read includes both multi-strings and preserves metadata for oversized data");
            var observed = values.Select(value => value.Value).OfType<RegistryValue>().ToArray();
            var proposal = await RegistryProposal.CreateAsync(
                target, observed, new Dictionary<string, string> { ["Timeout"] = "120", ["Label"] = "new" }, "Update test values.",
                CancellationToken.None);

            key.SetValue("Label", "changed after review", RegistryValueKind.String);
            var conflict = proposal.Apply(service);
            check(
                conflict is { Status: RegistryProposal.ApplyStatus.OutOfDate, AppliedCount: 0, JournalEntryId: null }
                && (int?)key.GetValue("Timeout") == 60
                && journal.ReadEntries().Length == 0, "A stale value blocks the proposal before any other edit is written");
            key.SetValue("Label", "old", RegistryValueKind.String);
            var applied = proposal.Apply(service);
            var entries = journal.ReadEntries();
            check(
                applied is { Status: RegistryProposal.ApplyStatus.Applied, AppliedCount: 2, JournalEntryId: { } entry }
                && entries.Any(item => item.Id == entry && item.Error is null)
                && (int?)key.GetValue("Timeout") == 120
                && (string?)key.GetValue("Label") == "new"
                && entries.Length == 2, "Applying a valid proposal changes both values and links to its recorded journal edit");
            check(
                proposal.Edits.All(edit => entries.Any(item =>
                    item.Before[0].Snapshot.Keys[0].Values is [var prior]
                    && item.After?[0].Snapshot.Keys[0].Values is [var updated]
                    && prior.Name == edit.Before.Name
                    && prior.SameData(edit.Before)
                    && updated.SameData(edit.After))), "Proposal journal entries record each value before and after the edit");

            var smallJournal = new RegistryJournal(
                folder.CreateSubdirectory("partial").FullName, administratorOnly: false, captureLimit: 2700);
            var partial = await RegistryProposal.CreateAsync(
                target, proposal.Edits.Select(edit => edit.After).ToArray(),
                new Dictionary<string, string> { ["Timeout"] = "180", ["Label"] = new string('x', 900) },
                "Verify that a failed second write reports the first write.", CancellationToken.None);
            var result = partial.Apply(new RegistryService { Journal = smallJournal });
            check(
                result is { Status: RegistryProposal.ApplyStatus.Incomplete, AppliedCount: 1, JournalEntryId: { } partialEntry }
                && smallJournal.ReadEntries().Single().Id == partialEntry
                && (int?)key.GetValue("Timeout") == 180
                && (string?)key.GetValue("Label") == "new",
                $"A partial apply reports the confirmed edit and links to its journal entry ({result.Status}, {result.AppliedCount} confirmed)");
        }
        finally
        {
            root.DeleteSubKey(target.SubKey, throwOnMissingSubKey: false);
            folder.Delete(true);
        }
    }

    private static async Task RenameProposalAsync(Action<bool, string> check)
    {
        const string request = """
                               { "jsonrpc": "2.0", "id": 1, "method": "tools/call", "params": {
                                 "name": "propose_key_rename", "arguments": { "newName": "Fabrikam" }
                               } }
                               """;
        var fixture = RegistryLocation.Parse(
            @"HKCU\Software\Regedit.AgentRename.Tests." + Guid.NewGuid().ToString("N"), RegistryView.Registry32);
        var source = fixture.Child("Contoso");
        var destination = fixture.Child("Fabrikam");
        using var root = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, fixture.View);
        var folder = Directory.CreateTempSubdirectory("Regedit.KeyRename.");
        var journal = new RegistryJournal(Path.Combine(folder.FullName, "journal"));
        var registry = new RegistryService { Journal = journal };
        var reader = new RegistryService(followLinks: false);
        var mcp = new RegistryProposalMcp(
            reader, (_, _, _) => throw new InvalidOperationException("A rename should not require a value read."));
        try
        {
            using (var child = root.CreateSubKey(source.Child("Orion").SubKey))
            {
                child.SetValue("Label", "Contoso");
            }

            mcp.BeginTurn(null, CancellationToken.None, [new(Key: source)], allowFullRegistryRead: true);
            check(
                IsError(await mcp.HandleAsync(request)) && mcp.EndTurn().Proposal is null,
                "Attachments and registry-wide read access do not grant an agent permission to propose a key rename");
            mcp.BeginTurn(source, CancellationToken.None);
            var overrideSource = request.Replace("\"newName\":", "\"path\": \"HKLM\", \"newName\":", StringComparison.Ordinal);
            check(IsError(await mcp.HandleAsync(overrideSource)), "The rename tool rejects a source path supplied by the agent");
            check(
                (await mcp.HandleAsync(request))?["result"]?["isError"]?.GetValue<bool>() == false,
                "The agent can stage a rename of the selected key without reading any values first");
            var proposal = mcp.EndTurn().Proposal ?? throw new InvalidOperationException("Missing staged rename proposal.");
            check(
                proposal.Target == source
                && proposal.RenameDestination == destination
                && proposal.Edits.Count == 0
                && SiblingNames().SequenceEqual(["Contoso"])
                && !journal.ReadEntries().Any(), "Staging the rename leaves the original subtree in place and the journal empty");

            var chat = new AgentChat { Target = source };
            chat.History.Entries.Add(AgentChat.CreateArtifact(proposal, 1, DateTimeOffset.UtcNow));
            var chatFolder = Path.Combine(folder.FullName, "chats");
            new AgentChatStore(chatFolder, NullLogger<AgentChatStore>.Instance).Save(chat);
            var restartedStore = new AgentChatStore(chatFolder, NullLogger<AgentChatStore>.Instance);
            var restored = AgentChat.Restore(restartedStore.Read(chat.Id) ?? throw new InvalidOperationException("Missing rename chat."));
            var artifact = restored.Proposals.Single();
            var reviewed = (RegistryProposal)artifact.Data;
            check(
                reviewed.Rename == proposal.Rename && reviewed.Outcome is null && artifact.Preview == "Contoso → Fabrikam",
                "A reopened chat preserves the rename operation and displays the old and new names in the artifact");

            var dialogs = new Dialogs();
            var model = new RegistryFilePreviewViewModel(
                RegistryView.Registry64, RegistryFileLayout.Split, dialogs,
                (_, _, _) => throw new InvalidOperationException("A rename must not be sent to the .reg importer."), NullLogger.Instance,
                reviewed, approved => Task.FromResult(approved.Apply(registry)));
            await model.OpenProposalAsync();
            check(
                model.IsKeyRename
                && model.Layout == RegistryFileLayout.Preview
                && model.SelectedKeyPath == source.Address
                && model.Rows is [{ Operation: "Rename key", Data: var destinationPath }]
                && destinationPath == destination.Address
                && model.ChangeDetails == $"{source.Address}\n→ {destination.Address}"
                && model.TargetRegistryView == RegistryView.Registry32
                && model.ImportCommand.CanExecute(null),
                "The change grid lists the rename under its selected key and shows both paths in the details pane");
            await model.ImportCommand.ExecuteAsync(null);
            check(
                dialogs.ProposalCalls == 1 && reviewed.Outcome is null && SiblingNames().SequenceEqual(["Contoso"]),
                "Canceling confirmation leaves the key in place");

            dialogs.ImportConfirmed = true;
            await model.ImportCommand.ExecuteAsync(null);
            var recorded = journal.ReadEntries().Single();
            check(
                reviewed.Outcome == new RegistryProposal.ApplyOutcome(RegistryProposal.ApplyStatus.Applied, 1, recorded.Id)
                && SiblingNames().SequenceEqual(["Fabrikam"])
                && registry.ReadValue(destination.Child("Orion"), "Label")?.DisplayPreview == "Contoso"
                && recorded.OperationKind == JournalOperation.RenameKey
                && !model.ImportCommand.CanExecute(null),
                "Apply renames the subtree once, preserves its data, and records the native rename");
            restartedStore.Save(restored);
            var saved = AgentChat.Restore(restartedStore.Read(chat.Id)!).Proposals.Single().Data as RegistryProposal;
            check(saved?.Outcome == reviewed.Outcome, "The applied rename retains its journal entry after reopening");

            journal.Revert(recorded.Id);
            check(SiblingNames().SequenceEqual(["Contoso"]), "The Change Journal can revert an applied key rename");
            var collision = RegistryProposal.ProposeRename(reader, source, destination.Name, CancellationToken.None);
            using (root.CreateSubKey(destination.SubKey))
            {
                check(
                    collision.Apply(registry).Status == RegistryProposal.ApplyStatus.OutOfDate
                    && SiblingNames().Order().SequenceEqual(["Contoso", "Fabrikam"]),
                    "Apply refuses a proposed name that became occupied after review");
            }

            root.DeleteSubKey(destination.SubKey);

            var stale = RegistryProposal.ProposeRename(reader, source, "AnotherName", CancellationToken.None);
            using var key = root.OpenSubKey(source.SubKey, writable: true)!;
            key.SetValue("Changed", "since review");
            check(
                stale.Apply(registry).Status == RegistryProposal.ApplyStatus.OutOfDate && SiblingNames().Contains("Contoso"),
                "Apply refuses to rename a source key that changed after staging");

            var next = RegistryProposal.ProposeRename(reader, source, "AnotherName", CancellationToken.None);
            key.SetValue("Changed", "equal length");
            // Simulate two writes in the same clock tick regardless of the host's timer resolution.
            var sameTime = next.Rename! with { SourceLastWrite = RegistryService.ReadLastWriteTime(key)!.Value };
            check(
                RegistryProposal.RestoreRename(source, sameTime).Apply(registry).Status == RegistryProposal.ApplyStatus.OutOfDate
                && SiblingNames().Contains("Contoso"),
                "A same-size value change blocks a saved rename even when the last-write timestamp matches");

            var beforeChild = RegistryProposal.ProposeRename(reader, source, destination.Name, CancellationToken.None);
            using (key.CreateSubKey("NewChild"))
            {
                var sameTimeWithChild = beforeChild.Rename! with { SourceLastWrite = RegistryService.ReadLastWriteTime(key)!.Value };
                check(
                    RegistryProposal.RestoreRename(source, sameTimeWithChild).Apply(registry).Status
                    == RegistryProposal.ApplyStatus.OutOfDate,
                    "An immediate child change blocks a rename even when the last-write timestamp matches");
            }

            var current = RegistryProposal.ProposeRename(reader, source, destination.Name, CancellationToken.None);
            var legacy = RegistryProposal.RestoreRename(source, current.Rename! with { SourceHash = null });
            check(
                legacy.Apply(registry).Status == RegistryProposal.ApplyStatus.OutOfDate && SiblingNames().Contains("Contoso"),
                "A legacy rename remains reviewable but cannot be applied without its original source hash");

            var edits = await RegistryProposal.CreateAsync(
                source, [new(source, registry.ReadValue(source, "Changed")!, "confirmed")], "Edit then rename", CancellationToken.None);
            check(
                edits.WithRename(current).Apply(registry) is { Status: RegistryProposal.ApplyStatus.Applied, AppliedCount: 2 }
                && registry.ReadValue(destination, "Changed")?.DisplayData == "confirmed",
                "The final rename check accepts the proposal's own direct value edit");
        }
        finally
        {
            root.DeleteSubKeyTree(fixture.SubKey, throwOnMissingSubKey: false);
            folder.Delete(recursive: true);
        }

        string[] SiblingNames() => registry.SubKeys(fixture);
        static bool IsError(JsonObject? response) => response?["result"]?["isError"]?.GetValue<bool>() == true;
    }

    private static async Task MixedProposalAsync(Action<bool, string> check)
    {
        const string read = """
                            { "jsonrpc": "2.0", "id": 1, "method": "tools/call", "params": { "name": "read_key", "arguments": {} } }
                            """;
        const string submit = """
                              { "jsonrpc": "2.0", "id": 2, "method": "tools/call", "params": { "name": "submit_proposal", "arguments": {
                                "reason": "Edit the values and rename the key", "newName": "Fabrikam",
                                "edits": [{ "name": "Timeout", "data": "120" }, { "name": "Label", "data": "new" }]
                              } } }
                              """;
        const string renameOnly = """
                                  { "jsonrpc": "2.0", "id": 3, "method": "tools/call", "params": {
                                    "name": "propose_key_rename", "arguments": { "newName": "OtherName" }
                                  } }
                                  """;
        var fixture = RegistryLocation.Parse(
            @"HKCU\Software\Regedit.MixedProposal." + Guid.NewGuid().ToString("N"), RegistryView.Registry32);
        var source = fixture.Child("Contoso");
        var destination = fixture.Child("Fabrikam");
        var orion = source.Child("Orion");
        var connectivity = orion.Child("Connectivity");
        var renamedOrion = destination.Child("Orion");
        var renamedConnectivity = renamedOrion.Child("Connectivity");
        using var root = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, fixture.View);
        var folder = Directory.CreateTempSubdirectory("Regedit.MixedProposal.");
        var journal = new RegistryJournal(folder.CreateSubdirectory("journal").FullName);
        var registry = new RegistryService { Journal = journal };
        var reader = new RegistryService(followLinks: false);
        var mcp = new RegistryProposalMcp(reader, (key, offset, token) => RegistryProposal.ReadValuePage(reader, key, offset, token));
        try
        {
            using (var key = root.CreateSubKey(orion.SubKey))
            {
                key.SetValue("Timeout", 60);
            }

            using (var key = root.CreateSubKey(connectivity.SubKey))
            {
                key.SetValue("Label", "old");
            }

            mcp.BeginTurn(source, CancellationToken.None);
            foreach (var target in new[] { orion, connectivity })
            {
                var readRequest = JsonNode.Parse(read)!;
                readRequest["params"]!["arguments"] = new JsonObject { ["key"] = Key(target) };
                await mcp.HandleAsync(readRequest.ToJsonString());
            }

            var label = new string('x', 300) + "\r\nend ";
            var request = JsonNode.Parse(submit)!;
            var requestedEdits = request["params"]!["arguments"]!["edits"]!.AsArray();
            requestedEdits[0]!["key"] = Key(orion);
            requestedEdits[1]!["key"] = Key(connectivity);
            requestedEdits[1]!["data"] = label;
            check(
                (await mcp.HandleAsync(request.ToJsonString()))?["result"]?["isError"]?.GetValue<bool>() == false,
                "One MCP call stages deeper subkey edits and the selected key rename");
            check(
                (await mcp.HandleAsync(renameOnly))?["result"]?["isError"]?.GetValue<bool>() == true,
                "A rename-only tool call cannot replace the value edits in a mixed draft");
            var proposal = mcp.EndTurn().Proposal ?? throw new InvalidOperationException("Missing mixed proposal.");
            check(
                proposal.ChangeCount == 3
                && proposal.RenameDestination == destination
                && registry.Read(source).Values.Length == 0
                && proposal.Edits.Select(edit => edit.Key).SequenceEqual([orion, connectivity])
                && registry.SubKeys(fixture).SequenceEqual(["Contoso"])
                && journal.ReadEntries().Length == 0, "Staging the combined proposal keeps the original registry key and journal intact");

            var chat = new AgentChat { Target = source };
            chat.History.Entries.Add(AgentChat.CreateArtifact(proposal, 1, DateTimeOffset.UtcNow));
            var store = new AgentChatStore(folder.CreateSubdirectory("chats").FullName, NullLogger<AgentChatStore>.Instance);
            store.Save(chat);
            var reopened = AgentChat.Restore(store.Read(chat.Id) ?? throw new InvalidOperationException("Missing mixed chat."));
            var transcript = reopened.ExportMarkdown();
            check(
                transcript.Contains(orion.Path, StringComparison.Ordinal)
                && transcript.Contains(connectivity.Path, StringComparison.Ordinal)
                && transcript.Contains(new string('x', 300) + "\\r\\nend ", StringComparison.Ordinal)
                && transcript.IndexOf("Rename key: " + source.Path, StringComparison.Ordinal)
                > transcript.IndexOf(connectivity.Path, StringComparison.Ordinal)
                && transcript.Contains(destination.Path, StringComparison.Ordinal),
                "Conversation export shows full subkey edits followed by the old and new paths of the rename");
            var reviewed = (RegistryProposal)reopened.Proposals.Single().Data;
            var dialogs = new Dialogs();
            var model = new RegistryFilePreviewViewModel(
                RegistryView.Registry64, RegistryFileLayout.Split, dialogs,
                (_, _, _) => throw new InvalidOperationException("A mixed proposal must use journaled writes."), NullLogger.Instance,
                reviewed, approved => Task.FromResult(approved.Apply(registry)));
            await model.OpenProposalAsync();
            check(
                model.IsKeyRename
                && model.SelectedKeyPath == source.Address
                && model.OpenKeyCommand.CanExecute(null)
                && model.Rows is [{ Operation: "Rename key", TargetKey: var renameKey, Data: var destinationPath }]
                && renameKey == source
                && destinationPath == destination.Address
                && model.ChangeDetails == $"{source.Address}\n→ {destination.Address}"
                && model.TargetRegistryView == fixture.View
                && model.ImportCommand.CanExecute(null), "A reopened mixed proposal initially shows the rename on its selected key");
            check(
                model.CreatePreviewKey(fixture.Path, fixture.Name, RegistryFileKeyChange.None).ChangeSuffix.Length == 0
                && model.CreatePreviewKey(source.Path, source.Name, RegistryFileKeyChange.None) is
                    { ChangeSuffix: "  → Fabrikam", AccessibleName: "Contoso, rename to Fabrikam" }
                && model.CreatePreviewKey(orion.Path, orion.Name, RegistryFileKeyChange.None) is
                    { ChangeSuffix: "  *", AccessibleName: "Orion, value edits" },
                "The proposal tree marks direct value edits and shows the new name beside the rename source");
            model.SelectedKeyPath = connectivity.Address;
            model.SelectedValue = model.Rows.Single();
            check(
                model.ChangeDetailsHeading == "Label"
                && model.ChangeDetails == $"{connectivity.Address}\n\"old\" → \"" + new string('x', 300) + "\\r\\nend \"",
                "Selecting a subkey filters its changes and reveals the full before and after values");
            await model.ImportCommand.ExecuteAsync(null);
            check(
                dialogs.ProposalCalls == 1 && reviewed.Outcome is null && journal.ReadEntries().Length == 0,
                "One confirmation controls the entire mixed proposal");

            using (root.CreateSubKey(destination.SubKey))
            {
                var blocked = reviewed.Apply(registry);
                check(
                    blocked is { Status: RegistryProposal.ApplyStatus.OutOfDate, AppliedCount: 0 }
                    && registry.ReadValue(orion, "Timeout")?.EditText(hex: false) == "60"
                    && registry.ReadValue(connectivity, "Label")?.DisplayData == "old"
                    && journal.ReadEntries().Length == 0, "An occupied rename destination blocks every value edit in the batch");
            }

            root.DeleteSubKey(destination.SubKey);
            using (var changed = root.OpenSubKey(connectivity.SubKey, writable: true)!)
            {
                changed.SetValue("Label", "changed outside the proposal");
                var stale = reviewed.Apply(registry);
                check(
                    stale is { Status: RegistryProposal.ApplyStatus.OutOfDate, AppliedCount: 0 }
                    && registry.ReadValue(orion, "Timeout")?.EditText(hex: false) == "60"
                    && journal.ReadEntries().Length == 0, "A conflict in a later subkey prevents the first value edit and the rename");
                changed.SetValue("Label", "old");
            }

            dialogs.ImportConfirmed = true;
            await model.ImportCommand.ExecuteAsync(null);
            var journalEntries = journal.ReadEntries();
            check(
                reviewed.Outcome == new RegistryProposal.ApplyOutcome(RegistryProposal.ApplyStatus.Applied, 3, journalEntries.Last().Id)
                && registry.SubKeys(fixture).SequenceEqual(["Fabrikam"])
                && registry.ReadValue(renamedOrion, "Timeout")?.EditText(hex: false) == "120"
                && registry.ReadValue(renamedConnectivity, "Label")?.DisplayData == label
                && !model.ImportCommand.CanExecute(null),
                "Confirming Apply from a filtered preview edits both subkeys before renaming their parent in one batch");

            check(
                journalEntries.Select(entry => entry.OperationKind).SequenceEqual(
                    [JournalOperation.EditValue, JournalOperation.EditValue, JournalOperation.RenameKey])
                && journalEntries.Take(2).Select(entry => entry.Before[0].Scope.ValueNames!.Single()).SequenceEqual(["Timeout", "Label"]),
                "The journal records the two reviewed value edits before the key rename");
            check(
                journalEntries.Take(2).Select(entry => entry.Before[0].Scope.Location).SequenceEqual([orion, connectivity]),
                "Journal entries name the exact subkeys edited before the rename");

            using (var key = root.OpenSubKey(destination.SubKey, writable: true)!)
            {
                key.SetValue("Large value", new byte[12000]);
            }

            var timeout = registry.ReadValue(renamedOrion, "Timeout")!;
            var next = await RegistryProposal.CreateAsync(
                destination, [new(renamedOrion, timeout, "180")], "Update the value before renaming the key", CancellationToken.None);
            var partial = next.WithRename(RegistryProposal.ProposeRename(reader, destination, "OtherName", CancellationToken.None));
            var smallJournal = new RegistryJournal(
                folder.CreateSubdirectory("partial").FullName, administratorOnly: false, captureLimit: 6000);
            var result = partial.Apply(new RegistryService { Journal = smallJournal });
            using var retained = root.OpenSubKey(renamedOrion.SubKey);
            check(
                result is { Status: RegistryProposal.ApplyStatus.Incomplete, AppliedCount: 1, JournalEntryId: { } entryId }
                && smallJournal.ReadEntries().Single().Id == entryId
                && (int?)retained!.GetValue("Timeout") == 180
                && registry.SubKeys(fixture).SequenceEqual(["Fabrikam"]),
                "A failed rename after a confirmed write reports the applied value edit and its journal entry");
        }
        finally
        {
            root.DeleteSubKeyTree(fixture.SubKey, throwOnMissingSubKey: false);
            folder.Delete(recursive: true);
        }

        static JsonObject Key(RegistryLocation key) => new() { ["path"] = key.Path, ["view"] = 32 };
    }

    private static RegistryFilePreviewViewModel Create(Dialogs dialogs, Func<string, string, RegistryView, Task>? import = null)
    {
        return new RegistryFilePreviewViewModel(
            RegistryView.Registry32, RegistryFileLayout.Split, dialogs, import ?? ((_, _, _) => Task.CompletedTask), NullLogger.Instance);
    }

    private static List<(string Title, string Message, NoticeKind Kind)> CaptureNotices(RegistryFilePreviewViewModel model)
    {
        var notices = new List<(string Title, string Message, NoticeKind Kind)>();
        model.Notice += (title, message, kind) => notices.Add((title, message, kind));
        return notices;
    }

    private static async Task<string> WriteAsync(string directory, string name, string text = Source)
    {
        var path = Path.Combine(directory, name);
        await File.WriteAllTextAsync(path, text, new UTF8Encoding(true, true));
        return path;
    }

    private static async Task SettledAsync(RegistryFilePreviewViewModel model)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (model.IsParsing && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10);
        }

        if (model.IsParsing)
        {
            throw new InvalidOperationException("The registry file preview did not settle.");
        }
    }

    private static async Task DocumentAsync(string directory, Action<bool, string> check)
    {
        var file = await WriteAsync(directory, "document.reg");
        var dialogs = new Dialogs();
        var model = Create(dialogs);
        var notices = CaptureNotices(model);
        check(
            !model.SaveCommand.CanExecute(null)
            && !model.ImportCommand.CanExecute(null)
            && model.OpenCommand.CanExecute(null)
            && model.Layout == RegistryFileLayout.Split, "An empty file model exposes open but disables commands that require a document");
        var sourceLoaded = 0;
        model.SourceLoaded += () => sourceLoaded++;
        await model.OpenAsync(file);
        check(
            sourceLoaded == 1
            && model.Text == Source
            && model.FilePath == file
            && !model.IsDirty
            && model.Document?.CanImport == true
            && model.ImportCommand.CanExecute(null)
            && model.TargetRegistryView == RegistryView.Registry32
            && model.Title == "document.reg",
            "Loading populates source, file identity, target view and command state without a native editor");
        check(
            model.SelectedKeyPath == Key && model.Rows.Count == 2 && model.Rows[1].Data == "original",
            "The file model selects its first key and builds source-order value rows");

        var jumps = new List<(int Line, bool Focus)>();
        model.SourceLineRequested += (line, focus) => jumps.Add((line, focus));
        model.SelectedValue = model.Rows[1];
        check(jumps is [(3, false)], "Selecting a preview row requests its source line without stealing focus");
        jumps.Clear();
        model.Text = Header
                     + "["
                     + Key
                     + "]\r\n\"Value\"=\"edited\"\r\n"
                     + "["
                     + Key
                     + "\\Child]\r\n@=\"child\"\r\n"
                     + "[-"
                     + Key
                     + "]\r\n["
                     + Key
                     + "]\r\n\"After\"=\"retained\"\r\n";
        check(
            model.IsDirty && model.Title.EndsWith(" *") && model.Document is null && !model.ImportCommand.CanExecute(null),
            "Editing invalidates import immediately and marks the document dirty");
        model.SelectSourceLine(8);
        await SettledAsync(model);
        check(
            model.Document?.KeyChanges[Key] == RegistryFileKeyChange.Recreate
            && model.Rows.Select(row => row.Operation)
                .SequenceEqual(["Create/open key", "Set value", "Delete key", "Create/open key", "Set value"]),
            "The preview model retains sequential delete/recreate instructions");
        check(jumps.Count == 0, "Parsing and source-driven selection never request a caret jump");
        check(model.Rows.All(row => model.KeyColumnText(row) == Key), "File instructions show the selected path in the Key column");

        model.Layout = RegistryFileLayout.AllChanges;
        var groups = RegistryFilePreviewGroup.GroupByKey(model.Rows);
        check(
            groups.Select(group => group.Key.Address).SequenceEqual([Key, Key + "\\Child", Key])
            && groups.Select(group => group.Count).SequenceEqual([2, 2, 3])
            && groups.SelectMany(group => group).Select(row => row.Line).SequenceEqual([2, 3, 4, 5, 6, 7, 8]),
            "All changes groups adjacent instructions without moving a later delete and recreate ahead of a child key");
        model.SelectedValue = model.Rows[3];
        check(model.KeyColumnText(model.Rows[3]) == Key + "\\Child", "All changes shows each file instruction's own key");
        RegistryLocation? child = null;
        model.OpenKeyRequested += key => child = key;
        model.SelectRegistry64Command.Execute(null);
        model.OpenKeyCommand.Execute(null);
        check(
            child?.Address == Key + "\\Child" && child.View == RegistryView.Registry64 && !model.GoToSelectedKeyCommand.CanExecute(null),
            "All changes opens the row in the current import view without moving the caret");
        model.SelectRegistry32Command.Execute(null);
        model.Layout = RegistryFileLayout.Preview;
        check(
            model.SelectedKeyPath == Key && model.Rows.Count == 5 && jumps.Count == 0,
            "Switching back from All changes restores the key and keeps the editor caret");

        model.Text = Header + "[" + Key + "]\r\n\"Broken\"=unknown\r\n";
        await SettledAsync(model);
        check(
            !model.ImportCommand.CanExecute(null)
            && model.DiagnosticLine == 3
            && notices.Count == 0
            && model.HasDiagnostics
            && model.IsProblemsExpanded, "Invalid source disables import and opens Problems without an operation notice");
        model.Layout = RegistryFileLayout.AllChanges;
        model.GoToErrorCommand.Execute(null);
        check(
            model.Layout == RegistryFileLayout.Split && jumps[^1] == (3, true),
            "Go to error requests an editor-visible layout and focused source navigation");

        var navigation = new List<RegistryLocation>();
        model.OpenKeyRequested += navigation.Add;
        model.Text = Source;
        model.Text = Source.Replace("original", "latest", StringComparison.Ordinal);
        model.Text = Source;
        await SettledAsync(model);
        check(
            !model.IsDirty && model.Document?.Diagnostics.Count == 0 && notices.Count == 0 && model.Rows[1].Data == "original",
            "Rapid edits publish only the current preview and restoring saved text clears dirty state");
        model.OpenKeyCommand.Execute(null);
        check(
            navigation is [{ View: RegistryView.Registry32 }] && navigation[0].Address == Key,
            "Open key carries the selected path and explicit registry view");
        model.SelectRegistry64Command.Execute(null);
        model.OpenKeyCommand.Execute(null);
        check(navigation[^1].View == RegistryView.Registry64, "Changing the target view affects key navigation");

        var history = new List<bool>();
        model.EditHistoryRequested += history.Add;
        model.SetEditorHistory(true, false);
        model.UndoCommand.Execute(null);
        model.RedoCommand.Execute(null);
        check(
            history is [false] && model.UndoCommand.CanExecute(null) && !model.RedoCommand.CanExecute(null),
            "History commands use editor-reported availability and request native history operations");
        await model.CloseCommand.ExecuteAsync(null);
        check(
            model.IsClosed && !model.SaveCommand.CanExecute(null) && !model.UndoCommand.CanExecute(null),
            "Closing a clean document disables all editing commands");
    }

    private static async Task FileCommandsAsync(string directory, Action<bool, string> check)
    {
        var file = await WriteAsync(directory, "commands.reg");
        var other = await WriteAsync(directory, "other.reg", Source.Replace("original", "other", StringComparison.Ordinal));
        var dialogs = new Dialogs();
        var model = Create(dialogs);
        var notices = CaptureNotices(model);
        await model.OpenAsync(file);
        var saves = 0;
        model.Saved += () => saves++;
        model.Text = Source.Replace("original", "edited", StringComparison.Ordinal);
        dialogs.Choice = RegistryFileSaveChoice.Cancel;
        await model.ReloadCommand.ExecuteAsync(null);
        await model.OpenAsync(other);
        await model.OpenCommand.ExecuteAsync(null);
        check(
            model.IsDirty && model.FilePath == file && dialogs.OpenCalls == 0 && model.Text.Contains("edited", StringComparison.Ordinal),
            "Cancel preserves unsaved edits during reload, host navigation and the open command");
        dialogs.Choice = RegistryFileSaveChoice.Discard;
        dialogs.OpenFile = null;
        await model.OpenCommand.ExecuteAsync(null);
        check(model.IsDirty && model.FilePath == file, "Canceling the picker after Discard leaves the original dirty document intact");
        await model.ReloadCommand.ExecuteAsync(null);
        check(!model.IsDirty && model.Text == Source, "Confirmed reload restores disk contents");

        model.Text = Source.Replace("original", "saved", StringComparison.Ordinal);
        await model.SaveCommand.ExecuteAsync(null);
        var savedBytes = await File.ReadAllBytesAsync(file);
        check(
            !model.IsDirty
            && saves == 1
            && savedBytes.AsSpan().StartsWith(Encoding.UTF8.GetPreamble())
            && (await File.ReadAllTextAsync(file)).Contains("saved", StringComparison.Ordinal),
            "Save preserves encoding and requests the editor save point after committing the document");
        model.Text = Source.Replace("original", "unsaved", StringComparison.Ordinal);
        await File.WriteAllTextAsync(file, Source + "; external\r\n", new UTF8Encoding(true, true));
        await model.SaveCommand.ExecuteAsync(null);
        check(
            model.IsDirty
            && saves == 1
            && notices.LastOrDefault().Kind == NoticeKind.Error
            && (await File.ReadAllTextAsync(file)).Contains("; external", StringComparison.Ordinal),
            "An external edit prevents overwrite, retains dirty state and publishes a recoverable error");

        dialogs.SaveFile = null;
        await model.SaveAsCommand.ExecuteAsync(null);
        check(model.FilePath == file && model.IsDirty, "Canceling Save as preserves file identity and edits");
        var copy = Path.Combine(directory, "copy.reg");
        dialogs.SaveFile = copy;
        await model.SaveAsCommand.ExecuteAsync(null);
        check(
            model.FilePath == copy && !model.IsDirty && saves == 2 && await File.ReadAllTextAsync(copy) == model.Text,
            "Save as commits current text and switches the document identity");
        model.Text += "; keep before open\r\n";
        dialogs.Choice = RegistryFileSaveChoice.Save;
        dialogs.OpenFile = other;
        model.SetEditorHistory(true, true);
        await model.OpenCommand.ExecuteAsync(null);
        check(
            model.FilePath == other
            && !model.IsDirty
            && !model.UndoCommand.CanExecute(null)
            && (await File.ReadAllTextAsync(copy)).Contains("; keep before open", StringComparison.Ordinal),
            "Save before opening commits the old document and resets history availability for the new one");
        await model.TryCloseAsync();
    }

    private static async Task DiagnosticsAsync(string directory, Action<bool, string> check)
    {
        var invalid = Header + "[" + Key + "]\r\n\"First\"=unknown\r\n\"Second\"=dword:invalid\r\n";
        var file = await WriteAsync(directory, "problems.reg", invalid);
        var model = Create(new Dialogs());
        var notices = CaptureNotices(model);
        var jumps = new List<(int Line, bool Focus)>();
        model.SourceLineRequested += (line, focus) => jumps.Add((line, focus));
        await model.OpenAsync(file);
        check(
            model.Diagnostics.Select(error => error.Line).SequenceEqual([3, 4])
            && model.Diagnostics.All(error => error.Message.Length > 0)
            && model.DiagnosticsSummary == "2 errors"
            && model.HasDiagnostics
            && !model.HasNoDiagnostics
            && model.IsProblemsExpanded
            && notices.Count == 0, "Problems exposes every parser error with its line and message without using an InfoBar");
        check(jumps.Count == 0, "Publishing diagnostics never requests a caret jump");

        var previous = model.Diagnostics;
        model.IsProblemsExpanded = false;
        model.Text = invalid + "; typing\r\n";
        check(
            model.IsParsing
            && ReferenceEquals(model.Diagnostics, previous)
            && !model.CanNavigateDiagnostics
            && !model.GoToDiagnosticCommand.CanExecute(previous[0]),
            "Pending parsing retains the Problems list and temporarily disables stale navigation");
        await SettledAsync(model);
        check(
            !model.IsProblemsExpanded && jumps.Count == 0,
            "Editing an invalid file preserves a collapsed Problems panel and leaves the caret alone");
        check(
            !model.GoToDiagnosticCommand.CanExecute(new RegistryFileDiagnostic(999, "Stale error")),
            "Diagnostics that do not belong to the current parse cannot navigate the editor");

        model.Layout = RegistryFileLayout.Preview;
        model.ShowProblemsCommand.Execute(null);
        check(
            model.Layout == RegistryFileLayout.Split && model.IsProblemsExpanded && jumps.Count == 0,
            "Showing Problems from preview-only reveals the editor without moving the caret");
        model.Layout = RegistryFileLayout.Editor;
        model.GoToDiagnosticCommand.Execute(model.Diagnostics[1]);
        check(
            model.Layout == RegistryFileLayout.Editor && jumps is [(4, true)],
            "Choosing any problem focuses its source line while preserving editor-only mode");

        model.Text = Source;
        await SettledAsync(model);
        check(
            !model.HasDiagnostics
            && model.HasNoDiagnostics
            && model.Diagnostics.Count == 0
            && !model.ShowProblemsCommand.CanExecute(null)
            && !model.GoToDiagnosticCommand.CanExecute(previous[0])
            && model.ImportCommand.CanExecute(null), "Correcting the file removes Problems and disables stale problem navigation");
        model.Text = invalid;
        await SettledAsync(model);
        check(
            model.IsProblemsExpanded && jumps is [(4, true)],
            "A new set of errors opens Problems without stealing editor focus or moving its caret");
        await model.TryCloseAsync();
    }

    private static async Task DiagnosticNoticeAsync(string directory, Action<bool, string> check)
    {
        var file = await WriteAsync(directory, "diagnostic-notice.reg");
        var model = Create(new Dialogs());
        var notices = CaptureNotices(model);
        await model.OpenAsync(file);
        model.Text = Header + "[" + Key + "]\r\n\"Broken\"=invalid\r\n";
        await SettledAsync(model);
        await model.SaveCommand.ExecuteAsync(null);
        check(
            notices.LastOrDefault().Title == "File saved"
            && model.DiagnosticLine == 3
            && model.GoToErrorCommand.CanExecute(null)
            && !model.ImportCommand.CanExecute(null),
            "Saving invalid source preserves diagnostic navigation independently of the operation notice");
        var requestedLine = 0;
        model.SourceLineRequested += (line, _) => requestedLine = line;
        model.GoToErrorCommand.Execute(null);
        check(requestedLine == 3, "The saved document's diagnostic still navigates to its source error");
        model.Text = Source;
        await SettledAsync(model);
        check(
            model.DiagnosticLine is null
            && !model.GoToErrorCommand.CanExecute(null)
            && model.ImportCommand.CanExecute(null)
            && notices.Count == 1
            && notices.LastOrDefault().Title == "File saved",
            "Correcting the source clears diagnostic navigation while preserving the operation notice");
        await model.TryCloseAsync();
    }

    private static async Task ImportAsync(string directory, Action<bool, string> check)
    {
        var file = await WriteAsync(directory, "import.reg");
        var dialogs = new Dialogs();
        string? snapshot = null, importedText = null, importedSource = null;
        RegistryView? importedView = null;
        var calls = 0;
        var failImport = false;
        var model = Create(
            dialogs, async (path, source, view) =>
            {
                calls++;
                snapshot = path;
                importedText = await File.ReadAllTextAsync(path);
                importedSource = source;
                importedView = view;
                if (failImport)
                {
                    throw new IOException("Test import failure");
                }
            });
        var notices = CaptureNotices(model);
        await model.OpenAsync(file);
        model.Text = Header + ";Requires=Logoff\r\n[" + Key + "]\r\n\"Value\"=\"unsaved\"\r\n";
        await SettledAsync(model);
        dialogs.ImportConfirmed = false;
        await model.ImportCommand.ExecuteAsync(null);
        check(
            calls == 0 && model.IsDirty && await File.ReadAllTextAsync(file) == Source,
            "Canceling import neither writes to the registry nor saves the source file");

        var confirmedText = model.Text;
        dialogs.ImportConfirmed = true;
        dialogs.OnImportConfirmation = () =>
        {
            check(
                model.IsBusy
                && !model.CanInteract
                && !model.SaveCommand.CanExecute(null)
                && !model.SelectRegistry64Command.CanExecute(null), "Import confirmation gates other document commands");
            model.SelectRegistry64Command.Execute(null);
            model.Text = Source;
        };
        await model.ImportCommand.ExecuteAsync(null);
        check(
            calls == 1
            && importedView == RegistryView.Registry32
            && importedSource == file
            && importedText == confirmedText
            && snapshot is not null
            && !File.Exists(snapshot)
            && await File.ReadAllTextAsync(file) == Source,
            "Import uses the confirmed unsaved snapshot and target view, then removes the temporary file");
        check(
            notices.LastOrDefault().Title == "Import complete"
            && notices.LastOrDefault().Kind == NoticeKind.Success
            && notices.LastOrDefault().Message.Contains("File recommends: Sign out.", StringComparison.Ordinal),
            "Successful import follow-up comes from the imported snapshot metadata");

        dialogs.OnImportConfirmation = null;
        failImport = true;
        await model.ImportCommand.ExecuteAsync(null);
        check(
            notices.LastOrDefault().Title == "Couldn't import the registry file"
            && notices.LastOrDefault().Kind == NoticeKind.Error
            && model.CanInteract
            && snapshot is not null
            && !File.Exists(snapshot)
            && !notices.LastOrDefault().Message.Contains("File recommends", StringComparison.Ordinal),
            "Failed imports restore command availability, remove snapshots and do not publish success follow-up");
        model.Text = Header + "[" + Key + "]\r\n\"Value\"=bad\r\n";
        var confirmations = dialogs.ImportCalls;
        await model.ImportCommand.ExecuteAsync(null);
        check(
            calls == 2 && dialogs.ImportCalls == confirmations,
            "Import validates current source even when a disabled command is invoked directly");
        dialogs.Choice = RegistryFileSaveChoice.Discard;
        await model.TryCloseAsync();
    }

    private static async Task CloseAsync(string directory, Action<bool, string> check)
    {
        var file = await WriteAsync(directory, "close.reg");
        var dialogs = new Dialogs { Choice = RegistryFileSaveChoice.Cancel };
        var model = Create(dialogs);
        var notices = CaptureNotices(model);
        await model.OpenAsync(file);
        model.Text += "; edited\r\n";
        var closed = 0;
        model.CloseRequested += () => closed++;
        check(
            !await model.TryCloseAsync() && !model.IsClosed && model.IsDirty && model.CanInteract && closed == 0,
            "Canceled close preserves the document and resumes interaction");
        var reply = new TaskCompletionSource<RegistryFileSaveChoice>(TaskCreationOptions.RunContinuationsAsynchronously);
        dialogs.CloseReply = reply.Task;
        var pending = model.TryCloseAsync();
        var prompts = dialogs.ChangesCalls;
        check(
            !await model.TryCloseAsync() && dialogs.ChangesCalls == prompts && model.IsBusy,
            "Repeated document close requests share the active confirmation without opening another dialog");
        reply.SetResult(RegistryFileSaveChoice.Save);
        check(
            await pending
            && model.IsClosed
            && !model.IsDirty
            && closed == 1
            && (await File.ReadAllTextAsync(file)).Contains("; edited", StringComparison.Ordinal),
            "Saving during close persists edits and requests one native close");
        check(await model.TryCloseAsync() && closed == 1, "An approved close is idempotent");
        var failures = new List<(string Title, string Message, NoticeKind Kind)>();
        model.Notice += (title, message, kind) => failures.Add((title, message, kind));
        model.ReportFailure(new IOException("Native window close failed"));
        check(
            notices.LastOrDefault().Kind == NoticeKind.Error
            && notices.Count > 0
            && notices.LastOrDefault().Message == "Native window close failed",
            "The native close boundary can publish an observed error through the file model");

        model.ReportFailure(new IOException("Native window close failed"));
        check(
            failures.Count == 2
            && failures.All(notice => notice.Message == "Native window close failed" && notice.Kind == NoticeKind.Error),
            "Repeated file-operation failures each publish a notification event");

        var failedSaveFile = await WriteAsync(directory, "failed-close-save.reg");
        var failedSaveDialogs = new Dialogs { Choice = RegistryFileSaveChoice.Save };
        var failedSave = Create(failedSaveDialogs);
        var failedSaveNotices = CaptureNotices(failedSave);
        await failedSave.OpenAsync(failedSaveFile);
        failedSave.Text += "; unsaved close\u005cn";
        await File.WriteAllTextAsync(failedSaveFile, Source + "; external change\u005cn", new UTF8Encoding(true, true));
        check(
            !await failedSave.TryCloseAsync()
            && failedSave.IsDirty
            && !failedSave.IsClosed
            && failedSave.CanInteract
            && failedSaveNotices.LastOrDefault().Kind == NoticeKind.Error,
            "A failed save prevents close and leaves the edited document available for recovery");
        failedSaveDialogs.Choice = RegistryFileSaveChoice.Discard;
        check(await failedSave.TryCloseAsync(), "A failed close can be retried with an explicit discard");

        var discard = Create(new Dialogs { Choice = RegistryFileSaveChoice.Discard });
        await discard.OpenAsync(file);
        discard.Text = "invalid pending parse";
        check(await discard.TryCloseAsync(), "Discard can close a document while its preview is pending");
        await Task.Delay(300);
        check(discard.IsClosed && discard.Document is null && !discard.IsParsing, "A canceled parse cannot publish a document after close");
    }

    private static Task<bool> UnexpectedTabPrompt(int tabCount) =>
        throw new InvalidOperationException($"Unexpected prompt for {tabCount} tabs.");

    private static async Task ShellCloseAsync(string directory, Action<bool, string> check)
    {
        var settings = AppSettings.Load(Path.Combine(directory, "shell-settings.json"));
        var registry = new RegistryService();
        var shell = new MainWindowViewModel(
            settings, SettingsViewModelTests.CreateForWindow(settings), new InvestigationStore(settings, () => { }), registry,
            location => new BrowserViewModel(registry, location), NullLogger<MainWindowViewModel>.Instance,
            NotesStoreTests.CreateStore(settings));
        var file = await WriteAsync(directory, "shell.reg");
        var firstDialogs = new Dialogs { Choice = RegistryFileSaveChoice.Cancel };
        var first = Create(firstDialogs);
        var second = Create(new Dialogs());
        await first.OpenAsync(file);
        await second.OpenAsync(file);
        first.Text += "; dirty child\r\n";
        shell.RegisterRegistryFile(first);
        shell.RegisterRegistryFile(second);
        check(
            !await shell.TryCloseAsync(UnexpectedTabPrompt, _ => Task.FromResult(NoteCloseChoice.Discard))
            && !shell.CanCloseWindow
            && !second.IsClosed
            && shell.CanOpenRegistryFile
            && !shell.NoteStore.IsPaused, "A canceled file close stops application shutdown and resumes the shell");

        var reply = new TaskCompletionSource<RegistryFileSaveChoice>(TaskCreationOptions.RunContinuationsAsynchronously);
        firstDialogs.CloseReply = reply.Task;
        var releaseWatch = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        shell.StartWatch(
            RegistryLocation.Parse(@"HKCU\Software"), "RegeditCloseTest", async update =>
            {
                await releaseWatch.Task;
                update();
            });
        var stopping = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        shell.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(shell.IsStoppingWatches) && shell.IsStoppingWatches)
            {
                stopping.TrySetResult();
            }
        };
        var closing = shell.TryCloseAsync(UnexpectedTabPrompt, _ => Task.FromResult(NoteCloseChoice.Discard));
        check(
            shell.IsClosing
            && !shell.CanOpenRegistryFile
            && !await shell.TryCloseAsync(UnexpectedTabPrompt, _ => throw new InvalidOperationException("Duplicate shell close")),
            "Application close owns reentrancy and blocks opening more file windows");
        reply.SetResult(RegistryFileSaveChoice.Discard);
        try
        {
            await stopping.Task.WaitAsync(TimeSpan.FromSeconds(10));
            check(!closing.IsCompleted && !shell.CanCloseWindow, "Window input is guarded while watch shutdown is pending");
        }
        finally
        {
            releaseWatch.TrySetResult();
        }

        check(
            await closing && first.IsClosed && second.IsClosed && shell.CanCloseWindow && !shell.IsStoppingWatches,
            "Application shutdown closes registered document models without native Window dependencies");
        shell.UnregisterRegistryFile(first);
        shell.UnregisterRegistryFile(second);
        shell.WindowClosed();

        var freshSettings = AppSettings.Load(Path.Combine(directory, "navigation-settings.json"));
        var navigationShell = new MainWindowViewModel(
            freshSettings, SettingsViewModelTests.CreateForWindow(freshSettings), new InvestigationStore(freshSettings, () => { }),
            registry, location => new BrowserViewModel(registry, location), NullLogger<MainWindowViewModel>.Instance,
            NotesStoreTests.CreateStore(freshSettings));
        List<SettingsTarget> editorRequests = [];
        navigationShell.SettingsRequested += editorRequests.Add;
        navigationShell.OpenRegistryFileEditorSettingsCommand.Execute(null);
        check(
            navigationShell.ActiveTab is SettingsTab && editorRequests.SequenceEqual([SettingsTarget.EditorLayout]),
            "Registry file settings navigation is owned by the shell view model");
        navigationShell.WindowClosed();
    }

    private static async Task BatchCloseAsync(string directory, Action<bool, string> check)
    {
        var settings = AppSettings.Load(Path.Combine(directory, "batch-close-settings.json"));
        var registry = new RegistryService();
        var shell = new MainWindowViewModel(
            settings, SettingsViewModelTests.CreateForWindow(settings), new InvestigationStore(settings, () => { }), registry,
            location => new BrowserViewModel(registry, location), NullLogger<MainWindowViewModel>.Instance,
            NotesStoreTests.CreateStore(settings, _ => throw new IOException("Test note save failure")));
        var file = await WriteAsync(directory, "batch-close.reg");
        var firstDialogs = new Dialogs { Choice = RegistryFileSaveChoice.Discard };
        var secondDialogs = new Dialogs { Choice = RegistryFileSaveChoice.Cancel };
        var first = Create(firstDialogs);
        var firstNotices = CaptureNotices(first);
        var second = Create(secondDialogs);
        await first.OpenAsync(file);
        await second.OpenAsync(file);
        first.Text += "; first unsaved edit\r\n";
        second.Text += "; second unsaved edit\r\n";
        shell.RegisterRegistryFile(first);
        shell.RegisterRegistryFile(second);
        var closed = 0;
        first.CloseRequested += () => closed++;
        second.CloseRequested += () => closed++;
        check(
            !await shell.TryCloseAsync(UnexpectedTabPrompt, _ => Task.FromResult(NoteCloseChoice.Discard))
            && !first.IsClosed
            && !second.IsClosed
            && first.IsDirty
            && second.IsDirty
            && closed == 0
            && first.CanInteract
            && second.CanInteract, "Canceling a later preview preserves earlier Discard decisions as editable unsaved documents");

        secondDialogs.Choice = RegistryFileSaveChoice.Discard;
        var note = shell.GetNote(RegistryLocation.Parse("HKCU\\Software\\BatchClose"));
        note.Text = "Unsaved note";
        check(
            !await shell.TryCloseAsync(UnexpectedTabPrompt, _ => Task.FromResult(NoteCloseChoice.Cancel))
            && !first.IsClosed
            && !second.IsClosed
            && first.IsDirty
            && second.IsDirty
            && note.IsDirty
            && closed == 0
            && first.CanInteract
            && second.CanInteract, "Canceling the notes prompt preserves every approved preview and its unsaved edits");

        var noteReply = new TaskCompletionSource<NoteCloseChoice>(TaskCreationOptions.RunContinuationsAsynchronously);
        var closing = shell.TryCloseAsync(UnexpectedTabPrompt, _ => noteReply.Task);
        check(
            first.IsClosePending
            && second.IsClosePending
            && !first.CanInteract
            && !second.CanInteract
            && !first.IsClosed
            && !second.IsClosed
            && closed == 0, "Approved previews are read-only while remaining exit confirmations are pending");
        var activation = 0;
        first.ActivationRequested += () => activation++;
        check(
            !await first.TryCloseAsync()
            && activation == 1
            && firstNotices.LastOrDefault().Message == "Finish the current operation before closing.",
            "Closing an occupied preview provides feedback and requests activation");

        first.Text += "; programmatic edit after approval\r\n";
        noteReply.SetResult(NoteCloseChoice.Discard);
        try
        {
            await closing;
            check(false, "Changing an approved preview must invalidate its close decision");
        }
        catch (InvalidOperationException)
        {
            check(
                !first.IsClosed && !second.IsClosed && closed == 0 && first.CanInteract && second.CanInteract,
                "A changed close approval aborts before any preview is destroyed");
        }

        check(
            await shell.TryCloseAsync(UnexpectedTabPrompt, _ => Task.FromResult(NoteCloseChoice.Discard))
            && first.IsClosed
            && second.IsClosed
            && closed == 2
            && shell.CanCloseWindow, "Preview windows close only after every current preview and note decision succeeds");
        shell.WindowClosed();
    }

    private sealed class Dialogs : IRegistryFileDialogs
    {
        internal string? OpenFile { get; set; }

        internal string? SaveFile { get; set; }

        internal RegistryFileSaveChoice Choice { get; set; } = RegistryFileSaveChoice.Discard;

        internal Task<RegistryFileSaveChoice>? CloseReply { get; set; }

        internal bool ImportConfirmed { get; set; }

        internal Action? OnImportConfirmation { get; set; }

        internal int OpenCalls { get; private set; }

        internal int ChangesCalls { get; private set; }

        internal int ImportCalls { get; private set; }

        internal int ProposalCalls { get; private set; }

        public Task<string?> PickOpenAsync()
        {
            this.OpenCalls++;
            return Task.FromResult(this.OpenFile);
        }

        public Task<string?> PickSaveAsync(string currentFile)
        {
            return Task.FromResult(this.SaveFile);
        }

        public Task<RegistryFileSaveChoice> ConfirmChangesAsync(string fileName)
        {
            this.ChangesCalls++;
            return this.CloseReply ?? Task.FromResult(this.Choice);
        }

        public Task<bool> ConfirmImportAsync(string fileName, RegistryView view)
        {
            this.ImportCalls++;
            this.OnImportConfirmation?.Invoke();
            return Task.FromResult(this.ImportConfirmed);
        }

        public Task<bool> ConfirmProposalAsync(RegistryProposal proposal)
        {
            this.ProposalCalls++;
            return Task.FromResult(this.ImportConfirmed);
        }
    }
}

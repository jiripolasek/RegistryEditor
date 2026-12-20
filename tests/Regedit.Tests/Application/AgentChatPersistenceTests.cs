// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using JPSoftworks.Regedit.Controls.Conversation;
using JPSoftworks.Regedit.Core.Import;
using JPSoftworks.Regedit.Core.Registry;
using JPSoftworks.Regedit.Core.Workspaces;
using JPSoftworks.Regedit.Models.Settings;
using JPSoftworks.Regedit.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Win32;

namespace JPSoftworks.Regedit.Tests.Application;

internal static class AgentChatPersistenceTests
{
    internal static async Task RunAsync(Action<bool, string> check)
    {
        var folder = Directory.CreateTempSubdirectory("Regedit.AgentChats.");
        AgentChatStore Open() => new(folder.FullName, NullLogger<AgentChatStore>.Instance);
        try
        {
            var originalStore = Open();
            var codex = AgentProviderInfo.For(AgentProvider.Codex);
            var claude = AgentProviderInfo.For(AgentProvider.Claude);
            var target = RegistryLocation.Parse(@"HKCU\Software\RegeditCopilotArchive", RegistryView.Registry32);
            var chat = new AgentChat
            {
                Target = target,
                SourceTabId = Guid.NewGuid(),
                ProviderInfo = codex,
                AgentSessionId = "test-session",
                AgentByokRevision = Guid.NewGuid(),
                PreferredModelId = "test-model",
                PreferredEffortId = "high",
                UseNotes = true,
                AllowFullRegistryRead = true
            };
            var file = Path.Combine(folder.FullName, "reference.txt");
            File.WriteAllText(file, "A text reference.");
            var key = RegistryLocation.Parse(@"HKLM\Software\OtherKey", RegistryView.Registry32);
            chat.Attachments.Add(new AgentAttachment(FilePath: file));
            chat.Attachments.Add(new AgentAttachment(Key: key, IncludeSubkeys: true, IncludeBothViews: true));
            chat.RememberRegistryGrants(
            [
                new(key.Child("ExactGrant")), new(key.Child("BranchGrant"), IncludeSubkeys: true),
                new(key.Child("BothViews"), IncludeSubkeys: true, IncludeBothViews: true)
            ]);
            const string request = "Increase the timeout";
            chat.SetTitleFromPrompt(request);
            var time = DateTimeOffset.FromUnixTimeSeconds(1760000000);
            chat.History.Entries.Add(new ConversationMessage("You", request, true, time));
            chat.History.Entries.Add(new ConversationMessage("Codex", "The proposal is ready.", false, time.AddSeconds(1)));
            chat.History.Entries.Add(new ConversationMessage("Codex", string.Empty, false, time.AddSeconds(2)));
            chat.History.Entries.Add(AgentChat.CreateReferences([target, key], time.AddSeconds(2)));
            var report = new RegistryReadReport(
            [
                new(target, RegistryReadOperation.Values, RegistryReadResult.Succeeded, "1 of 1 value entries returned."),
                new(key, RegistryReadOperation.Values, RegistryReadResult.Denied, "Outside the chat's registry scope.")
            ], Truncated: true, AuthorizedBranches: [target]);
            chat.History.Entries.Add(AgentChat.CreateReadSummary(report, [key.Child("SearchHit")], time.AddSeconds(2)));
            chat.History.Draft = "Unsent follow-up";
            var before = new RegistryValue("Timeout", RegistryValueType.DWord, [60, 0, 0, 0]);
            var proposal = await RegistryProposal.CreateAsync(
                target, [before], new Dictionary<string, string> { ["Timeout"] = "120" }, "Update the timeout.", CancellationToken.None);
            chat.History.Entries.Add(AgentChat.CreateArtifact(proposal, 1, time.AddSeconds(3)));
            var noteDraft = new AgentNoteDraft(
                new KeyNote(target, "An agent draft."), AgentNoteDraft.Hash("Existing note."), Replace: false);
            chat.History.Entries.Add(AgentChat.CreateNoteArtifact(noteDraft, time.AddSeconds(4)));
            originalStore.Save(chat);

            var restart = Open();
            var restored = restart.Load().Chats.Single();
            var markdown = restored.ExportMarkdown();
            check(
                markdown == chat.ExportMarkdown()
                && markdown.StartsWith($"# {request}\r\n", StringComparison.Ordinal)
                && markdown.Contains($"## You · {time:yyyy-MM-dd HH:mm:ss zzz}\r\n\r\n{request}", StringComparison.Ordinal)
                && markdown.Contains("## Codex · ", StringComparison.Ordinal)
                && markdown.Contains("The proposal is ready.\r\n\r\n## Referenced keys", StringComparison.Ordinal)
                && markdown.Contains("Access denied. Outside the chat's registry scope.", StringComparison.Ordinal)
                && markdown.Contains("Additional registry activity was omitted.", StringComparison.Ordinal)
                && markdown.Contains("Not applied\r\n    Update the timeout.", StringComparison.Ordinal)
                && markdown.Contains("Timeout (REG_DWORD)\r\n      60 → 120", StringComparison.Ordinal)
                && markdown.EndsWith("An agent draft.\r\n", StringComparison.Ordinal),
                "The full Markdown transcript preserves the same messages, read results and artifacts after reopening");
            check(
                !markdown.Contains(chat.History.Draft, StringComparison.Ordinal)
                && !markdown.Contains(file, StringComparison.Ordinal)
                && !markdown.Contains("A text reference.", StringComparison.Ordinal)
                && !markdown.Contains("ExactGrant", StringComparison.Ordinal)
                && !markdown.Contains("test-session", StringComparison.Ordinal)
                && !markdown.Contains(noteDraft.BaselineHash!, StringComparison.Ordinal),
                "Conversation export omits unsent text, attached files, unvisited grants and internal identifiers");
            check(
                restored.Id == chat.Id
                && restored.Revision == chat.Revision
                && restored.SourceTabId == chat.SourceTabId
                && restored.AgentSessionId == chat.AgentSessionId
                && restored.PreferredModelId == chat.PreferredModelId
                && restored.History.Draft == chat.History.Draft
                && restored.Title == request, "A restarted Regedit restores the draft, model, agent session and exact source-tab identity");
            check(restored.AgentByokRevision == chat.AgentByokRevision, "The saved session retains its BYOK configuration identity");
            check(
                restored.ProviderInfo.IsSameAgent(codex)
                && restored.PreferredEffortId == "high"
                && restored.Attachments is [{ FilePath: not null }, { Key: not null }]
                && restored.Attachments.Zip(chat.Attachments).All(pair => pair.First.SameResource(pair.Second)),
                "Saved chats retain their provider, effort and references");
            check(
                restored.UseNotes && restored.History.Artifacts.Any(item => Equals(item.Data, noteDraft)),
                "The per-chat note permission and reviewed draft persist");
            check(
                restored.AllowFullRegistryRead
                && restored.Attachments[1] is { IncludeSubkeys: true, IncludeBothViews: true }
                && restored.GrantedRegistryScopes is
                [
                    { IncludeSubkeys: false } grant, { IncludeSubkeys: true, IncludeBothViews: false } branch,
                    { IncludeSubkeys: true, IncludeBothViews: true } bothViews
                ]
                && grant.Key.IsSameLocation(key.Child("ExactGrant"))
                && branch.Covers(key.Child("BranchGrant").Child("Descendant"))
                && !branch.Covers(key.Child("BranchGrant") with { View = RegistryView.Registry64 })
                && bothViews.Covers(key.Child("BothViews").Child("Descendant") with { View = RegistryView.Registry64 })
                && restored.ReadRequest is null,
                "A chat remembers one both-view grant and honors older single-view grants across instances");
            check(originalStore.ReadRegistryAccess() == AgentRegistryAccess.AskBeforeExpanding, "Agent registry access defaults to asking");
            restart.SaveRegistryAccess(AgentRegistryAccess.StayWithinContext);
            check(
                Open().ReadRegistryAccess() == AgentRegistryAccess.StayWithinContext,
                "The default registry access policy is saved and shared across instances");
            originalStore.SaveRegistryAccess(AgentRegistryAccess.AllowAllLocalReads);
            check(
                restart.ReadRegistryAccess() == AgentRegistryAccess.AllowAllLocalReads,
                "The full local read policy persists as a shared opt-in");
            var textContext = await restored.Attachments[0].ReadAsync(
                (_, _, _) => throw new InvalidOperationException(), CancellationToken.None);
            var keyContext = await restored.Attachments[1].ReadAsync(
                (location, offset, _) =>
                {
                    check(offset == 0 && location.IsSameLocation(key), "The agent gets only the explicitly referenced key");
                    return new RegistryProposal.ValuePage(1, null, [new(before.Name, before.Type, (uint)before.Data.Length, before)]);
                }, CancellationToken.None);
            check(
                JsonNode.Parse(textContext)?["text"]?.GetValue<string>() == "A text reference."
                && JsonNode.Parse(keyContext)?["view"]?.GetValue<string>() == "32-bit"
                && JsonNode.Parse(keyContext)?["values"]?[0]?["canPropose"]?.GetValue<bool>() == false,
                "Attached files and registry keys are serialized as reference data");
            originalStore.UpdateSettings(codex, settings => settings with { Model = "test-model" });
            restart.UpdateSettings(codex, settings => settings with { UseManagedAdapter = true, LastModelId = "last-used" });
            originalStore.UpdateSettings(codex, settings => settings with { Effort = "high" });
            check(
                restart.ReadSettings(codex) is { Model: "test-model", Effort: "high", UseManagedAdapter: true, LastModelId: "last-used" }
                && restart.ReadSettings(claude) == new AgentProviderSettings(),
                "Each provider keeps its own settings, including adapter setup and options updated from different windows");
            const string apiKey = "regedit-secret-fixture-key";
            var protectedKey = AgentApiKeyProtection.Protect(apiKey);
            var byok = new AgentByokSettings(Guid.NewGuid(), "https://example.test/v1", ProtectedKey: protectedKey);
            originalStore.UpdateSettings(codex, settings => settings with { Byok = byok });
            check(
                restart.ReadSettings(codex).Byok == byok
                && restart.ReadSettings(claude).Byok is null
                && AgentApiKeyProtection.Unprotect(protectedKey) == apiKey
                && !File.ReadAllText(Path.Combine(folder.FullName, "Codex.settings")).Contains(apiKey, StringComparison.Ordinal),
                "BYOK settings preserve the Windows-protected key per provider across instances");
            originalStore.UpdateSettings(codex, settings => settings with { Byok = null });
            check(
                restart.ReadSettings(codex).Byok is null
                && !File.ReadAllText(Path.Combine(folder.FullName, "Codex.settings")).Contains(protectedKey, StringComparison.Ordinal),
                "Turning off BYOK removes the saved credential");
            check(restart.ReadInstructions() == string.Empty, "Profiles without shared agent instructions start empty");
            const string instructions = "Use concise responses.\nKeep registry paths on separate lines.";
            originalStore.SaveInstructions(instructions);
            check(restart.ReadInstructions() == instructions, "Regedit instances share the saved multiline instructions");
            const string agentInstructions = "Use a checklist.\nExplain each proposed change.";
            originalStore.UpdateSettings(codex, settings => settings with { Instructions = agentInstructions });
            check(
                restart.ReadSettings(codex).Instructions == agentInstructions
                && restart.ReadSettings(claude).Instructions is null
                && restart.ReadInstructions() == instructions,
                "Additional instructions are saved per agent alongside the shared instructions");
            restart.UpdateSettings(codex, settings => settings with { Instructions = null });
            check(
                originalStore.ReadSettings(codex).Instructions is null && originalStore.ReadInstructions() == instructions,
                "Clearing an agent's additional instructions preserves the shared instructions");
            restart.SaveInstructions(string.Empty);
            check(originalStore.ReadInstructions() == string.Empty, "Clearing shared instructions persists across instances");
            var readOnly = new AgentChat { Target = RegistryLocation.Parse("HKLM"), SourceTabId = Guid.NewGuid() };
            var savedReadOnly = AgentChat.Restore(readOnly.Capture(Guid.NewGuid()));
            check(
                savedReadOnly.Target == readOnly.Target && savedReadOnly.SourceTabId == readOnly.SourceTabId,
                "A read-only hive stays attached to its chat across restarts");
            check(
                restored.History.Entries is
                [
                    ConversationMessage { IsUser: true }, ConversationMessage { IsUser: false }, ConversationReferences,
                    ConversationReferences,
                    ConversationArtifact, ConversationArtifact
                ]
                && restored.History.Entries[0].CreatedAt == time
                && restored.History.Entries[4].CreatedAt == time.AddSeconds(3),
                "Saved transcript entries keep their roles, order and timestamps");
            var references = restored.History.Entries.OfType<ConversationReferences>().ToArray();
            check(
                references[0].Summary is null
                && references[0].Items.Select(link => link.Data).OfType<RegistryLocation>().SequenceEqual([target, key]),
                "Clickable key references retain their exact paths and registry views after a restart");
            check(
                references[1].Summary == "1 key read · 1 access denied"
                && references[1].Footer is not null
                && references[1].Items is [{ Detail: { } denied, Status: "Access denied" }, { Detail: { } read }, { Detail: "Referenced" }]
                && read.Contains("value entries returned", StringComparison.Ordinal)
                && denied.Contains("Access denied", StringComparison.Ordinal)
                && references[1].Items.Select(link => link.Data).OfType<RegistryLocation>()
                    .SequenceEqual([key, target, key.Child("SearchHit")]),
                "A saved read summary restores actual outcomes, navigable views and reference-only paths");
            check(
                references[0].Items.Select(link => link.CopyPath).SequenceEqual([target.Address, key.Address])
                && references[1].Items.Select(link => link.CopyPath)
                    .SequenceEqual([key.Address, target.Address, key.Child("SearchHit").Address]),
                "Restored key references and read summaries copy plain registry addresses");
            check(
                restart.Read(chat.Id)?.Entries[3].ReadReport?.AuthorizedBranches is [var branchRead] && branchRead.IsSameLocation(target),
                "A saved read report retains the authorization in effect during that turn");
            var child = target.Child("Orion").Child("Connectivity") with { View = RegistryView.Registry64 };
            var readReport = new RegistryReadReport(
            [
                new(target, RegistryReadOperation.Values, RegistryReadResult.Succeeded, "Values returned."),
                new(
                    child, RegistryReadOperation.Anomalies, RegistryReadResult.Incomplete, "Unchecked link targets (1).",
                    IncludeSubkeys: true),
                new(target.Child("Orion"), RegistryReadOperation.Values, RegistryReadResult.Succeeded, "Values returned."),
                new(target.Child("Settings"), RegistryReadOperation.Subkeys, RegistryReadResult.Succeeded, "Names returned.")
            ], Truncated: false, AuthorizedBranches: [target]);
            var hit = target.Child("SearchHit");
            var inspected = new AgentChat();
            inspected.History.Entries.Add(AgentChat.CreateReadSummary(readReport, [hit], time));
            var savedInspection = inspected.Capture(Guid.NewGuid());
            var activity = inspected.ExportMarkdown();
            check(
                activity.Contains(child.Path + " · 64-bit", StringComparison.Ordinal)
                && activity.Contains(target.Child("Settings").Path + " · 32-bit", StringComparison.Ordinal)
                && activity.Contains(hit.Path + " · 32-bit · Referenced", StringComparison.Ordinal),
                "Export includes exact paths and views even when the sidebar groups a branch");
            var shared = AgentChat.Restore(savedInspection).History.Entries.OfType<ConversationReferences>().Single();
            check(
                shared.Context == @"HKCU\Software\RegeditCopilotArchive"
                && shared.Items is
                [
                    { Status: "Incomplete", Label: @"Orion\Connectivity", Qualifier: "64-bit" } first,
                    { Label: "RegeditCopilotArchive", Qualifier: "32-bit", Summary: "2 subkeys checked · 1 subkey referenced" }
                ]
                && first.Description == child.Path
                && savedInspection.Entries[0] is { KeyReferences: [var savedHit], ReadReport.Entries.Length: 4 }
                && savedHit.IsSameLocation(hit)
                && inspected.GrantedRegistryScopes.Count == 0,
                "Activity condenses authorized descendants and references while retaining exact exceptions and raw history");
            var individual = AgentChat.CreateReadSummary(readReport with { AuthorizedBranches = [] }, [hit], time);
            check(
                individual.Items.Length == 5 && individual.Items.All(item => item.Summary is null),
                "Unrelated and key-only reads stay individually navigable");
            var artifact = restored.Proposals.Single();
            var reopened = (RegistryProposal)artifact.Data;
            check(
                reopened.Target == target
                && reopened.Source == proposal.Source
                && reopened.Edits.Single().Before.SameData(before)
                && reopened.Edits.Single().After.SameData(proposal.Edits.Single().After),
                "A restored proposal retains the exact 32-bit target and the captured and proposed values");
            check(
                artifact.Detail == "Timeout" && artifact.Preview == "60 → 120" && reopened.Outcome is null,
                "A restored proposal rebuilds its inline before and after preview from the captured values");
            await CheckChangingContextAsync(restored, target, proposal, before, check);
            check(restart.Load().Chats.Single().Id == chat.Id, "A separate Regedit instance can open the same saved chat");
            using (var running = originalStore.TryAcquireAgentLease(chat.Id))
            using (var competing = restart.TryAcquireAgentLease(chat.Id))
            {
                check(running is not null && competing is null, "A second instance cannot take over an active agent turn");
            }

            using (var available = restart.TryAcquireAgentLease(chat.Id))
            {
                check(available is not null, "Another instance can pick up the chat after the active turn ends");
            }

            var outcome = new RegistryProposal.ApplyOutcome(RegistryProposal.ApplyStatus.Applied, 1, Guid.NewGuid());
            proposal.RecordOutcome(outcome);
            chat.History.Draft = "A newer draft";
            originalStore.Save(chat);
            Reject(() => restart.Save(restored), check, "A stale editor cannot overwrite another window's newer chat");
            Reject(() => restart.Delete(restored), check, "A stale editor cannot delete a newer chat");
            chat.CustomTitle = "Timeout investigation";
            originalStore.Save(chat);
            var renamed = restart.Load().Chats.Single();
            var appliedTranscript = renamed.ExportMarkdown();
            check(
                appliedTranscript.StartsWith("# Timeout investigation", StringComparison.Ordinal)
                && appliedTranscript.Contains("Applied · Timeout", StringComparison.Ordinal),
                "An exported saved chat uses its custom title and the recorded proposal outcome");
            check(
                renamed.Proposals.Single() is { Action: "View change journal", Data: RegistryProposal applied }
                && applied.Outcome == outcome, "A saved applied proposal keeps its journal action and exact entry after restart");
            check(
                renamed.HistoryTitle == chat.CustomTitle
                && renamed.Id == chat.Id
                && renamed.SourceTabId == chat.SourceTabId
                && renamed.History.Draft == "A newer draft"
                && renamed.Proposals.Count() == 1
                && renamed.History.Entries[0] is ConversationMessage { Text: request },
                "A renamed chat keeps its source tab, draft, transcript, and proposals across instances");
            var draftOnly = new AgentChat();
            draftOnly.History.Draft = "Draft before the first prompt";
            originalStore.Save(draftOnly);
            var draftPath = Path.Combine(folder.FullName, draftOnly.Id.ToString("N") + ".json");
            var legacy = JsonNode.Parse(File.ReadAllText(draftPath))!.AsObject();
            legacy.Remove("Provider");
            legacy.Remove("UseNotes");
            legacy.Remove("AllowFullRegistryRead");
            File.WriteAllText(draftPath, legacy.ToJsonString());
            var corrupt = Path.Combine(folder.FullName, Guid.NewGuid().ToString("N") + ".json");
            File.WriteAllText(corrupt, "{}");
            var (chats, hasErrors) = Open().Load();
            check(
                hasErrors
                && chats.Length == 2
                && chats.Single(item => item.Id == chat.Id).History.Draft == "A newer draft"
                && chats.Single(item => item.Id == draftOnly.Id).History.Draft == draftOnly.History.Draft,
                "Saved drafts survive independently of other windows and a corrupt chat file");
            var restoredDraft = chats.Single(item => item.Id == draftOnly.Id);
            check(
                restoredDraft.ProviderInfo.Id == AgentProvider.Copilot
                && !restoredDraft.UseNotes
                && !restoredDraft.AllowFullRegistryRead
                && restoredDraft.HistoryTitle == draftOnly.History.Draft
                && restoredDraft.LastSavedAt == draftOnly.LastSavedAt,
                "The chat picker can identify a restored draft and sort it by its saved time");
            restoredDraft.CustomTitle = "Planned investigation";
            restart.Save(restoredDraft);
            var namedDraft = Open().Load().Chats.Single(item => item.Id == draftOnly.Id);
            namedDraft.SetTitleFromPrompt(namedDraft.History.Draft);
            namedDraft.History.AddMessage("You", namedDraft.History.Draft, isUser: true);
            check(
                namedDraft.HistoryTitle == "Planned investigation"
                && AgentChat.Restore(namedDraft.Capture(Guid.NewGuid())).HistoryTitle == namedDraft.HistoryTitle,
                "A manual draft title survives the first prompt and reopening the chat");

            originalStore.Delete(chat);
            check(Open().Load().Chats.Single().Id == draftOnly.Id, "Deleting a saved chat persists without affecting another draft");
            CheckCustomAgents(originalStore, restart, check);
            CheckLaunchBoundary(check);

            try
            {
                RegistryProposal.Restore(
                    target, [before], proposal.Source.Replace(target.Path, @"HKEY_LOCAL_MACHINE\Software", StringComparison.Ordinal));
                check(false, "A stored proposal cannot substitute another target");
            }
            catch (ArgumentException)
            {
                check(true, "A stored proposal cannot substitute another target");
            }
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    private static void CheckLaunchBoundary(Action<bool, string> check)
    {
        var first = new AgentLaunch(Path.Combine(Path.GetTempPath(), "copilot.exe"), false, null);
        var second = new AgentLaunch(Path.Combine(Path.GetTempPath(), "Copilot.exe"), false, null);
        var chat = new AgentChat { AgentSessionId = "legacy" };
        check(chat.SessionToResume(first.Identity, null) == "legacy", "Chats saved before launch tracking can still resume");

        chat.UseSessionForTurn("original", first.Identity, null);
        chat.History.AddMessage("You", "Earlier turn", isUser: true);
        var restored = AgentChat.Restore(chat.Capture(Guid.NewGuid()));
        check(
            restored.SessionToResume(first.Identity, null) == "original" && restored.SessionToResume(second.Identity, null) is null,
            "A case-only executable path change starts a fresh agent session while an unchanged launch can resume after a restart");

        restored.UseSessionForTurn("updated", second.Identity, null);
        restored.History.AddMessage("You", "Next turn", isUser: true);
        restored.UseSessionForTurn("updated", second.Identity, null);
        var saved = restored.Capture(Guid.NewGuid());
        var reopened = AgentChat.Restore(saved);
        var transcript = reopened.ExportMarkdown();
        var boundary = transcript.IndexOf("Agent connection changed", StringComparison.Ordinal);
        check(
            boundary > transcript.IndexOf("Earlier turn", StringComparison.Ordinal)
            && boundary < transcript.IndexOf("Next turn", StringComparison.Ordinal),
            "The exported conversation retains the connection boundary between messages");
        check(
            saved.Entries is [{ Text: "Earlier turn", DividerBefore: null }, { Text: "Next turn", DividerBefore: not null }]
            && reopened.History.Entries is
                [ConversationMessage { Text: "Earlier turn" }, ConversationDivider, ConversationMessage { Text: "Next turn" }]
            && reopened.SessionToResume(second.Identity, null) == "updated",
            "The chat preserves one divider before the first turn with the updated executable");
    }

    private static void CheckCustomAgents(AgentChatStore store, AgentChatStore restart, Action<bool, string> check)
    {
        var first = AgentProviderInfo.Custom(Guid.NewGuid(), "First custom agent");
        var second = AgentProviderInfo.Custom(Guid.NewGuid(), "Second custom agent");
        var executable = Path.Combine(store.Folder, "Custom agent.exe");
        File.WriteAllText(executable, string.Empty);
        const string arguments = "--acp --profile \"test profile\"";
        const string instructions = "Summarize findings.\nInclude the source key.";
        store.UpdateSettings(
            first,
            settings => settings with
            {
                Name = first.Name,
                Executable = executable,
                Arguments = arguments,
                Model = "configured-model",
                Effort = "high",
                Instructions = instructions
            }, allowCustomCreation: true);
        store.UpdateSettings(second, settings => settings with { Name = second.Name, Executable = executable }, allowCustomCreation: true);
        var chat = new AgentChat { ProviderInfo = first, AgentSessionId = "custom-session", PreferredModelId = "preferred" };
        chat.History.Draft = "Custom draft";
        store.Save(chat);

        check(
            restart.ReadProviders().Where(provider => provider.CustomId is not null).SequenceEqual([first, second])
            && restart.ReadSettings(first) is
                { Arguments: arguments, Model: "configured-model", Effort: "high", Instructions: instructions }
            && restart.ReadSettings(second) is { Model: null, Effort: null, Arguments: null, Instructions: null },
            "Custom ACP agents have separate launch and model settings shared across instances");

        restart.UpdateSettings(first, settings => settings with { Name = "Renamed custom agent", LastModelId = "seen-model" });
        var restored = store.Load().Chats.Single(item => item.Id == chat.Id);
        check(
            restored.ProviderInfo.IsSameAgent(first)
            && restored.ProviderInfo.Name == "Renamed custom agent"
            && restored.AgentSessionId == chat.AgentSessionId
            && restored.PreferredModelId == chat.PreferredModelId
            && restored.History.Draft == "Custom draft"
            && store.ReadSettings(first) is { LastModelId: "seen-model", Instructions: instructions },
            "A renamed agent retains its saved chat, draft, ACP session, and last-used model");

        store.Save(restored);
        restart.RemoveCustomAgent(first);
        try
        {
            store.UpdateSettings(first, settings => settings with { Name = first.Name, LastModelId = "stale-model" });
            check(false, "A stale settings edit cannot recreate a removed agent");
        }
        catch (FileNotFoundException)
        {
            check(true, "A stale settings edit cannot recreate a removed agent");
        }

        var afterRemoval = store.Load().Chats.Single(item => item.Id == chat.Id);
        check(
            store.ReadProviders().Where(provider => provider.CustomId is not null).SequenceEqual([second])
            && !File.Exists(Path.Combine(store.Folder, first.SettingsFileName))
            && afterRemoval.Revision == restored.Revision
            && afterRemoval.ProviderInfo.IsSameAgent(first)
            && afterRemoval.ProviderInfo.Name == "Renamed custom agent"
            && afterRemoval.History.Draft == "Custom draft",
            "Removing a custom agent deletes only its configuration and preserves its archived chat identity and draft");
    }

    private static async Task CheckChangingContextAsync(
        AgentChat origin,
        RegistryLocation firstKey,
        RegistryProposal firstProposal,
        RegistryValue before,
        Action<bool, string> check)
    {
        var nextKey = firstKey with { View = RegistryView.Registry64 };
        var nextProposal = await RegistryProposal.CreateAsync(
            nextKey, [before], new Dictionary<string, string> { [before.Name] = "180" }, "Update the 64-bit timeout.",
            CancellationToken.None);
        var nextNote = new AgentNoteDraft(new KeyNote(nextKey.Child("Child"), "Draft for this branch."), null, false, nextKey);
        var chat = new AgentChat
        {
            Target = firstKey, SourceTabId = origin.SourceTabId, RetryRequest = new AgentRetryRequest("Try again", null, null)
        };
        chat.History.Entries.Add(AgentChat.CreateArtifact(firstProposal, 1, DateTimeOffset.UtcNow));
        chat.History.Entries.Add(AgentChat.CreateArtifact(nextProposal, 2, DateTimeOffset.UtcNow));
        chat.History.Entries.Add(AgentChat.CreateNoteArtifact(nextNote, DateTimeOffset.UtcNow));

        var saved = chat.Capture(Guid.NewGuid());
        var json = JsonSerializer.Serialize(saved, AgentChatJsonContext.Default.SavedAgentChat);
        var reopened = AgentChat.Restore(JsonSerializer.Deserialize(json, AgentChatJsonContext.Default.SavedAgentChat)!);
        check(
            reopened.Proposals.Select(item => ((RegistryProposal)item.Data!).Target).SequenceEqual([firstKey, nextKey])
            && reopened.History.Artifacts.Any(item => Equals(item.Data, nextNote))
            && reopened.SourceTabId == origin.SourceTabId,
            "Proposals and notes keep the scope of each request alongside the chat's original source tab");
        check(reopened.RetryRequest == chat.RetryRequest, "A saved context-free retry does not acquire the original chat key");

        CheckProposalRefresh(firstProposal, nextProposal, origin.SourceTabId, check);

        var firstEntry = saved.Entries[0];
        var legacy = AgentChat.Restore(
            saved with { Entries = [firstEntry with { Proposal = firstEntry.Proposal! with { Target = null } }], RetryRequest = null });
        check(
            ((RegistryProposal)legacy.Proposals.Single().Data!).Target == firstKey
            && legacy.RetryRequest is { Target: { } retryTarget }
            && retryTarget == firstKey, "Legacy proposals and retries fall back to the original chat key");
    }

    private static void CheckProposalRefresh(
        RegistryProposal proposal,
        RegistryProposal nextProposal,
        Guid? sourceTabId,
        Action<bool, string> check)
    {
        var culture = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("cs-CZ");
            var target = proposal.Target;
            var chat = new AgentChat { Target = target, SourceTabId = sourceTabId };
            var original = string.Format(AppStrings.AgentChat_RefreshFromRequest, "Původní dotaz {0}\nSecond line");
            var user = new AgentRetryRequest(original, target, sourceTabId);
            chat.AddRequest(user);
            var first = AgentChat.CreateArtifact(proposal, 1, DateTimeOffset.UtcNow);
            chat.History.Entries.Add(first);
            var request = chat.CreateProposalRefresh(first, proposal);
            check(
                user.DisplayText == original
                && user.Prompt == original
                && request.IsProposalRefresh
                && request.Prompt.StartsWith("Check the selected key", StringComparison.Ordinal)
                && request.Prompt.EndsWith("\n\n" + original, StringComparison.Ordinal)
                && request.DisplayText == string.Format(AppStrings.AgentChat_RefreshFromRequest, original),
                "A user can type the localized refresh message verbatim without becoming a generated request");

            chat.History.AddMessage("You", "Unrelated follow-up", isUser: true);
            chat.AddRequest(request);
            chat.History.Entries.Add(AgentChat.CreateArtifact(nextProposal, 2, DateTimeOffset.UtcNow));
            chat.RetryRequest = request;
            var snapshot = JsonSerializer.Serialize(chat.Capture(Guid.NewGuid()), AgentChatJsonContext.Default.SavedAgentChat);
            var restored = AgentChat.Restore(JsonSerializer.Deserialize(snapshot, AgentChatJsonContext.Default.SavedAgentChat)!);
            var repeated = restored.CreateProposalRefresh(restored.Proposals.Last(), nextProposal);
            check(
                restored.History.LatestMessage is { IsGenerated: true } message
                && message.Text == request.DisplayText
                && restored.ExportMarkdown().Contains(message.Text.ReplaceLineEndings("\r\n"), StringComparison.Ordinal)
                && !restored.ExportMarkdown().Contains("Check the selected key", StringComparison.Ordinal)
                && repeated.Prompt == request.Prompt
                && repeated.DisplayText == request.DisplayText
                && repeated.Target == nextProposal.Target
                && repeated.SourceTabId == sourceTabId
                && restored.RetryRequest == request, "Refreshes keep the original intent across intervening turns, export and reload");

            const string newName = "Ukázka {0}";
            var rename = RegistryProposal.RestoreRename(target, new(newName, target.Path, DateTimeOffset.UtcNow));
            var combined = proposal.WithRename(rename);
            var editsOnly = WithoutUserMessage(proposal);
            var renameOnly = WithoutUserMessage(rename);
            var both = WithoutUserMessage(combined);
            var changes = JsonNode.Parse(both.Prompt[both.Prompt.IndexOf('{')..])!;
            var edit = changes["edits"]![0]!;
            check(
                edit["key"]?["path"]?.GetValue<string>() == target.Path
                && edit["key"]?["view"]?.GetValue<int>() == 32
                && edit["name"]?.GetValue<string>() == "Timeout"
                && edit["type"]?.GetValue<string>() == "REG_DWORD"
                && edit["data"]?.GetValue<string>() == "120"
                && changes["newName"]?.GetValue<string>() == newName
                && !both.Prompt.Contains(proposal.Source, StringComparison.Ordinal)
                && !editsOnly.Prompt.Contains("newName", StringComparison.Ordinal)
                && !renameOnly.Prompt.Contains("edits", StringComparison.Ordinal),
                "A missing request uses structured proposal data without localized .reg metadata");

            foreach (var language in AppLanguages.Supported)
            {
                CultureInfo.CurrentUICulture = language;
                check(
                    restored.RetryRequest!.DisplayText == string.Format(AppStrings.AgentChat_RefreshFromRequest, original)
                    && restored.RetryRequest.Prompt == request.Prompt
                    && restored.CreateProposalRefresh(restored.Proposals.Last(), nextProposal).Prompt == request.Prompt
                    && WithoutUserMessage(combined).Prompt == both.Prompt
                    && editsOnly.DisplayText == AppStrings.AgentChat_RefreshValueEdits
                    && renameOnly.DisplayText == string.Format(AppStrings.AgentChat_RefreshRename, newName)
                    && both.DisplayText == string.Format(AppStrings.AgentChat_RefreshEditsAndRename, newName)
                    && new[] { editsOnly.DisplayText, renameOnly.DisplayText, both.DisplayText }.Distinct().Count() == 3,
                    $"Refresh messages in {language.Name} keep the agent request independent of the UI language");
            }

            var legacy = new AgentChat { Target = target, SourceTabId = sourceTabId };
            const string oldText = "Dřívější překlad";
            legacy.History.AddMessage("You", oldText, isUser: true, isGenerated: true);
            rename.RecordOutcome(new(RegistryProposal.ApplyStatus.OutOfDate, 0));
            legacy.History.Entries.Add(AgentChat.CreateArtifact(rename, 1, DateTimeOffset.UtcNow));
            legacy.RetryRequest = new AgentRetryRequest(oldText, target, sourceTabId, IsProposalRefresh: true);
            var reopened = AgentChat.Restore(legacy.Capture(Guid.NewGuid()));
            check(
                reopened.History.LatestMessage?.Text == oldText
                && reopened.RetryRequest == renameOnly
                && reopened.CreateProposalRefresh(reopened.Proposals.Single(), rename).Prompt == renameOnly.Prompt,
                "A legacy refresh retains its transcript and rebuilds the request from the stale proposal");

            combined.RecordOutcome(new(RegistryProposal.ApplyStatus.OutOfDate, 0));
            legacy.History.Entries.Add(AgentChat.CreateArtifact(combined, 2, DateTimeOffset.UtcNow));
            var ambiguous = AgentChat.Restore(legacy.Capture(Guid.NewGuid()));
            check(
                ambiguous.RetryRequest is null && ambiguous.Proposals.Count() == 2 && ambiguous.History.LatestMessage?.Text == oldText,
                "An ambiguous legacy retry never resends translated text or guesses which stale proposal to refresh");

            AgentRetryRequest WithoutUserMessage(RegistryProposal item)
            {
                var history = new AgentChat { Target = target, SourceTabId = sourceTabId };
                var artifact = AgentChat.CreateArtifact(item, 1, DateTimeOffset.UtcNow);
                history.History.Entries.Add(artifact);
                return history.CreateProposalRefresh(artifact, item);
            }
        }
        finally
        {
            CultureInfo.CurrentUICulture = culture;
        }
    }

    private static void Reject(Action action, Action<bool, string> check, string message)
    {
        try
        {
            action();
            check(false, message);
        }
        catch (IOException)
        {
            check(true, message);
        }
    }
}

// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.Globalization;
using JPSoftworks.Regedit.Controls.Conversation;
using JPSoftworks.Regedit.Core.Import;
using JPSoftworks.Regedit.Core.Registry;
using Microsoft.Win32;

namespace JPSoftworks.Regedit.Services;

internal sealed record AgentRetryRequest(string Prompt, RegistryLocation? Target, Guid? SourceTabId, bool IsProposalRefresh = false);

internal sealed partial class AgentChat
{
    private string? _title;

    internal Guid Id { get; private init; } = Guid.NewGuid();

    internal Guid? Revision { get; set; }

    internal DateTimeOffset LastSavedAt { get; set; } = DateTimeOffset.UtcNow;

    internal ConversationHistory History { get; } = new();

    internal string? CustomTitle { get; set; }

    internal string Title => this.CustomTitle ?? this._title ?? AppStrings.NewChat;

    internal string HistoryTitle => this.CustomTitle is null && this._title is null && !string.IsNullOrWhiteSpace(this.History.Draft)
        ? FormatTitle(this.History.Draft.Trim())
        : this.Title;

    internal RegistryLocation? Target { get; set; }

    internal Guid? SourceTabId { get; set; }

    internal RegistryAgentSession? Session { get; set; }

    internal AgentProviderInfo ProviderInfo { get; set; } = AgentProviderInfo.For(AgentProvider.Copilot);

    internal string? AgentSessionId { get; set; }

    internal Guid? AgentByokRevision { get; set; }

    internal string? AgentLaunchId { get; set; }

    internal string? PreferredModelId { get; set; }

    internal string? PreferredEffortId { get; set; }

    internal List<AgentAttachment> Attachments { get; } = [];

    internal bool AllowFullRegistryRead { get; set; }

    internal List<RegistryReadScope> GrantedRegistryScopes { get; } = [];

    internal RegistryReadRequest? ReadRequest { get; set; }

    internal bool UseNotes { get; set; }

    internal IEnumerable<ConversationArtifact> Proposals => this.History.Artifacts.Where(artifact => artifact.Data is RegistryProposal);

    internal string? UnavailableModel { get; set; }

    internal bool NeedsAdapterSetup { get; set; }

    internal AgentRetryRequest? RetryRequest { get; set; }

    internal bool IsBusy { get; set; }

    internal bool RefreshAgentSettingsAfterOperation { get; set; }

    internal CancellationTokenSource? Turn { get; set; }

    internal RegistryLocation? TurnTarget { get; set; }

    internal void SetTitleFromPrompt(string prompt) => this._title = FormatTitle(prompt);

    internal string? SessionToResume(string launchId, Guid? byokRevision) =>
        (this.AgentLaunchId is null || this.AgentLaunchId == launchId) && this.AgentByokRevision == byokRevision
            ? this.AgentSessionId
            : null;

    internal void UseSessionForTurn(string? sessionId, string launchId, Guid? byokRevision)
    {
        if (this.AgentLaunchId is { } previous && previous != launchId && this.History.LatestMessage is not null)
        {
            this.History.Entries.Add(new ConversationDivider(AppStrings.AgentConnectionChangedNewSession, DateTimeOffset.Now));
        }

        this.AgentSessionId = sessionId;
        this.AgentLaunchId = launchId;
        this.AgentByokRevision = byokRevision;
    }

    internal void RememberRegistryGrants(IEnumerable<RegistryReadScope> grants)
    {
        foreach (var grant in grants)
        {
            if (RegistryProposal.SupportsReadTarget(grant.Key) && !this.GrantedRegistryScopes.Any(scope => scope.Covers(grant)))
            {
                if (grant.IncludeBothViews)
                {
                    this.GrantedRegistryScopes.RemoveAll(scope => scope.IncludeSubkeys == grant.IncludeSubkeys
                                                                  && grant.Key.IsSameLocation(scope.Key with { View = grant.Key.View }));
                }

                this.GrantedRegistryScopes.Add(grant);
            }
        }
    }

    internal AgentRetryRequest CreateProposalRefresh(ConversationArtifact artifact, RegistryProposal proposal)
    {
        var previous = this.History.Entries.TakeWhile(entry => entry != artifact).OfType<ConversationMessage>()
            .LastOrDefault(message => message.IsUser);
        var prompt = previous?.Text ?? proposal.Source;
        if (previous is null && proposal.Rename is { } rename)
        {
            prompt += "\n" + string.Format(AppStrings.AgentChatRenameAfterValueEdits, rename.NewName);
        }

        if (previous is not { IsGenerated: true })
        {
            prompt = AppStrings.AgentChatRefreshProposal + "\n\n" + prompt;
        }

        return new AgentRetryRequest(prompt, proposal.Target, this.SourceTabId, IsProposalRefresh: true);
    }

    internal static ConversationArtifact CreateArtifact(RegistryProposal proposal, int number, DateTimeOffset createdAt)
    {
        var detail = proposal.Rename is not null ? proposal.Edits.Count switch
            {
                0 => AppStrings.RenameKey,
                1 => AppStrings.AgentChat1ValueEditRenameKey,
                var count => string.Format(AppStrings.AgentEditsAndRename, count)
            } :
            proposal.Edits is [var edit] ? edit.After.DisplayName : string.Format(AppStrings.AgentValueChanges, proposal.Edits.Count);
        var action = AppStrings.ReviewChanges;
        if (proposal.Outcome is { } outcome)
        {
            var status = outcome.Status switch
            {
                RegistryProposal.ApplyStatus.Applied => AppStrings.Applied,
                RegistryProposal.ApplyStatus.OutOfDate => AppStrings.OutOfDate,
                RegistryProposal.ApplyStatus.LinkedTarget => AppStrings.RegistryLinkInPath,
                _ when outcome.AppliedCount == proposal.ChangeCount => AppStrings.JournalIncomplete,
                _ when outcome.AppliedCount == 0 => AppStrings.ApplyIncomplete,
                _ => string.Format(AppStrings.AgentPartiallyApplied, outcome.AppliedCount, proposal.ChangeCount)
            };
            detail = $"{status} · {detail}";
            action = outcome.Status switch
            {
                RegistryProposal.ApplyStatus.OutOfDate => AppStrings.RequestAFreshProposal,
                RegistryProposal.ApplyStatus.LinkedTarget => AppStrings.ReviewOriginalProposal,
                _ => AppStrings.ViewChangeJournal
            };
        }

        var preview = proposal.Rename is { } rename
            ? $"{Shorten(proposal.Target.Name, 36)} → {Shorten(rename.NewName, 36)}"
            : string.Join(
                '\n', proposal.Edits.Take(2).Select(change =>
                {
                    var transition
                        = $"{FormatProposalValue(change.Before, preview: true)} → {FormatProposalValue(change.After, preview: true)}";
                    return proposal.Edits.Count == 1 ? transition : $"{Shorten(change.After.DisplayName, 36)} · {transition}";
                }));
        return new ConversationArtifact(
            string.Format(AppStrings.AgentProposalNumber, number), detail, action, proposal, createdAt, preview);
    }

    internal static ConversationReferences CreateReferences(RegistryLocation[] keys, DateTimeOffset createdAt) =>
        new(keys.Select(CreateReference).ToArray(), createdAt);

    internal static ConversationReferences CreateReadSummary(
        RegistryReadReport report,
        RegistryLocation[] references,
        DateTimeOffset createdAt)
    {
        var groups = report.Entries.GroupBy(entry => ReadLocationId(entry.Key), StringComparer.OrdinalIgnoreCase).ToArray();
        var referenceOnly = references.Where(key => !report.Entries.Any(entry => key.IsSameLocation(entry.Key)))
            .DistinctBy(ReadLocationId, StringComparer.OrdinalIgnoreCase);
        // In older chats, a completed or partial recursive scan is evidence that the branch was authorized.
        var branches = (report.AuthorizedBranches
                        ?? report.Entries
                            .Where(entry =>
                                Checked(entry)
                                && entry.IncludeSubkeys
                                && entry.Operation is RegistryReadOperation.Search or RegistryReadOperation.Anomalies)
                            .Select(entry => entry.Key)).OrderBy(key => key.SubKey.Length).ToArray();
        var rows = groups.Select(group =>
            {
                var detail = string.Join(
                    '\n', group.OrderBy(entry => entry.Result == RegistryReadResult.Succeeded).Select(FormatReadEntry));
                var status = group.Any(entry => entry.Result == RegistryReadResult.Denied) ? AppStrings.AccessDenied :
                    group.Any(entry => entry.Result == RegistryReadResult.Unavailable) ? AppStrings.Unavailable :
                    group.Any(entry => entry.Result == RegistryReadResult.Incomplete) ? AppStrings.Incomplete : null;
                return new ReadActivityRow(group.First().Key, detail, status);
            }).Concat(referenceOnly.Select(key => new ReadActivityRow(key, AppStrings.Referenced, IsReferenceOnly: true)))
            .Select(row => (Row: row, Branch: BranchFor(row))).GroupBy(
                item => ReadLocationId(item.Branch), StringComparer.OrdinalIgnoreCase)
            .Select(group => SummarizeBranch(group.ToArray())).OrderBy(row => row.Status is null).ToArray();
        var shared = SharedReadLocation(rows.Select(row => row.Key).ToArray());
        var items = rows.Select(row => new ConversationReference(
            ReadLabel(row.Key, shared), row.Key.Path, row.Key, row.Detail,
            row.Key.View == RegistryView.Registry32 ? AppStrings.View32Bit : AppStrings.View64Bit, row.Status, row.Summary,
            CopyPath: row.Key.Address)).ToArray();

        static bool Checked(RegistryReadEntry entry) => entry.Result is RegistryReadResult.Succeeded or RegistryReadResult.Incomplete;
        var parts = new List<string>();
        var read = groups.Count(group => group.Any(entry => Checked(entry)
                                                            && entry.Operation is RegistryReadOperation.Values
                                                                or RegistryReadOperation.Comparison));
        AddCount(read, AppStrings.AgentChatKeyRead, AppStrings.AgentChatKeysRead);
        AddCount(
            groups.Count(group => group.Any(entry => entry.Result == RegistryReadResult.Denied)), AppStrings.AgentChatAccessDenied,
            AppStrings.AgentChatAccessDenied);
        AddCount(
            groups.Count(group => group.Any(entry => entry.Result == RegistryReadResult.Unavailable)), AppStrings.AgentChatKeyUnavailable,
            AppStrings.AgentChatKeysUnavailable);
        AddCount(
            groups.Count(group => group.Any(entry => entry.Result == RegistryReadResult.Incomplete)), AppStrings.AgentChatIncomplete,
            AppStrings.AgentChatIncomplete);
        AddCount(
            report.Entries.Count(entry => Checked(entry) && entry.Operation == RegistryReadOperation.Search), AppStrings.AgentChatSearch,
            AppStrings.AgentChatSearches);
        AddCount(
            report.Entries.Count(entry => Checked(entry) && entry.Operation == RegistryReadOperation.Anomalies),
            AppStrings.AgentChatAnomalyScan, AppStrings.AgentChatAnomalyScans);
        AddCount(
            report.Entries.Count(entry => Checked(entry) && entry.Operation == RegistryReadOperation.Subkeys),
            AppStrings.AgentChatSubkeyList, AppStrings.AgentChatSubkeyLists);

        return new ConversationReferences(
            items, createdAt, string.Join(" · ", parts.Take(3)), report.Truncated ? AppStrings.AdditionalRegistryActivityWasOmitted : null,
            new ReadActivityData(report, references), shared is null ? null : AbbreviateRegistryPath(shared));

        void AddCount(int count, string singular, string plural)
        {
            if (count > 0)
            {
                parts.Add($"{count} {(count == 1 ? singular : plural)}");
            }
        }

        RegistryLocation BranchFor(ReadActivityRow row) => row.Status is null
            ? branches.FirstOrDefault(row.Key.IsAtOrBelow)
              ?? (report.AllowFullRegistryRead ? row.Key with { SubKey = string.Empty } : row.Key)
            : row.Key;
    }

    private static string ReadLocationId(RegistryLocation key) => $"{key.View} {key.Path}";

    private static ReadActivityRow SummarizeBranch((ReadActivityRow Row, RegistryLocation Branch)[] items)
    {
        if (items is [var single])
        {
            return single.Row;
        }

        var branch = items[0].Branch;
        var direct = items.FirstOrDefault(item => item.Row.Key.IsSameLocation(branch)).Row;
        var checkedCount = items.Count(item => !item.Row.IsReferenceOnly && !item.Row.Key.IsSameLocation(branch));
        var referenceCount = items.Count(item => item.Row.IsReferenceOnly && !item.Row.Key.IsSameLocation(branch));
        var summary = string.Join(
            " · ",
            new[] { FormatCount(checkedCount, AppStrings.AgentChatChecked), FormatCount(referenceCount, AppStrings.AgentChatReferenced) }
                .OfType<string>());
        return (direct ?? new ReadActivityRow(branch, null)) with { Summary = summary };

        static string? FormatCount(int count, string action) =>
            count == 0 ? null : $"{count} {(count == 1 ? AppStrings.AgentChatSubkey : AppStrings.AgentChatSubkeys)} {action}";
    }

    private static ConversationReference CreateReference(RegistryLocation key)
    {
        var view = key.View == RegistryView.Registry32 ? AppStrings.View32Bit : AppStrings.View64Bit;
        return new ConversationReference($"{key.Name} · {view}", $"{key.Path} · {view}", key, CopyPath: key.Address);
    }

    private static RegistryLocation? SharedReadLocation(RegistryLocation[] keys)
    {
        if (keys.Length < 2)
        {
            return null;
        }

        RegistryLocation? candidate = keys[0];
        foreach (var key in keys.Skip(1))
        {
            var comparable = key with { View = keys[0].View };
            while (candidate is not null && !comparable.IsAtOrBelow(candidate))
            {
                candidate = candidate.Parent;
            }

            if (candidate is null)
            {
                break;
            }
        }

        return candidate is { SubKey.Length: > 0 } ? candidate : null;
    }

    private static string ReadLabel(RegistryLocation key, RegistryLocation? shared) =>
        shared is null ? AbbreviateRegistryPath(key) :
        key.SubKey.Length == shared.SubKey.Length ? key.Name : key.SubKey[(shared.SubKey.Length + 1)..];

    private static string AbbreviateRegistryPath(RegistryLocation key)
    {
        var root = RegistryLocation.Roots.First(hive => hive.Hive == key.Hive).Alias;
        return key.SubKey.Length == 0 ? root : $"{root}\\{key.SubKey}";
    }

    private static string FormatReadEntry(RegistryReadEntry entry)
    {
        if (entry.Operation == RegistryReadOperation.Values
            && entry.Result is RegistryReadResult.Succeeded or RegistryReadResult.Incomplete)
        {
            return entry.Detail;
        }

        var action = entry.Operation switch
        {
            RegistryReadOperation.Values => AppStrings.Values,
            RegistryReadOperation.Subkeys => AppStrings.Subkeys,
            RegistryReadOperation.Comparison => AppStrings.CompareValues,
            RegistryReadOperation.Search => AppStrings.BranchSearch,
            RegistryReadOperation.Anomalies => entry.IncludeSubkeys ? AppStrings.ScanKeyAndSubkeys : AppStrings.ScanKey,
            _ => AppStrings.ReadAccess
        };
        var result = entry.Result switch
        {
            RegistryReadResult.Denied => AppStrings.AgentChatAccessDeniedFormatReadEntry,
            RegistryReadResult.Unavailable => AppStrings.AgentChatUnavailable,
            RegistryReadResult.Incomplete => AppStrings.PartialResults,
            _ => string.Empty
        };
        return $"{action} · {result}{entry.Detail}";
    }

    internal static ConversationArtifact CreateNoteArtifact(AgentNoteDraft draft, DateTimeOffset createdAt)
    {
        var title = draft.Note.ValueName switch
        {
            null => draft.Note.Location.Name,
            "" => AppStrings.DefaultValueName,
            var name => name
        };
        return new ConversationArtifact(
            AppStrings.NoteDraft, title, AppStrings.ReviewNote, draft, createdAt, Shorten(draft.Note.Text, 140));
    }

    private static string FormatTitle(string text) => Shorten(text.Split(['\r', '\n'], 2)[0].TrimEnd(), 50);

    private static string FormatProposalValue(RegistryValue value, bool preview)
    {
        var text = value.EditText(hex: false).Replace("\r", "\\r").Replace("\n", "\\n").Replace("\t", "\\t");
        var formatted = preview ? Shorten(text, 28) : text;
        return value.Type is RegistryValueType.String or RegistryValueType.ExpandString ? $"“{formatted}”" : formatted;
    }

    private static string Shorten(string text, int length)
    {
        var elements = new StringInfo(text);
        return elements.LengthInTextElements > length ? elements.SubstringByTextElements(0, length).TrimEnd() + "…" : text;
    }

    internal SavedAgentChat Capture(Guid revision)
    {
        var entries = new List<SavedAgentEntry>();
        string? dividerBefore = null;
        foreach (var entry in this.History.Entries)
        {
            switch (entry)
            {
                case ConversationMessage { Text.Length: > 0 } message:
                    entries.Add(
                        new SavedAgentEntry(
                            message.CreatedAt, message.IsUser, message.Text, DividerBefore: dividerBefore,
                            IsProposalRefresh: message.IsGenerated));
                    dividerBefore = null;
                    break;
                case ConversationDivider divider:
                    dividerBefore = divider.Text;
                    break;
                case ConversationArtifact { Data: RegistryProposal proposal } artifact:
                    var observed = proposal.Edits.Select(edit => edit.Before).ToArray();
                    var editTargets = proposal.Edits.Select(edit => edit.Key).ToArray();
                    entries.Add(
                        new SavedAgentEntry(
                            artifact.CreatedAt,
                            Proposal: new SavedAgentProposal(
                                proposal.Source, observed, proposal.Target, proposal.Outcome, proposal.Rename, editTargets)));
                    break;
                case ConversationArtifact { Data: AgentNoteDraft draft } note:
                    entries.Add(new SavedAgentEntry(note.CreatedAt, NoteDraft: draft));
                    break;
                case ConversationReferences { Data: ReadActivityData activity } references:
                    entries.Add(new SavedAgentEntry(references.CreatedAt, KeyReferences: activity.References, ReadReport: activity.Report));
                    break;
                case ConversationReferences references:
                    var links = references.Items.Select(item => item.Data).OfType<RegistryLocation>().ToArray();
                    entries.Add(new SavedAgentEntry(references.CreatedAt, KeyReferences: links));
                    break;
            }
        }

        var grantedKeys = this.GrantedRegistryScopes.Where(scope => !scope.IncludeSubkeys).SelectMany(scope => scope.KeyViews).ToArray();
        var grantedBranches = this.GrantedRegistryScopes.Where(scope => scope.IncludeSubkeys).SelectMany(scope => scope.KeyViews).ToArray();
        return new SavedAgentChat(
            this.Id, revision, DateTimeOffset.UtcNow, this.History.Draft, this.Target, this.SourceTabId, this.AgentSessionId,
            this.PreferredModelId, this.RetryRequest?.Prompt, entries.ToArray(), this.ProviderInfo.Id, this.PreferredEffortId,
            this.Attachments.Count == 0 ? null : this.Attachments.ToArray(), this.UseNotes, this.AgentByokRevision, this.RetryRequest,
            this.AllowFullRegistryRead, grantedKeys.Length == 0 ? null : grantedKeys, grantedBranches.Length == 0 ? null : grantedBranches,
            this.CustomTitle, this.ProviderInfo.CustomId, this.ProviderInfo.CustomId is not null ? this.ProviderInfo.Name : null,
            this.AgentLaunchId);
    }

    internal static AgentChat Restore(SavedAgentChat saved, IReadOnlyList<AgentProviderInfo>? providers = null)
    {
        if (saved.Id == Guid.Empty
            || saved.Revision == Guid.Empty
            || saved.Draft is null
            || saved.Entries is null
            || !Enum.IsDefined(saved.Provider)
            || saved.Provider == AgentProvider.Custom && (saved.CustomAgentId is null || saved.CustomAgentId == Guid.Empty)
            || saved.Target is { } target && !RegistryProposal.SupportsReadTarget(target)
            || saved.RetryRequest?.Target is { } retryTarget && !RegistryProposal.SupportsReadTarget(retryTarget))
        {
            throw new ArgumentException(AppStrings.TheSavedAgentChatIsIncomplete);
        }

        var chat = new AgentChat
        {
            Id = saved.Id,
            Revision = saved.Revision,
            LastSavedAt = saved.SavedAt,
            CustomTitle = saved.CustomTitle?.Trim() is { Length: > 0 } title ? title : null,
            Target = saved.Target,
            SourceTabId = saved.SourceTabId,
            ProviderInfo
                = saved.Provider == AgentProvider.Custom && saved.CustomAgentId is { } customId
                    ? providers?.FirstOrDefault(provider => provider.CustomId == customId)
                      ?? AgentProviderInfo.Custom(customId, saved.CustomAgentName ?? AppStrings.CustomAgent)
                    : AgentProviderInfo.For(saved.Provider),
            AgentSessionId = saved.AgentSessionId,
            AgentByokRevision = saved.AgentByokRevision,
            AgentLaunchId = saved.AgentLaunchId,
            PreferredModelId = saved.PreferredModelId,
            PreferredEffortId = saved.PreferredEffortId,
            AllowFullRegistryRead = saved.AllowFullRegistryRead,
            UseNotes = saved.UseNotes,
            RetryRequest = saved.RetryRequest
                           ?? (saved.RetryPrompt is { } prompt ? new AgentRetryRequest(prompt, saved.Target, saved.SourceTabId) : null)
        };
        if (saved.Attachments is { } attachments)
        {
            chat.Attachments.AddRange(attachments.Where(item => item is { IsValid: true }).Take(AgentAttachment.MaximumAttachments));
        }

        chat.RememberRegistryGrants(RestoreGrants(saved.GrantedRegistryKeys, includeSubkeys: false));
        chat.RememberRegistryGrants(RestoreGrants(saved.GrantedRegistryBranches, includeSubkeys: true));

        chat.History.Draft = saved.Draft;
        var proposalNumber = 0;
        foreach (var entry in saved.Entries)
        {
            switch (entry)
            {
                case { Text: { Length: > 0 } text, Proposal: null, KeyReferences: null, NoteDraft: null }:
                    if (entry.DividerBefore is { Length: > 0 } divider)
                    {
                        chat.History.Entries.Add(new ConversationDivider(divider, entry.CreatedAt));
                    }

                    chat.History.Entries.Add(
                        new ConversationMessage(
                            entry.IsUser ? AppStrings.You : chat.ProviderInfo.Name, text, entry.IsUser, entry.CreatedAt,
                            entry.IsProposalRefresh));
                    break;
                case { Text: null, Proposal: { Source: not null, Observed: not null } proposal, KeyReferences: null, NoteDraft: null }
                    when (proposal.Target ?? chat.Target) is { } location:
                    var restored = RegistryProposal.Restore(
                        location, proposal.Observed, proposal.Source, proposal.Rename, proposal.EditTargets);
                    if (proposal.Outcome is { } outcome)
                    {
                        restored.RecordOutcome(outcome);
                    }

                    chat.History.Entries.Add(CreateArtifact(restored, ++proposalNumber, entry.CreatedAt));
                    break;
                case { Text: null, Proposal: null, NoteDraft: null } when entry.KeyReferences is not null || entry.ReadReport is not null:
                    var keys = (entry.KeyReferences ?? []).Where(RegistryProposal.SupportsReadTarget)
                        .Take(2 * RegistryProposalMcp.MaximumReferences).ToArray();
                    var reads = entry.ReadReport?.Entries
                        ?.Where(read =>
                            read is { Detail: not null }
                            && RegistryProposal.SupportsReadTarget(read.Key)
                            && Enum.IsDefined(read.Operation)
                            && Enum.IsDefined(read.Result)).Take(RegistryProposalMcp.MaximumReferences).ToArray();
                    if (reads is { Length: > 0 })
                    {
                        var report = entry.ReadReport!;
                        var branches = report.AuthorizedBranches?.Where(RegistryProposal.SupportsReadTarget)
                            .Take(RegistryProposalMcp.MaximumReferences).ToArray();
                        chat.History.Entries.Add(
                            CreateReadSummary(report with { Entries = reads, AuthorizedBranches = branches }, keys, entry.CreatedAt));
                    }
                    else if (keys.Length > 0)
                    {
                        chat.History.Entries.Add(CreateReferences(keys, entry.CreatedAt));
                    }

                    break;
                case { Text: null, Proposal: null, KeyReferences: null, NoteDraft: { } draft }:
                    draft.Validate();
                    if ((draft.Scope ?? chat.Target) is not { } noteTarget
                        || !RegistryProposal.SupportsTarget(noteTarget)
                        || !draft.Note.Location.IsAtOrBelow(noteTarget))
                    {
                        throw new ArgumentException(AppStrings.AgentChatSavedNoteDraftOutsideIts);
                    }

                    chat.History.Entries.Add(CreateNoteArtifact(draft, entry.CreatedAt));
                    break;
                default:
                    throw new ArgumentException(AppStrings.AgentChatSavedAgentChatContainsInvalid);
            }
        }

        if (chat.History.Entries.OfType<ConversationMessage>().FirstOrDefault(message => message.IsUser) is { } first)
        {
            chat.SetTitleFromPrompt(first.Text);
        }

        return chat;
    }

    private static IEnumerable<RegistryReadScope> RestoreGrants(RegistryLocation[]? keys, bool includeSubkeys) =>
        (keys ?? []).Where(RegistryProposal.SupportsReadTarget).GroupBy(key => key.Path, StringComparer.OrdinalIgnoreCase).Select(group =>
        {
            var first = group.First();
            return new RegistryReadScope(first, includeSubkeys, IncludeBothViews: group.Any(key => key.View != first.View));
        });

    private sealed record ReadActivityData(RegistryReadReport Report, RegistryLocation[] References);

    private sealed record ReadActivityRow(
        RegistryLocation Key,
        string? Detail,
        string? Status = null,
        bool IsReferenceOnly = false,
        string? Summary = null);
}

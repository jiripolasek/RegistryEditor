// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.Text.Json;
using JPSoftworks.Regedit.Controls.Conversation;
using JPSoftworks.Regedit.Core.Import;
using JPSoftworks.Regedit.Core.Registry;
using JPSoftworks.Regedit.Infrastructure;
using JPSoftworks.Regedit.Services;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Dispatching;

namespace JPSoftworks.Regedit.Views.Tools;

internal sealed class AgentWorkspace : IDisposable
{
    internal event EventHandler? ChatsChanged;

    internal event EventHandler<AgentChat>? ChatChanged;

    internal event EventHandler<string>? SaveFailed;

    internal event EventHandler? RegistryAccessChanged;

    internal event EventHandler? ProvidersChanged;

    private static readonly TimeSpan TurnTimeout = TimeSpan.FromMinutes(3);
    private readonly AgentChatStore _store;
    private readonly DispatcherQueue _dispatcher;
    private readonly ILogger _logger;
    private readonly DispatcherQueueTimer _saveTimer;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly RegistryService _registry = new(followLinks: false);
    private readonly List<AgentChat> _chats = [];
    private readonly Dictionary<AgentChat, bool> _pending = [];
    private readonly Dictionary<AgentChat, FileStream> _operations = [];
    private FileSystemWatcher? _watcher;

    internal IReadOnlyList<AgentChat> Chats => this._chats;

    internal IReadOnlyList<AgentProviderInfo> Providers { get; private set; }

    internal AgentChat SelectedChat { get; set; }

    internal bool HasLoadErrors { get; }

    internal AgentRegistryAccess RegistryAccess { get; private set; }

    internal string? RegistryAccessError { get; private set; }

    internal AgentWorkspace(AgentChatStore store, DispatcherQueue dispatcher, ILogger logger)
    {
        this._store = store;
        this._dispatcher = dispatcher;
        this._logger = logger;
        this._saveTimer = dispatcher.CreateTimer();
        this._saveTimer.Interval = TimeSpan.FromSeconds(1);
        this._saveTimer.IsRepeating = false;
        this._saveTimer.Tick += this.SaveTimer_Tick;
        this.RefreshRegistryAccess();
        this.WatchArchive();
        this.Providers = store.ReadProviders();
        var (chats, hasErrors) = store.Load(this.Providers);
        this.HasLoadErrors = hasErrors;
        foreach (var chat in chats)
        {
            this.Attach(chat);
        }

        if (this._chats.Count == 0)
        {
            this.Attach(new AgentChat());
        }

        this.SelectedChat = this._chats[0];
    }

    public void Dispose()
    {
        this._lifetime.Cancel();
        this._watcher?.Dispose();
        if (this._dispatcher.HasThreadAccess)
        {
            this.FlushChats(requireAll: false);
            this._saveTimer.Tick -= this.SaveTimer_Tick;
        }

        Task.WhenAll(this._chats.Select(CloseSessionAsync)).GetAwaiter().GetResult();
        foreach (var lease in this._operations.Values)
        {
            lease.Dispose();
        }

        this._operations.Clear();
        this._lifetime.Dispose();
    }

    internal bool HasConfiguredAgent(AgentProviderInfo provider) => this.Providers.Any(provider.IsSameAgent);

    private AgentProviderInfo AgentForNewChat(AgentChat previous) =>
        this.Providers.FirstOrDefault(previous.ProviderInfo.IsSameAgent) ?? AgentProviderInfo.For(AgentProvider.Copilot);

    internal AgentChat NewChat(AgentChat previous)
    {
        var chat = new AgentChat { ProviderInfo = this.AgentForNewChat(previous) };
        this.Attach(chat);
        this.SelectedChat = chat;
        this.ChatsChanged?.Invoke(this, EventArgs.Empty);
        return chat;
    }

    internal async Task ChangeProviderAsync(AgentChat chat, AgentProviderInfo provider)
    {
        if (chat.ProviderInfo.IsSameAgent(provider)
            || chat.History.Entries.Count > 0
            || this.Providers.FirstOrDefault(provider.IsSameAgent) is not { } selected
            || this.BeginOperation(chat) is not { } current)
        {
            return;
        }

        try
        {
            if (current.History.Entries.Count > 0)
            {
                return;
            }

            await CloseSessionAsync(current);
            current.ProviderInfo = selected;
            current.AgentSessionId = current.PreferredModelId = current.PreferredEffortId = null;
            current.AgentByokRevision = null;
            current.AgentLaunchId = null;
            this.QueueSave(current);
            await this.EnsureConnectedAsync(current);
        }
        finally
        {
            this.EndOperation(current);
        }
    }

    internal void SetUseNotes(AgentChat chat, bool useNotes) =>
        this.UpdateContext(chat, current => current.UseNotes = useNotes);

    internal void RenameChat(AgentChat chat, string title)
    {
        if (!string.IsNullOrWhiteSpace(title))
        {
            this.UpdateContext(chat, current => current.CustomTitle = title.Trim());
        }
    }

    internal void SetFullRegistryRead(AgentChat chat, bool allowed) =>
        this.UpdateContext(chat, current => current.AllowFullRegistryRead = allowed);

    internal void RevokeRegistryReads(AgentChat chat, RegistryReadScope? scope = null) =>
        this.UpdateContext(
            chat,
            current => current.GrantedRegistryScopes.RemoveAll(granted =>
                scope is null
                || scope.IncludeSubkeys == granted.IncludeSubkeys
                && scope.IncludeBothViews == granted.IncludeBothViews
                && scope.Key.IsSameLocation(granted.Key)));

    internal void UpdateAttachment(AgentChat chat, AgentAttachment attachment, bool remove = false, bool updateScope = false)
    {
        if (!attachment.IsValid)
        {
            return;
        }

        this.UpdateContext(
            chat, current =>
            {
                var attachments = current.Attachments;
                if (remove)
                {
                    attachments.RemoveAll(item => item.SameResource(attachment));
                    return;
                }

                var index = attachments.FindIndex(item => item.SameResource(attachment)
                                                          || attachment.IncludeBothViews
                                                          && attachment.Key is { } key
                                                          && item.MatchesKey(key));
                if (index >= 0)
                {
                    if (updateScope && attachment.Key is not null)
                    {
                        attachments[index] = attachment;
                    }
                }
                else if (attachments.Count < AgentAttachment.MaximumAttachments)
                {
                    attachments.Add(attachment);
                }
            });
    }

    private void UpdateContext(AgentChat chat, Action<AgentChat> update)
    {
        if (this.BeginOperation(chat) is not { } current)
        {
            return;
        }

        try
        {
            update(current);
            this.QueueSave(current);
        }
        finally
        {
            this.EndOperation(current);
        }
    }

    internal async Task DeleteChatAsync(AgentChat chat)
    {
        if (this.TryDeleteChat(chat))
        {
            await CloseSessionAsync(chat);
        }
    }

    internal IEnumerable<AgentChat> GetCleanupChats(DateTimeOffset? savedBefore) =>
        this._chats.Where(chat => this.CanCleanUp(chat, savedBefore));

    internal async Task<int> DeleteChatsAsync(AgentChat[] chats, DateTimeOffset? savedBefore)
    {
        var deleted = new List<AgentChat>();
        foreach (var chat in chats)
        {
            try
            {
                if (this.CanCleanUp(chat, savedBefore) && this.TryDeleteChat(chat, notify: false))
                {
                    deleted.Add(chat);
                }
            }
            catch (Exception ex) when (IsStorageError(ex))
            {
                this._logger.LogFailure(LogLevel.Warning, "Delete saved agent chat", ex);
            }
        }

        if (deleted.Count > 0)
        {
            this.ChatsChanged?.Invoke(this, EventArgs.Empty);
            await Task.WhenAll(deleted.Select(CloseSessionAsync));
        }

        return deleted.Count;
    }

    private bool CanCleanUp(AgentChat chat, DateTimeOffset? savedBefore) => !chat.IsBusy
                                                                            && (savedBefore is { } cutoff
                                                                                ? chat.Revision is not null
                                                                                  && chat.LastSavedAt < cutoff
                                                                                  && !this._pending.ContainsKey(chat)
                                                                                : chat.Revision is not null
                                                                                  || this._pending.ContainsKey(chat) && ShouldSave(chat));

    private bool TryDeleteChat(AgentChat chat, bool notify = true)
    {
        if (chat.IsBusy || !this._chats.Contains(chat) || this._lifetime.IsCancellationRequested)
        {
            return false;
        }

        using var lease = this._store.TryAcquireAgentLease(chat.Id);
        if (lease is null)
        {
            this.ReportBusy(chat);
            return false;
        }

        this._store.Delete(chat);
        this.Replace(chat, null, notify);
        return true;
    }

    internal async Task ConnectAsync(AgentChat chat, bool setupAdapter = false)
    {
        if (chat.Session is not null || this.BeginOperation(chat) is not { } current)
        {
            return;
        }

        try
        {
            await this.EnsureConnectedAsync(current, setupAdapter && current.ProviderInfo.IsSameAgent(chat.ProviderInfo));
        }
        finally
        {
            this.EndOperation(current);
        }
    }

    private async Task<bool> EnsureConnectedAsync(AgentChat chat, bool setupAdapter = false)
    {
        var provider = chat.ProviderInfo;
        try
        {
            var settings = this._store.ReadSettings(provider);
            var (launch, notice) = provider.ResolveLaunch(settings);
            if (chat.Session is { } connected)
            {
                if (connected.MatchesSettings(settings, launch))
                {
                    return true;
                }

                await CloseSessionAsync(chat);
            }

            chat.UnavailableModel = null;
            chat.NeedsAdapterSetup = launch is { UseNpx: true } && !settings.UseManagedAdapter;
            if (launch is null || chat.NeedsAdapterSetup && !setupAdapter)
            {
                chat.History.Status = notice ?? string.Empty;
                return false;
            }

            chat.History.Status = chat.NeedsAdapterSetup
                ? string.Format(AppStrings.AgentSettingUpAdapter, provider.Name)
                : string.Format(AppStrings.ConnectingToFormatEllipsis, provider.Name);
            if (chat.NeedsAdapterSetup)
            {
                this._store.UpdateSettings(provider, latest => latest with { UseManagedAdapter = true });
                chat.NeedsAdapterSetup = false;
            }

            using var request = CancellationTokenSource.CreateLinkedTokenSource(this._lifetime.Token);
            request.CancelAfter(TimeSpan.FromSeconds(launch.UseNpx ? 120 : 30));
            var session = new RegistryAgentSession(
                provider, launch, this._registry, provider.Id == AgentProvider.Custom ? null : settings.Byok);
            chat.Session = session;
            var sameCredentials = session.ByokRevision == chat.AgentByokRevision;
            await session.InitializeAsync(chat.SessionToResume(session.LaunchId, session.ByokRevision), request.Token);
            if (chat.AgentLaunchId is null && session.ResumedPreviousSession)
            {
                chat.AgentLaunchId = session.LaunchId;
                this.QueueSave(chat);
            }

            if (!sameCredentials)
            {
                chat.PreferredModelId = null;
            }

            try
            {
                await session.ApplyInitialModelAsync(chat.PreferredModelId, settings, request.Token);
                if ((chat.PreferredEffortId ?? settings.Effort) is { } effort
                    && session.Efforts?.Find(effort) is not null
                    && session.Efforts.CurrentId != effort)
                {
                    await session.SetEffortAsync(effort, request.Token);
                }
            }
            catch (InvalidOperationException ex)
            {
                if (session.Models is { Current: null })
                {
                    chat.History.Status = string.Format(AppStrings.ChooseAnotherModelToContinueFormat, ex.Message);
                    return false;
                }

                chat.History.Status = string.Format(AppStrings.CouldntApplyTheAgentOptionsFormat, ex.Message);
                return true;
            }

            ShowReadyStatus(chat);
            return true;
        }
        catch (Exception ex)
        {
            if (!this._lifetime.IsCancellationRequested)
            {
                chat.History.Status = ex is OperationCanceledException
                    ? string.Format(AppStrings.AgentTimedOut, provider.Name)
                    : ex.Message;
                await CloseSessionAsync(chat);
            }

            return false;
        }
    }

    internal async Task SetOptionAsync(AgentChat chat, AgentChoice choice, bool effort = false)
    {
        if (this.BeginOperation(chat) is not { } current)
        {
            return;
        }

        try
        {
            if (!await this.EnsureConnectedAsync(current) || current.Session is not { } session)
            {
                return;
            }

            current.History.Status = string.Format(AppStrings.SelectingFormatEllipsis, choice.Name);
            using var request = CancellationTokenSource.CreateLinkedTokenSource(this._lifetime.Token);
            request.CancelAfter(TimeSpan.FromSeconds(15));
            if (effort)
            {
                await session.SetEffortAsync(choice.Id, request.Token);
                current.PreferredEffortId = choice.Id;
            }
            else
            {
                await session.SetModelAsync(choice.Id, request.Token);
                current.PreferredModelId = choice.Id;
                if (session.ByokRevision is null)
                {
                    this.RememberModel(current.ProviderInfo, choice.Id);
                }

                current.UnavailableModel = null;
                if (session.Efforts?.Find(current.PreferredEffortId) is null)
                {
                    current.PreferredEffortId = null;
                }
            }

            this.QueueSave(current);
            ShowReadyStatus(current);
        }
        catch (Exception ex)
        {
            if (!this._lifetime.IsCancellationRequested)
            {
                current.History.Status = ex is OperationCanceledException
                    ?
                    string.Format(AppStrings.AgentResponseTimedOut, current.ProviderInfo.Name)
                    : !effort && ex is InvalidOperationException
                        ? string.Format(AppStrings.ChooseAnotherModelToContinueFormat, ex.Message)
                        : string.Format(AppStrings.CouldntChangeTheAgentOptionFormat, ex.Message);
                if (ex is not InvalidOperationException)
                {
                    await CloseSessionAsync(current);
                }
            }
        }
        finally
        {
            this.EndOperation(current);
        }
    }

    internal async Task SubmitAsync(AgentChat chat, AgentRetryRequest request, NotesStore notes, bool retry)
    {
        var (prompt, target, sourceTabId, isProposalRefresh) = request;
        if (target is not null && !RegistryProposal.SupportsReadTarget(target)
            || string.IsNullOrWhiteSpace(prompt)
            || this.BeginOperation(chat) is not { } current)
        {
            return;
        }

        using var turn = CancellationTokenSource.CreateLinkedTokenSource(this._lifetime.Token);
        turn.CancelAfter(TurnTimeout);
        (RegistryReadReport Report, RegistryLocation[] References)? interruptedReads = null;
        try
        {
            if (!await this.EnsureConnectedAsync(current)
                || current.Session is not { } session
                || current.UnavailableModel is not null
                || session.Models is { Current: null })
            {
                return;
            }

            var sharedInstructions = this._store.ReadInstructions();
            var agentInstructions = this._store.ReadSettings(current.ProviderInfo).Instructions;
            this.RefreshRegistryAccess();
            var fullRegistryRead = current.AllowFullRegistryRead || this.RegistryAccess == AgentRegistryAccess.AllowAllLocalReads;
            var askBeforeExpanding = this.RegistryAccess == AgentRegistryAccess.AskBeforeExpanding;
            if (current.Target is null && target is not null)
            {
                current.Target = target;
                current.SourceTabId = sourceTabId;
            }

            if (current.History.Entries.Count == 0)
            {
                current.SetTitleFromPrompt(prompt);
                this.ChatsChanged?.Invoke(this, EventArgs.Empty);
            }

            string? submittedDraft = null;
            if (!isProposalRefresh && (!retry || current.RetryRequest == request) && current.History.Draft.Trim() == prompt)
            {
                submittedDraft = current.History.Draft;
                current.History.Draft = string.Empty;
            }

            current.RetryRequest = null;
            current.UseSessionForTurn(session.SessionId, session.LaunchId, session.ByokRevision);
            current.History.AddMessage(AppStrings.You, prompt, isUser: true, isGenerated: isProposalRefresh);
            // Reserve the reply's position before its first chunk, even if a proposal arrives first.
            var reply = current.History.AddMessage(current.ProviderInfo.Name, string.Empty, isUser: false);
            this.QueueSave(current);
            current.TurnTarget = target;
            current.Turn = turn;
            current.History.Status = string.Empty;
            this.ChatChanged?.Invoke(this, current);
            var result = await session.PromptAsync(
                target, prompt, sharedInstructions, agentInstructions, current.Attachments, fullRegistryRead,
                current.GrantedRegistryScopes.ToArray(),
                askBeforeExpanding && !fullRegistryRead ? approval => this.RequestRegistryReadAsync(current, approval, turn) : null,
                current.UseNotes ? notes.SavedNotes : null, chunk => this._dispatcher.TryEnqueue(() =>
                {
                    if (!turn.IsCancellationRequested && reply.Append(chunk))
                    {
                        this.QueueSave(current);
                    }
                }), (report, keys) => interruptedReads = (report, keys), turn.Token);

            // Finish applying queued reply chunks before another instance can take this chat.
            var drained = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            if (this._dispatcher.TryEnqueue(() => drained.TrySetResult()))
            {
                await drained.Task.WaitAsync(this._lifetime.Token);
            }

            if (this._lifetime.IsCancellationRequested)
            {
                return;
            }

            if (result.UnavailableModel is null && reply.Text.Length > 0 && session.Models?.Current is { } model)
            {
                current.PreferredModelId ??= model.Id;
                if (session.ByokRevision is null)
                {
                    this.RememberModel(current.ProviderInfo, model.Id);
                }
            }

            if (result.ReadReport is { } readReport)
            {
                current.History.Entries.Add(AgentChat.CreateReadSummary(readReport, result.References, DateTimeOffset.Now));
            }
            else if (interruptedReads is { } interrupted)
            {
                interruptedReads = null;
                current.History.Entries.Add(AgentChat.CreateReadSummary(interrupted.Report, interrupted.References, DateTimeOffset.Now));
            }
            else if (result.References.Length > 0)
            {
                current.History.Entries.Add(AgentChat.CreateReferences(result.References, DateTimeOffset.Now));
            }

            if (result.NoteDraft is { } draft)
            {
                current.History.Entries.Add(AgentChat.CreateNoteArtifact(draft, DateTimeOffset.Now));
            }

            if (result.Proposal is { } proposal)
            {
                current.History.Entries.Add(AgentChat.CreateArtifact(proposal, current.Proposals.Count() + 1, DateTimeOffset.Now));
                current.History.Status = session.Notice ?? string.Empty;
            }
            else if (result.UnavailableModel is { } unavailable)
            {
                // Some agents only reject the model once they receive the prompt.
                if (submittedDraft is not null && current.History.Draft.Length == 0)
                {
                    current.History.Draft = submittedDraft;
                }

                current.UnavailableModel = unavailable;
                current.RetryRequest = request;
                ShowReadyStatus(current);
            }
            else
            {
                var hasReply = !string.IsNullOrWhiteSpace(reply.Text) || result.NoteDraft is not null || result.References.Length > 0;
                if (!hasReply)
                {
                    current.RetryRequest = request;
                }

                current.History.Status = session.Models is { Current: null } ? AppStrings.AgentWorkspaceChooseAvailableModelBeforeSending :
                    hasReply ? session.Notice ?? string.Empty :
                    string.Format(AppStrings.AgentNoAnswer, current.ProviderInfo.Name, session.Notice).TrimEnd();
            }
        }
        catch (Exception ex)
        {
            if (!this._lifetime.IsCancellationRequested)
            {
                if (interruptedReads is { } interrupted)
                {
                    current.History.Entries.Add(
                        AgentChat.CreateReadSummary(interrupted.Report, interrupted.References, DateTimeOffset.Now));
                }

                current.RetryRequest = request;
                current.History.Status = ex is OperationCanceledException ? AppStrings.AgentStoppedRetryWhenReady : ex.Message;
                await CloseSessionAsync(current);
            }
        }
        finally
        {
            current.Turn = null;
            current.TurnTarget = null;
            current.ReadRequest?.Completion.TrySetResult(RegistryReadDecision.Deny);
            current.ReadRequest = null;
            this.QueueSave(current);
            this.EndOperation(current);
        }
    }

    internal async Task<RegistryProposal.ApplyOutcome> ApplyProposalAsync(
        AgentChat chat,
        ConversationArtifact artifact,
        RegistryProposal proposal,
        Func<RegistryProposal, Task<RegistryProposal.ApplyOutcome>> apply)
    {
        if (proposal.Outcome is { } outcome)
        {
            return outcome;
        }

        var index = chat.Proposals.ToList().IndexOf(artifact);
        var latestChat = this._chats.FirstOrDefault(item => item.Id == chat.Id);
        if (index < 0 || latestChat is null)
        {
            throw new InvalidOperationException(AppStrings.AgentWorkspaceReopenProposalFromItsChat);
        }

        if (this.BeginOperation(latestChat) is not { } current)
        {
            throw new InvalidOperationException(AppStrings.AgentWorkspaceChatUnavailableWaitAnyActive);
        }

        try
        {
            var currentArtifact = current.Proposals.ElementAtOrDefault(index);
            if (currentArtifact is not { Data: RegistryProposal reviewed }
                || currentArtifact.CreatedAt != artifact.CreatedAt
                || !reviewed.Target.IsSameLocation(proposal.Target)
                || reviewed.Source != proposal.Source
                || reviewed.Rename != proposal.Rename
                || reviewed.Edits.Count != proposal.Edits.Count
                || !reviewed.Edits.Zip(proposal.Edits).All(edits => edits.First.Key.IsSameLocation(edits.Second.Key)
                                                                    && edits.First.Before.SameData(edits.Second.Before)))
            {
                throw new InvalidOperationException(AppStrings.AgentWorkspaceSavedProposalChangedReopenFrom);
            }

            if (reviewed.Outcome is { } savedOutcome)
            {
                return savedOutcome;
            }

            var result = await apply(reviewed);
            reviewed.RecordOutcome(result);
            this.QueueSave(current);
            current.History.Entries[current.History.Entries.IndexOf(currentArtifact)]
                = AgentChat.CreateArtifact(reviewed, index + 1, currentArtifact.CreatedAt);
            return result;
        }
        finally
        {
            this.EndOperation(current);
        }
    }

    private Task<RegistryReadDecision> RequestRegistryReadAsync(AgentChat chat, RegistryReadRequest request, CancellationTokenSource turn)
    {
        if (!this._dispatcher.TryEnqueue(() =>
            {
                if (chat.Turn != turn || turn.IsCancellationRequested || chat.ReadRequest is not null)
                {
                    request.Completion.TrySetResult(RegistryReadDecision.Deny);
                    return;
                }

                turn.CancelAfter(Timeout.InfiniteTimeSpan);
                chat.ReadRequest = request;
                this.ChatChanged?.Invoke(this, chat);
            }))
        {
            request.Completion.TrySetResult(RegistryReadDecision.Deny);
        }

        return request.Completion.Task;
    }

    internal void DecideRegistryRead(AgentChat chat, RegistryReadRequest request, RegistryReadDecision decision)
    {
        if (chat.Turn is not { IsCancellationRequested: false } turn || !ReferenceEquals(chat.ReadRequest, request))
        {
            return;
        }

        chat.ReadRequest = null;
        var grants = request.ApprovedGrants(decision);
        if (decision.Remember && grants.Length > 0)
        {
            chat.RememberRegistryGrants(grants);
            this.QueueSave(chat);
        }

        turn.CancelAfter(TurnTimeout);
        request.Completion.TrySetResult(decision with { Grants = grants });
        this.ChatChanged?.Invoke(this, chat);
    }

    private void RememberModel(AgentProviderInfo provider, string modelId)
    {
        try
        {
            this._store.UpdateSettings(provider, settings => settings with { LastModelId = modelId });
        }
        catch (FileNotFoundException) when (provider.CustomId is { } id)
        {
            this.RefreshCustomAgents(id);
        }
        catch (Exception ex) when (IsStorageError(ex))
        {
            this.ReportStorageError(ex);
        }
    }

    internal async Task ReadContextReportAsync(AgentChat chat)
    {
        if (chat.Session is not { CanRequestContextReport: true } || this.BeginOperation(chat) is not { } current)
        {
            return;
        }

        try
        {
            if (current.Session is { } session)
            {
                using var request = CancellationTokenSource.CreateLinkedTokenSource(this._lifetime.Token);
                request.CancelAfter(TimeSpan.FromSeconds(15));
                await session.ReadContextReportAsync(request.Token);
            }
        }
        catch (Exception ex)
        {
            if (!this._lifetime.IsCancellationRequested)
            {
                current.History.Status = ex is OperationCanceledException ? AppStrings.TheContextReportTimedOut : ex.Message;
                if (ex is not InvalidOperationException)
                {
                    await CloseSessionAsync(current);
                }
            }
        }
        finally
        {
            this.EndOperation(current);
        }
    }

    internal void Stop(AgentChat chat)
    {
        chat.Turn?.Cancel();
        this.ChatChanged?.Invoke(this, chat);
    }

    private static void ShowReadyStatus(AgentChat chat)
    {
        chat.History.Status = chat.Session?.Models switch
        {
            { Choices.Length: > 0 } when chat.UnavailableModel is { } model => string.Format(AppStrings.ChooseAnotherModel, model),
            _ when chat.UnavailableModel is { } model => string.Format(AppStrings.CheckModelSettings, model, chat.ProviderInfo.Name),
            { Choices.Length: 0 } => string.Format(AppStrings.AgentNoAvailableModels, chat.ProviderInfo.Name),
            { Current: null } => AppStrings.AgentWorkspaceDefaultModelUnavailableChooseModel,
            _ when chat.RetryRequest is not null => AppStrings.ReadyToRetryTheLastRequest,
            _ when chat.AgentSessionId is not null && chat.Session is { ResumedPreviousSession: false } => string.Format(
                AppStrings.AgentNewSession, chat.ProviderInfo.Name),
            _ => chat.Session?.Notice ?? string.Empty
        };
    }

    private AgentChat? BeginOperation(AgentChat chat)
    {
        if (chat.IsBusy || this._lifetime.IsCancellationRequested || !this._chats.Contains(chat))
        {
            return null;
        }

        FileStream? lease = null;
        try
        {
            lease = this._store.TryAcquireAgentLease(chat.Id);
            if (lease is null)
            {
                this.ReportBusy(chat);
                return null;
            }

            if (this.RefreshChat(chat.Id) is not { } current)
            {
                return null;
            }

            this._operations.Add(current, lease);
            lease = null;
            current.IsBusy = true;
            this.ChatChanged?.Invoke(this, current);
            return current;
        }
        catch (Exception ex) when (IsStorageError(ex))
        {
            this.ReportStorageError(ex);
            return null;
        }
        finally
        {
            lease?.Dispose();
        }
    }

    private void EndOperation(AgentChat chat)
    {
        try
        {
            if (!this._lifetime.IsCancellationRequested && this._pending.ContainsKey(chat))
            {
                this.Save(chat);
            }
        }
        catch (Exception ex) when (IsStorageError(ex))
        {
            this.ReportStorageError(ex);
        }
        finally
        {
            if (this._operations.Remove(chat, out var lease))
            {
                lease.Dispose();
            }

            chat.IsBusy = false;
            var refreshAgentSettings = chat.RefreshAgentSettingsAfterOperation;
            chat.RefreshAgentSettingsAfterOperation = false;
            if (!this._lifetime.IsCancellationRequested)
            {
                if (!this.HasConfiguredAgent(chat.ProviderInfo))
                {
                    _ = CloseSessionAsync(chat);
                }
                else if (refreshAgentSettings && chat.Session is not null)
                {
                    this.RefreshProviderSettings(chat.ProviderInfo, chat);
                }

                this.ChatChanged?.Invoke(this, chat);
            }
        }
    }

    private void ReportBusy(AgentChat chat) => chat.History.Status = AppStrings.AgentWorkspaceChatBusyAnotherRegeditInstance;

    private void Attach(AgentChat chat)
    {
        this._chats.Add(chat);
        chat.History.DraftChanged += this.Draft_Changed;
    }

    private void Replace(AgentChat chat, AgentChat? replacement, bool notify = true)
    {
        var index = this._chats.IndexOf(chat);
        chat.History.DraftChanged -= this.Draft_Changed;
        this._pending.Remove(chat);
        if (replacement is null)
        {
            this._chats.RemoveAt(index);
            if (this._chats.Count == 0)
            {
                this.Attach(new AgentChat { ProviderInfo = this.AgentForNewChat(chat) });
            }
        }
        else
        {
            this._chats[index] = replacement;
            replacement.History.DraftChanged += this.Draft_Changed;
        }

        if (this.SelectedChat == chat)
        {
            this.SelectedChat = this._chats[Math.Min(index, this._chats.Count - 1)];
        }

        if (notify)
        {
            this.ChatsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void Draft_Changed(object? sender, EventArgs args)
    {
        if (this._chats.FirstOrDefault(chat => ReferenceEquals(chat.History, sender)) is { } chat)
        {
            this.QueueSave(chat, draftOnly: true);
        }
    }

    private void QueueSave(AgentChat chat, bool draftOnly = false)
    {
        if (this._lifetime.IsCancellationRequested || !this._chats.Contains(chat))
        {
            return;
        }

        this._pending[chat] = draftOnly && this._pending.GetValueOrDefault(chat, true);
        if (!this._saveTimer.IsRunning)
        {
            this._saveTimer.Start();
        }
    }

    internal void FlushChats() => this.FlushChats(requireAll: true);

    private void FlushChats(bool requireAll)
    {
        this._saveTimer.Stop();
        Exception? failure = null;
        var retry = false;
        foreach (var chat in this._pending.Keys.ToArray())
        {
            try
            {
                if (this._operations.ContainsKey(chat))
                {
                    this.Save(chat);
                    continue;
                }

                using var lease = this._store.TryAcquireAgentLease(chat.Id);
                if (lease is null)
                {
                    retry = true;
                    continue;
                }

                if (this.RefreshChat(chat.Id) is { } current && this._pending.ContainsKey(current))
                {
                    this.Save(current);
                }
            }
            catch (Exception ex) when (IsStorageError(ex))
            {
                failure ??= ex;
            }
        }

        if (retry && !this._lifetime.IsCancellationRequested)
        {
            this._saveTimer.Start();
        }

        if (requireAll && failure is not null)
        {
            throw new IOException(string.Format(AppStrings.CouldNotSaveAgentChatsFormat, failure.Message), failure);
        }

        if (requireAll && retry)
        {
            throw new IOException(AppStrings.AgentWorkspaceCouldNotSaveAgentChats);
        }

        if (failure is not null)
        {
            this.ReportStorageError(failure);
        }
    }

    private void Save(AgentChat chat)
    {
        if (ShouldSave(chat))
        {
            this._store.Save(chat);
        }

        this._pending.Remove(chat);
    }

    private static bool ShouldSave(AgentChat chat) => chat.Revision is not null
                                                      || chat.History.Draft.Length > 0
                                                      || chat.History.Entries.Count > 0
                                                      || chat.Attachments.Count > 0
                                                      || chat.UseNotes
                                                      || chat.AllowFullRegistryRead
                                                      || chat.GrantedRegistryScopes.Count > 0
                                                      || chat.CustomTitle is not null
                                                      || chat.ProviderInfo.Id != AgentProvider.Copilot;

    private void SaveTimer_Tick(DispatcherQueueTimer sender, object args) => this.FlushChats(requireAll: false);

    private void WatchArchive()
    {
        try
        {
            Directory.CreateDirectory(this._store.Folder);
            this._watcher = new FileSystemWatcher(this._store.Folder);
            this._watcher.Filters.Add("*.json");
            this._watcher.Filters.Add(AgentChatStore.RegistryAccessFileName);
            this._watcher.Filters.Add(AgentChatStore.CustomAgentSettingsPattern);
            foreach (var provider in AgentProviderInfo.All)
            {
                this._watcher.Filters.Add(provider.SettingsFileName);
            }

            this._watcher.Created += this.ArchiveChanged;
            this._watcher.Changed += this.ArchiveChanged;
            this._watcher.Deleted += this.ArchiveChanged;
            this._watcher.Renamed += this.ArchiveChanged;
            this._watcher.EnableRaisingEvents = true;
        }
        catch (Exception ex) when (IsStorageError(ex))
        {
            this._watcher?.Dispose();
            this._watcher = null;
            this._logger.LogFailure(LogLevel.Warning, "Watch saved agent chats", ex);
        }
    }

    private void ArchiveChanged(object sender, FileSystemEventArgs args)
    {
        if (string.Equals(args.Name, AgentChatStore.RegistryAccessFileName, StringComparison.OrdinalIgnoreCase))
        {
            this._dispatcher.TryEnqueue(DispatcherQueuePriority.Low, this.RefreshRegistryAccess);
            return;
        }

        var name = Path.GetFileNameWithoutExtension(args.Name);
        if (Guid.TryParseExact(name, "N", out var id))
        {
            this._dispatcher.TryEnqueue(
                DispatcherQueuePriority.Low, () =>
                {
                    if (!this._lifetime.IsCancellationRequested)
                    {
                        try
                        {
                            this.RefreshChat(id);
                        }
                        catch (Exception ex) when (IsStorageError(ex))
                        {
                            this._logger.LogFailure(LogLevel.Warning, "Reload saved agent chat", ex);
                        }
                    }
                });
        }
        else if (AgentChatStore.TryGetCustomAgentId(args.Name, out var customId))
        {
            this._dispatcher.TryEnqueue(DispatcherQueuePriority.Low, () => this.RefreshCustomAgents(customId));
        }
        else if (AgentProviderInfo.All.FirstOrDefault(provider => string.Equals(
                     provider.SettingsFileName, args.Name, StringComparison.OrdinalIgnoreCase)) is { } provider)
        {
            this._dispatcher.TryEnqueue(DispatcherQueuePriority.Low, () => this.RefreshProviderSettings(provider));
        }
    }

    internal void SaveRegistryAccess(AgentRegistryAccess access)
    {
        this._store.SaveRegistryAccess(access);
        this.SetRegistryAccess(access);
    }

    internal void RefreshRegistryAccess()
    {
        if (this._lifetime.IsCancellationRequested)
        {
            return;
        }

        AgentRegistryAccess access;
        try
        {
            access = this._store.ReadRegistryAccess();
        }
        catch (Exception ex) when (IsStorageError(ex))
        {
            this._logger.LogFailure(LogLevel.Warning, "Reload agent registry access", ex);
            this.SetRegistryAccess(AgentRegistryAccess.StayWithinContext, ex.Message);
            return;
        }

        this.SetRegistryAccess(access);
    }

    private void SetRegistryAccess(AgentRegistryAccess access, string? error = null)
    {
        if (this.RegistryAccess != access || this.RegistryAccessError != error)
        {
            this.RegistryAccess = access;
            this.RegistryAccessError = error;
            this.RegistryAccessChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    internal void RefreshCustomAgents(Guid changedId)
    {
        if (this._lifetime.IsCancellationRequested)
        {
            return;
        }

        var providers = this._store.ReadProviders();
        if (!this.Providers.SequenceEqual(providers))
        {
            this.Providers = providers;
            foreach (var chat in this._chats)
            {
                if (chat.ProviderInfo.CustomId is { } id)
                {
                    chat.ProviderInfo = providers.FirstOrDefault(provider => provider.CustomId == id)
                                        ?? AgentProviderInfo.Custom(id, chat.ProviderInfo.Name);
                }
            }

            this.ProvidersChanged?.Invoke(this, EventArgs.Empty);
        }

        this.RefreshProviderSettings(AgentProviderInfo.Custom(changedId));
    }

    private void RefreshProviderSettings(AgentProviderInfo provider, AgentChat? completedChat = null)
    {
        if (this._lifetime.IsCancellationRequested)
        {
            return;
        }

        try
        {
            var settings = this._store.ReadSettings(provider);
            var (launch, notice) = provider.ResolveLaunch(settings);
            foreach (var chat in completedChat is null ? this._chats : [completedChat])
            {
                if (!chat.ProviderInfo.IsSameAgent(provider))
                {
                    continue;
                }

                if (chat.IsBusy)
                {
                    chat.RefreshAgentSettingsAfterOperation = true;
                }
                else if (chat.Session is { } session && !session.MatchesSettings(settings, launch))
                {
                    _ = CloseSessionAsync(chat);
                    chat.UnavailableModel = null;
                    chat.History.Status = launch is null
                        ? notice ?? provider.Setup
                        : AppStrings.AgentWorkspaceAgentSettingsChangedConnectContinue;
                    if (completedChat is null)
                    {
                        this.ChatChanged?.Invoke(this, chat);
                    }
                }
            }
        }
        catch (Exception ex) when (IsStorageError(ex))
        {
            this._logger.LogFailure(LogLevel.Warning, "Reload saved agent settings", ex);
        }
    }

    private AgentChat? RefreshChat(Guid id)
    {
        var chat = this._chats.FirstOrDefault(item => item.Id == id);
        if (chat?.IsBusy == true)
        {
            return chat;
        }

        var saved = this._store.Read(id);
        if (saved?.Revision == chat?.Revision)
        {
            return chat;
        }

        if (chat is null)
        {
            var added = AgentChat.Restore(saved!, this.Providers);
            this.Attach(added);
            this.ChatsChanged?.Invoke(this, EventArgs.Empty);
            return added;
        }

        var pendingDraft = this._pending.TryGetValue(chat, out var draftOnly);
        if (pendingDraft && !draftOnly)
        {
            return chat;
        }

        var replacement = saved is null ? null : AgentChat.Restore(saved, this.Providers);
        if (pendingDraft)
        {
            replacement ??= new AgentChat
            {
                ProviderInfo = chat.ProviderInfo, PreferredModelId = chat.PreferredModelId, PreferredEffortId = chat.PreferredEffortId
            };
            replacement.History.Draft = chat.History.Draft;
            this.QueueReplacementSave(replacement);
        }

        this.Replace(chat, replacement);
        _ = CloseSessionAsync(chat);
        return replacement;
    }

    private void QueueReplacementSave(AgentChat chat)
    {
        this._pending[chat] = true;
        if (!this._saveTimer.IsRunning)
        {
            this._saveTimer.Start();
        }
    }

    private void ReportStorageError(Exception error)
    {
        this._logger.LogFailure(LogLevel.Warning, "Save agent chat", error);
        if (!this._lifetime.IsCancellationRequested)
        {
            this.SaveFailed?.Invoke(this, error.Message);
        }
    }

    private static bool IsStorageError(Exception error) =>
        error is IOException or UnauthorizedAccessException or JsonException or ArgumentException;

    private static Task CloseSessionAsync(AgentChat chat)
    {
        var session = chat.Session;
        chat.Session = null;
        return session?.DisposeAsync().AsTask() ?? Task.CompletedTask;
    }
}

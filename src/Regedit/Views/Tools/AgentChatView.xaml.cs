// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.Text.Json;
using JPSoftworks.Regedit.Controls.Conversation;
using JPSoftworks.Regedit.Controls.Shared;
using JPSoftworks.Regedit.Core.Import;
using JPSoftworks.Regedit.Core.Registry;
using JPSoftworks.Regedit.Dialogs;
using JPSoftworks.Regedit.Infrastructure;
using JPSoftworks.Regedit.Models.Tools;
using JPSoftworks.Regedit.Services;
using JPSoftworks.Regedit.Views.Shell;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace JPSoftworks.Regedit.Views.Tools;

internal sealed partial class AgentChatView : UserControl, IToolSurface
{
    private const int ChatCleanupDays = 3;
    private readonly MainWindow _window;
    private readonly App _app;
    private readonly AgentWorkspace _workspace;
    private AgentChat _chat;
    private string? _originalChatTitle;
    private bool _closed, _syncingOptions;
    private Guid? _remoteSourceTabId;
    private int? _remoteSourceProcess;
    private int _sourceProbe;

    private RegistryLocation? Target =>
        this._window.ViewModel.ContextLocation is { } location && RegistryProposal.SupportsReadTarget(location) ? location : null;

    private bool CanInteract => !this._closed && !this._window.IsAdministrator;

    private bool CanEditChat => this.CanInteract && !this._chat.IsBusy;

    private bool CanChangeProvider => this.CanEditChat && this._chat.History.Entries.Count == 0;

    private bool HasConfiguredAgent => this._workspace.HasConfiguredAgent(this._chat.ProviderInfo);

    private bool CanSend => this.CanEditChat
                            && this.HasConfiguredAgent
                            && !this._chat.NeedsAdapterSetup
                            && this._chat.UnavailableModel is null
                            && this._chat.Session?.Models is not { Current: null };

    internal AgentChatView(MainWindow window)
    {
        this._window = window;
        this._app = (App)Application.Current;
        this._workspace = this._app.AgentChats;
        this._chat = this._workspace.SelectedChat;
        this.InitializeComponent();
        this.AddExportActions(this.ChatActionsMenu);
        var providerContextMenu = new MenuFlyout();
        providerContextMenu.Items.Add(this.CreateConfigureAgentsItem(providerContextMenu));
        this.ProviderPicker.ContextFlyout = providerContextMenu;
        this.AttachContextGestures();
        this.Conversation.PresentArtifact = this.PresentArtifact;
        this.Conversation.ConfigureComposer("AgentPrompt", "SendAgentPrompt");
        this.ApplyComposerSettings();
        this.Conversation.ConfigureReplyLinks(RegistryLaunch.Scheme, this.RegistryLink_Requested);
        this.Conversation.EmptyText = AppStrings.AgentChatProposedChangesWillAppearHere;

        this.Conversation.CopyRequested += (_, text) => ClipboardText.Set(text);
        this.Conversation.SendRequested += this.Send_Requested;
        this.Conversation.StopRequested += this.Stop_Requested;
        this.Conversation.RetryRequested += this.Retry_Requested;
        this.Conversation.ArtifactRequested += this.Artifact_Requested;
        this.Conversation.ReferenceRequested += this.Reference_Requested;
        this._workspace.ChatsChanged += this.Chats_Changed;
        this._workspace.ChatChanged += this.Chat_Changed;
        this._workspace.SaveFailed += this.Save_Failed;
        this._workspace.RegistryAccessChanged += this.RegistryAccess_Changed;
        this._workspace.ProvidersChanged += this.Providers_Changed;
        this._app.BrowserTabsChanged += this.BrowserTabs_Changed;
        window.Activated += this.Window_Activated;
        window.Closed += this.Window_Closed;
        this.ShowChat(this._chat);
        if (this._workspace.HasLoadErrors)
        {
            StatusNotifications.Show(
                window.Notifications, AppStrings.CouldNotRestoreSomeAgentChats, AppStrings.AgentChatRegistryEditorProfileStillContains,
                NoticeKind.Warning, key: "agent-chats");
        }
    }

    ToolKind IToolSurface.Tool => ToolKind.Agent;

    Button? IToolSurface.MenuButton => null;

    IReadOnlyList<ToolCommand> IToolSurface.PanelCommands => [];

    void IToolSurface.RequestFocus(bool preferSelection)
    {
        if (this.ChatHistory.Visibility == Visibility.Visible)
        {
            this.ChatList.Focus(FocusState.Programmatic);
        }
        else
        {
            this.Conversation.FocusComposer();
        }
    }

    void IToolSurface.CopyContextFrom(IToolSurface source) { }

    internal void ApplyComposerSettings() => this.Conversation.SendOnEnter = this._window.Settings.AgentChatSendOnEnter;

    internal bool FocusPrompt()
    {
        this.FinishTitleEdit(save: true);
        this.ShowConversation();
        return this.Conversation.FocusComposer(FocusState.Keyboard);
    }

    internal void UpdateTarget()
    {
        var target = this._chat.Turn is null ? this.Target : this._chat.TurnTarget;
        var provider = this._chat.ProviderInfo;
        var supported = target is not null && !this._window.IsAdministrator;
        var canPropose = supported && RegistryProposal.SupportsTarget(target);
        var hasAgent = this.HasConfiguredAgent;
        this.Conversation.AvailabilityNotice = this._window.IsAdministrator ? AppStrings.AgentChatOpenRegistryEditorStandardAccess :
            !hasAgent && !this._chat.IsBusy ? AppStrings.AgentChatCustomAgentWasRemovedStart : null;
        this.Conversation.PromptPlaceholder = canPropose ? AppStrings.AgentChatAskAboutKeyDescribeChangeEllipsis :
            supported ? AppStrings.AskAboutThisKeyEllipsis : AppStrings.AskAQuestionEllipsis;
        this.UpdateSourceTabAction();
        this.ChatsButton.IsEnabled = this.CanInteract;
        this.NewChatButton.IsEnabled = this.CanInteract;
        this.HistoryNewChatButton.IsEnabled = this.CanInteract;
        this.ProviderSelection.Visibility = this.CanInteract ? Visibility.Visible : Visibility.Collapsed;
        this.ProviderPicker.IsEnabled = this.CanInteract;
        this.ContextButton.IsEnabled = this.CanInteract;
        var includesNotes = canPropose && this._chat.UseNotes;
        var contextCount = this.UpdateComposerContext(target, includesNotes);
        AutomationProperties.SetName(
            this.ContextButton, contextCount == 0 ? AppStrings.AddContext : string.Format(AppStrings.ManageContextCount, contextCount));
        this.ModelPicker.IsEnabled = this.CanEditChat && this._chat.Session?.Models is { Choices.Length: > 0 };
        this.EffortPicker.IsEnabled = this.CanSend && this._chat.Session?.Efforts is { Choices.Length: > 0 };
        this.ContextReportButton.IsEnabled = this.CanSend;
        this.AgentOptionsButton.Visibility = this._chat.Session is not null ? Visibility.Visible : Visibility.Collapsed;
        this.EffortPicker.Visibility = this._chat.Session?.Efforts is { Choices.Length: > 0 } ? Visibility.Visible : Visibility.Collapsed;
        var showConnect = this.CanEditChat && hasAgent && this._chat.Session is null;
        this.ConnectButton.Visibility = showConnect ? Visibility.Visible : Visibility.Collapsed;
        this.ConnectButton.Content = this._chat.NeedsAdapterSetup ? AppStrings.SetUpAdapter : AppStrings.Connect;
        AutomationProperties.SetName(
            this.ConnectButton,
            this._chat.NeedsAdapterSetup
                ? string.Format(AppStrings.SetUpAdapterForFormat, provider.Name)
                : string.Format(AppStrings.ConnectFormat, provider.Name));
        this.ModelPicker.Visibility = this._chat.Session?.Models is null ? Visibility.Collapsed : Visibility.Visible;
        this.UpdateRegistryReadPrompt();
        this.Conversation.SetActions(
            canSend: this.CanSend, workingStatus: this._chat.Turn switch
            {
                null => null,
                { IsCancellationRequested: true } => string.Format(AppStrings.StoppingFormatEllipsis, provider.Name),
                _ when this._chat.ReadRequest is not null => null,
                _ => string.Format(AppStrings.IsWorkingFormatEllipsis, provider.Name)
            }, canStop: this._chat.Turn is { IsCancellationRequested: false },
            retryDescription: this._chat.RetryRequest is { } retry
                ? retry.Target is { } retryTarget
                    ? string.Format(AppStrings.RetryAtFormat, ToolPresentation.Address(retryTarget))
                    : AppStrings.RetryTheLastRequest
                : null, canRetry: this.CanSend);
    }

    private void UpdateSourceTabAction()
    {
        if (this._closed)
        {
            return;
        }

        var source = this._chat.SourceTabId is { } id ? this._app.FindSourceTab(id) : null;
        var hasRemoteSource = this._remoteSourceTabId == this._chat.SourceTabId && this._remoteSourceProcess is not null;
        var canJump = source is { } origin
            ? origin.Window != this._window || origin.Window.ViewModel.ActiveTab != origin.Tab
            : hasRemoteSource;
        this.SourceTabItem.Visibility = canJump ? Visibility.Visible : Visibility.Collapsed;
        this.UpdateChatActions();
    }

    private void UpdateChatActions()
    {
        this.ChatTitleButton.IsEnabled = this.CanEditChat;
        this.RenameChatItem.Visibility = this.CanInteract ? Visibility.Visible : Visibility.Collapsed;
        this.RenameChatItem.IsEnabled = this.CanEditChat;
        this.ChatActionsButton.Visibility = this.CanInteract
                                            || this.SourceTabItem.Visibility == Visibility.Visible
                                            || this.ProposalsMenu.Visibility == Visibility.Visible
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void BrowserTabs_Changed(object? sender, EventArgs args) =>
        this.DispatcherQueue.TryEnqueue(this.UpdateSourceTabAction);

    private async void Window_Activated(object sender, WindowActivatedEventArgs args)
    {
        this.UpdateSourceTabAction();
        if (args.WindowActivationState != WindowActivationState.Deactivated)
        {
            await this.RefreshRemoteSourceAsync();
        }
    }

    private async void SourceTab_Click(object sender, RoutedEventArgs args)
    {
        if (this._chat.SourceTabId is not { } id)
        {
            return;
        }

        if (this._app.CheckSourceTab(id, activate: true))
        {
            return;
        }

        if (this._app.AgentSources is { } sources
            && this._remoteSourceTabId == id
            && this._remoteSourceProcess is { } process
            && !await sources.ActivateAsync(process, id))
        {
            await this.RefreshRemoteSourceAsync();
        }
    }

    private async Task RefreshRemoteSourceAsync()
    {
        var probe = ++this._sourceProbe;
        if (!this._closed
            && this.IsLoaded
            && this._chat.SourceTabId is { } id
            && this._app.FindSourceTab(id) is null
            && this._app.AgentSources is { } sources)
        {
            var process = await sources.FindAsync(id);
            if (!this._closed && probe == this._sourceProbe)
            {
                this._remoteSourceTabId = id;
                this._remoteSourceProcess = process;
                this.UpdateSourceTabAction();
            }
        }
    }

    private void ShowChat(AgentChat chat)
    {
        if (chat.Id != this._chat.Id)
        {
            this.FinishTitleEdit(save: false);
        }

        this._chat = chat;
        this.Conversation.ShowHistory(chat.History);
        this.RefreshChatTitle();
        this.RefreshProviderOptions();
        this.RefreshProposals();
        this.UpdateTarget();
        _ = this.RefreshRemoteSourceAsync();
    }

    private void Chats_Changed(object? sender, EventArgs args)
    {
        if (this._workspace.Chats.Contains(this._chat))
        {
            this.RefreshChatTitle();
        }
        else
        {
            this.ShowChat(this._workspace.Chats.FirstOrDefault(chat => chat.Id == this._chat.Id) ?? this._workspace.SelectedChat);
        }

        if (this.ChatHistory.Visibility == Visibility.Visible)
        {
            this.RebuildChatList();
        }
    }

    private void Chat_Changed(object? sender, AgentChat chat)
    {
        if (this._chat == chat)
        {
            this.RefreshChatTitle();
            this.RefreshProviderOptions();
            this.RefreshProposals();
            this.UpdateTarget();
        }

        if (this.ChatHistory.Visibility == Visibility.Visible)
        {
            this.RebuildChatList();
        }
    }

    private void RegistryAccess_Changed(object? sender, EventArgs args) => this.UpdateTarget();

    private void Providers_Changed(object? sender, EventArgs args)
    {
        this.RefreshProviderOptions();
        this.UpdateTarget();
        if (this.ChatHistory.Visibility == Visibility.Visible)
        {
            this.RebuildChatList();
        }
    }

    private void RefreshChatTitle()
    {
        var title = this._chat.HistoryTitle;
        this.ChatTitle.Text = title;
        AutomationProperties.SetName(this.ChatTitleButton, title);
        ToolTipService.SetToolTip(this.ChatTitleButton, string.Format(AppStrings.RenameFormat, title));
    }

    private void ChatTitle_Click(object sender, RoutedEventArgs args)
    {
        if (!this.CanManageChat(this._chat))
        {
            return;
        }

        this._originalChatTitle = this._chat.HistoryTitle;
        this.ChatTitleInput.Text = this._originalChatTitle;
        this.ChatTitleButton.Visibility = Visibility.Collapsed;
        this.ChatTitleInput.Visibility = Visibility.Visible;
        this.ChatTitleInput.Focus(FocusState.Programmatic);
        this.ChatTitleInput.SelectAll();
    }

    private void ChatTitleInput_KeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key is VirtualKey.Enter or VirtualKey.Escape)
        {
            args.Handled = true;
            this.FinishTitleEdit(save: args.Key == VirtualKey.Enter);
            this.ChatTitleButton.Focus(FocusState.Keyboard);
        }
    }

    private void ChatTitleInput_LostFocus(object sender, RoutedEventArgs args) => this.FinishTitleEdit(save: true);

    private void FinishTitleEdit(bool save)
    {
        if (this._originalChatTitle is not { } original)
        {
            return;
        }

        this._originalChatTitle = null;
        var title = this.ChatTitleInput.Text.Trim();
        this.ChatTitleButton.Visibility = Visibility.Visible;
        this.ChatTitleInput.Visibility = Visibility.Collapsed;
        if (save && title != original && title != this._chat.HistoryTitle && this.CanManageChat(this._chat))
        {
            this._workspace.RenameChat(this._chat, title);
        }
    }

    private void ShowChats_Click(object sender, RoutedEventArgs args)
    {
        this.FinishTitleEdit(save: true);
        this.ConversationHeader.Visibility = Visibility.Collapsed;
        this.Conversation.Visibility = Visibility.Collapsed;
        this.RebuildChatList();
        this.ChatHistory.Visibility = Visibility.Visible;
        this.ChatList.Focus(FocusState.Programmatic);
    }

    private void BackToChat_Click(object sender, RoutedEventArgs args)
    {
        this.ShowConversation();
        this.ChatsButton.Focus(FocusState.Programmatic);
    }

    private void ShowConversation()
    {
        this.ChatHistory.Visibility = Visibility.Collapsed;
        this.ConversationHeader.Visibility = Visibility.Visible;
        this.Conversation.Visibility = Visibility.Visible;
    }

    private void RebuildChatList()
    {
        this.ChatList.Items.Clear();
        foreach (var chat in this._workspace.Chats.OrderByDescending(chat => chat == this._chat).ThenByDescending(chat => chat.LastSavedAt))
        {
            var title = chat.HistoryTitle;
            var details = new List<string> { chat.ProviderInfo.Name };
            if (chat.ReadRequest is not null && chat.Turn is { IsCancellationRequested: false })
            {
                details.Insert(0, AppStrings.NeedsApproval);
            }

            if (!string.IsNullOrWhiteSpace(chat.History.Draft))
            {
                details.Add(AppStrings.Draft);
            }

            var count = chat.Proposals.Count();
            if (count > 0)
            {
                details.Add(count == 1 ? AppStrings.AgentChat1Proposal : string.Format(AppStrings.ProposalCount, count));
            }

            if (chat.Target is { } target)
            {
                details.Add(target.Name);
            }

            var caption = string.Join(" · ", details);
            var content = new StackPanel { Spacing = 2 };
            content.Children.Add(
                new TextBlock
                {
                    Text = title, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis
                });
            if (caption.Length > 0)
            {
                content.Children.Add(
                    new TextBlock
                    {
                        Text = caption, Style = (Style)this.Resources["ChatCaptionStyle"], TextTrimming = TextTrimming.CharacterEllipsis
                    });
            }

            var actions = this.CreateChatActions(chat, title);
            var layout = new Grid { ColumnSpacing = 6 };
            layout.ColumnDefinitions.Add(new ColumnDefinition());
            layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(actions, 1);
            layout.Children.Add(content);
            layout.Children.Add(actions);
            var row = new ListViewItem { Tag = chat.Id, Content = layout, ContextFlyout = actions.Flyout };
            AutomationProperties.SetName(row, title);
            AutomationProperties.SetHelpText(row, caption);
            ToolTipService.SetToolTip(row, $"{title}\n{chat.LastSavedAt.ToLocalTime():g}");
            this.ChatList.Items.Add(row);
            if (chat == this._chat)
            {
                this.ChatList.SelectedItem = row;
            }
        }
    }

    private Button CreateChatActions(AgentChat chat, string title)
    {
        var rename = new MenuFlyoutItem { Text = AppStrings.RenameChatEllipsis, Icon = new SymbolIcon(Symbol.Rename) };
        AutomationProperties.SetAutomationId(rename, "RenameAgentChat");
        rename.Click += async (_, _) => await this.RenameChatAsync(chat);
        var delete = new MenuFlyoutItem { Text = AppStrings.DeleteChatEllipsis, Icon = new SymbolIcon(Symbol.Delete) };
        AutomationProperties.SetAutomationId(delete, "DeleteAgentChat");
        delete.Click += async (_, _) => await this.ConfirmDeleteChatAsync(chat);
        var menu = new MenuFlyout { Placement = FlyoutPlacementMode.BottomEdgeAlignedRight };
        menu.Opening += (_, _) => rename.IsEnabled = delete.IsEnabled = this.CanManageChat(chat);
        menu.Items.Add(rename);
        this.AddExportActions(menu, chat);
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(delete);
        var actions = new Button
        {
            Style = (Style)this.Resources["ChatActionButtonStyle"],
            Content = new FontIcon { Glyph = "\uE712", FontSize = 14 },
            Flyout = menu
        };
        AutomationProperties.SetName(actions, string.Format(AppStrings.ChatActionsForFormat, title));
        ToolTipService.SetToolTip(actions, AppStrings.ChatActions);
        return actions;
    }

    private async void ChatList_SelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        var index = this.ChatList.SelectedIndex;
        if (this.CanInteract
            && index >= 0
            && this.ChatList.Items[index] is ListViewItem { Tag: Guid id }
            && this._workspace.Chats.FirstOrDefault(chat => chat.Id == id) is { } selected
            && selected != this._chat)
        {
            this._workspace.SelectedChat = selected;
            this.ShowChat(selected);
            this.ShowConversation();
            this.Conversation.FocusComposer();
            await this.ConnectAsync();
        }
    }

    private async void NewChat_Click(object sender, RoutedEventArgs args)
    {
        if (!this.CanInteract)
        {
            return;
        }

        this.FinishTitleEdit(save: true);
        if (!this.HasConfiguredAgent
            || this._chat.History is not { Entries.Count: 0, Draft.Length: 0 }
            || this._chat.Attachments.Count > 0
            || this._chat.CustomTitle is not null)
        {
            this.ShowChat(this._workspace.NewChat(this._chat));
        }

        this.ShowConversation();
        this.Conversation.FocusComposer();
        await this.ConnectAsync();
    }

    private bool CanManageChat(AgentChat chat) => this.CanInteract && !chat.IsBusy && this._workspace.Chats.Contains(chat);

    private void ManageChats_Opening(object sender, object args)
    {
        this.DeleteOlderChatsItem.IsEnabled = this.CanInteract && this._workspace.GetCleanupChats(OlderChatCutoff()).Any();
        this.DeleteAllChatsItem.IsEnabled = this.CanInteract && this._workspace.GetCleanupChats(savedBefore: null).Any();
    }

    private async void DeleteOlderChats_Click(object sender, RoutedEventArgs args) =>
        await this.ConfirmDeleteChatsAsync(OlderChatCutoff());

    private async void DeleteAllChats_Click(object sender, RoutedEventArgs args) =>
        await this.ConfirmDeleteChatsAsync(savedBefore: null);

    private static DateTimeOffset OlderChatCutoff() => DateTimeOffset.UtcNow.AddDays(-ChatCleanupDays);

    private static string ChatCount(int count) => count == 1 ? AppStrings.AgentChat1Chat : string.Format(AppStrings.ChatCount, count);

    private async Task ConfirmDeleteChatsAsync(DateTimeOffset? savedBefore)
    {
        var chats = this._workspace.GetCleanupChats(savedBefore).ToArray();
        if (!this.CanInteract || chats.Length == 0)
        {
            return;
        }

        var consequences = AppStrings.AgentChatRemovesMessagesDraftsProposalsFrom;
        var detail = savedBefore is null ? consequences : string.Format(AppStrings.OldChatsWarning, ChatCleanupDays, consequences);
        var dialog = new AppDialog(
            string.Format(AppStrings.ConfirmDeleteChats, ChatCount(chats.Length)), detail, AppStrings.Delete,
            defaultButton: ContentDialogButton.Close);
        if (await this._window.Dialogs.ShowAsync(dialog) != ContentDialogResult.Primary || !this.CanInteract)
        {
            return;
        }

        var deleted = await this._workspace.DeleteChatsAsync(chats, savedBefore);
        var skipped = chats.Length - deleted;
        var title = deleted == 0 ? AppStrings.NoChatsDeleted : string.Format(AppStrings.DeletedFormat, ChatCount(deleted));
        StatusNotifications.Show(
            this._window.Notifications, title,
            skipped == 0 ? string.Empty : string.Format(AppStrings.CouldNotDeleteFormat, ChatCount(skipped)),
            skipped == 0 ? NoticeKind.Success : NoticeKind.Warning, key: "agent-chat-cleanup");
    }

    private async void RenameChat_Click(object sender, RoutedEventArgs args) => await this.RenameChatAsync(this._chat);

    private async Task RenameChatAsync(AgentChat chat)
    {
        if (!this.CanManageChat(chat))
        {
            return;
        }

        var form = new NameForm(AppStrings.ChatName, chat.HistoryTitle);
        AutomationProperties.SetAutomationId(form.Input, "AgentChatName");
        var dialog = new AppDialog(AppStrings.RenameChat, form, AppStrings.Rename);
        dialog.FocusOnOpen(form.Input);
        form.Input.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(form.Input.Text);
        if (await this._window.Dialogs.ShowAsync(dialog) == ContentDialogResult.Primary
            && this._workspace.Chats.FirstOrDefault(item => item.Id == chat.Id) is { } current
            && this.CanManageChat(current))
        {
            this._workspace.RenameChat(current, form.Value);
        }
    }

    private async Task ConfirmDeleteChatAsync(AgentChat chat)
    {
        if (!this.CanManageChat(chat))
        {
            return;
        }

        if (chat.History.Entries.Count > 0 || chat.History.Draft.Length > 0 || chat.CustomTitle is not null)
        {
            var dialog = new AppDialog(
                string.Format(AppStrings.ConfirmDeleteChat, chat.HistoryTitle), AppStrings.AgentChatWillRemoveItsMessagesDraft,
                AppStrings.Delete, defaultButton: ContentDialogButton.Close);
            if (await this._window.Dialogs.ShowAsync(dialog) != ContentDialogResult.Primary || !this.CanManageChat(chat))
            {
                return;
            }
        }

        try
        {
            await this._workspace.DeleteChatAsync(chat);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            this._window.Logger.LogFailure(LogLevel.Warning, "Delete agent chat", ex);
            StatusNotifications.Show(
                this._window.Notifications, AppStrings.CouldNotDeleteTheChat, ex.Message, NoticeKind.Error, key: "agent-chats");
        }
    }

    private async void View_Loaded(object sender, RoutedEventArgs args) =>
        await Task.WhenAll(this.ConnectAsync(), this.RefreshRemoteSourceAsync());

    private async void Connect_Click(object sender, RoutedEventArgs args) => await this.ConnectAsync(this._chat.NeedsAdapterSetup);

    private Task ConnectAsync(bool setupAdapter = false) =>
        this.CanEditChat && this.HasConfiguredAgent ? this._workspace.ConnectAsync(this._chat, setupAdapter) : Task.CompletedTask;

    private async void ModelPicker_Changed(object sender, SelectionChangedEventArgs args) =>
        await this.ChangeOptionAsync(this.ModelPicker, effort: false);

    private async void EffortPicker_Changed(object sender, SelectionChangedEventArgs args) =>
        await this.ChangeOptionAsync(this.EffortPicker, effort: true);

    private async void ContextReport_Click(object sender, RoutedEventArgs args) =>
        await this._workspace.ReadContextReportAsync(this._chat);

    private async Task ChangeOptionAsync(ComboBox picker, bool effort)
    {
        if (!this._syncingOptions && this.CanEditChat && picker.SelectedItem is AgentChoice choice)
        {
            var chat = this._chat;
            await Task.Yield();
            if (this._chat == chat && this.CanEditChat && ReferenceEquals(picker.SelectedItem, choice))
            {
                await this._workspace.SetOptionAsync(chat, choice, effort);
            }
        }
    }

    private async void Send_Requested(object? sender, string prompt)
    {
        if (this.CanSend)
        {
            await this._workspace.SubmitAsync(
                this._chat, this.Target, this._window.ViewModel.ContextTabId, this._window.ViewModel.NoteStore, prompt, retry: false);
        }
    }

    internal async Task SubmitOmniboxQueryAsync(string prompt, RegistryLocation? target, Guid sourceTabId)
    {
        if (!this.CanInteract)
        {
            return;
        }

        var chat = this._chat;
        if (chat.IsBusy
            || chat.Revision is not null
            || chat.Target is not null
            || chat.UseNotes
            || chat.Attachments.Count > 0
            || chat.History is not { Entries.Count: 0, Draft.Length: 0 })
        {
            chat = this._workspace.NewChat(chat);
        }

        chat.Target = target;
        chat.SourceTabId = target is not null ? sourceTabId : null;
        chat.History.Draft = prompt;
        this.ShowChat(chat);
        this.ShowConversation();
        this.Conversation.FocusComposer();
        await this._workspace.SubmitAsync(chat, target, chat.SourceTabId, this._window.ViewModel.NoteStore, prompt, retry: false);
    }

    private async void Retry_Requested(object? sender, EventArgs args)
    {
        if (this.CanSend && this._chat.RetryRequest is { } retry)
        {
            await this._workspace.SubmitAsync(
                this._chat, retry.Target, retry.SourceTabId, this._window.ViewModel.NoteStore, retry.Prompt, retry: true);
        }
    }

    private void Stop_Requested(object? sender, EventArgs args) => this._workspace.Stop(this._chat);

    private void RefreshProposals()
    {
        this.ProposalsMenu.Items.Clear();
        foreach (var artifact in this._chat.Proposals.Reverse())
        {
            if (artifact.Data is RegistryProposal proposal)
            {
                var item = new MenuFlyoutItem { Text = $"{artifact.Title} · {proposal.Target.Name} · {artifact.Detail}" };
                ToolTipService.SetToolTip(item, ToolPresentation.Address(proposal.Target));
                item.Click += async (_, _) => await this.OpenProposalArtifactAsync(artifact, proposal);
                this.ProposalsMenu.Items.Add(item);
            }
        }

        var count = this.ProposalsMenu.Items.Count;
        this.ProposalsMenu.Text = string.Format(AppStrings.ProposalsFormat, count);
        this.ProposalsMenu.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        this.UpdateChatActions();
    }

    private async void Artifact_Requested(object? sender, ConversationArtifact artifact)
    {
        if (artifact.Data is RegistryProposal proposal)
        {
            await this.OpenProposalArtifactAsync(artifact, proposal);
        }
        else if (artifact.Data is AgentNoteDraft draft)
        {
            await this.ReviewNoteAsync(draft);
        }
    }

    private async void Reference_Requested(object? sender, ConversationReference reference)
    {
        if (reference.Data is RegistryLocation key)
        {
            await this.OpenReferencedKeyAsync(key, newTab: true);
        }
    }

    private async void RegistryLink_Requested(Uri uri)
    {
        RegistryLocation key;
        try
        {
            key = RegistryLaunch.ParseUri(uri.OriginalString);
        }
        catch (ArgumentException ex)
        {
            this._chat.History.Status = string.Format(AppStrings.CouldntOpenTheRegistryLinkFormat, ex.Message);
            return;
        }

        await this.OpenReferencedKeyAsync(key, newTab: true);
    }

    private async Task OpenReferencedKeyAsync(RegistryLocation key, bool newTab)
    {
        if (!this.CanInteract)
        {
            return;
        }

        var chat = this._chat;
        try
        {
            await this._window.ViewModel.NavigateFromToolsAsync(key, newTab);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or InvalidOperationException)
        {
            chat.History.Status = string.Format(AppStrings.CouldntOpenTheReferencedKeyFormat, ex.Message);
        }
    }

    private async Task OpenProposalArtifactAsync(ConversationArtifact artifact, RegistryProposal proposal)
    {
        if (!this.CanInteract || !this._chat.History.Entries.Contains(artifact))
        {
            return;
        }

        switch (proposal.Outcome)
        {
            case null or { Status: RegistryProposal.ApplyStatus.LinkedTarget }:
                await this.ReviewProposalAsync(artifact, proposal);
                break;
            case { Status: RegistryProposal.ApplyStatus.OutOfDate }:
                await this.RequestFreshProposalAsync(artifact, proposal);
                break;
            case { JournalEntryId: { } entry }:
                await this._window.ShowHistoryJournalAsync(entry);
                break;
            default:
                this._window.ViewModel.OpenBottomTool(ToolKind.Journal);
                break;
        }
    }

    private async Task RequestFreshProposalAsync(ConversationArtifact artifact, RegistryProposal proposal)
    {
        var chat = this._chat;
        if (!this.CanSend)
        {
            chat.History.Status = chat.IsBusy
                ? AppStrings.AgentChatFinishCurrentRequestBeforeRefreshing
                : AppStrings.AgentChatConnectAgentAvailableModelRequest;
            return;
        }

        const string refresh = "Check the selected key and prepare a fresh proposal for these changes.\n\n";
        var savedChanges = proposal.Source;
        if (proposal.Rename is { } rename)
        {
            savedChanges += $"\nRename the selected key to {rename.NewName} after any value edits.";
        }

        var prompt = chat.History.Entries.TakeWhile(entry => entry != artifact).OfType<ConversationMessage>()
                         .LastOrDefault(message => message.IsUser)?.Text
                     ?? savedChanges;
        if (!prompt.StartsWith(refresh, StringComparison.Ordinal))
        {
            prompt = refresh + prompt;
        }

        await this._workspace.SubmitAsync(chat, proposal.Target, chat.SourceTabId, this._window.ViewModel.NoteStore, prompt, retry: true);
    }

    private async Task ReviewProposalAsync(ConversationArtifact artifact, RegistryProposal proposal)
    {
        var chat = this._chat;
        if (!this.CanInteract || !chat.History.Entries.Contains(artifact))
        {
            return;
        }

        try
        {
            await this._window.OpenRegistryProposalAsync(
                proposal,
                reviewed => this._workspace.ApplyProposalAsync(chat, artifact, reviewed, this._window.RegistryMenu.ApplyProposalAsync));
        }
        catch (Exception ex)
        {
            if (!this._closed)
            {
                chat.History.Status = string.Format(AppStrings.CouldntOpenTheProposalFormat, ex.Message);
            }
        }
    }

    private void RefreshProviderOptions()
    {
        this._syncingOptions = true;
        try
        {
            var session = this._chat.Session;
            var models = session?.Models;
            var provider = this._chat.ProviderInfo;
            if (this.ProviderPickerLabel.Text != provider.Name)
            {
                this.ProviderPickerLabel.Text = provider.Name;
                AutomationProperties.SetName(this.ProviderPicker, string.Format(AppStrings.ChatAgentFormat, provider.Name));
            }

            var logo = provider.Id switch
            {
                AgentProvider.Custom => null,
                AgentProvider.Codex => "CodexIconData",
                AgentProvider.Claude => "ClaudeCodeIconData",
                _ => "GitHubCopilotIconData"
            };
            var logoVisibility = logo is null ? Visibility.Collapsed : Visibility.Visible;
            if (this.AgentOptionsTitle.Text != provider.Name || this.AgentOptionsLogoBadge.Visibility != logoVisibility)
            {
                this.AgentOptionsLogoBadge.Visibility = logoVisibility;
                if (logo is not null)
                {
                    this.AgentOptionsLogo.Data = (Geometry)XamlBindingHelper.ConvertValue(typeof(Geometry), this._app.Resources[logo]);
                }

                this.AgentOptionsTitle.Text = provider.Name;
            }

            this.ModelPicker.ItemsSource = models?.Choices;
            this.ModelPicker.SelectedItem = this._chat.UnavailableModel is null ? models?.Current : null;
            this.EffortPicker.ItemsSource = session?.Efforts?.Choices;
            this.EffortPicker.SelectedItem = session?.Efforts?.Current;
            var label = this.ModelPicker.SelectedItem?.ToString() ?? (models is null ? provider.Name : AppStrings.ChooseAModel);
            if (session?.Efforts?.Current is { } effort)
            {
                label += $" · {effort.Name}";
            }

            this.AgentOptionsLabel.Text = label;
            AutomationProperties.SetName(this.AgentOptionsButton, string.Format(AppStrings.AgentSessionOptionsFormat, label));
            ToolTipService.SetToolTip(this.AgentOptionsButton, label);
            this.RefreshContextUsage(session);
        }
        finally
        {
            this._syncingOptions = false;
        }
    }

    private void RefreshContextUsage(RegistryAgentSession? session)
    {
        var usage = session?.ContextUsage;
        this.ContextMeter.Visibility = usage is null ? Visibility.Collapsed : Visibility.Visible;
        if (usage is not null)
        {
            this.ContextUsageBar.Value = usage.Percentage;
            this.ContextUsageText.Text = string.Format(AppStrings.TokenUsage, usage.Used, usage.Size);
            this.SessionCostText.Visibility = usage.Cost is null ? Visibility.Collapsed : Visibility.Visible;
            this.SessionCostText.Text = usage.Cost is { } cost ? string.Format(AppStrings.SessionCost, cost, usage.Currency) : string.Empty;
        }

        var canRequest = usage is null && session?.CanRequestContextReport == true;
        this.ContextUnavailableText.Visibility = usage is null && !canRequest ? Visibility.Visible : Visibility.Collapsed;
        this.ContextReportButton.Visibility = canRequest ? Visibility.Visible : Visibility.Collapsed;
        this.ContextReportScroll.Visibility
            = canRequest && session?.ContextReport is { Length: > 0 } ? Visibility.Visible : Visibility.Collapsed;
        this.ContextReportText.Text = session?.ContextReport ?? string.Empty;
    }

    private void Save_Failed(object? sender, string message) =>
        StatusNotifications.Show(
            this._window.Notifications, AppStrings.CouldNotSaveAgentChats, message, NoticeKind.Error, key: "agent-chats");

    private void Window_Closed(object sender, WindowEventArgs args)
    {
        this._closed = true;
        this._window.Activated -= this.Window_Activated;
        this._window.Closed -= this.Window_Closed;
        this._app.BrowserTabsChanged -= this.BrowserTabs_Changed;
        this._workspace.ChatsChanged -= this.Chats_Changed;
        this._workspace.ChatChanged -= this.Chat_Changed;
        this._workspace.SaveFailed -= this.Save_Failed;
        this._workspace.RegistryAccessChanged -= this.RegistryAccess_Changed;
        this._workspace.ProvidersChanged -= this.Providers_Changed;
        this.Conversation.ShowHistory(null);
    }
}

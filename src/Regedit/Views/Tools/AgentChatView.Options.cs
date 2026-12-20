// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.Runtime.InteropServices;
using System.Text.Json;
using JPSoftworks.Regedit.Controls.Conversation;
using JPSoftworks.Regedit.Controls.Shared;
using JPSoftworks.Regedit.Core.Import;
using JPSoftworks.Regedit.Core.Registry;
using JPSoftworks.Regedit.Dialogs;
using JPSoftworks.Regedit.Infrastructure;
using JPSoftworks.Regedit.Infrastructure.Input;
using JPSoftworks.Regedit.Models.Tools;
using JPSoftworks.Regedit.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.Win32;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Pickers;

namespace JPSoftworks.Regedit.Views.Tools;

internal sealed partial class AgentChatView
{
    private RegistryReadRequest? _displayedReadRequest;

    private static string FullRegistryDescription => AppStrings.AgentAccess_LocalRegistryScope;

    private static string ProposalReviewReminder => AppStrings.AgentAccess_OnlyYouCanApplyProposedChanges;

    private bool CanAttachContext => this.CanEditChat && this._chat.Attachments.Count < AgentAttachment.MaximumAttachments;

    private bool CanDropRegistryKey => this.IsLoaded && this.Conversation.Visibility == Visibility.Visible && this.CanAttachContext;

    private void AttachContextGestures() => MiddleClick.Attach(
        this.ContextItemsHost,
        args =>
            MiddleClick.Container<Border>(this.ContextItemsHost, args, border => border.Tag is AgentContextItem)?.Tag as AgentContextItem,
        this.RemoveContext);

    private int UpdateComposerContext(RegistryLocation? target, bool includesNotes)
    {
        this.ContextItemsHost.IsEnabled = this.CanEditChat;
        if (!this.CanInteract)
        {
            this.Conversation.ComposerContext = null;
            return 0;
        }

        var items = this._chat.Attachments.Select(attachment => attachment.Key is { } key
            ? new AgentContextItem(
                attachment, key.Name + (attachment.IncludeSubkeys ? AppStrings.AgentChat_SubkeysSuffix : string.Empty),
                ReadAddress(key, attachment.IncludeBothViews)
                + (attachment.IncludeSubkeys ? AppStrings.ChatContext_WithSubkeys : string.Empty), SymbolGlyphs.Get(Symbol.Folder))
            : new AgentContextItem(attachment, attachment.Label, attachment.FilePath!, SymbolGlyphs.Get(Symbol.Document))).ToList();
        if (target is not null)
        {
            var scope = RegistryProposalMcp.SelectedReadScope(target);
            var selected = new AgentAttachment(Key: target, IncludeSubkeys: scope.IncludeSubkeys, IncludeBothViews: scope.IncludeBothViews);
            var pinned = this._chat.Attachments.Where(attachment => attachment.MatchesKey(target)).ToArray();
            if (!pinned.Any(attachment => attachment.ReadScope?.Covers(scope) == true))
            {
                items.Insert(
                    0,
                    new AgentContextItem(
                        selected, target.Name, ReadAddress(target, includeBothViews: true), SymbolGlyphs.Get(Symbol.Folder),
                        IsImplicit: true,
                        CanAttach: pinned.Length > 0 || this._chat.Attachments.Count < AgentAttachment.MaximumAttachments));
            }
        }

        if (includesNotes)
        {
            items.Add(
                new AgentContextItem(
                    null, AppStrings.ChatContext_RegistryNotes, AppStrings.ChatContext_RegistryNotes, ToolKind.Notes.Choice().Glyph));
        }

        var approvedCount = this._chat.GrantedRegistryScopes.Count;
        if (approvedCount > 0)
        {
            var label = this._chat.GrantedRegistryScopes.Any(scope => scope.IncludeSubkeys)
                ?
                approvedCount == 1
                    ? AppStrings.AgentChat_RegistryGrantSingular
                    : string.Format(AppStrings.AgentChat_RegistryGrantPlural, approvedCount)
                : approvedCount == 1
                    ? AppStrings.AgentChat_ApprovedKeySingular
                    : string.Format(AppStrings.AgentChat_ApprovedKeyPlural, approvedCount);
            items.Add(new AgentContextItem(null, label, label, SymbolGlyphs.Get(Symbol.Folder), IsReadGrant: true));
        }

        var sharedRead = this._workspace.RegistryAccess == AgentRegistryAccess.AllowAllLocalReads;
        if (sharedRead || this._chat.AllowFullRegistryRead)
        {
            var description = sharedRead ? FullRegistryDescription + AppStrings.AgentAccess_SettingsSuffix : FullRegistryDescription;
            items.Insert(
                0,
                new AgentContextItem(
                    null, AppStrings.AgentAccess_EntireLocalRegistry, description, "\uE7F4", IsFullRegistry: true,
                    IsSharedRegistry: sharedRead));
        }

        if (this.ContextItems.ItemsSource is not AgentContextItem[] previous || !previous.SequenceEqual(items))
        {
            this.ContextItems.ItemsSource = items.ToArray();
        }

        this.Conversation.ComposerContext = items.Count == 0 ? null : this.ContextItemsHost;
        return items.Count;
    }

    private static string ReadAddress(RegistryLocation key, bool includeBothViews) =>
        includeBothViews ? string.Format(AppStrings.AgentAccess_BothViewsFormat, key.Address) : ToolPresentation.Address(key);

    private void UpdateRegistryReadPrompt()
    {
        var chat = this._chat;
        var request = this.CanInteract && chat.Turn is { IsCancellationRequested: false } ? chat.ReadRequest : null;
        if (ReferenceEquals(this._displayedReadRequest, request))
        {
            return;
        }

        this._displayedReadRequest = request;
        this.Conversation.ComposerNoticeContent = request is null ? null : this.CreateRegistryReadPrompt(chat, request);
    }

    private StackPanel CreateRegistryReadPrompt(AgentChat chat, RegistryReadRequest request)
    {
        var title = new TextBlock
        {
            Text = request.Scopes.Length == 1
                ? string.Format(AppStrings.AgentAccess_RequestsRegistryAccessFormat, chat.ProviderInfo.Name)
                : string.Format(AppStrings.AgentAccess_RequestLocations, chat.ProviderInfo.Name, request.Scopes.Length),
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap
        };
        AutomationProperties.SetAutomationId(title, "AgentRegistryReadRequest");
        AutomationProperties.SetLiveSetting(title, AutomationLiveSetting.Polite);
        title.Loaded += (_, _) =>
        {
            if (AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
            {
                FrameworkElementAutomationPeer.CreatePeerForElement(title)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
            }
        };

        var caption = (Style)this.Resources["ChatCaptionStyle"];
        var reason = new TextBlock { Text = request.Reason, Style = caption, TextWrapping = TextWrapping.Wrap };
        var rows = new StackPanel { Spacing = 8 };
        var choices = new List<(RegistryReadScope Scope, ComboBox Picker, TextBlock Covered)>();
        foreach (var scope in request.Scopes)
        {
            var address = ReadAddress(scope.Key, scope.IncludeBothViews);
            var path = new TextBlock { Text = address, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
            AutomationProperties.SetAutomationId(path, $"AgentRegistryReadPath{choices.Count}");
            var picker = new ComboBox();
            var exact = new ComboBoxItem { Content = AppStrings.ChatContext_ThisKey, Tag = false };
            picker.Items.Add(exact);
            picker.SelectedItem = exact;
            if (request.CanIncludeSubkeys(scope.Key))
            {
                var branch = new ComboBoxItem { Content = AppStrings.ChatContext_ThisKeyAndItsSubkeys, Tag = true };
                picker.Items.Add(branch);
                if (scope.IncludeSubkeys)
                {
                    picker.SelectedItem = branch;
                }
            }

            picker.Items.Add(new ComboBoxItem { Content = AppStrings.AgentAccess_SkipThisKey });
            AutomationProperties.SetAutomationId(picker, $"AgentRegistryReadScope{choices.Count}");
            AutomationProperties.SetName(picker, string.Format(AppStrings.AgentAccess_ReadAccessForFormat, address));
            var covered = new TextBlock
            {
                Text = AppStrings.ChatContext_IncludedInTheParentBranch, Style = caption, Visibility = Visibility.Collapsed
            };
            choices.Add((scope, picker, covered));
            rows.Children.Add(new StackPanel { Spacing = 3, Children = { path, picker, covered } });
        }

        var scroll = new ScrollViewer
        {
            MaxHeight = 176,
            HorizontalScrollMode = ScrollMode.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = rows
        };
        var reminder = new TextBlock
        {
            Text = string.Format(AppStrings.AgentAccess_ReadReminder, ProposalReviewReminder),
            Style = caption,
            TextWrapping = TextWrapping.Wrap
        };
        var deny = new Button { Content = AppStrings.AgentAccess_Deny };
        AutomationProperties.SetAutomationId(deny, "DenyAgentRegistryRead");
        deny.Click += (_, _) => this._workspace.DecideRegistryRead(chat, request, RegistryReadDecision.Deny);
        var allowForChat = new MenuFlyoutItem { Text = AppStrings.AgentAccess_AllowForThisChat };
        AutomationProperties.SetAutomationId(allowForChat, "AllowAgentRegistryReadForChat");
        allowForChat.Click += (_, _) => Decide(remember: true);
        var allow = new SplitButton { Content = AppStrings.AgentAccess_AllowOnce, Flyout = new MenuFlyout { Items = { allowForChat } } };
        AutomationProperties.SetAutomationId(allow, "AllowAgentRegistryReadOnce");
        allow.Click += (_, _) => Decide(remember: false);
        foreach (var row in choices)
        {
            row.Picker.SelectionChanged += (_, _) => RefreshChoices();
        }

        RefreshChoices();
        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Children = { deny, allow }
        };
        return new StackPanel
        {
            Spacing = 6,
            Children =
            {
                title,
                reason,
                scroll,
                reminder,
                actions
            }
        };

        void RefreshChoices()
        {
            var branches = choices.Where(row => row.Picker.SelectedItem is ComboBoxItem { Tag: true })
                .Select(row => row.Scope with { IncludeSubkeys = true }).ToArray();
            foreach (var row in choices)
            {
                var included = branches.Any(branch => !branch.Key.IsSameLocation(row.Scope.Key) && branch.Covers(row.Scope.Key));
                row.Picker.Visibility = included ? Visibility.Collapsed : Visibility.Visible;
                row.Covered.Visibility = included ? Visibility.Visible : Visibility.Collapsed;
            }

            allow.IsEnabled = choices.Any(row =>
                row.Picker.Visibility == Visibility.Visible && row.Picker.SelectedItem is ComboBoxItem { Tag: bool });
        }

        void Decide(bool remember)
        {
            var grants = choices
                .Where(row => row.Picker.Visibility == Visibility.Visible && row.Picker.SelectedItem is ComboBoxItem { Tag: bool })
                .Select(row => row.Scope with { IncludeSubkeys = ((ComboBoxItem)row.Picker.SelectedItem).Tag is true }).ToArray();
            this._workspace.DecideRegistryRead(chat, request, new RegistryReadDecision(grants, remember));
        }
    }

    private void AttachCurrentKey_Click(object sender, RoutedEventArgs args)
    {
        if (this.CanEditChat
            && sender is FrameworkElement
            {
                Tag: AgentContextItem { IsImplicit: true, CanAttach: true, Attachment: { Key: { } key } attachment }
            }
            && key.IsSameLocation(this.Target))
        {
            this._workspace.UpdateAttachment(this._chat, attachment, updateScope: true);
            this.Conversation.FocusComposer();
        }
    }

    private void RemoveContext_Click(object sender, RoutedEventArgs args)
    {
        if (sender is FrameworkElement { Tag: AgentContextItem item })
        {
            this.RemoveContext(item);
        }
    }

    private void OpenRegistryGrants_Click(object sender, RoutedEventArgs args)
    {
        if (sender is Button { Parent: Grid { Parent: Border { ContextFlyout: MenuFlyout menu } border } })
        {
            menu.ShowAt(border);
        }
    }

    private void RemoveContext(AgentContextItem item)
    {
        if (!this.CanEditChat || item.IsImplicit || item.IsSharedRegistry)
        {
            return;
        }

        if (item.Attachment is { } attachment)
        {
            this._workspace.UpdateAttachment(this._chat, attachment, remove: true);
        }
        else if (item.IsFullRegistry)
        {
            this._workspace.SetFullRegistryRead(this._chat, false);
        }
        else if (item.IsReadGrant)
        {
            this._workspace.RevokeRegistryReads(this._chat);
        }
        else
        {
            this._workspace.SetUseNotes(this._chat, false);
        }

        this.Conversation.FocusComposer();
    }

    private void ContextItemMenu_Opening(object? sender, object args)
    {
        if (sender is not MenuFlyout { Target.Tag: AgentContextItem item } menu)
        {
            return;
        }

        menu.Items.Clear();
        var chat = this._chat;
        if (item.IsSharedRegistry)
        {
            var settings = new MenuFlyoutItem
            {
                Text = AppStrings.AgentSettings_RegistryAccessSettings, Icon = new SymbolIcon(Symbol.Setting)
            };
            settings.Click += (_, _) => this._window.RunAfterMenuCloses(menu, this._window.ShowAgentSettings);
            menu.Items.Add(settings);
            return;
        }

        if (item.Attachment is { Key: { } key } attachment)
        {
            var goToKey = new MenuFlyoutItem { Text = AppStrings.ChatContext_GoToKey, Icon = new SymbolIcon(Symbol.Folder) };
            goToKey.Click += async (_, _) => await this.OpenReferencedKeyAsync(key, newTab: false);
            menu.Items.Add(goToKey);

            var newTab = new MenuFlyoutItem { Text = AppStrings.Navigation_OpenInNewTab, Icon = new SymbolIcon(Symbol.NewWindow) };
            newTab.Click += async (_, _) => await this.OpenReferencedKeyAsync(key, newTab: true);
            menu.Items.Add(newTab);

            var branch = new ToggleMenuFlyoutItem
            {
                Text = item.IsImplicit ? AppStrings.ChatContext_AttachWithSubkeys : AppStrings.ChatContext_IncludeSubkeys,
                IsChecked = !item.IsImplicit && attachment.IncludeSubkeys,
                IsEnabled = this.CanEditChat && (!item.IsImplicit || item.CanAttach)
            };
            AutomationProperties.SetAutomationId(branch, "AgentIncludeSubkeys");
            branch.Click += (_, _) =>
            {
                if (this._chat == chat && this.CanEditChat && (!item.IsImplicit || item.CanAttach && key.IsSameLocation(this.Target)))
                {
                    this._workspace.UpdateAttachment(chat, attachment with { IncludeSubkeys = branch.IsChecked }, updateScope: true);
                }
            };
            menu.Items.Add(branch);
        }
        else if (item.IsReadGrant)
        {
            foreach (var granted in chat.GrantedRegistryScopes)
            {
                var location = new MenuFlyoutSubItem
                {
                    Text = ReadAddress(granted.Key, granted.IncludeBothViews)
                           + (granted.IncludeSubkeys ? AppStrings.ChatContext_WithSubkeys : string.Empty)
                };
                ToolTipService.SetToolTip(location, location.Text);
                var revoke = new MenuFlyoutItem { Text = AppStrings.AgentAccess_RevokeAccess, IsEnabled = this.CanEditChat };
                revoke.Click += (_, _) => this._workspace.RevokeRegistryReads(chat, granted);
                location.Items.Add(revoke);
                menu.Items.Add(location);
            }
        }
        else if (!item.IsFullRegistry && item.Attachment is null && this.Target is { } currentKey)
        {
            var notes = new MenuFlyoutItem { Text = AppStrings.NoteCommand_OpenNotesForThisKey };
            notes.Click += (_, _) => this._window.ShowNotesForKey(currentKey);
            menu.Items.Add(notes);
        }

        if ((item.Attachment?.Key?.Address ?? item.Attachment?.FilePath) is { } path)
        {
            var copy = new MenuFlyoutItem { Text = AppStrings.RegistryCommand_CopyPath, Icon = new SymbolIcon(Symbol.Copy) };
            copy.Click += (_, _) => ClipboardText.Set(path);
            menu.Items.Add(copy);
        }

        if (item.IsImplicit)
        {
            return;
        }

        if (menu.Items.Count > 0)
        {
            menu.Items.Add(new MenuFlyoutSeparator());
        }

        var remove = new MenuFlyoutItem
        {
            Text = item.IsReadGrant ? AppStrings.AgentAccess_RevokeAllApprovedKeys :
                item.IsFullRegistry ? AppStrings.AgentAccess_RevokeRegistryAccess :
                item.Attachment is null ? AppStrings.ChatContext_RemoveRegistryNotes : AppStrings.ChatAttachment_RemoveAttachment,
            IsEnabled = this.CanEditChat,
            Icon = new SymbolIcon(Symbol.Cancel)
        };
        remove.Click += (_, _) =>
        {
            if (this._chat == chat)
            {
                this.RemoveContext(item);
            }
        };
        menu.Items.Add(remove);
    }

    private void AddExportActions(MenuFlyout menu, AgentChat? savedChat = null)
    {
        var copy = new MenuFlyoutItem { Text = AppStrings.AgentChat_CopyConversation, Icon = new SymbolIcon(Symbol.Copy) };
        var save = new MenuFlyoutItem { Text = AppStrings.AgentChat_SaveConversationAsEllipsis, Icon = new SymbolIcon(Symbol.Save) };
        AutomationProperties.SetAutomationId(copy, "CopyAgentChat");
        AutomationProperties.SetAutomationId(save, "SaveAgentChat");
        var chat = savedChat ?? this._chat;
        menu.Opening += (_, _) =>
        {
            chat = savedChat ?? this._chat;
            copy.IsEnabled = save.IsEnabled = this.CanManageChat(chat) && chat.History.Entries.Count > 0;
        };
        copy.Click += async (_, _) => await this.ExportConversationAsync(chat, save: false);
        save.Click += async (_, _) => await this.ExportConversationAsync(chat, save: true);
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(copy);
        menu.Items.Add(save);
    }

    private async Task ExportConversationAsync(AgentChat chat, bool save)
    {
        if (!this.CanManageChat(chat) || chat.History.Entries.Count == 0)
        {
            return;
        }

        try
        {
            var transcript = chat.ExportMarkdown();
            if (save)
            {
                var name = string.Join(
                        ' ',
                        chat.Title.Split(
                            Path.GetInvalidFileNameChars(), StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                    .TrimEnd(' ', '.');
                var suggested = name.Length is > 0 and <= 100
                    ? string.Format(AppStrings.ChatExport_FileName, name)
                    : AppStrings.ChatExport_FallbackFileName;
                if (await new RegistryDialogs(this._window).PickSaveAsync(suggested, ".md", AppStrings.ChatExport_MarkdownDocument) is not
                    { } path)
                {
                    return;
                }

                await File.WriteAllTextAsync(path, transcript);
            }
            else
            {
                ClipboardText.Set(transcript);
            }

            StatusNotifications.Show(
                this._window.Notifications, save ? AppStrings.AgentChat_ConversationSaved : AppStrings.AgentChat_ConversationCopied,
                chat.Title, NoticeKind.Success, key: "agent-chat-export");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or COMException or ArgumentException)
        {
            StatusNotifications.Show(
                this._window.Notifications,
                save ? AppStrings.AgentChat_SaveConversationFailed : AppStrings.AgentChat_CopyConversationFailed, ex.Message,
                NoticeKind.Error, key: "agent-chat-export");
        }
    }

    private (FrameworkElement? Icon, MenuFlyout? Menu) PresentArtifact(ConversationArtifact artifact)
    {
        if (artifact.Data is not RegistryProposal proposal)
        {
            return default;
        }

        var menu = new MenuFlyout();
        if (proposal.Outcome is not null)
        {
            var review = new MenuFlyoutItem
            {
                Text = AppStrings.AgentProposal_ReviewOriginalProposal, Icon = new SymbolIcon(Symbol.Document)
            };
            review.Click += async (_, _) => await this.ReviewProposalAsync(artifact, proposal);
            menu.Items.Add(review);
        }

        if (proposal.Rename is null)
        {
            var save = new MenuFlyoutItem { Text = AppStrings.AgentProposal_SaveProposalAsEllipsis, Icon = new SymbolIcon(Symbol.Save) };
            AutomationProperties.SetAutomationId(save, "SaveConversationProposal");
            save.Click += async (_, _) => await this.SaveProposalAsync(artifact.Title, proposal);
            menu.Items.Add(save);
        }

        var icon = (FrameworkElement)((DataTemplate)this._app.Resources["RegistryProposalIcon"]).LoadContent();
        return (icon, menu.Items.Count == 0 ? null : menu);
    }

    private async Task SaveProposalAsync(string title, RegistryProposal proposal)
    {
        if (!this.CanInteract)
        {
            return;
        }

        var chat = this._chat;
        try
        {
            if (await new RegistryDialogs(this._window).PickSaveAsync(title, ".reg", AppStrings.FileType_RegistryFile) is { } path)
            {
                await proposal.SaveAsync(path);
                chat.History.Status = string.Format(AppStrings.AgentProposal_SavedProposalToFormat, Path.GetFileName(path));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or COMException)
        {
            chat.History.Status = string.Format(AppStrings.AgentProposal_SaveFailed, ex.Message);
        }
    }

    private bool AcceptRegistryKeyDrop(DragEventArgs args)
    {
        if (!args.DataView.Contains(RegistryKeyDrag.Format))
        {
            return false;
        }

        args.Handled = true;
        var canDrop = this.CanDropRegistryKey;
        args.AcceptedOperation = canDrop ? DataPackageOperation.Copy : DataPackageOperation.None;
        return canDrop;
    }

    private void RegistryKey_DragOver(object sender, DragEventArgs args)
    {
        if (this.AcceptRegistryKeyDrop(args))
        {
            args.DragUIOverride.Caption = AppStrings.AgentChat_AddKeyToAgentChat;
            args.DragUIOverride.IsCaptionVisible = true;
        }
    }

    private async void RegistryKey_Drop(object sender, DragEventArgs args)
    {
        if (!this.AcceptRegistryKeyDrop(args))
        {
            return;
        }

        var chat = this._chat;
        var deferral = args.GetDeferral();
        try
        {
            var key = await RegistryKeyDrag.ReadKeyAsync(args.DataView);
            var reference = new AgentAttachment(Key: key, IncludeBothViews: true);
            if (this._chat == chat && this.CanDropRegistryKey && reference.IsValid)
            {
                this._workspace.UpdateAttachment(chat, reference);
                this.Conversation.FocusComposer();
            }
            else
            {
                args.AcceptedOperation = DataPackageOperation.None;
            }
        }
        finally
        {
            deferral.Complete();
        }
    }

    private void ProviderMenu_Opening(object? sender, object args)
    {
        var chat = this._chat;
        this.ProviderMenu.Items.Clear();
        foreach (var provider in this._workspace.Providers)
        {
            var choice = new RadioMenuFlyoutItem
            {
                Text = provider.Name,
                GroupName = "ChatAgents",
                IsChecked = chat.ProviderInfo.IsSameAgent(provider),
                IsEnabled = this.CanChangeProvider
            };
            choice.Click += async (_, _) =>
            {
                // Let the flyout close before the provider change updates the composer.
                await Task.Yield();
                if (this._chat == chat && this.CanChangeProvider)
                {
                    await this._workspace.ChangeProviderAsync(chat, provider);
                }
            };
            this.ProviderMenu.Items.Add(choice);
        }

        this.ProviderMenu.Items.Add(new MenuFlyoutSeparator());
        this.ProviderMenu.Items.Add(this.CreateConfigureAgentsItem(this.ProviderMenu));
    }

    private MenuFlyoutItem CreateConfigureAgentsItem(MenuFlyout menu)
    {
        var item = new MenuFlyoutItem { Text = AppStrings.AgentSettings_ConfigureAgentsEllipsis, Icon = new SymbolIcon(Symbol.Setting) };
        AutomationProperties.SetAutomationId(item, "ConfigureAgents");
        item.Click += (_, _) => this._window.RunAfterMenuCloses(menu, this._window.ShowAgentSettings);
        return item;
    }

    private void ContextMenu_Opening(object? sender, object args)
    {
        var chat = this._chat;
        this.ContextMenu.Items.Clear();
        foreach (var attachment in chat.Attachments)
        {
            var reference = new MenuFlyoutSubItem
            {
                Text = attachment.Key is { } location
                    ? $"{location.Name} · {(attachment.IncludeBothViews ? AppStrings.AgentAccess_BothViews : location.View == RegistryView.Registry32 ? AppStrings.RegistryView_Bits32 : AppStrings.RegistryView_Bits64)}"
                      + (attachment.IncludeSubkeys ? AppStrings.AgentChat_SubkeysSuffix : string.Empty)
                    : attachment.Label,
                Icon = new SymbolIcon(attachment.Key is null ? Symbol.Document : Symbol.Folder)
            };
            AutomationProperties.SetName(reference, attachment.FilePath ?? attachment.Label);
            ToolTipService.SetToolTip(reference, attachment.FilePath ?? attachment.Label);
            var remove = new MenuFlyoutItem { Text = AppStrings.ChatContext_RemoveReference, IsEnabled = this.CanEditChat };
            remove.Click += (_, _) => this._workspace.UpdateAttachment(chat, attachment, remove: true);
            reference.Items.Add(remove);
            this.ContextMenu.Items.Add(reference);
        }

        if (this.ContextMenu.Items.Count > 0)
        {
            this.ContextMenu.Items.Add(new MenuFlyoutSeparator());
        }

        var file = new MenuFlyoutItem { Text = AppStrings.ChatContext_AttachTextFileEllipsis, IsEnabled = this.CanAttachContext };
        file.Click += async (_, _) => await this.AttachFileAsync(chat);
        this.ContextMenu.Items.Add(file);
        var key = new MenuFlyoutItem { Text = AppStrings.ChatContext_ReferenceARegistryKeyEllipsis, IsEnabled = this.CanAttachContext };
        key.Click += async (_, _) => await this.AttachKeyAsync(chat);
        this.ContextMenu.Items.Add(key);

        var fullRegistry = new ToggleMenuFlyoutItem
        {
            Text = AppStrings.AgentAccess_ReadEntireLocalRegistry, IsChecked = chat.AllowFullRegistryRead, IsEnabled = this.CanEditChat
        };
        AutomationProperties.SetAutomationId(fullRegistry, "AgentFullRegistryRead");
        var fullRegistryHelp = string.Format(AppStrings.AgentAccess_ReadPermission, FullRegistryDescription, ProposalReviewReminder);
        AutomationProperties.SetHelpText(fullRegistry, fullRegistryHelp);
        ToolTipService.SetToolTip(fullRegistry, fullRegistryHelp);
        fullRegistry.Click += (_, _) =>
        {
            if (this._chat == chat && this.CanEditChat)
            {
                this._workspace.SetFullRegistryRead(chat, fullRegistry.IsChecked);
            }
        };
        this.ContextMenu.Items.Add(fullRegistry);

        var notes = new ToggleMenuFlyoutItem
        {
            Text = AppStrings.ChatContext_UseRegistryNotes,
            IsChecked = chat.UseNotes,
            IsEnabled = this.CanEditChat && RegistryProposal.SupportsTarget(this.Target)
        };
        AutomationProperties.SetAutomationId(notes, "AgentUseRegistryNotes");
        ToolTipService.SetToolTip(notes, AppStrings.ChatContext_ShareBranchNotes);
        notes.Click += (_, _) => this._workspace.SetUseNotes(chat, notes.IsChecked);
        this.ContextMenu.Items.Add(notes);
        this.ContextMenu.Items.Add(new MenuFlyoutSeparator());
        this.ContextMenu.Items.Add(this.CreateConfigureAgentsItem(this.ContextMenu));
    }

    private async Task ReviewNoteAsync(AgentNoteDraft draft)
    {
        if (!this.CanInteract)
        {
            return;
        }

        var chat = this._chat;
        var store = this._window.ViewModel.NoteStore;
        var existing = store.SavedNotes.FirstOrDefault(draft.Note.HasSameTarget)?.Text;
        string proposed;
        try
        {
            proposed = draft.ReviewText(existing);
        }
        catch (InvalidOperationException ex)
        {
            chat.History.Status = ex.Message;
            return;
        }

        var key = draft.Note.Location;
        var target = draft.Note.ValueName is { } name
            ? string.Format(AppStrings.ChatContext_ValueNoteFormat, (name.Length == 0 ? AppStrings.RegistryValue_DefaultValueName : name))
            : AppStrings.InspectorNote_KeyNote;
        var content = new StackPanel
        {
            Spacing = 10,
            Children =
            {
                new TextBlock
                {
                    Text
                        = $"{target}\n{key.Path} · {(key.View == RegistryView.Registry32 ? AppStrings.RegistryView_Bits32 : AppStrings.RegistryView_Bits64)}",
                    TextWrapping = TextWrapping.Wrap
                }
            }
        };
        if (draft.Replace && existing is not null)
        {
            content.Children.Add(
                new TextBox
                {
                    Header = AppStrings.AgentNoteDraft_CurrentNote,
                    IsReadOnly = true,
                    AcceptsReturn = true,
                    MaxHeight = 120,
                    TextWrapping = TextWrapping.Wrap,
                    Text = existing
                });
        }

        var editor = new TextBox
        {
            Header = AppStrings.AgentNoteDraft_NoteToSave,
            AcceptsReturn = true,
            MinHeight = 100,
            MaxHeight = 200,
            TextWrapping = TextWrapping.Wrap,
            Text = proposed
        };
        AutomationProperties.SetAutomationId(editor, "AgentNoteReviewText");
        content.Children.Add(editor);
        var dialog = new AppDialog(
            AppStrings.AgentNoteDraft_ReviewNote, content, AppStrings.NoteCommand_SaveNote, defaultButton: ContentDialogButton.Close);
        dialog.PrimaryButtonClick += (_, args) =>
        {
            try
            {
                if (!this.CanInteract)
                {
                    throw new InvalidOperationException(AppStrings.AgentChat_Unavailable);
                }

                store.SaveReviewedNote(draft.Note with { Text = editor.Text }, existing);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException
                                           or JsonException)
            {
                args.Cancel = true;
                dialog.ShowError(ex.Message);
            }
        };
        if (await this._window.Dialogs.ShowAsync(dialog) == ContentDialogResult.Primary)
        {
            chat.History.Status = AppStrings.AgentNoteDraft_Saved;
        }
    }

    private async Task AttachFileAsync(AgentChat chat)
    {
        try
        {
            var picker = new FileOpenPicker();
            WinRT.Interop.InitializeWithWindow.Initialize(picker, this._window.Handle);
            picker.FileTypeFilter.Add("*");
            if (await picker.PickSingleFileAsync() is { Path: { Length: > 0 } path } && this._chat == chat && this.CanEditChat)
            {
                if (new FileInfo(path).Length > AgentAttachment.MaximumFileBytes)
                {
                    chat.History.Status = AppStrings.ChatAttachment_TextFilesRequired;
                    return;
                }

                this._workspace.UpdateAttachment(chat, new AgentAttachment(FilePath: path));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or COMException)
        {
            chat.History.Status = ex.Message;
        }
    }

    private async Task AttachKeyAsync(AgentChat chat)
    {
        var active = this._window.ViewModel.VisibleBrowser?.Location;
        var target = this.Target;
        var view = active?.View ?? target?.View ?? RegistryView.Registry64;
        var input = new TextBox
        {
            Header = AppStrings.ChatContext_LocalRegistryKey,
            PlaceholderText = @"HKCU\Software\Example",
            Text = RegistryProposal.SupportsReadTarget(active) ? active!.Path : target?.Path ?? string.Empty
        };
        var includeSubkeys = new CheckBox { Content = AppStrings.ChatContext_IncludeSubkeys };
        var reminder = new TextBlock
        {
            Text = string.Format(AppStrings.AgentAccess_ReadReminder, ProposalReviewReminder), TextWrapping = TextWrapping.Wrap
        };
        var body = new StackPanel { Spacing = 8, Children = { input, includeSubkeys, reminder } };
        var dialog = new AppDialog(AppStrings.ChatContext_ReferenceARegistryKey, body, AppStrings.ChatContext_AddReference);
        dialog.FocusOnOpen(input);
        RegistryLocation? reference = null;
        dialog.PrimaryButtonClick += (_, args) =>
        {
            try
            {
                var key = RegistryLocation.Parse(input.Text, view);
                if (!RegistryProposal.SupportsReadTarget(key))
                {
                    throw new ArgumentException(AppStrings.ChatContext_ChooseALocalRegistryKey);
                }

                reference = key;
            }
            catch (ArgumentException ex)
            {
                args.Cancel = true;
                dialog.ShowError(ex.Message);
            }
        };

        if (await this._window.Dialogs.ShowAsync(dialog) == ContentDialogResult.Primary
            && this._chat == chat
            && this.CanEditChat
            && reference is not null)
        {
            this._workspace.UpdateAttachment(
                chat, new AgentAttachment(Key: reference, IncludeSubkeys: includeSubkeys.IsChecked == true, IncludeBothViews: true),
                updateScope: true);
        }
    }
}

internal sealed record AgentContextItem(
    AgentAttachment? Attachment,
    string Label,
    string Description,
    string Glyph,
    bool IsImplicit = false,
    bool CanAttach = true,
    bool IsFullRegistry = false,
    bool IsReadGrant = false,
    bool IsSharedRegistry = false)
{
    private static readonly FontFamily SymbolFont = new("Segoe Fluent Icons");
    private static readonly FontFamily NotesFont = new(ToolPresentation.FluentSystemIconsFontFamily);

    public FontFamily IconFont => this.Attachment is null && !this.IsFullRegistry && !this.IsReadGrant ? NotesFont : SymbolFont;

    public Visibility ImplicitVisibility => this.IsImplicit ? Visibility.Visible : Visibility.Collapsed;

    public Visibility ExplicitVisibility => this.IsImplicit ? Visibility.Collapsed : Visibility.Visible;

    public Visibility GrantVisibility => this.IsReadGrant ? Visibility.Visible : Visibility.Collapsed;

    public Visibility LabelVisibility => this.IsReadGrant ? Visibility.Collapsed : Visibility.Visible;

    public Visibility RemoveVisibility => this.IsSharedRegistry ? Visibility.Collapsed : Visibility.Visible;

    public Thickness ExplicitPadding => new(7, 0, this.IsSharedRegistry ? 7 : 1, 0);

    private bool IncludesSubkeys => this.Attachment?.IncludeSubkeys == true;

    public string CompactScope => this.IncludesSubkeys ? AppStrings.AgentChat_SubkeysCompactScope : AppStrings.ChatContext_KeyOnly;

    public string ScopeLabel => this.IncludesSubkeys ? AppStrings.ChatContext_ThisKeyAndItsSubkeys : AppStrings.ChatContext_ThisKey;

    public string AttachName => string.Format(AppStrings.ChatContext_AttachCurrentKey, this.Description);

    public string AttachHint => $"{this.Description}\n{this.ScopeLabel}"
                                + (this.CanAttach ? AppStrings.ChatContext_AttachKeyHint : AppStrings.ChatContext_RemoveAttachmentHint);

    public string RemoveName => this.IsFullRegistry
        ? AppStrings.AgentAccess_RevokeAllLocalReads
        : string.Format(AppStrings.ChatContext_RemoveFormat, this.Description);
}

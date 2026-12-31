// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.Collections.Specialized;
using System.Globalization;
using JPSoftworks.Regedit.Controls.Shared;
using JPSoftworks.DesktopToolkit.Controls;
using JPSoftworks.Regedit.Infrastructure.Input;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.UI.ViewManagement;
using VirtualKey = Windows.System.VirtualKey;

namespace JPSoftworks.Regedit.Controls.Conversation;

internal sealed partial class ConversationPanel : UserControl
{
    internal event EventHandler<string>? SendRequested;

    internal event EventHandler<string>? CopyRequested;

    internal event EventHandler<ConversationArtifact>? ArtifactRequested;

    internal event EventHandler<ConversationReference>? ReferenceRequested;

    internal event EventHandler? RetryRequested;

    internal event EventHandler? StopRequested;

    private readonly Dictionary<ConversationMessage, MessageView> _messageViews = [];
    private readonly UISettings _animationSettings = new();

    private readonly MarkdownConfiguration _replyMarkdown = new()
    {
        ReadFeatures = MarkdownFeatures.GitHub & ~MarkdownFeatures.Html,
        IsFindBarEnabled = false,
        Theme = new ResourceDictionary { ["BodyLineHeight"] = 1.4 }
    };

    private readonly DispatcherQueueTimer _messageRenderTimer;
    private ConversationHistory? _history;
    private ConversationMessage? _pendingMessage;
    private MessageView? _latestMessageView;
    private MessageView? _replyView;
    private string? _availabilityNotice;
    private bool _canSend, _scrollQueued, _isRunning;
    private bool _sendOnEnter, _isComposingText;

    public UIElement? ComposerTools
    {
        get => this.ToolsSlot.Content as UIElement;
        set => this.ToolsSlot.Content = value;
    }

    public UIElement? ComposerContext
    {
        get => this.ContextSlot.Content as UIElement;
        set
        {
            this.ContextSlot.Content = value;
            this.ContextSlot.Visibility = value is null ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    internal UIElement? ComposerNoticeContent
    {
        get => this.NoticeSlot.Content as UIElement;
        set
        {
            if (!ReferenceEquals(this.NoticeSlot.Content, value))
            {
                this.NoticeSlot.Content = value;
                this.UpdateStatus();
            }
        }
    }

    public UIElement? EmptyContent
    {
        get => this.EmptyContentSlot.Content as UIElement;
        set
        {
            this.EmptyContentSlot.Content = value;
            this.EmptyContentSlot.Visibility = value is null ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    internal Func<ConversationArtifact, (FrameworkElement? Icon, MenuFlyout? Menu)>? PresentArtifact { get; set; }

    internal string EmptyText { set => this.EmptyStateText.Text = value; }

    internal string PromptPlaceholder { set => this.Prompt.PlaceholderText = value; }

    internal bool SendOnEnter
    {
        set
        {
            this._sendOnEnter = value;
            var shortcut = value ? "Enter" : "Ctrl+Enter";
            AutomationProperties.SetAcceleratorKey(this.SendButton, shortcut);
            ToolTipService.SetToolTip(this.SendButton, string.Format(AppStrings.ChatMessage_SendFormat, shortcut));
        }
    }

    internal string? AvailabilityNotice
    {
        set
        {
            this._availabilityNotice = value;
            this.UpdateStatus();
        }
    }

    public ConversationPanel()
    {
        this.InitializeComponent();
        this.Prompt.TextCompositionStarted += (_, _) => this._isComposingText = true;
        this.Prompt.TextCompositionEnded += (_, _) => this._isComposingText = false;
        this.ConfigureReplyLinks();
        this._messageRenderTimer = this.DispatcherQueue.CreateTimer();
        this._messageRenderTimer.Interval = TimeSpan.FromMilliseconds(70);
        this._messageRenderTimer.IsRepeating = false;
        this._messageRenderTimer.Tick += (_, _) => this.RenderPendingMessage();
        this.ComposerShadow.Receivers.Add(this.ComposerShadowReceiver);
    }

    internal void ConfigureComposer(string promptId, string sendId)
    {
        AutomationProperties.SetAutomationId(this.Prompt, promptId);
        AutomationProperties.SetAutomationId(this.SendButton, sendId);
    }

    internal void ConfigureReplyLinks(string? scheme = null, Action<Uri>? open = null)
    {
        // Only resolve links so displaying a reply cannot fetch embedded resources.
        this._replyMarkdown.ResolveResource = request =>
            request is { Kind: MarkdownResourceKind.Link, ResolvedUri: { IsAbsoluteUri: true } uri }
            && (uri.Scheme == scheme || uri.Scheme is "http" or "https")
                ? uri
                : null;
        this._replyMarkdown.HandleLink = request =>
        {
            if (request.ResolvedUri is { IsAbsoluteUri: true } link && link.Scheme == scheme)
            {
                open?.Invoke(link);
                return true;
            }

            return request.ResolvedUri is not { IsAbsoluteUri: true, Scheme: "http" or "https" } && !request.Address.StartsWith('#');
        };
    }

    internal void SetActions(bool canSend, string? workingStatus, bool canStop, string? retryDescription, bool canRetry)
    {
        var isRunning = canStop || !string.IsNullOrEmpty(workingStatus);
        this.WorkingIndicator.SetStatus(workingStatus, isWorking: canStop);
        if (this._isRunning != isRunning)
        {
            this._isRunning = isRunning;
            if (!isRunning)
            {
                this.RenderPendingMessage();
            }

            this.UpdateLatestMessage();
        }

        this._canSend = canSend;
        this.UpdateSend();
        this.SendButton.Visibility = isRunning ? Visibility.Collapsed : Visibility.Visible;
        this.StopButton.Visibility = isRunning ? Visibility.Visible : Visibility.Collapsed;
        this.StopButton.IsEnabled = canStop;
        this.RetryButton.Visibility = retryDescription is not null ? Visibility.Visible : Visibility.Collapsed;
        this.RetryButton.IsEnabled = canRetry;
        ToolTipService.SetToolTip(this.RetryButton, retryDescription);
    }

    internal bool FocusComposer(FocusState state = FocusState.Programmatic) => this.Prompt.Focus(state);

    internal void ShowHistory(ConversationHistory? history)
    {
        if (this._history == history)
        {
            return;
        }

        if (this._history is { } previous)
        {
            previous.DraftChanged -= this.History_DraftChanged;
            previous.StatusChanged -= this.History_StatusChanged;
            previous.Entries.CollectionChanged -= this.History_EntriesChanged;
        }

        this._history = history;
        if (history is not null)
        {
            history.DraftChanged += this.History_DraftChanged;
            history.StatusChanged += this.History_StatusChanged;
            history.Entries.CollectionChanged += this.History_EntriesChanged;
        }

        this.RebuildMessages();
        this.History_DraftChanged(this, EventArgs.Empty);
        this.History_StatusChanged(this, EventArgs.Empty);
        this.QueueScrollToLatest();
    }

    private void RebuildMessages()
    {
        this._messageRenderTimer.Stop();
        this._pendingMessage = null;
        foreach (var message in this._messageViews.Keys)
        {
            message.TextChanged -= this.Message_TextChanged;
        }

        this._latestMessageView = null;
        this._replyView = null;
        this._messageViews.Clear();
        this.Messages.Children.Clear();
        if (this._history is { } history)
        {
            foreach (var entry in history.Entries)
            {
                this.RenderEntry(entry);
            }
        }

        this.EmptyState.Visibility = this.Messages.Children.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        this.UpdateLatestMessage();
    }

    private void History_DraftChanged(object? sender, EventArgs args)
    {
        var draft = this._history?.Draft ?? string.Empty;
        if (this.Prompt.Text != draft)
        {
            this.Prompt.Text = draft;
        }
    }

    private void History_StatusChanged(object? sender, EventArgs args) => this.UpdateStatus();

    private void EmptyStateLayout_SizeChanged(object sender, SizeChangedEventArgs args)
    {
        // Balance the notice below the empty state with space above it, as far as the panel allows.
        var notice = this.ComposerNotice.Visibility == Visibility.Visible ? this.ComposerNotice.ActualHeight : 0;
        var space = Math.Max(0, this.MessagesScroll.ActualHeight - this.EmptyState.ActualHeight);
        var margin = this.EmptyState.Margin;
        margin.Top = Math.Min(notice, space);
        this.EmptyState.Margin = margin;
    }

    private void UpdateStatus()
    {
        var status = this._availabilityNotice ?? this._history?.Status ?? string.Empty;
        var hasContent = this.NoticeSlot.Content is not null;
        this.StatusScroll.Visibility = hasContent ? Visibility.Collapsed : Visibility.Visible;
        this.ComposerNotice.Visibility = hasContent || status.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (this.StatusText.Text == status)
        {
            return;
        }

        this.StatusText.Text = status;
        if (!hasContent && status.Length > 0 && AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
        {
            FrameworkElementAutomationPeer.CreatePeerForElement(this.StatusText)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }
    }

    private void History_EntriesChanged(object? sender, NotifyCollectionChangedEventArgs args)
    {
        if (args is { Action: NotifyCollectionChangedAction.Add, NewItems: { } items }
            && args.NewStartingIndex + items.Count == this._history?.Entries.Count)
        {
            foreach (ConversationEntry entry in items)
            {
                this.RenderEntry(entry);
            }

            this.EmptyState.Visibility = Visibility.Collapsed;
            this.UpdateLatestMessage();
        }
        else
        {
            this.RebuildMessages();
        }
    }

    private void RenderEntry(ConversationEntry entry)
    {
        switch (entry)
        {
            case ConversationMessage message:
                this.RenderMessage(message);
                break;
            case ConversationDivider divider:
                this.RenderDivider(divider);
                break;
            case ConversationArtifact artifact:
                this.RenderArtifact(artifact);
                break;
            case ConversationReferences references:
                this.RenderReferences(references);
                break;
        }
    }

    private void RenderDivider(ConversationDivider divider)
    {
        var rule = (Style)this.Resources["ConversationDividerRuleStyle"];
        var label = new TextBlock { Text = divider.Text, Style = (Style)this.Resources["ConversationCaptionStyle"] };
        AutomationProperties.SetAutomationId(label, "ConversationDivider");
        var end = new Border { Style = rule };
        var row = new Grid { Margin = new Thickness(4, 8, 4, 8), ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetColumn(label, 1);
        Grid.SetColumn(end, 2);
        row.Children.Add(new Border { Style = rule });
        row.Children.Add(label);
        row.Children.Add(end);
        this._replyView = null;
        this.Messages.Children.Add(row);
    }

    private void RenderReferences(ConversationReferences references)
    {
        FrameworkElement content;
        if (references.Summary is null && references.Items is [var reference])
        {
            var open = new Button
            {
                Content = new TextBlock
                {
                    Text = string.Format(AppStrings.ChatMessage_OpenFormat, reference.Label),
                    TextTrimming = TextTrimming.CharacterEllipsis
                },
                Style = (Style)this.Resources["CopyMessageStyle"],
                FontSize = 12
            };
            AutomationProperties.SetName(open, string.Format(AppStrings.ChatMessage_OpenFormat, reference.Description));
            AutomationProperties.SetAutomationId(open, "ConversationReferences");
            ToolTipService.SetToolTip(open, reference.Description);
            open.Click += (_, _) => this.ReferenceRequested?.Invoke(this, reference);
            content = open;
            if (this.CreateReferenceCopyButton(reference, reference.Description) is { } copy)
            {
                var row = new Grid { ColumnSpacing = 4, Children = { open, copy } };
                row.ColumnDefinitions.Add(new ColumnDefinition());
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                Grid.SetColumn(copy, 1);
                content = row;
            }
        }
        else
        {
            var label = references.Summary ?? string.Format(AppStrings.ChatMessage_ReferencedKeysFormat, references.Items.Length);
            var button = new DropDownButton
            {
                Content = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap },
                Flyout = this.CreateReferenceDetails(references),
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0),
                Padding = new Thickness(0),
                MinHeight = 24,
                FontSize = 12,
                HorizontalContentAlignment = HorizontalAlignment.Left
            };
            AutomationProperties.SetName(button, label);
            AutomationProperties.SetAutomationId(button, "ConversationReferences");
            content = button;
        }

        content.HorizontalAlignment = HorizontalAlignment.Left;
        content.Margin = new Thickness(4, 0, 0, 0);
        if (this._replyView is { } reply)
        {
            reply.AddContent(content);
        }
        else
        {
            this.Messages.Children.Add(content);
        }
    }

    private Flyout CreateReferenceDetails(ConversationReferences references)
    {
        var caption = (Style)this.Resources["ConversationCaptionStyle"];
        var flyout = new Flyout();
        var rows = new StackPanel { Spacing = 2 };
        foreach (var item in references.Items)
        {
            rows.Children.Add(this.CreateReferenceRow(item, flyout));
        }

        if (references.Footer is { } footer)
        {
            rows.Children.Add(new TextBlock { Text = footer, Style = caption, TextWrapping = TextWrapping.Wrap });
        }

        var layout = new StackPanel { Width = 300, Spacing = 6 };
        if (references.Context is { } context)
        {
            var contextLabel = new TextBlock { Text = context, Style = caption, TextTrimming = TextTrimming.CharacterEllipsis };
            ToolTipService.SetToolTip(contextLabel, context);
            layout.Children.Add(contextLabel);
        }

        layout.Children.Add(
            new ScrollViewer
            {
                MaxHeight = 320,
                HorizontalScrollMode = ScrollMode.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Content = rows
            });
        flyout.Content = layout;
        return flyout;
    }

    private StackPanel CreateReferenceRow(ConversationReference item, Flyout flyout)
    {
        var caption = (Style)this.Resources["ConversationCaptionStyle"];
        var accessiblePath = item.Qualifier is { } view ? $"{item.Description} · {view}" : item.Description;
        var open = new HyperlinkButton
        {
            Padding = new Thickness(0),
            MinWidth = 0,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 13,
            Content = new TextBlock { Text = item.Label, TextTrimming = TextTrimming.CharacterEllipsis }
        };
        AutomationProperties.SetName(open, string.Format(AppStrings.ChatMessage_OpenFormat, accessiblePath));
        ToolTipService.SetToolTip(open, accessiblePath);
        open.Click += (_, _) =>
        {
            flyout.Hide();
            this.ReferenceRequested?.Invoke(this, item);
        };

        var qualifier = new TextBlock
        {
            Text = item.Qualifier ?? string.Empty, Style = caption, VerticalAlignment = VerticalAlignment.Center
        };
        var status = new TextBlock
        {
            Text = item.Status ?? string.Empty,
            Style = (Style)this.Resources["ReferenceStatusStyle"],
            VerticalAlignment = VerticalAlignment.Center
        };
        var chevron = new PreparedIcon { Glyph = "\uE70D", Size = 10 };
        var toggle = new Button
        {
            Width = 24,
            Height = 24,
            Padding = new Thickness(0),
            Style = (Style)this.Resources["CopyMessageStyle"],
            Content = chevron
        };
        var details = new StackPanel
        {
            Margin = new Thickness(1, 0, 0, 6),
            Spacing = 3,
            Visibility = Visibility.Collapsed,
            Children =
            {
                new TextBlock
                {
                    Text = item.Description, Style = caption, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true
                }
            }
        };
        if (item.Detail is { } detail)
        {
            details.Children.Add(new TextBlock { Text = detail, Style = caption, TextWrapping = TextWrapping.Wrap });
        }

        AutomationProperties.SetName(toggle, string.Format(AppStrings.ChatMessage_ShowDetailsFor, accessiblePath));
        toggle.Click += (_, _) =>
        {
            var expand = details.Visibility != Visibility.Visible;
            details.Visibility = expand ? Visibility.Visible : Visibility.Collapsed;
            chevron.Glyph = expand ? "\uE70E" : "\uE70D";
            AutomationProperties.SetName(
                toggle,
                string.Format(
                    AppStrings.ChatMessage_ReferenceDetails, (expand ? AppStrings.ChatMessage_Hide : AppStrings.ChatMessage_Show),
                    accessiblePath));
        };

        var heading = new Grid { ColumnSpacing = 8 };
        heading.ColumnDefinitions.Add(new ColumnDefinition());
        heading.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        heading.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        heading.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        heading.Children.Add(open);
        Grid.SetColumn(status, 1);
        heading.Children.Add(status);
        Grid.SetColumn(qualifier, 2);
        heading.Children.Add(qualifier);
        Grid.SetColumn(toggle, 3);
        heading.Children.Add(toggle);
        if (this.CreateReferenceCopyButton(item, accessiblePath) is { } copy)
        {
            heading.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(copy, 4);
            heading.Children.Add(copy);
        }

        var row = new StackPanel { Children = { heading } };
        if (item.Summary is { } summary)
        {
            row.Children.Add(
                new TextBlock { Text = summary, Style = caption, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(1, 0, 0, 4) });
        }

        row.Children.Add(details);
        return row;
    }

    private Button? CreateReferenceCopyButton(ConversationReference reference, string accessiblePath)
    {
        if (reference.CopyPath is not { } path)
        {
            return null;
        }

        var copy = new Button
        {
            Width = 24,
            Height = 24,
            Padding = new Thickness(0),
            Style = (Style)this.Resources["CopyMessageStyle"],
            Content = new PreparedIcon { Glyph = "\uE8C8", Size = 12 }
        };
        AutomationProperties.SetName(copy, string.Format(AppStrings.AgentChat_CopyPathForFormat, accessiblePath));
        AutomationProperties.SetAutomationId(copy, "CopyReferencePath");
        ToolTipService.SetToolTip(copy, AppStrings.RegistryCommand_CopyPath);
        copy.Click += (_, _) => this.CopyRequested?.Invoke(this, path);
        return copy;
    }

    private void Message_TextChanged(object? sender, EventArgs args)
    {
        if (sender is not ConversationMessage message)
        {
            return;
        }

        if (this._pendingMessage is { } pending && pending != message)
        {
            this.RenderPendingMessage();
        }

        this._pendingMessage = message;
        if (!this._messageRenderTimer.IsRunning)
        {
            this._messageRenderTimer.Start();
        }
    }

    private void RenderPendingMessage()
    {
        this._messageRenderTimer.Stop();
        if (this._pendingMessage is { } message)
        {
            this._pendingMessage = null;
            if (this._messageViews.TryGetValue(message, out var view))
            {
                view.SetText(message);
            }
        }
    }

    private void RenderMessage(ConversationMessage message)
    {
        var view = this.AddMessageRow(message);
        view.SetText(message);
        this._messageViews.Add(message, view);
        message.TextChanged += this.Message_TextChanged;
        this._replyView = message.IsUser ? null : view;
    }

    private MessageView AddMessageRow(ConversationMessage? message)
    {
        var isUser = message?.IsUser == true;
        var timestamp = new TextBlock
        {
            Style = (Style)this.Resources["ConversationCaptionStyle"],
            Opacity = 0,
            Visibility = Visibility.Collapsed,
            VerticalAlignment = VerticalAlignment.Center
        };
        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            HorizontalAlignment = isUser ? HorizontalAlignment.Right : HorizontalAlignment.Left,
            Margin = new Thickness(4, 0, 4, 0),
            Children = { timestamp }
        };
        var row = new StackPanel
        {
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), Visibility = Visibility.Collapsed, Children = { actions }
        };

        Border? card = null;
        Button? copy = null;
        if (message is not null)
        {
            UIElement body;
            if (isUser)
            {
                body = new TextBlock
                {
                    TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, IsTextSelectionEnabled = true
                };
            }
            else
            {
                var viewer = new MarkdownViewer
                {
                    Configuration = this._replyMarkdown,
                    FontSize = this.FontSize,
                    Padding = new Thickness(0),
                    Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent)
                };
                AutomationProperties.SetName(viewer, message.Author);
                AutomationProperties.SetAutomationId(viewer, "ConversationMarkdownReply");
                body = viewer;
            }

            card = new Border
            {
                Style = (Style)this.Resources[isUser ? "UserCardStyle" : "ReplyCardStyle"],
                Visibility = Visibility.Collapsed,
                Child = body
            };
            row.Children.Insert(0, card);
            copy = new Button
            {
                Style = (Style)this.Resources["CopyMessageStyle"],
                Opacity = 0,
                Visibility = Visibility.Collapsed,
                Content = new PreparedIcon { Glyph = "\uE8C8", Size = 12 }
            };
            AutomationProperties.SetName(
                copy,
                isUser
                    ? AppStrings.ChatMessage_CopyYourMessage
                    : string.Format(AppStrings.ChatMessage_CopyMessageFromFormat, message.Author));
            ToolTipService.SetToolTip(copy, AppStrings.ChatMessage_CopyMessage);
            copy.Click += (_, _) => this.CopyRequested?.Invoke(this, message.Text);
            actions.Children.Insert(isUser ? 1 : 0, copy);
        }

        this.Messages.Children.Add(row);
        return new MessageView(row, card, actions, copy, timestamp, this._animationSettings);
    }

    private void RenderArtifact(ConversationArtifact artifact)
    {
        var title = artifact.Detail.Length > 0 ? $"{artifact.Title} · {artifact.Detail}" : artifact.Title;
        var (icon, menu) = this.PresentArtifact?.Invoke(artifact) ?? default;
        var details = new StackPanel { Spacing = 4 };
        details.Children.Add(
            new TextBlock
            {
                Text = title,
                Style = (Style)this.Resources["ConversationLabelStyle"],
                TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = 2
            });
        if (artifact.Preview is { Length: > 0 } preview)
        {
            details.Children.Add(new TextBlock { Text = preview, Style = (Style)this.Resources["ArtifactDetailStyle"] });
        }

        details.Children.Add(new TextBlock { Text = artifact.Action, Style = (Style)this.Resources["ArtifactActionStyle"] });
        var layout = new Grid { ColumnSpacing = 9 };
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        layout.ColumnDefinitions.Add(new ColumnDefinition());
        icon ??= new PreparedIcon { Glyph = "\uE8A5", Size = 16 };
        icon.VerticalAlignment = VerticalAlignment.Top;
        icon.Margin = new Thickness(0, 2, 0, 0);
        layout.Children.Add(icon);
        Grid.SetColumn(details, 1);
        layout.Children.Add(details);
        if (menu is null)
        {
            layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var chevron = new PreparedIcon { Glyph = "\uE76C", Size = 10 };
            Grid.SetColumn(chevron, 2);
            layout.Children.Add(chevron);
        }

        var card = new Button { Style = (Style)this.Resources["ArtifactCardStyle"], Content = layout, ContextFlyout = menu };
        AutomationProperties.SetAutomationId(card, "OpenConversationArtifact");
        AutomationProperties.SetName(card, $"{artifact.Action}, {title}");
        AutomationProperties.SetHelpText(card, artifact.Preview ?? FormatTimestamp(artifact));
        card.Click += (_, _) => this.ArtifactRequested?.Invoke(this, artifact);
        ToolTipService.SetToolTip(card, FormatTimestamp(artifact));
        FrameworkElement content = card;
        if (menu is not null)
        {
            card.Padding = new Thickness(12, 9, 36, 9);
            var more = new Button
            {
                Style = (Style)this.Resources["CopyMessageStyle"],
                Flyout = menu,
                Content = new PreparedIcon { Glyph = "\uE712", Size = 13 },
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 4, 4, 0)
            };
            AutomationProperties.SetAutomationId(more, "ConversationArtifactActions");
            AutomationProperties.SetName(more, string.Format(AppStrings.ChatMessage_ActionsFor, title));
            ToolTipService.SetToolTip(more, AppStrings.ChatMessage_MoreActions);
            content = new Grid { Children = { card, more } };
        }

        var reply = this._replyView ??= this.AddMessageRow(null);
        reply.AddArtifact(content, artifact);
    }

    private void UpdateLatestMessage()
    {
        var latest = this._replyView;
        if (this._latestMessageView is { } previous && previous != latest)
        {
            previous.SetReplyState(isLatest: false, isStreaming: false);
        }

        this._latestMessageView = latest;
        latest?.SetReplyState(isLatest: !this._isRunning, isStreaming: this._isRunning);
    }

    private static string FormatTimestamp(ConversationEntry entry) =>
        entry.CreatedAt.ToLocalTime().ToString("G", CultureInfo.CurrentCulture);

    private void QueueScrollToLatest()
    {
        if (this._scrollQueued)
        {
            return;
        }

        this._scrollQueued = this.DispatcherQueue.TryEnqueue(
            DispatcherQueuePriority.Low, () =>
            {
                this._scrollQueued = false;
                this.MessagesScroll.UpdateLayout();
                this.MessagesScroll.ChangeView(null, this.MessagesScroll.ScrollableHeight, null, disableAnimation: true);
            });
    }

    private void UpdateSend() => this.SendButton.IsEnabled = this._canSend && !string.IsNullOrWhiteSpace(this.Prompt.Text);

    private void Prompt_FocusChanged(object sender, RoutedEventArgs args)
    {
        var hasFocus = this.Prompt.FocusState != FocusState.Unfocused;
        if (!hasFocus)
        {
            this._isComposingText = false;
        }

        VisualStateManager.GoToState(this, hasFocus ? "ComposerFocused" : "ComposerIdle", useTransitions: false);
    }

    private void Prompt_PreviewKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key != VirtualKey.Enter
            || !this._sendOnEnter
            || this._isComposingText
            || RegistryKeyboardShortcuts.Modifiers != 0
            || RegistryKeyboardShortcuts.IsWindowsDown)
        {
            return;
        }

        args.Handled = true;
        if (!args.KeyStatus.WasKeyDown)
        {
            this.Submit();
        }
    }

    private void Prompt_Changed(object sender, TextChangedEventArgs args)
    {
        var draft = ((TextBox)sender).Text;
        if (this._history is { } history)
        {
            history.Draft = draft;
        }

        if (this.SendButton is not null)
        {
            this.UpdateSend();
        }
    }

    private void Send_Click(object sender, RoutedEventArgs args) => this.Submit();

    private void Send_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        this.Submit();
    }

    private void Submit()
    {
        if (!this.SendButton.IsEnabled)
        {
            return;
        }

        var text = this.Prompt.Text.Trim();
        this.FocusComposer();
        this.QueueScrollToLatest();
        this.SendRequested?.Invoke(this, text);
    }

    private void Retry_Click(object sender, RoutedEventArgs args)
    {
        this.QueueScrollToLatest();
        this.RetryRequested?.Invoke(this, EventArgs.Empty);
    }

    private void Stop_Click(object sender, RoutedEventArgs args) => this.StopRequested?.Invoke(this, EventArgs.Empty);

    private sealed class MessageView
    {
        private readonly StackPanel _row;
        private readonly Border? _card;
        private readonly StackPanel _actions;
        private readonly Button? _copy;
        private readonly TextBlock _timestamp;
        private readonly UISettings _animationSettings;
        private bool _isLatest, _isStreaming, _pointerOver, _hasFocus;

        internal MessageView(
            StackPanel row,
            Border? card,
            StackPanel actions,
            Button? copy,
            TextBlock timestamp,
            UISettings animationSettings)
        {
            this._row = row;
            this._card = card;
            this._actions = actions;
            this._copy = copy;
            this._timestamp = timestamp;
            this._animationSettings = animationSettings;
            row.PointerEntered += (_, _) =>
            {
                this._pointerOver = true;
                this.UpdateActions();
            };
            row.PointerExited += (_, _) =>
            {
                this._pointerOver = false;
                this.UpdateActions();
            };
            row.GotFocus += (_, _) =>
            {
                this._hasFocus = true;
                this.UpdateActions();
            };
            row.LostFocus += (_, _) =>
            {
                this._hasFocus = false;
                this.UpdateActions();
            };
            this.UpdateActions();
        }

        internal void AddContent(UIElement content)
        {
            this._row.Children.Insert(this._row.Children.Count - 1, content);
            this._row.Visibility = Visibility.Visible;
        }

        internal void AddArtifact(FrameworkElement content, ConversationArtifact artifact)
        {
            if (this._row.Visibility == Visibility.Visible)
            {
                content.Margin = new Thickness(0, 6, 0, 0);
            }

            this.AddContent(content);
            if (this._card is not { Visibility: Visibility.Visible })
            {
                this.SetTimestamp(FormatTimestamp(artifact));
            }
        }

        internal void SetReplyState(bool isLatest, bool isStreaming)
        {
            this._isLatest = isLatest;
            this._isStreaming = isStreaming;
            this.UpdateActions();
        }

        internal void SetText(ConversationMessage message)
        {
            if (this._card is not { } card)
            {
                return;
            }

            if (card.Child is MarkdownViewer viewer)
            {
                viewer.Text = message.Text;
            }
            else if (card.Child is TextBlock body)
            {
                body.Text = message.Text;
                AutomationProperties.SetName(body, $"{message.Author}. {message.Text}");
            }

            if (card.Visibility == Visibility.Collapsed && message.Text.Length > 0)
            {
                card.Visibility = Visibility.Visible;
                this._row.Visibility = Visibility.Visible;
                if (this._copy is { } copy)
                {
                    copy.Visibility = Visibility.Visible;
                    AutomationProperties.SetAccessibilityView(this._timestamp, AccessibilityView.Raw);
                }

                this.SetTimestamp(FormatTimestamp(message));
            }
        }

        private void SetTimestamp(string timestamp)
        {
            this._timestamp.Text = timestamp;
            this._timestamp.Visibility = Visibility.Visible;
            if (this._copy is { } copy)
            {
                AutomationProperties.SetHelpText(copy, timestamp);
            }
        }

        private void UpdateActions()
        {
            var reveal = this._isLatest || this._pointerOver || this._hasFocus;
            this._actions.Visibility = this._isStreaming ? Visibility.Collapsed : Visibility.Visible;
            if (this._copy is { } copy)
            {
                this.FadeFooterElement(copy, reveal);
                copy.IsHitTestVisible = reveal;
            }

            this.FadeFooterElement(this._timestamp, reveal);
        }

        private void FadeFooterElement(UIElement element, bool show)
        {
            var opacity = show ? 1d : 0d;
            if (element.Opacity == opacity)
            {
                return;
            }

            element.OpacityTransition = this._animationSettings.AnimationsEnabled
                ? new ScalarTransition { Duration = TimeSpan.FromMilliseconds(show ? 85 : 65) }
                : null;
            element.Opacity = opacity;
        }
    }
}

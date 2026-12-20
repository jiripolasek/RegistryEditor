// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.Collections.ObjectModel;

namespace JPSoftworks.Regedit.Controls.Conversation;

internal sealed class ConversationHistory
{
    internal event EventHandler? DraftChanged;

    internal event EventHandler? StatusChanged;

    private string _draft = string.Empty;
    private string _status = string.Empty;

    internal ObservableCollection<ConversationEntry> Entries { get; } = [];

    internal string Draft
    {
        get => this._draft;
        set
        {
            if (this._draft != value)
            {
                this._draft = value;
                this.DraftChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    internal string Status
    {
        get => this._status;
        set
        {
            if (this._status != value)
            {
                this._status = value;
                this.StatusChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    internal IEnumerable<ConversationArtifact> Artifacts => this.Entries.OfType<ConversationArtifact>();

    internal ConversationMessage? LatestMessage =>
        this.Entries.OfType<ConversationMessage>().LastOrDefault(message => message.Text.Length > 0);

    internal ConversationMessage AddMessage(
        string author,
        string text,
        bool isUser,
        bool isGenerated = false,
        string? originalRequest = null)
    {
        var message = new ConversationMessage(author, text, isUser, DateTimeOffset.Now, isGenerated, originalRequest);
        this.Entries.Add(message);
        return message;
    }
}

internal abstract class ConversationEntry(DateTimeOffset createdAt)
{
    internal DateTimeOffset CreatedAt { get; private protected set; } = createdAt;
}

internal sealed class ConversationDivider(string text, DateTimeOffset createdAt) : ConversationEntry(createdAt)
{
    internal string Text { get; } = text;
}

internal sealed class ConversationMessage(
    string author,
    string text,
    bool isUser,
    DateTimeOffset createdAt,
    bool isGenerated = false,
    string? originalRequest = null) : ConversationEntry(createdAt)
{
    internal event EventHandler? TextChanged;

    private const int ReplyLengthLimit = 24000;

    internal string Author { get; } = author;

    internal bool IsUser { get; } = isUser;

    internal bool IsGenerated { get; } = isGenerated;

    internal string? OriginalRequest { get; } = originalRequest;

    internal string Text { get; private set; } = text;

    internal bool Append(string chunk)
    {
        if (chunk.Length == 0 || this.Text.Length >= ReplyLengthLimit)
        {
            return false;
        }

        if (this.Text.Length == 0)
        {
            this.CreatedAt = DateTimeOffset.Now;
        }

        this.Text += chunk[..Math.Min(chunk.Length, ReplyLengthLimit - this.Text.Length)];
        this.TextChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }
}

internal sealed class ConversationArtifact(
    string title,
    string detail,
    string action,
    object data,
    DateTimeOffset createdAt,
    string? preview = null) : ConversationEntry(createdAt)
{
    internal string Title { get; } = title;

    internal string Detail { get; } = detail;

    internal string Action { get; } = action;

    internal object Data { get; } = data;

    internal string? Preview { get; } = preview;
}

internal sealed record ConversationReference(
    string Label,
    string Description,
    object Data,
    string? Detail = null,
    string? Qualifier = null,
    string? Status = null,
    string? Summary = null,
    string? CopyPath = null);

internal sealed class ConversationReferences(
    ConversationReference[] items,
    DateTimeOffset createdAt,
    string? summary = null,
    string? footer = null,
    object? data = null,
    string? context = null) : ConversationEntry(createdAt)
{
    internal ConversationReference[] Items { get; } = items;

    internal string? Summary { get; } = summary;

    internal string? Footer { get; } = footer;

    internal object? Data { get; } = data;

    internal string? Context { get; } = context;
}

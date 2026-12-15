// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using JPSoftworks.Regedit.Core.Import;
using JPSoftworks.Regedit.Core.Registry;
using JPSoftworks.Regedit.Infrastructure;
using JPSoftworks.Regedit.Persistence;
using Microsoft.Extensions.Logging;

namespace JPSoftworks.Regedit.Services;

internal enum AgentRegistryAccess
{
    AskBeforeExpanding,
    StayWithinContext,
    AllowAllLocalReads
}

internal sealed record SavedAgentProposal(
    string Source,
    RegistryValue[] Observed,
    RegistryLocation? Target = null,
    RegistryProposal.ApplyOutcome? Outcome = null,
    RegistryProposal.KeyRename? Rename = null,
    RegistryLocation[]? EditTargets = null);

internal sealed record SavedAgentEntry(
    DateTimeOffset CreatedAt,
    bool IsUser = false,
    string? Text = null,
    SavedAgentProposal? Proposal = null,
    RegistryLocation[]? KeyReferences = null,
    AgentNoteDraft? NoteDraft = null,
    RegistryReadReport? ReadReport = null,
    string? DividerBefore = null,
    bool IsProposalRefresh = false);

internal sealed record SavedAgentChat(
    Guid Id,
    Guid Revision,
    DateTimeOffset SavedAt,
    string Draft,
    RegistryLocation? Target,
    Guid? SourceTabId,
    string? AgentSessionId,
    string? PreferredModelId,
    string? RetryPrompt,
    SavedAgentEntry[] Entries,
    AgentProvider Provider = AgentProvider.Copilot,
    string? PreferredEffortId = null,
    AgentAttachment[]? Attachments = null,
    bool UseNotes = false,
    Guid? AgentByokRevision = null,
    AgentRetryRequest? RetryRequest = null,
    bool AllowFullRegistryRead = false,
    RegistryLocation[]? GrantedRegistryKeys = null,
    RegistryLocation[]? GrantedRegistryBranches = null,
    string? CustomTitle = null,
    Guid? CustomAgentId = null,
    string? CustomAgentName = null,
    string? AgentLaunchId = null);

internal sealed class AgentChatStore(string folder, ILogger<AgentChatStore> logger)
{
    internal const string RegistryAccessFileName = "RegistryAccess.settings";
    internal const string CustomAgentSettingsPattern = "CustomAgent-*.settings";

    internal string Folder => folder;

    private string InstructionsPath => Path.Combine(folder, "Instructions.settings");

    private string RegistryAccessPath => Path.Combine(folder, RegistryAccessFileName);

    internal (AgentChat[] Chats, bool HasErrors) Load(IReadOnlyList<AgentProviderInfo>? providers = null)
    {
        if (!Directory.Exists(folder))
        {
            return ([], false);
        }

        providers ??= this.ReadProviders();
        var chats = new List<(DateTimeOffset SavedAt, AgentChat Chat)>();
        var hasErrors = false;
        try
        {
            foreach (var path in Directory.EnumerateFiles(folder, "*.json"))
            {
                if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out var id))
                {
                    continue;
                }

                try
                {
                    var saved = Read(path, id);
                    chats.Add((saved.SavedAt, AgentChat.Restore(saved, providers)));
                }
                catch (FileNotFoundException)
                {
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
                {
                    hasErrors = true;
                    logger.LogFailure(LogLevel.Warning, "Restore Copilot chat", ex);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            hasErrors = true;
            logger.LogFailure(LogLevel.Warning, "Read saved Copilot chats", ex);
        }

        return (chats.OrderByDescending(item => item.SavedAt).Select(item => item.Chat).ToArray(), hasErrors);
    }

    internal SavedAgentChat? Read(Guid id)
    {
        try
        {
            return Read(this.ChatPath(id), id);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    internal FileStream? TryAcquireAgentLease(Guid id)
    {
        Directory.CreateDirectory(folder);
        try
        {
            return new FileStream(
                this.ChatPath(id) + ".agent", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
        }
        catch (IOException ex) when ((ex.HResult & 0xffff) is 32 or 33)
        {
            return null;
        }
    }

    internal void Save(AgentChat chat)
    {
        var saved = chat.Capture(Guid.NewGuid());
        Directory.CreateDirectory(folder);
        var path = this.ChatPath(chat.Id);
        using var lease = this.Acquire();
        CheckRevision(path, chat);
        Write(path, saved, AgentChatJsonContext.Default.SavedAgentChat);
        chat.Revision = saved.Revision;
        chat.LastSavedAt = saved.SavedAt;
    }

    internal AgentProviderInfo[] ReadProviders()
    {
        if (!Directory.Exists(folder))
        {
            return AgentProviderInfo.All;
        }

        var custom = new List<AgentProviderInfo>();
        try
        {
            foreach (var path in Directory.EnumerateFiles(folder, CustomAgentSettingsPattern))
            {
                if (!TryGetCustomAgentId(Path.GetFileName(path), out var id))
                {
                    continue;
                }

                try
                {
                    var provider = AgentProviderInfo.Custom(id);
                    if (this.ReadSettings(provider).Name?.Trim() is { Length: > 0 } name && !name.Any(char.IsControl))
                    {
                        custom.Add(provider with { Name = name });
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
                {
                    logger.LogFailure(LogLevel.Warning, "Restore custom ACP agent", ex);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogFailure(LogLevel.Warning, "Read custom ACP agents", ex);
        }

        return [.. AgentProviderInfo.All, .. custom.OrderBy(provider => provider.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    internal static bool TryGetCustomAgentId(string? fileName, out Guid id)
    {
        const string prefix = "CustomAgent-";
        id = Guid.Empty;
        var name = Path.GetFileNameWithoutExtension(fileName);
        return name?.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) == true
               && string.Equals(Path.GetExtension(fileName), ".settings", StringComparison.OrdinalIgnoreCase)
               && Guid.TryParseExact(name.AsSpan(prefix.Length), "N", out id)
               && id != Guid.Empty;
    }

    internal AgentProviderSettings ReadSettings(AgentProviderInfo provider) =>
        ReadSettingsFile(this.SettingsPath(provider), AgentChatJsonContext.Default.AgentProviderSettings) ?? new();

    internal string ReadInstructions() => ReadSettingsFile(this.InstructionsPath, AgentChatJsonContext.Default.String) ?? string.Empty;

    internal void SaveInstructions(string instructions)
    {
        Directory.CreateDirectory(folder);
        using var lease = this.Acquire();
        Write(this.InstructionsPath, instructions, AgentChatJsonContext.Default.String);
    }

    internal AgentRegistryAccess ReadRegistryAccess()
    {
        var access = ReadSettingsFile(this.RegistryAccessPath, AgentChatJsonContext.Default.AgentRegistryAccess);
        return Enum.IsDefined(access) ? access : AgentRegistryAccess.StayWithinContext;
    }

    internal void SaveRegistryAccess(AgentRegistryAccess access)
    {
        Directory.CreateDirectory(folder);
        using var lease = this.Acquire();
        Write(this.RegistryAccessPath, access, AgentChatJsonContext.Default.AgentRegistryAccess);
    }

    private static T? ReadSettingsFile<T>(string path, JsonTypeInfo<T> type)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            return JsonSerializer.Deserialize(stream, type);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return default;
        }
    }

    internal AgentProviderSettings UpdateSettings(
        AgentProviderInfo provider,
        Func<AgentProviderSettings, AgentProviderSettings> update,
        bool allowCustomCreation = false)
    {
        Directory.CreateDirectory(folder);
        using var lease = this.Acquire();
        var previous = this.ReadSettings(provider);
        if (provider.CustomId is not null && !allowCustomCreation && string.IsNullOrWhiteSpace(previous.Name))
        {
            throw new FileNotFoundException(AppStrings.ThisCustomAgentWasRemoved);
        }

        var settings = update(previous);
        if (settings != previous)
        {
            Write(this.SettingsPath(provider), settings, AgentChatJsonContext.Default.AgentProviderSettings);
        }

        return settings;
    }

    internal void RemoveCustomAgent(AgentProviderInfo provider)
    {
        if (provider.CustomId is null)
        {
            throw new ArgumentException(AppStrings.ChooseACustomAgentToRemove, nameof(provider));
        }

        if (Directory.Exists(folder))
        {
            using var lease = this.Acquire();
            File.Delete(this.SettingsPath(provider));
        }
    }

    private string SettingsPath(AgentProviderInfo provider) => Path.Combine(folder, provider.SettingsFileName);

    private static void Write<T>(string path, T content, JsonTypeInfo<T> type)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, content, type);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    internal void Delete(AgentChat chat)
    {
        if (chat.Revision is null || !Directory.Exists(folder))
        {
            return;
        }

        var path = this.ChatPath(chat.Id);
        using var lease = this.Acquire();
        if (File.Exists(path))
        {
            CheckRevision(path, chat);
            File.Delete(path);
        }
    }

    private string ChatPath(Guid id) => Path.Combine(folder, id.ToString("N") + ".json");

    private FileStream Acquire() =>
        ProfileFileLock.Acquire(Path.Combine(folder, "chats.lock"), AppStrings.AgentChatStoreAnotherWindowUpdatingChatsTry);

    private static SavedAgentChat Read(string path, Guid id)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        var saved = JsonSerializer.Deserialize(stream, AgentChatJsonContext.Default.SavedAgentChat);
        return saved is { Revision: var revision } && saved.Id == id && revision != Guid.Empty
            ? saved
            : throw new JsonException(AppStrings.AgentChatStoreSavedChatHasInvalidIdentity);
    }

    private static void CheckRevision(string path, AgentChat chat)
    {
        var revision = File.Exists(path) ? Read(path, chat.Id).Revision : (Guid?)null;
        if (revision != chat.Revision)
        {
            throw new IOException(AppStrings.AgentChatStoreAnotherRegeditInstanceChangedChat);
        }
    }
}

[JsonSourceGenerationOptions(DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, IgnoreReadOnlyProperties = true)]
[JsonSerializable(typeof(SavedAgentChat))]
[JsonSerializable(typeof(AgentProviderSettings))]
[JsonSerializable(typeof(AgentRegistryAccess))]
[JsonSerializable(typeof(string))]
internal sealed partial class AgentChatJsonContext : JsonSerializerContext;

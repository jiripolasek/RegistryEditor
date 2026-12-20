// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using JPSoftworks.Regedit.Core.Import;
using JPSoftworks.Regedit.Core.Registry;
using JPSoftworks.Regedit.Core.Workspaces;

namespace JPSoftworks.Regedit.Services;

internal sealed partial class RegistryAgentSession : IAsyncDisposable
{
    private const string MarketplaceWarning = "Codex could not update marketplace `";
    private const string ModelResumeWarning = "This session was recorded with model `";

    // The MCP child relays bytes between its standard streams and the app-owned pipe.
    private const string Relay = """
                                 $ErrorActionPreference = 'Stop'
                                 $pipe = [IO.Pipes.NamedPipeClientStream]::new('.', $env:REGEDIT_MCP_PIPE, 'InOut', 'Asynchronous')
                                 try {
                                     $pipe.Connect(10000)
                                     $inputCopy = [Console]::OpenStandardInput().CopyToAsync($pipe)
                                     $outputCopy = $pipe.CopyToAsync([Console]::OpenStandardOutput())
                                     $finished = [Threading.Tasks.Task]::WhenAny([Threading.Tasks.Task[]] @($inputCopy, $outputCopy)).GetAwaiter().GetResult()
                                     $finished.GetAwaiter().GetResult()
                                 } finally {
                                     $pipe.Dispose()
                                 }
                                 """;

    private readonly AgentProviderInfo _provider;
    private readonly AgentByokSettings? _byok;
    private readonly string? _apiKey;
    private readonly Func<RegistryLocation, int, CancellationToken, RegistryProposal.ValuePage> _readValues;
    private readonly DirectoryInfo _workingDirectory;
    private readonly NamedPipeServerStream _pipe;
    private readonly string _pipeName = "Regedit.Agent." + Guid.NewGuid().ToString("N");
    private readonly Process _process;
    private readonly RegistryProposalMcp _tools;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Task _serve, _stderr;
    private readonly StringBuilder? _connectionDiagnostics;
    private string? _sessionId;
    private string? _notice;
    private int _requestId, _disposed;

    private static string MarketplaceNotice => AppStrings.AgentSession_CodexPluginRefreshFailed;

    internal AgentSessionOptions? Models { get; private set; }

    internal AgentSessionOptions? Efforts { get; private set; }

    internal AgentContextUsage? ContextUsage { get; private set; }

    internal string? Notice => this._provider.Id == AgentProvider.Codex ? CurrentCodexNotice(this._notice, this.Models) : this._notice;

    internal bool CanRequestContextReport { get; private set; }

    internal string? ContextReport { get; private set; }

    private AgentSessionOptions? Modes { get; set; }

    internal string? SessionId => this._sessionId;

    internal bool ResumedPreviousSession { get; private set; }

    internal Guid? ByokRevision => this._byok?.Revision;

    internal string LaunchId { get; }

    internal RegistryAgentSession(
        AgentProviderInfo provider,
        AgentLaunch launch,
        RegistryService registry,
        AgentByokSettings? byok,
        bool testConnection = false)
    {
        this._provider = provider;
        this._byok = byok;
        this._connectionDiagnostics = testConnection ? new StringBuilder() : null;
        this.LaunchId = launch.Identity;
        this._readValues = (key, offset, token) => RegistryProposal.ReadValuePage(registry, key, offset, token);
        this._tools = new RegistryProposalMcp(registry, this._readValues);
        this._workingDirectory = Directory.CreateTempSubdirectory("Regedit.Agent.");
        this._pipe = new NamedPipeServerStream(
            this._pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try
        {
            this._apiKey = ReadApiKey(byok);
            var start = provider.StartInfo(
                launch.Executable, this._workingDirectory.FullName, launch.UseNpx, byok, this._apiKey, launch.Arguments);
            this._process = Process.Start(start)
                            ?? throw new InvalidOperationException(string.Format(AppStrings.AgentSession_StartFailed, provider.Name));
        }
        catch
        {
            this._pipe.Dispose();
            this._lifetime.Dispose();
            DeleteEmptyDirectory(this._workingDirectory);
            throw;
        }

        this._process.StandardInput.AutoFlush = true;
        this._stderr = this._connectionDiagnostics is { } diagnostics
            ? this.ReadConnectionErrorsAsync(diagnostics)
            : this._process.StandardError.BaseStream.CopyToAsync(Stream.Null, this._lifetime.Token);
        this._serve = this._tools.ServeAsync(this._pipe, this._lifetime.Token);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref this._disposed, 1) != 0)
        {
            return;
        }

        this._lifetime.Cancel();
        this._pipe.Dispose();
        try
        {
            if (!this._process.HasExited)
            {
                this._process.Kill(entireProcessTree: true);
                await this._process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            }

            await Task.WhenAll(this._serve, this._stderr).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or InvalidOperationException or TimeoutException
                                       or System.ComponentModel.Win32Exception)
        {
        }
        finally
        {
            this._process.Dispose();
            this._lifetime.Dispose();
            DeleteEmptyDirectory(this._workingDirectory);
        }
    }

    internal bool MatchesSettings(AgentProviderSettings settings, AgentLaunch? launch) =>
        launch is not null
        && this.LaunchId == launch.Identity
        && (!launch.UseNpx || settings.UseManagedAdapter)
        && (this._provider.Id == AgentProvider.Custom || this.ByokRevision == settings.Byok?.Revision);

    internal async Task SetModelAsync(string modelId, CancellationToken token)
    {
        if (this.Models is not { } models)
        {
            throw new InvalidOperationException(string.Format(AppStrings.AgentSession_NoModelChoice, this._provider.Name));
        }

        // A provider can report its fallback before or during a rejected selection.
        this.Models = models with { CurrentId = null };
        try
        {
            await this.SetOptionAsync("model", modelId, token).ConfigureAwait(false);
        }
        catch (InvalidOperationException)
        {
            this.Models = this.Models with { CurrentId = null };
            throw;
        }
    }

    internal async Task ApplyInitialModelAsync(string? preferredModelId, AgentProviderSettings settings, CancellationToken token)
    {
        var confirmReportedModel = this._provider.Id == AgentProvider.Copilot;
        if (this.Models is not { } models)
        {
            return;
        }

        var configuredModel = confirmReportedModel ? this._byok?.Model : null;
        var model = configuredModel is null
            ? models.InitialModelToSet(preferredModelId, settings, confirmReportedModel)
            : models.Find(configuredModel);
        if (model is null)
        {
            if (configuredModel is not null)
            {
                this.Models = models with { CurrentId = null };
                throw new InvalidOperationException(AppStrings.AgentTest_CopilotModelMissing);
            }

            return;
        }

        await this.SetModelAsync(model.Id, token).ConfigureAwait(false);
    }

    internal Task SetEffortAsync(string effortId, CancellationToken token) => this.SetOptionAsync("thought_level", effortId, token);

    internal async Task ReadContextReportAsync(CancellationToken token)
    {
        if (this._sessionId is null || !this.CanRequestContextReport)
        {
            return;
        }

        const int reportLimit = 4096;
        var report = new StringBuilder();
        var result = await this.RequestAsync(
                "session/prompt",
                new JsonObject
                {
                    ["sessionId"] = this._sessionId,
                    ["prompt"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = RegistryAgentInstructions.ContextReport })
                }, token, chunk => report.Append(chunk.AsSpan(0, Math.Min(chunk.Length, reportLimit - report.Length))))
            .ConfigureAwait(false);
        this.ContextReport = result.GetProperty("stopReason").GetString() == "end_turn" && report.Length > 0
            ? report.ToString().Trim()
            : throw new InvalidOperationException(AppStrings.AgentSession_MissingContextReport);
    }

    private AgentSessionOptions? GetOption(string category) => category switch
    {
        "model" => this.Models,
        "thought_level" => this.Efforts,
        _ => this.Modes
    };

    private async Task SetOptionAsync(string category, string value, CancellationToken token)
    {
        if (this._sessionId is null || this.GetOption(category) is not { } option || option.Find(value) is null)
        {
            throw new InvalidOperationException(string.Format(AppStrings.AgentSession_OptionMissing, this._provider.Name));
        }

        var parameters = new JsonObject { ["sessionId"] = this._sessionId };
        if (option.LegacyMethod is { } method)
        {
            parameters[option.ConfigId] = value;
            await this.RequestAsync(method, parameters, token).ConfigureAwait(false);
            var selected = option with { CurrentId = value };
            if (category == "model")
            {
                this.Models = selected;
            }
            else
            {
                this.Modes = selected;
            }

            return;
        }

        parameters["configId"] = option.ConfigId;
        parameters["value"] = value;
        var result = await this.RequestAsync("session/set_config_option", parameters, token).ConfigureAwait(false);
        this.UpdateOptions(result);
        if (this.GetOption(category)?.CurrentId != value)
        {
            throw new InvalidOperationException(string.Format(AppStrings.AgentSession_OptionNotConfirmed, this._provider.Name));
        }
    }

    internal async
        Task<(RegistryProposal? Proposal, string? UnavailableModel, RegistryLocation[] References, AgentNoteDraft? NoteDraft,
            RegistryReadReport? ReadReport)> PromptAsync(
            RegistryLocation? target,
            string text,
            string sharedInstructions,
            string? agentInstructions,
            IReadOnlyList<AgentAttachment> attachments,
            bool allowFullRegistryRead,
            RegistryReadScope[] grantedScopes,
            Func<RegistryReadRequest, Task<RegistryReadDecision>>? requestRead,
            IReadOnlyList<KeyNote>? savedNotes,
            Action<string> onMessage,
            Action<RegistryReadReport, RegistryLocation[]> onInterruptedRead,
            CancellationToken token)
    {
        if (this._sessionId is null)
        {
            throw new InvalidOperationException(AppStrings.AgentChat_ConnectBeforeSending);
        }

        if (target is not null && !RegistryProposal.SupportsReadTarget(target))
        {
            throw new InvalidOperationException(AppStrings.AgentChat_ConnectWithKey);
        }

        if (this._provider.RestrictedMode is { } mode && this.Modes?.CurrentId != mode)
        {
            throw new InvalidOperationException(string.Format(AppStrings.AgentSession_ModeChanged, this._provider.Name));
        }

        try
        {
            this.ContextReport = null;
            this._notice = null;
            var attachedKeys = attachments.Where(item => item.Key is not null).ToArray();
            this._tools.BeginTurn(target, token, attachedKeys, savedNotes, allowFullRegistryRead, grantedScopes, requestRead);
            var prompt = RegistryAgentInstructions.BuildPrompt(
                text, sharedInstructions, agentInstructions, target, attachedKeys, savedNotes is not null, allowFullRegistryRead,
                requestRead is not null, grantedScopes);
            var content = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = prompt });
            foreach (var attachment in attachments.Where(attachment => !attachment.IncludeSubkeys))
            {
                var data = await attachment.ReadAsync(this._readValues, token).ConfigureAwait(false);
                content.Add(
                    (JsonNode)new JsonObject { ["type"] = "text", ["text"] = RegistryAgentInstructions.Attachment(attachment, data) });
            }

            // Some agents stream an execution failure as a normal reply.
            const int diagnosticLength = 1024;
            var diagnostic = new StringBuilder();
            var result = await this.RequestAsync(
                "session/prompt", new JsonObject { ["sessionId"] = this._sessionId, ["prompt"] = content }, token, chunk =>
                {
                    diagnostic.Append(chunk.AsSpan(0, Math.Min(chunk.Length, diagnosticLength - diagnostic.Length)));
                    onMessage(chunk);
                }).ConfigureAwait(false);

            token.ThrowIfCancellationRequested();
            var (proposal, references, noteDraft, readReport) = this._tools.EndTurn();
            if (result.GetProperty("stopReason").GetString() != "end_turn")
            {
                proposal = null;
                noteDraft = null;
            }

            return (proposal, proposal is null ? AgentSessionOptions.ReadUnavailableModel(diagnostic.ToString()) : null, references,
                noteDraft, readReport);
        }
        catch (UnavailableModelException ex)
        {
            onMessage(ex.Message);
            return (null, ex.ModelId, [], null, null);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
            try
            {
                await this.SendAsync(
                    new JsonObject
                    {
                        ["jsonrpc"] = "2.0",
                        ["method"] = "session/cancel",
                        ["params"] = new JsonObject { ["sessionId"] = this._sessionId }
                    }, cancel.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or InvalidOperationException)
            {
            }

            throw;
        }
        finally
        {
            var interrupted = this._tools.EndTurn();
            if (interrupted.ReadReport is { } partial)
            {
                onInterruptedRead(partial, interrupted.References);
            }
        }
    }

    internal async Task InitializeAsync(string? previousSessionId, CancellationToken token)
    {
        var useGateway = this._provider.Id == AgentProvider.Codex && this._byok is not null;
        var clientCapabilities = new JsonObject();
        if (this._provider.Id == AgentProvider.Codex)
        {
            clientCapabilities["session"] = new JsonObject { ["notices"] = new JsonObject() };
        }

        if (useGateway)
        {
            clientCapabilities["auth"] = new JsonObject { ["_meta"] = new JsonObject { ["gateway"] = true } };
        }

        var initialized = await this.RequestAsync(
                "initialize", new JsonObject { ["protocolVersion"] = 1, ["clientCapabilities"] = clientCapabilities }, token)
            .ConfigureAwait(false);
        if (initialized.GetProperty("protocolVersion").GetInt32() != 1)
        {
            throw new InvalidOperationException(string.Format(AppStrings.AgentSession_ProtocolMismatch, this._provider.Name));
        }

        if (useGateway && this._byok is { } byok)
        {
            await this.ConfigureCodexGatewayAsync(initialized, byok, token).ConfigureAwait(false);
        }

        var parameters = new JsonObject
        {
            ["cwd"] = this._workingDirectory.FullName,
            ["mcpServers"] = this._connectionDiagnostics is not null
                ? new JsonArray()
                : new JsonArray(
                    new JsonObject
                    {
                        ["name"] = RegistryProposalMcp.Name,
                        ["command"] = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"),
                        ["args"] = new JsonArray(
                            "-NoLogo", "-NoProfile", "-NonInteractive", "-WindowStyle", "Hidden", "-EncodedCommand",
                            Convert.ToBase64String(Encoding.Unicode.GetBytes(Relay))),
                        ["env"] = new JsonArray(new JsonObject { ["name"] = "REGEDIT_MCP_PIPE", ["value"] = this._pipeName })
                    })
        };
        if (!string.IsNullOrWhiteSpace(previousSessionId)
            && initialized.TryGetProperty("agentCapabilities", out var capabilities)
            && capabilities.ValueKind == JsonValueKind.Object
            && capabilities.TryGetProperty("loadSession", out var loadSession)
            && loadSession.ValueKind == JsonValueKind.True)
        {
            try
            {
                parameters["sessionId"] = previousSessionId;
                this._sessionId = previousSessionId;
                // Regedit restores the transcript and proposals locally. Let Copilot replay into the protocol only.
                var restored = await this.RequestAsync("session/load", parameters, token).ConfigureAwait(false);
                this.UpdateOptions(restored);
                this.ResumedPreviousSession = true;
            }
            catch (Exception ex) when (ex is RequestFailedException or UnavailableModelException)
            {
                parameters.Remove("sessionId");
                this._sessionId = null;
                this._notice = null;
                this.Models = null;
                this.Efforts = null;
                this.Modes = null;
            }
        }

        if (!this.ResumedPreviousSession)
        {
            var session = await this.RequestAsync("session/new", parameters, token).ConfigureAwait(false);
            this._sessionId = session.GetProperty("sessionId").GetString()
                              ?? throw new InvalidOperationException(
                                  string.Format(AppStrings.AgentSession_MissingSessionId, this._provider.Name));
            this.UpdateOptions(session);
        }

        if (this._provider.RestrictedMode is { } mode && this.Modes?.CurrentId != mode)
        {
            if (this.Modes?.Find(mode) is null)
            {
                throw new InvalidOperationException(string.Format(AppStrings.AgentSession_MissingMode, this._provider.Name, mode));
            }

            await this.SetOptionAsync("mode", mode, token).ConfigureAwait(false);
        }
    }

    private async Task ConfigureCodexGatewayAsync(JsonElement initialized, AgentByokSettings byok, CancellationToken token)
    {
        if (!initialized.TryGetProperty("authMethods", out var methods)
            || methods.ValueKind != JsonValueKind.Array
            || !methods.EnumerateArray().Any(method => AgentSessionOptions.ReadText(method, "id") == "gateway"))
        {
            throw new InvalidOperationException(AppStrings.AgentSession_CodexUnsupportedFeature);
        }

        var headers = new JsonObject();
        if (this._apiKey is { } apiKey)
        {
            headers["Authorization"] = $"Bearer {apiKey}";
        }

        await this.RequestAsync(
            "authenticate",
            new JsonObject
            {
                ["methodId"] = "gateway",
                ["_meta"] = new JsonObject
                {
                    ["gateway"] = new JsonObject
                    {
                        ["baseUrl"] = this._provider.GetApiEndpoint(byok).AbsoluteUri, ["headers"] = headers
                    }
                }
            }, token).ConfigureAwait(false);
    }

    private void UpdateOptions(JsonElement result)
    {
        this.Models = AgentSessionOptions.Read(result) ?? this.Models;
        this.Modes = AgentSessionOptions.Read(result, "mode") ?? this.Modes;
        if (result.ValueKind == JsonValueKind.Object && result.TryGetProperty("configOptions", out _))
        {
            this.Efforts = AgentSessionOptions.Read(result, "thought_level");
        }
    }

    private async Task<JsonElement> RequestAsync(
        string method,
        JsonObject parameters,
        CancellationToken token,
        Action<string>? onMessage = null)
    {
        var requestId = ++this._requestId;
        await this.SendAsync(
                new JsonObject { ["jsonrpc"] = "2.0", ["id"] = requestId, ["method"] = method, ["params"] = parameters }, token)
            .ConfigureAwait(false);

        while (await this._process.StandardOutput.ReadLineAsync(token).ConfigureAwait(false) is { } line)
        {
            using var document = JsonDocument.Parse(line);
            var message = document.RootElement;
            if (message.TryGetProperty("method", out var incomingMethod))
            {
                await this.HandleMessageAsync(message, incomingMethod.GetString(), onMessage, token).ConfigureAwait(false);
                continue;
            }

            if (!message.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.Number || id.GetInt32() != requestId)
            {
                continue;
            }

            if (message.TryGetProperty("error", out var error))
            {
                var providerMessage = error.GetProperty("message").GetString();
                if (providerMessage is not null && AgentSessionOptions.ReadUnavailableModel(providerMessage) is { } modelId)
                {
                    throw new UnavailableModelException(this.RedactApiKey(modelId), this.RedactApiKey(providerMessage));
                }

                if (error.GetProperty("code").GetInt32() == -32000)
                {
                    throw new AgentAuthenticationException(
                        this._byok is null
                            ? string.Format(AppStrings.AgentSession_SignInRequired, this._provider.Name, this._provider.Setup)
                            : string.Format(AppStrings.AgentSession_AuthenticationFailed, this._provider.Name));
                }

                var issue = ClassifyConnectionError(providerMessage ?? string.Empty);
                var detail = providerMessage is null ? AppStrings.AgentSession_UnknownError : this.RedactApiKey(providerMessage);
                throw new RequestFailedException(string.Format(AppStrings.AgentSession_Error, this._provider.Name, detail), issue);
            }

            return message.GetProperty("result").Clone();
        }

        if (this._connectionDiagnostics is not null)
        {
            // Read the final stderr messages before classifying a CLI that closed its ACP stream.
            try
            {
                await this._stderr.WaitAsync(TimeSpan.FromMilliseconds(250), token).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
            }
        }

        throw new IOException(
            this._byok is null
                ? string.Format(AppStrings.AgentSession_ConnectionClosed, this._provider.Name, this._provider.Setup)
                : string.Format(AppStrings.AgentSession_ApiConnectionClosed, this._provider.Name));
    }

    private string RedactApiKey(string text) => this._apiKey is { Length: > 0 } key
        ? text.Replace(key, this._connectionDiagnostics is null ? AppStrings.AgentSettings_APIKey : "***", StringComparison.Ordinal)
        : text;

    private static string? ReadApiKey(AgentByokSettings? byok)
    {
        try
        {
            return byok?.ProtectedKey is { } protectedKey ? AgentApiKeyProtection.Unprotect(protectedKey) : null;
        }
        catch (InvalidOperationException ex)
        {
            throw new AgentAuthenticationException(ex.Message, ex);
        }
    }

    private async Task HandleMessageAsync(JsonElement message, string? method, Action<string>? onMessage, CancellationToken token)
    {
        if (message.TryGetProperty("id", out var id))
        {
            var reply = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = JsonNode.Parse(id.GetRawText()) };
            if (method == "session/request_permission")
            {
                var choice = this._tools.HasActiveTurn ? ChooseRegeditToolPermission(message.GetProperty("params")) : null;
                reply["result"] = new JsonObject
                {
                    ["outcome"] = choice is { } optionId
                        ? new JsonObject { ["outcome"] = "selected", ["optionId"] = optionId }
                        : new JsonObject { ["outcome"] = "cancelled" }
                };
            }
            else
            {
                reply["error"] = new JsonObject { ["code"] = -32601, ["message"] = "Unsupported client method." };
            }

            await this.SendAsync(reply, token).ConfigureAwait(false);
        }
        else if (method == "session/update")
        {
            var parameters = message.GetProperty("params");
            if (parameters.GetProperty("sessionId").GetString() != this._sessionId)
            {
                return;
            }

            var update = parameters.GetProperty("update");
            switch (update.GetProperty("sessionUpdate").GetString())
            {
                case "config_option_update":
                    this.UpdateOptions(update);
                    break;
                case "usage_update" when AgentContextUsage.Read(update) is { } usage:
                    this.ContextUsage = usage;
                    break;
                case "available_commands_update" when this._provider.Id == AgentProvider.Copilot
                                                      && update.TryGetProperty("availableCommands", out var commands)
                                                      && commands.ValueKind == JsonValueKind.Array:
                    this.CanRequestContextReport = commands.EnumerateArray()
                        .Any(command => AgentSessionOptions.ReadText(command, "name") == "context");
                    break;
                case "notice" when AgentSessionOptions.ReadText(update, "title") is { } title:
                    this.RecordNotice(title);
                    break;
                case "agent_message_chunk" when update.TryGetProperty("content", out var content)
                                                && AgentSessionOptions.ReadText(content, "type") == "text"
                                                && AgentSessionOptions.ReadText(content, "text") is { } text:
                    {
                        if (this._provider.Id == AgentProvider.Codex && LegacyCodexNoticeTitle(text) is { } warning)
                        {
                            this.RecordNotice(warning);
                        }
                        else if (!text.StartsWith("Info: Disabled tools:", StringComparison.Ordinal))
                        {
                            onMessage?.Invoke(this.RedactApiKey(text));
                        }

                        break;
                    }
            }
        }
    }

    private void RecordNotice(string title)
    {
        if (this._connectionDiagnostics is { } diagnostics)
        {
            AppendConnectionDiagnostic(diagnostics, "\n" + this.RedactApiKey(title) + "\n");
            return;
        }

        this._notice = NoticeCaption(this.RedactApiKey(title)) ?? this._notice;
    }

    private static string? LegacyCodexNoticeTitle(string text)
    {
        const string prefix = "Warning: ";
        var warning = text.AsSpan().TrimStart();
        return warning.StartsWith(prefix + MarketplaceWarning, StringComparison.Ordinal)
               || warning.StartsWith(prefix + ModelResumeWarning, StringComparison.Ordinal)
            ? warning[prefix.Length..].ToString()
            : null;
    }

    internal static string? CurrentCodexNotice(string? notice, AgentSessionOptions? models)
    {
        if (notice is null || models?.Current is not { } current || !notice.StartsWith(ModelResumeWarning, StringComparison.Ordinal))
        {
            return notice;
        }

        const string separator = "` but is resuming with `";
        var end = notice.IndexOf(separator, ModelResumeWarning.Length, StringComparison.Ordinal);
        if (end <= ModelResumeWarning.Length)
        {
            return notice;
        }

        var recorded = notice[ModelResumeWarning.Length..end];
        var currentId = current.Id;
        // Legacy Codex adapters combine the model and effort as model[effort].
        var effortStart = currentId.IndexOf('[');
        if (models.LegacyMethod is not null && effortStart > 0 && currentId.EndsWith(']'))
        {
            currentId = currentId[..effortStart];
        }

        return currentId == recorded
            ? null
            : NoticeCaption(string.Format(AppStrings.AgentSession_ModelChanged, models.Find(recorded)?.Name ?? recorded, current.Name));
    }

    internal static string? NoticeCaption(string title)
    {
        var text = title.AsSpan().Trim();
        if (text.StartsWith(MarketplaceWarning, StringComparison.Ordinal))
        {
            return MarketplaceNotice;
        }

        var lineEnd = text.IndexOfAny('\r', '\n');
        var line = lineEnd < 0 ? text : text[..lineEnd].TrimEnd();
        const int maxLength = 240;
        return line.Length switch
        {
            0 => null,
            > maxLength => line[..(maxLength - 1)].ToString() + "…",
            _ => line.ToString()
        };
    }

    internal static string? ChooseRegeditToolPermission(JsonElement request)
    {
        if (!request.TryGetProperty("toolCall", out var tool) || !request.TryGetProperty("options", out var options))
        {
            return null;
        }

        var name = AgentSessionOptions.ReadText(tool, "name");
        if (name is null && tool.TryGetProperty("_meta", out var meta) && meta.TryGetProperty("claudeCode", out var claude))
        {
            name = AgentSessionOptions.ReadText(claude, "toolName");
        }

        if (!RegistryProposalMcp.IsRegeditTool(name))
        {
            return null;
        }

        foreach (var option in options.EnumerateArray())
        {
            if (AgentSessionOptions.ReadText(option, "kind") == "allow_once")
            {
                return AgentSessionOptions.ReadText(option, "optionId");
            }
        }

        return null;
    }

    private Task SendAsync(JsonObject request, CancellationToken token) =>
        this._process.StandardInput.WriteLineAsync(request.ToJsonString().AsMemory(), token);

    private static void DeleteEmptyDirectory(DirectoryInfo directory)
    {
        try
        {
            directory.Delete();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private sealed class UnavailableModelException(string modelId, string message) : InvalidOperationException(message)
    {
        internal string ModelId { get; } = modelId;
    }

    private sealed class RequestFailedException(string message, AgentConnectionIssue issue) : InvalidOperationException(message)
    {
        internal AgentConnectionIssue Issue { get; } = issue;
    }

    private sealed class AgentAuthenticationException(string message, Exception? inner = null) : InvalidOperationException(message, inner);
}

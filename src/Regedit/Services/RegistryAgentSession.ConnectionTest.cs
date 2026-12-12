// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.ComponentModel;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using JPSoftworks.Regedit.Core.Registry;

namespace JPSoftworks.Regedit.Services;

internal enum AgentConnectionIssue { None, Executable, Authentication, ApiEndpoint, Model, Reply }

internal sealed record AgentConnectionResult(AgentConnectionIssue Issue, string Title, string Message, AgentChoice[]? Choices = null);

internal sealed partial class RegistryAgentSession
{
    private const int ConnectionOutputLimit = 4096;

    internal static async Task<AgentConnectionResult> TestConnectionAsync(
        AgentProviderInfo provider,
        AgentProviderSettings settings,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var (launch, notice) = provider.ResolveLaunch(settings);
        if (launch is null)
        {
            return new(AgentConnectionIssue.Executable, "CLI or ACP adapter unavailable", notice ?? provider.Setup);
        }

        if (launch.UseNpx && !settings.UseManagedAdapter)
        {
            return new(
                AgentConnectionIssue.Executable, "ACP adapter setup required",
                $"{provider.Name} was detected. Use Set up adapter in Agent chat or enter the path to an installed ACP adapter here.");
        }

        var byok = provider.Id == AgentProvider.Custom ? null : settings.Byok;
        var requested = provider.Id == AgentProvider.Copilot && byok is not null ? byok.Model : settings.Model;
        if (byok is not null)
        {
            try
            {
                _ = provider.GetApiEndpoint(byok);
            }
            catch (ArgumentException error)
            {
                return new(AgentConnectionIssue.ApiEndpoint, "Check the API endpoint", error.Message);
            }

            if (provider.Id == AgentProvider.Copilot && (string.IsNullOrWhiteSpace(requested) || requested.Any(char.IsControl)))
            {
                return new(AgentConnectionIssue.Model, "API model required", "Enter the model ID your API endpoint expects.");
            }

            if (provider.Id == AgentProvider.Claude && byok.ProtectedKey is null)
            {
                return AuthenticationFailure(byok);
            }
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(launch.UseNpx ? 120 : 30));
        var stage = AgentConnectionIssue.Executable;
        RegistryAgentSession? session = null;
        var reply = new StringBuilder();
        try
        {
            session = new RegistryAgentSession(provider, launch, new RegistryService(followLinks: false), byok, testConnection: true);
            await session.InitializeAsync(null, timeout.Token).ConfigureAwait(false);

            stage = AgentConnectionIssue.Model;
            if (requested is not null && session.Models?.Find(requested) is null)
            {
                return ClassifyConnectionError(session.ConnectionDetails()) == AgentConnectionIssue.Authentication
                    ? AuthenticationFailure(byok)
                    : ModelFailure(session, requested);
            }

            await session.ApplyInitialModelAsync(null, settings, timeout.Token).ConfigureAwait(false);
            if (session.Models is { Current: null })
            {
                return ClassifyConnectionError(session.ConnectionDetails()) == AgentConnectionIssue.Authentication
                    ? AuthenticationFailure(byok)
                    : ModelFailure(session, requested ?? session.Models.CurrentId);
            }

            stage = AgentConnectionIssue.Reply;
            var result = await session.RequestAsync(
                    "session/prompt",
                    new JsonObject
                    {
                        ["sessionId"] = session._sessionId,
                        ["prompt"]
                            = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "Connection test. Reply with exactly OK." })
                    }, timeout.Token, chunk => reply.Append(chunk.AsSpan(0, Math.Min(chunk.Length, ConnectionOutputLimit - reply.Length))))
                .ConfigureAwait(false);

            var text = reply.ToString();
            if (AgentSessionOptions.ReadText(result, "stopReason") == "end_turn"
                && text.Trim().Trim('`', '*', '.', '"').Equals("OK", StringComparison.OrdinalIgnoreCase))
            {
                var model = session.Models?.Current?.Name;
                var label = model is null ? "The agent’s default model" : session.SafeModelLabel(model);
                var authentication = byok is not null ? " through the configured API endpoint" :
                    provider.Id == AgentProvider.Custom ? string.Empty : " using the CLI’s current credentials";
                return new(AgentConnectionIssue.None, "Connection works", $"{label} answered the test request{authentication}.");
            }

            var unavailable = AgentSessionOptions.ReadUnavailableModel(text);
            return DescribeConnectionFailure(
                byok, ClassifyConnectionError(text + "\n" + session.ConnectionDetails()), session, unavailable ?? requested);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            var details = session?.ConnectionDetails() ?? string.Empty;
            var issue = ClassifyConnectionError(details);
            return issue == AgentConnectionIssue.None
                ? new(
                    AgentConnectionIssue.Reply, "Connection test timed out",
                    stage == AgentConnectionIssue.Executable
                        ? "Check the CLI or ACP adapter, then test again."
                        : "Check that the provider is reachable, then test again.")
                : DescribeConnectionFailure(byok, issue, session, requested);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException
                                          or JsonException or KeyNotFoundException or Win32Exception)
        {
            var issue = error is AgentAuthenticationException ? AgentConnectionIssue.Authentication :
                error is UnavailableModelException ? AgentConnectionIssue.Model :
                ClassifyConnectionError(error.Message + "\n" + session?.ConnectionDetails());
            var unavailable = (error as UnavailableModelException)?.ModelId;
            return DescribeConnectionFailure(byok, issue == AgentConnectionIssue.None ? stage : issue, session, unavailable ?? requested);
        }
        finally
        {
            if (session is not null)
            {
                await session.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    private static AgentConnectionResult AuthenticationFailure(AgentByokSettings? byok) => byok is null
        ? new(AgentConnectionIssue.Authentication, "Sign-in required", "Sign in to the agent’s CLI, then test again.")
        : new(
            AgentConnectionIssue.Authentication, "API authentication failed",
            "Check the API key and its access to the configured endpoint, then test again.");

    private static AgentConnectionResult ModelFailure(RegistryAgentSession? session, string? requested)
    {
        var failed = requested ?? session?.Models?.CurrentId;
        var choices = session?.Models?.Choices
            .Where(choice =>
                choice.Id != failed
                && choice.Id.Length <= 128
                && !choice.Id.Any(char.IsControl)
                && session.RedactApiKey(choice.Id) == choice.Id)
            .Select(choice => new AgentChoice(choice.Id, session.SafeModelLabel(choice.Name))).ToArray();
        var message = failed is null
            ? "The agent didn’t confirm a usable model."
            : $"The agent couldn’t use “{session?.SafeModelLabel(failed) ?? failed}”.";
        message += choices is { Length: > 0 } ? " Choose a reported model and test again." : " Check the model ID and test again.";
        return new(AgentConnectionIssue.Model, "Model unavailable", message, choices);
    }

    private static AgentConnectionResult DescribeConnectionFailure(
        AgentByokSettings? byok,
        AgentConnectionIssue issue,
        RegistryAgentSession? session,
        string? requested) => issue switch
    {
        AgentConnectionIssue.Authentication => AuthenticationFailure(byok),
        AgentConnectionIssue.Model => ModelFailure(session, requested),
        AgentConnectionIssue.Executable => new(
            issue, "Couldn’t connect to the CLI or adapter",
            "Check the executable path and launch arguments. Use an up-to-date CLI or ACP adapter, then test again."),
        _ => new(
            AgentConnectionIssue.Reply, "The model didn’t complete the test",
            byok is null
                ? "Check the provider’s availability and test again."
                : "Check the API endpoint and provider availability, then test again.")
    };

    internal static AgentConnectionIssue ClassifyConnectionError(string details)
    {
        bool Contains(string text) => details.Contains(text, StringComparison.OrdinalIgnoreCase);
        if (Contains("authentication required")
            || Contains("authentication_error")
            || Contains("invalid_api_key")
            || Contains("invalid api key")
            || Contains("incorrect api key")
            || Contains("unauthorized")
            || Contains("HTTP 401")
            || Contains("status code 401")
            || Contains("not logged in")
            || Contains("not signed in")
            || Contains("not authenticated")
            || Contains("sign-in required")
            || Contains("login required")
            || Contains("please run /login"))
        {
            return AgentConnectionIssue.Authentication;
        }

        return AgentSessionOptions.ReadUnavailableModel(details) is not null
               || Contains("model_not_found")
               || Contains("unknown model")
               || Contains("model")
               && (Contains("does not exist")
                   || Contains("not available")
                   || Contains("not found")
                   || Contains("does not support")
                   || Contains("not supported")
                   || Contains("do not have access"))
            ? AgentConnectionIssue.Model
            : AgentConnectionIssue.None;
    }

    private string SafeModelLabel(string value) => NoticeCaption(this.RedactApiKey(value)) ?? "Model";

    private string ConnectionDetails()
    {
        if (this._connectionDiagnostics is not { } diagnostics)
        {
            return string.Empty;
        }

        lock (diagnostics)
        {
            return diagnostics.ToString() + "\n" + this._notice;
        }
    }

    private async Task ReadConnectionErrorsAsync(StringBuilder diagnostics)
    {
        var buffer = new char[1024];
        var stderr = this._process.StandardError;
        int count;
        while ((count = await stderr.ReadAsync(buffer.AsMemory(), this._lifetime.Token).ConfigureAwait(false)) > 0)
        {
            lock (diagnostics)
            {
                diagnostics.Append(buffer, 0, count);
                diagnostics.Remove(0, Math.Max(0, diagnostics.Length - ConnectionOutputLimit));
            }
        }
    }
}

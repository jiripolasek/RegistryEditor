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
            return new(AgentConnectionIssue.Executable, AppStrings.AgentTest_CLIOrACPAdapterUnavailable, notice ?? provider.Setup);
        }

        if (launch.UseNpx && !settings.UseManagedAdapter)
        {
            return new(
                AgentConnectionIssue.Executable, AppStrings.AgentTest_ACPAdapterSetupRequired,
                string.Format(AppStrings.AgentTest_AgentAdapterSetupRequired, provider.Name));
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
                return new(AgentConnectionIssue.ApiEndpoint, AppStrings.AgentTest_CheckTheAPIEndpoint, error.Message);
            }

            if (provider.Id == AgentProvider.Copilot && (string.IsNullOrWhiteSpace(requested) || requested.Any(char.IsControl)))
            {
                return new(
                    AgentConnectionIssue.Model, AppStrings.AgentTest_APIModelRequired, AppStrings.AgentSetup_ModelAndEndpointRequired);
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
                            = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = RegistryAgentInstructions.ConnectionTest })
                    }, timeout.Token, chunk => reply.Append(chunk.AsSpan(0, Math.Min(chunk.Length, ConnectionOutputLimit - reply.Length))))
                .ConfigureAwait(false);

            var text = reply.ToString();
            if (AgentSessionOptions.ReadText(result, "stopReason") == "end_turn"
                && text.Trim().Trim('`', '*', '.', '"').Equals(
                    RegistryAgentInstructions.ConnectionTestReply, StringComparison.OrdinalIgnoreCase))
            {
                var model = session.Models?.Current?.Name;
                var label = model is null ? AppStrings.AgentSettings_DefaultModelHint : session.SafeModelLabel(model);
                var authentication = byok is not null ? AppStrings.AgentTest_ThroughTheConfiguredAPIEndpoint :
                    provider.Id == AgentProvider.Custom ? string.Empty : AppStrings.AgentTest_UsingTheCLIsCurrentCredentials;
                return new(
                    AgentConnectionIssue.None, AppStrings.AgentTest_ConnectionWorks,
                    string.Format(AppStrings.AgentTest_Success, label, authentication));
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
                    AgentConnectionIssue.Reply, AppStrings.AgentTest_ConnectionTestTimedOut,
                    stage == AgentConnectionIssue.Executable ? AppStrings.AgentTest_CheckAdapter : AppStrings.AgentTest_CheckConnectivity)
                : DescribeConnectionFailure(byok, issue, session, requested);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException
                                          or JsonException or KeyNotFoundException or Win32Exception)
        {
            var issue = ClassifyConnectionError(error, session?.ConnectionDetails() ?? string.Empty);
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
        ? new(AgentConnectionIssue.Authentication, AppStrings.AgentTest_SignInRequired, AppStrings.AgentTest_SignInToCli)
        : new(AgentConnectionIssue.Authentication, AppStrings.AgentTest_APIAuthenticationFailed, AppStrings.AgentTest_CheckApiKey);

    private static AgentConnectionResult ModelFailure(RegistryAgentSession? session, string? requested)
    {
        var failed = requested ?? session?.Models?.CurrentId;
        var choices = session?.Models?.Choices
            .Where(choice =>
                choice.Id != failed
                && choice.Id.Length <= 128
                && !choice.Id.Any(char.IsControl)
                && (session._apiKey is not { Length: > 0 } key || !choice.Id.Contains(key, StringComparison.Ordinal)))
            .Select(choice => new AgentChoice(choice.Id, session.SafeModelLabel(choice.Name))).ToArray();
        var message = failed is null
            ? AppStrings.AgentTest_UnconfirmedModel
            : string.Format(AppStrings.AgentSession_ModelUnavailable, session?.SafeModelLabel(failed) ?? failed);
        message += choices is { Length: > 0 } ? AppStrings.AgentTest_ChooseReportedModel : AppStrings.AgentTest_CheckModelId;
        return new(AgentConnectionIssue.Model, AppStrings.AgentTest_ModelUnavailable, message, choices);
    }

    private static AgentConnectionResult DescribeConnectionFailure(
        AgentByokSettings? byok,
        AgentConnectionIssue issue,
        RegistryAgentSession? session,
        string? requested) => issue switch
    {
        AgentConnectionIssue.Authentication => AuthenticationFailure(byok),
        AgentConnectionIssue.Model => ModelFailure(session, requested),
        AgentConnectionIssue.Executable => new(issue, AppStrings.AgentTest_ConnectionFailed, AppStrings.AgentTest_CheckExecutable),
        _ => new(
            AgentConnectionIssue.Reply, AppStrings.AgentTest_Incomplete,
            byok is null ? AppStrings.AgentTest_CheckAvailability : AppStrings.AgentTest_CheckEndpoint)
    };

    internal static AgentConnectionIssue ClassifyConnectionError(Exception error, string diagnostics) => error switch
    {
        AgentAuthenticationException => AgentConnectionIssue.Authentication,
        UnavailableModelException => AgentConnectionIssue.Model,
        RequestFailedException { Issue: not AgentConnectionIssue.None } failure => failure.Issue,
        _ => ClassifyConnectionError(diagnostics)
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

    private string SafeModelLabel(string value) => NoticeCaption(this.RedactApiKey(value)) ?? AppStrings.AgentTest_Model;

    private string ConnectionDetails()
    {
        if (this._connectionDiagnostics is not { } diagnostics)
        {
            return string.Empty;
        }

        lock (diagnostics)
        {
            return diagnostics.ToString();
        }
    }

    private async Task ReadConnectionErrorsAsync(StringBuilder diagnostics)
    {
        var buffer = new char[1024];
        var stderr = this._process.StandardError;
        int count;
        while ((count = await stderr.ReadAsync(buffer.AsMemory(), this._lifetime.Token).ConfigureAwait(false)) > 0)
        {
            AppendConnectionDiagnostic(diagnostics, buffer.AsSpan(0, count));
        }
    }

    private static void AppendConnectionDiagnostic(StringBuilder diagnostics, ReadOnlySpan<char> text)
    {
        lock (diagnostics)
        {
            diagnostics.Append(text);
            diagnostics.Remove(0, Math.Max(0, diagnostics.Length - ConnectionOutputLimit));
        }
    }
}

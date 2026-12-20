// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.Text.Json;
using System.Text.Json.Nodes;
using JPSoftworks.Regedit.Core.Registry;
using JPSoftworks.Regedit.Services;

namespace JPSoftworks.Regedit.Tests.Application;

internal static class AgentSessionOptionsTests
{
    internal static async Task RunAsync(Action<bool, string> check)
    {
        CheckProviderDiscovery(check);
        await CheckModelRejectionAsync(check);
        using var session = JsonDocument.Parse(
            """
            { "configOptions": [
                { "id": "effort", "category": "thought_level", "type": "select", "currentValue": "medium", "options": [
                    { "value": "medium", "name": "Medium" }, { "value": "high", "name": "High" }
                ] },
                { "id": "model-picker", "category": "model", "type": "select", "currentValue": "retired", "options": [
                    { "name": "Available", "group": "recommended", "options": [
                        { "value": "auto", "name": "  ", "_meta": null },
                        { "value": "fast", "name": "Fast", "_meta": { "copilotEnablement": "enabled", "copilotUsage": "1x" } },
                        { "value": "disabled", "name": "Disabled", "_meta": { "copilotEnablement": "disabled" } }
                    ] }
                ] }
            ] }
            """);
        var models = AgentSessionOptions.Read(session.RootElement);
        check(
            models is { ConfigId: "model-picker", CurrentId: "retired", Current: null, Choices: [{ Id: "auto" }, { Id: "fast" }] },
            "The live model catalog keeps reported enabled choices in order and leaves a retired default unselected");
        check(models?.Find("fast")?.ToString() == "Fast (1x)", "The picker labels a model with its reported usage");
        var reported = models! with { CurrentId = "auto" };
        check(
            reported.Current is { Id: "auto", Name: "auto" },
            "A blank model name uses the model ID as the connection test label and keeps the selected model");
        var noDefaults = new AgentProviderSettings();
        check(
            reported.InitialModelToSet(null, noDefaults, confirmReportedModel: true)?.Id == "auto"
            && reported.InitialModelToSet("auto", noDefaults, confirmReportedModel: true)?.Id == "auto"
            && reported.InitialModelToSet("retired", noDefaults, confirmReportedModel: true)?.Id == "auto",
            "Copilot gets an explicit selection for the available model shown on startup");
        check(
            reported.InitialModelToSet("fast", noDefaults, confirmReportedModel: true)?.Id == "fast"
            && models?.InitialModelToSet(null, noDefaults, confirmReportedModel: true) is null,
            "An available preference takes priority and an unavailable reported model is never selected");
        check(
            reported.InitialModelToSet(null, noDefaults, confirmReportedModel: false) is null
            && reported.InitialModelToSet("auto", noDefaults, confirmReportedModel: false) is null
            && reported.InitialModelToSet("fast", noDefaults, confirmReportedModel: false)?.Id == "fast",
            "Other agents only receive an available model choice that differs from their reported one");
        var defaults = new AgentProviderSettings(Model: "auto", LastModelId: "fast");
        check(
            reported.InitialModelToSet("fast", defaults, confirmReportedModel: true)?.Id == "fast"
            && reported.InitialModelToSet(null, defaults, confirmReportedModel: true)?.Id == "auto"
            && reported.InitialModelToSet("retired", defaults with { Model = "disabled" }, confirmReportedModel: true)?.Id == "fast",
            "An available chat choice comes first, followed by the provider default and the last-used model");
        check(
            AgentSessionOptions.Read(session.RootElement, "thought_level") is { Current.Name: "Medium", Choices.Length: 2 },
            "The effort picker uses the reported values independently of the models");

        using var changed = JsonDocument.Parse(
            """
            { "configOptions": [
                { "id": "model", "type": "select", "currentValue": "fast", "options": [{ "value": "fast", "name": "Fast" }] }
            ] }
            """);
        check(AgentSessionOptions.Read(changed.RootElement)?.Current?.Name == "Fast", "The model picker uses the acknowledged choice");
        check(AgentSessionOptions.Read(default) is null, "An absent configuration leaves the CLI model in use");
        check(
            AgentSessionOptions.ReadUnavailableModel("Error: Execution failed: Model \"gpt-5.4\" is not available.\n") == "gpt-5.4",
            "A streaming CLI execution failure identifies the unavailable model");
        check(AgentSessionOptions.ReadUnavailableModel("I couldn't read that value.") is null, "Ordinary chat text keeps the active model");
        check(
            RegistryAgentSession.ClassifyConnectionError("Error: Execution failed: Model \"gpt-5.4\" is not available.")
            == AgentConnectionIssue.Model
            && RegistryAgentSession.ClassifyConnectionError("HTTP 404: model_not_found") == AgentConnectionIssue.Model,
            "Connection tests distinguish unavailable models from a broken CLI");
        check(
            RegistryAgentSession.ClassifyConnectionError("HTTP 401: invalid_api_key") == AgentConnectionIssue.Authentication
            && RegistryAgentSession.ClassifyConnectionError("Not logged in. Please run /login.") == AgentConnectionIssue.Authentication
            && RegistryAgentSession.ClassifyConnectionError("The provider closed its connection. Install the CLI and run copilot login.")
            == AgentConnectionIssue.None,
            "Connection tests classify authentication errors without treating general setup instructions as an auth failure");
        var displayError = new IOException("Model not found. Sign-in required.");
        check(
            RegistryAgentSession.ClassifyConnectionError(displayError, string.Empty) == AgentConnectionIssue.None
            && RegistryAgentSession.ClassifyConnectionError(displayError, "model_not_found") == AgentConnectionIssue.Model
            && RegistryAgentSession.ClassifyConnectionError(displayError, "HTTP 401") == AgentConnectionIssue.Authentication,
            "Connection tests ignore phrases in display errors and classify provider diagnostics");
        check(
            RegistryAgentSession.NoticeCaption("Codex could not update marketplace `fixture`: timed out.\rUpdating files: 100%")
            == "Codex couldn't refresh a plugin marketplace."
            && RegistryAgentSession.NoticeCaption("  Configuration warning  \r\nMore detail here.") == "Configuration warning"
            && RegistryAgentSession.NoticeCaption(new string('x', 500))?.Length == 240
            && RegistryAgentSession.NoticeCaption(" \r\n") is null,
            "Agent notices show a bounded caption without marketplace clone output");
        const string resumeWarning
            = "This session was recorded with model `gpt-6-luna` but is resuming with `gpt-6-2-astra`. Consider switching back.";
        var catalog = new AgentSessionOptions("model", "gpt-6-luna", [new("gpt-6-luna", "6 Luna"), new("gpt-6-2-astra", "6.2 Astra")]);
        var legacyCodex = new AgentSessionOptions(
            "modelId", "gpt-6-luna[max]", [new("gpt-6-luna[max]", "6 Luna · Max")], "session/set_model");
        check(
            RegistryAgentSession.CurrentCodexNotice(resumeWarning, catalog) is null
            && RegistryAgentSession.CurrentCodexNotice(resumeWarning, legacyCodex) is null,
            "Restoring the recorded Codex model clears a stale resume warning");
        check(
            RegistryAgentSession.CurrentCodexNotice(resumeWarning, catalog with { CurrentId = "gpt-6-2-astra" })
            == "This chat was recorded with 6 Luna. Codex is using 6.2 Astra."
            && RegistryAgentSession.CurrentCodexNotice(resumeWarning, catalog with { CurrentId = null }) == resumeWarning
            && RegistryAgentSession.CurrentCodexNotice("Configuration warning", catalog) == "Configuration warning",
            "Genuine mismatches and unrelated notices remain visible");

        using var legacy = JsonDocument.Parse(
            """
            { "models": { "currentModelId": "active", "availableModels": [{ "modelId": "active", "name": "Active" }] },
              "modes": { "currentModeId": "default", "availableModes": [{ "id": "plan", "name": "Plan" }] } }
            """);
        check(
            AgentSessionOptions.Read(legacy.RootElement) is { Current.Id: "active", LegacyMethod: "session/set_model" }
            && AgentSessionOptions.Read(legacy.RootElement, "mode") is { ConfigId: "modeId", LegacyMethod: "session/set_mode" },
            "Legacy ACP model and mode reports remain usable");

        using var regedit = JsonDocument.Parse(
            """
            { "toolCall": { "_meta": { "claudeCode": { "toolName": "mcp__regedit__submit_proposal" } } },
              "options": [{ "kind": "allow_always", "optionId": "always" }, { "kind": "allow_once", "optionId": "once" }] }
            """);
        using var external = JsonDocument.Parse(
            """
            { "toolCall": { "name": "shell", "title": "mcp__regedit__read_key" },
              "options": [{ "kind": "allow_once", "optionId": "once" }] }
            """);
        check(
            RegistryAgentSession.ChooseRegeditToolPermission(regedit.RootElement) == "once"
            && RegistryAgentSession.ChooseRegeditToolPermission(external.RootElement) is null,
            "ACP approvals grant only a one-time call to a Regedit tool");

        using var usage = JsonDocument.Parse("""{"used":53000,"size":200000,"cost":{"amount":0.045,"currency":"USD"}}""");
        using var missingUsage = JsonDocument.Parse("""{"used":0,"size":0}""");
        check(
            AgentContextUsage.Read(usage.RootElement) is { Used: 53000, Size: 200000, Percentage: 26.5, Cost: 0.045m, Currency: "USD" }
            && AgentContextUsage.Read(missingUsage.RootElement) is null,
            "The session uses provider-reported context counts and optional cost");
    }

    private static async Task CheckModelRejectionAsync(Action<bool, string> check)
    {
        var executable = Environment.ProcessPath!;
        var arguments = Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase)
            ? $"\"{typeof(AgentSessionOptionsTests).Assembly.Location}\" --model-selection-agent"
            : "--model-selection-agent";
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await using var agent = new RegistryAgentSession(
            AgentProviderInfo.Custom(Guid.NewGuid()), new AgentLaunch(executable, false, arguments),
            new RegistryService(followLinks: false), byok: null, testConnection: true);
        await agent.InitializeAsync(null, timeout.Token);
        check(agent.Models?.Current?.Id == "default", "The agent starts with its own default model");

        await ExpectRejectionAsync(
            agent.ApplyInitialModelAsync("rejected", new(), timeout.Token),
            "A rejected saved model leaves the picker available without selecting the agent default");
        await agent.SetModelAsync("alternate", timeout.Token);
        check(agent.Models?.Current?.Id == "alternate", "An explicit choice recovers the same session");
        await ExpectRejectionAsync(
            agent.SetModelAsync("mismatch", timeout.Token),
            "An agent confirming a different model leaves neither the previous model nor the fallback selected");

        async Task ExpectRejectionAsync(Task selection, string message)
        {
            try
            {
                await selection;
            }
            catch (InvalidOperationException)
            {
                check(agent.Models is { Current: null } models && models.Find("alternate") is not null, message);
                return;
            }

            check(false, message);
        }
    }

    internal static void RunModelAgent()
    {
        while (Console.ReadLine() is { } line)
        {
            using var request = JsonDocument.Parse(line);
            var root = request.RootElement;
            var method = root.GetProperty("method").GetString();
            var choice = method == "session/set_config_option" ? root.GetProperty("params").GetProperty("value").GetString() : null;
            var current = choice == "alternate" ? "alternate" : "default";
            var response = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = root.GetProperty("id").GetInt32() };
            response[choice == "rejected" ? "error" : "result"] = method == "initialize" ? new JsonObject { ["protocolVersion"] = 1 } :
                choice == "rejected" ? new JsonObject { ["code"] = -32602, ["message"] = "Model rejected" } : JsonNode.Parse(
                    $$"""
                      { "sessionId":"fixture", "configOptions":[
                          { "id":"model", "type":"select", "currentValue":"{{current}}", "options":[
                              { "value":"default" }, { "value":"alternate" }, { "value":"rejected" }, { "value":"mismatch" } ] } ] }
                      """);
            Console.WriteLine(response.ToJsonString());
        }
    }

    private static void CheckProviderDiscovery(Action<bool, string> check)
    {
        var folder = Directory.CreateTempSubdirectory("Regedit.AgentDiscovery.");
        try
        {
            var claude = AgentProviderInfo.For(AgentProvider.Claude);
            var codex = AgentProviderInfo.For(AgentProvider.Codex);
            var copilot = AgentProviderInfo.For(AgentProvider.Copilot);
            string[] search = [folder.FullName];
            var npx = Path.Combine(folder.FullName, "npx.cmd");
            File.WriteAllText(npx, string.Empty);
            check(claude.FindLaunch(null, search) is { Executable: null, UseNpx: false }, "Node alone does not detect Claude Code");

            File.WriteAllText(Path.Combine(folder.FullName, "claude.exe"), string.Empty);
            check(
                claude.FindLaunch(null, []) is { Executable: null, UseNpx: false }
                && claude.FindLaunch(null, search) is { Executable: not null, UseNpx: true, Notice: not null } launch
                && launch.Executable == npx, "A native Claude install offers managed ACP setup");
            File.Delete(npx);
            check(
                claude.FindLaunch(null, search) is { Executable: null, Notice: { } notice } && notice.Contains("Node.js"),
                "A detected agent without npx gives a setup hint");
            File.WriteAllText(npx, string.Empty);

            File.WriteAllText(Path.Combine(folder.FullName, "codex.cmd"), string.Empty);
            check(codex.FindLaunch(null, search) is { UseNpx: true }, "A native Codex npm shim is detected as well");
            var start = claude.StartInfo(npx, folder.FullName, useNpx: true);
            check(
                start.FileName.EndsWith("cmd.exe", StringComparison.OrdinalIgnoreCase)
                && start.Arguments == $"/d /s /v:off /c \"\"{npx}\" --yes --prefer-offline @agentclientprotocol/claude-agent-acp@0.65.0\""
                && start.RedirectStandardInput
                && start.RedirectStandardOutput
                && start.Environment["CLAUDE_AGENT_ACP_PROTOCOL"] == "v1",
                "The Windows npm shim uses the pinned Claude adapter, ACP v1, and redirected streams");
            check(
                codex.StartInfo(npx, folder.FullName, useNpx: true).Environment["INITIAL_AGENT_MODE"] == "read-only",
                "The npm adapter retains Codex's read-only mode");

            var installed = Path.Combine(folder.FullName, "claude-agent-acp.cmd");
            var configured = Path.Combine(folder.FullName, "portable adapter.exe");
            var direct = Path.Combine(folder.FullName, "copilot.exe");
            File.WriteAllText(installed, string.Empty);
            File.WriteAllText(configured, string.Empty);
            File.WriteAllText(direct, string.Empty);
            check(
                claude.FindLaunch(null, search) == (installed, false, null)
                && claude.FindLaunch(configured, search) == (configured, false, null)
                && claude.FindLaunch(configured + ".missing", search) is { Executable: null, UseNpx: false },
                "Installed adapters and explicit settings take precedence over managed setup");
            check(
                copilot.FindLaunch(null, search) == (direct, false, null)
                && copilot.StartInfo(direct, folder.FullName, useNpx: false).ArgumentList.Contains("--acp"),
                "Copilot connects directly in ACP mode");
            var defaultLaunch = copilot.ResolveLaunch(new AgentProviderSettings(Executable: direct)).Launch;
            var changedLaunch = copilot.ResolveLaunch(new AgentProviderSettings(Executable: configured)).Launch;
            check(
                defaultLaunch?.Executable == direct
                && changedLaunch?.Executable == configured
                && defaultLaunch.Identity != changedLaunch.Identity,
                "A built-in provider gets a different launch identity when its configured executable changes");

            var custom = AgentProviderInfo.Custom(Guid.NewGuid(), "Test agent");
            const string customArguments = "--acp --profile \"two words\"";
            custom.ValidateCustomSettings(new AgentProviderSettings(Executable: configured, Name: custom.Name, Arguments: customArguments));
            var customStart = custom.StartInfo(configured, folder.FullName, useNpx: false, arguments: customArguments);
            check(
                custom.FindLaunch(null, search).Executable is null
                && custom.FindLaunch(configured, search) == (configured, false, null)
                && customStart.FileName == configured
                && customStart.Arguments == customArguments
                && customStart.ArgumentList.Count == 0
                && !customStart.UseShellExecute
                && customStart.RedirectStandardInput
                && customStart.RedirectStandardOutput,
                "A custom ACP executable receives its configured arguments directly over redirected streams");
            try
            {
                custom.StartInfo(installed, folder.FullName, useNpx: false, arguments: customArguments);
                check(false, "Custom launch arguments do not go through a command shim");
            }
            catch (ArgumentException)
            {
                check(true, "Custom launch arguments do not go through a command shim");
            }

            const string apiKey = "regedit-byok-fixture-key";
            var byok = new AgentByokSettings(Guid.NewGuid(), "http://127.0.0.1:8000/v1", "fixture-model");
            var copilotByok = copilot.StartInfo(direct, folder.FullName, useNpx: false, byok, apiKey);
            check(
                copilotByok.Environment["COPILOT_MODEL"] == byok.Model
                && copilotByok.Environment["COPILOT_PROVIDER_BASE_URL"] == byok.BaseUrl
                && copilotByok.Environment["COPILOT_PROVIDER_API_KEY"] == apiKey
                && copilotByok.Environment["COPILOT_OFFLINE"] == "true"
                && copilotByok.ArgumentList.All(argument => !argument.Contains(apiKey, StringComparison.Ordinal)),
                "Copilot starts the configured BYOK model with its credential in the child environment");
            var localCopilot = copilot.StartInfo(direct, folder.FullName, useNpx: false, byok);
            check(
                !localCopilot.Environment.ContainsKey("COPILOT_PROVIDER_API_KEY")
                && !localCopilot.Environment.ContainsKey("COPILOT_PROVIDER_BEARER_TOKEN")
                && localCopilot.Environment["COPILOT_PROVIDER_WIRE_API"] == "completions"
                && copilot.StartInfo(direct, folder.FullName, useNpx: false, byok with { UseResponsesApi = true })
                    .Environment["COPILOT_PROVIDER_WIRE_API"]
                == "responses", "A keyless Copilot endpoint does not inherit legacy provider credentials");
            var claudeByok = claude.StartInfo(configured, folder.FullName, useNpx: false, byok, apiKey);
            check(
                claudeByok.Environment["ANTHROPIC_API_KEY"] == apiKey
                && claudeByok.Environment["ANTHROPIC_BASE_URL"] == byok.BaseUrl
                && !claudeByok.Environment.ContainsKey("ANTHROPIC_AUTH_TOKEN"),
                "Claude Code uses the configured Anthropic API key and endpoint");
            var codexByok = codex.StartInfo(configured, folder.FullName, useNpx: false, byok, apiKey);
            check(
                codexByok.Environment["INITIAL_AGENT_MODE"] == "read-only"
                && !codexByok.Environment.Values.Contains(apiKey)
                && !codexByok.Environment.ContainsKey("APP_SERVER_LOGS"),
                "Codex keeps its restricted mode and reserves the API key for the ACP gateway request");
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }
}

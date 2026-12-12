// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace JPSoftworks.Regedit.Services;

internal enum AgentProvider { Copilot, Codex, Claude, Custom }

internal sealed record AgentProviderSettings(
    string? Executable = null,
    string? Model = null,
    string? Effort = null,
    bool UseManagedAdapter = false,
    string? LastModelId = null,
    AgentByokSettings? Byok = null,
    string? Name = null,
    string? Arguments = null,
    string? Instructions = null);

internal sealed record AgentByokSettings(
    Guid Revision,
    string? BaseUrl = null,
    string? Model = null,
    string? ProtectedKey = null,
    bool UseResponsesApi = false);

internal sealed class AgentLaunch(string executable, bool useNpx, string? arguments)
{
    internal string Executable { get; } = executable;

    internal bool UseNpx { get; } = useNpx;

    internal string? Arguments { get; } = arguments;

    // Chat history can identify the previous launch without storing its path or command-line arguments.
    // Preserve path casing because Windows directories can be case-sensitive.
    internal string Identity { get; }
        = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{Path.GetFullPath(executable)}\0{useNpx}\0{arguments}")));
}

internal sealed record AgentProviderInfo(
    AgentProvider Id,
    string Name,
    string Command,
    string Setup,
    string? RestrictedMode = null,
    string? NativeCommand = null,
    string? AdapterPackage = null,
    Guid? CustomId = null)
{
    internal static AgentProviderInfo[] All { get; } =
    [
        new(
            AgentProvider.Copilot, "GitHub Copilot", "copilot",
            "Install GitHub Copilot CLI and run copilot login, or set the path to your existing installation in Settings → Agents."),
        new(
            AgentProvider.Codex, "Codex", "codex-acp",
            "Install Codex and sign in, or set the path to an installed ACP adapter in Settings → Agents.", "read-only", "codex",
            "@agentclientprotocol/codex-acp@1.1.13"),
        new(
            AgentProvider.Claude, "Claude Code", "claude-agent-acp",
            "Install Claude Code and sign in, or set the path to an installed ACP adapter in Settings → Agents.", "plan", "claude",
            "@agentclientprotocol/claude-agent-acp@0.65.0")
    ];

    internal string SettingsFileName => this.CustomId is { } id ? $"CustomAgent-{id:N}.settings" : $"{this.Id}.settings";

    internal string DefaultApiBaseUrl => this.Id == AgentProvider.Claude ? "https://api.anthropic.com" : "https://api.openai.com/v1";

    internal static AgentProviderInfo For(AgentProvider provider) => All.First(info => info.Id == provider);

    internal static AgentProviderInfo Custom(Guid id, string name = "Custom agent") =>
        new(AgentProvider.Custom, name, string.Empty, "Configure this ACP agent in Settings → Agents.", CustomId: id);

    internal bool IsSameAgent(AgentProviderInfo other) => this.Id == other.Id && this.CustomId == other.CustomId;

    public override string ToString() => this.Name;

    internal Uri GetApiEndpoint(AgentByokSettings byok)
    {
        var url = byok.BaseUrl ?? this.DefaultApiBaseUrl;
        if (url.Any(char.IsControl)
            || !Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttps && (uri.Scheme != Uri.UriSchemeHttp || !uri.IsLoopback))
            || uri.Host.Length == 0
            || uri.UserInfo.Length > 0
            || uri.Query.Length > 0
            || uri.Fragment.Length > 0)
        {
            throw new ArgumentException("Enter an HTTPS API base URL or an HTTP loopback URL, without credentials or a query string.");
        }

        return uri;
    }

    internal void ValidateByok(AgentByokSettings byok, bool hasKey)
    {
        _ = this.GetApiEndpoint(byok);
        if (this.Id == AgentProvider.Copilot && (string.IsNullOrWhiteSpace(byok.Model) || byok.Model.Any(char.IsControl)))
        {
            throw new ArgumentException("Enter the model ID your API endpoint expects.");
        }

        if (this.Id == AgentProvider.Claude && !hasKey)
        {
            throw new ArgumentException("Enter an Anthropic API key.");
        }
    }

    internal (string? Executable, bool UseNpx, string? Notice) FindLaunch(
        string? configuredPath,
        IEnumerable<string>? searchDirectories = null)
    {
        if (configuredPath is { Length: > 0 })
        {
            return this.IsExecutablePath(configuredPath)
                ? (configuredPath, false, null)
                : (null, false, $"Set the path to an installed {this.Name} executable in Settings → Agents.");
        }

        if (this.Id == AgentProvider.Custom)
        {
            return (null, false, this.Setup);
        }

        searchDirectories ??= SearchDirectories();
        if (this.FindCommand(this.Command, searchDirectories) is { } executable)
        {
            return (executable, false, null);
        }

        if (this.NativeCommand is { } native && this.FindCommand(native, searchDirectories) is not null)
        {
            return this.FindCommand("npx", searchDirectories) is { } npx
                ? (npx, true, $"{this.Name} detected. Set up its ACP adapter to connect. The first connection may download it using npm.")
                : (null, false, $"{this.Name} detected. Install Node.js for adapter setup or set the adapter path in Settings → Agents.");
        }

        return (null, false, this.Setup);
    }

    internal (AgentLaunch? Launch, string? Notice) ResolveLaunch(AgentProviderSettings settings)
    {
        if (this.Id == AgentProvider.Custom && string.IsNullOrWhiteSpace(settings.Name))
        {
            return (null, this.Setup);
        }

        var (executable, useNpx, notice) = this.FindLaunch(settings.Executable);
        return (
            executable is null ? null : new AgentLaunch(executable, useNpx, this.Id == AgentProvider.Custom ? settings.Arguments : null),
            notice);
    }

    internal ProcessStartInfo StartInfo(
        string executable,
        string workingDirectory,
        bool useNpx,
        AgentByokSettings? byok = null,
        string? apiKey = null,
        string? arguments = null)
    {
        if (!this.IsExecutablePath(executable))
        {
            throw new FileNotFoundException($"Choose an installed {this.Name} executable.");
        }

        var package = useNpx ? this.AdapterPackage ?? throw new InvalidOperationException("This provider has no npm adapter.") : null;
        var shim = Path.GetExtension(executable).Equals(".cmd", StringComparison.OrdinalIgnoreCase);
        if (this.Id == AgentProvider.Custom)
        {
            ValidateCustomArguments(executable, arguments);
        }

        var start = new ProcessStartInfo(shim ? Path.Combine(Environment.SystemDirectory, "cmd.exe") : executable)
        {
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8
        };

        if (shim)
        {
            // Only the validated shim path and fixed npm arguments go through cmd.exe.
            var adapterArguments = package is null ? string.Empty : $" --yes --prefer-offline {package}";
            start.Arguments = $"/d /s /v:off /c \"\"{executable}\"{adapterArguments}\"";
        }
        else if (package is not null)
        {
            start.ArgumentList.Add("--yes");
            start.ArgumentList.Add("--prefer-offline");
            start.ArgumentList.Add(package);
        }

        switch (this.Id)
        {
            case AgentProvider.Copilot:
                foreach (var argument in new[]
                         {
                             "--acp", "--stdio", "--no-auto-update", "--no-custom-instructions", "--disable-builtin-mcps",
                             "--sync-session=off", "--available-tools=" + RegistryProposalMcp.CopilotToolNames,
                             "--allow-tool=" + RegistryProposalMcp.ToolPermissions
                         })
                {
                    start.ArgumentList.Add(argument);
                }

                break;
            case AgentProvider.Codex:
                start.Environment["INITIAL_AGENT_MODE"] = "read-only";
                start.Environment["CODEX_CONFIG"] = """
                                                    {"approval_policy":"never","web_search":"disabled","features":{"shell_tool":false,"unified_exec":false,"hooks":false,"plugins":false}}
                                                    """;
                break;
            case AgentProvider.Claude:
                start.Environment["CLAUDE_AGENT_ACP_PROTOCOL"] = "v1";
                break;
            case AgentProvider.Custom when !shim:
                start.Arguments = arguments ?? string.Empty;
                break;
        }

        if (byok is not null)
        {
            this.ValidateByok(byok, apiKey is not null);
            this.ConfigureByok(start, byok, apiKey);
        }

        return start;
    }

    internal void ValidateCustomSettings(AgentProviderSettings settings)
    {
        if (string.IsNullOrWhiteSpace(settings.Name) || settings.Name.Any(char.IsControl))
        {
            throw new ArgumentException("Enter a name for the agent.");
        }

        if (settings.Executable is not { } executable || !this.IsExecutablePath(executable))
        {
            throw new ArgumentException("Enter the full path to an installed ACP executable (.exe or .cmd).");
        }

        ValidateCustomArguments(executable, settings.Arguments);
    }

    private static void ValidateCustomArguments(string executable, string? arguments)
    {
        if (arguments?.Any(character => char.IsControl(character) && character != '\t') == true)
        {
            throw new ArgumentException("Enter the launch arguments on one line.");
        }

        if (!string.IsNullOrWhiteSpace(arguments) && Path.GetExtension(executable).Equals(".cmd", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("To pass launch arguments, choose the executable that runs the .cmd adapter.");
        }
    }

    private void ConfigureByok(ProcessStartInfo start, AgentByokSettings byok, string? apiKey)
    {
        var environment = start.Environment;
        switch (this.Id)
        {
            case AgentProvider.Copilot:
                // Inherited helpers and provider files can override the explicitly selected endpoint and credentials.
                foreach (var name in environment.Keys
                             .Where(name => name.StartsWith("COPILOT_PROVIDER_", StringComparison.OrdinalIgnoreCase)).ToArray())
                {
                    environment.Remove(name);
                }

                environment.Remove("COPILOT_PROVIDERS_CONFIG");
                environment["COPILOT_OFFLINE"] = "true";
                environment["COPILOT_PROVIDER_TYPE"] = "openai";
                environment["COPILOT_PROVIDER_BASE_URL"] = this.GetApiEndpoint(byok).AbsoluteUri;
                environment["COPILOT_PROVIDER_WIRE_API"] = byok.UseResponsesApi ? "responses" : "completions";
                environment["COPILOT_MODEL"] = byok.Model;
                if (apiKey is not null)
                {
                    environment["COPILOT_PROVIDER_API_KEY"] = apiKey;
                }

                break;
            case AgentProvider.Codex:
                // The ACP gateway sends credentials to the app server. Its wire log can include request bodies.
                environment.Remove("APP_SERVER_LOGS");
                break;
            case AgentProvider.Claude:
                environment.Remove("ANTHROPIC_AUTH_TOKEN");
                environment.Remove("ANTHROPIC_CUSTOM_HEADERS");
                environment.Remove("CLAUDE_CODE_USE_BEDROCK");
                environment.Remove("CLAUDE_CODE_USE_VERTEX");
                environment.Remove("CLAUDE_CODE_USE_FOUNDRY");
                environment["ANTHROPIC_BASE_URL"] = this.GetApiEndpoint(byok).AbsoluteUri.TrimEnd('/');
                environment["ANTHROPIC_API_KEY"] = apiKey;
                break;
        }
    }

    private static IEnumerable<string> SearchDirectories()
    {
        yield return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WinGet", "Links");
        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator))
        {
            yield return directory;
        }

        yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm");
        yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin");
        yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "nodejs");
    }

    private string? FindCommand(string command, IEnumerable<string> directories)
    {
        foreach (var entry in directories)
        {
            var directory = entry.Trim().Trim('"');
            if (!Path.IsPathFullyQualified(directory))
            {
                continue;
            }

            var executable = Path.Combine(directory, command + ".exe");
            if (this.IsExecutablePath(executable))
            {
                return executable;
            }

            var shim = Path.ChangeExtension(executable, ".cmd");
            if (this.Id != AgentProvider.Copilot && this.IsExecutablePath(shim))
            {
                return shim;
            }
        }

        return null;
    }

    internal bool IsExecutablePath(string path)
    {
        var extension = Path.GetExtension(path);
        return Path.IsPathFullyQualified(path)
               && File.Exists(path)
               && !path.Any(char.IsControl)
               && !path.Contains('"')
               && (extension.Equals(".exe", StringComparison.OrdinalIgnoreCase)
                   || this.Id != AgentProvider.Copilot
                   && extension.Equals(".cmd", StringComparison.OrdinalIgnoreCase)
                   && !path.Contains('%'));
    }
}

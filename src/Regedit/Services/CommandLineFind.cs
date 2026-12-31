// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.Text.Json;
using System.Text.Json.Serialization;
using JPSoftworks.Regedit.Core.Registry;
using JPSoftworks.Regedit.Core.Search;
using Microsoft.Win32;

namespace JPSoftworks.Regedit.Services;

internal sealed record CommandLineFind(RegistryLaunchTarget Target, string Format)
{
    internal const string Usage = "regedit2 find <path> <query> [--32 | --64] [--format text|json|links]";

    internal SavedSearch Search => this.Target.Search!;

    internal static CommandLineFind Parse(ReadOnlySpan<string> arguments)
    {
        if (arguments.Length < 2 || arguments[0].StartsWith("--", StringComparison.Ordinal))
        {
            throw new ArgumentException(Usage);
        }

        // Reuse the editor's view selection, link parsing, scope and query validation.
        var launch = new List<string> { arguments[0], "--search=" + arguments[1] };
        string? format = null;
        for (var index = 2; index < arguments.Length; index++)
        {
            var option = arguments[index];
            if (option is "--32" or "--64")
            {
                launch.Add(option);
            }
            else if (format is null && option == "--format" && index + 1 < arguments.Length)
            {
                format = arguments[++index];
            }
            else if (format is null && option.StartsWith("--format=", StringComparison.Ordinal))
            {
                format = option["--format=".Length..];
            }
            else
            {
                throw new ArgumentException(Usage);
            }
        }

        if (format is not (null or "text" or "json" or "links"))
        {
            throw new ArgumentException(Usage);
        }

        var target = RegistryLaunch.ParseArguments(launch.ToArray()).Single();
        if (format == "links" && target.Location.Machine is not null)
        {
            throw new ArgumentException(AppStrings.CommandLine_FindLinks);
        }

        return new CommandLineFind(target, format ?? "text");
    }

    internal async Task<CommandLineExitCode> RunAsync(
        RegistrySearchRunner runner, TextWriter output, TextWriter error, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!this.Target.Location.IsComputer)
        {
            try
            {
                // Activity searches can read history without ever opening the requested key.
                runner.CheckRoot(this.Target.Location);
            }
            catch (FileNotFoundException ex)
            {
                error.WriteLine(ex.Message);
                return CommandLineExitCode.InvalidArguments;
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException)
            {
                // Let the search report inaccessible keys along with any partial results.
            }
        }

        var result = await runner.FindAsync(this.Search, null, token).ConfigureAwait(false);
        return this.WriteResults(result, output, error, token);
    }

    internal CommandLineExitCode WriteResults(
        RegistrySearchResults result, TextWriter output, TextWriter error, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var skippedLinks = false;
        if (this.Format == "json")
        {
            output.Write("[");
        }

        for (var index = 0; index < result.Matches.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            var match = result.Matches[index];
            switch (this.Format)
            {
                case "json":
                    var row = new FindRow(
                        match.MalformedKey?.DisplayPath ?? match.Location.Address,
                        match.Location.View == RegistryView.Registry32 ? 32 : 64,
                        match.ValueName, match.MatchedText);
                    if (index != 0)
                    {
                        output.WriteLine(",");
                    }

                    output.Write(JsonSerializer.Serialize(row, FindJsonContext.Default.FindRow));
                    break;
                case "links":
                    if (match.CanNavigate && RegistryLaunch.FormatUri(match.Location, match.ValueName) is { } link)
                    {
                        output.WriteLine(link);
                    }
                    else
                    {
                        skippedLinks = true;
                    }

                    break;
                default:
                    output.Write(match.AnomalyDisplayPath);
                    if (match.ValueName is not null)
                    {
                        output.Write("\t");
                        output.Write(match.AnomalyDisplayName);
                    }

                    output.WriteLine();
                    break;
            }
        }

        if (this.Format == "json")
        {
            output.WriteLine("]");
        }

        var status = CommandLineExitCode.Success;
        void Warn(bool condition, string message)
        {
            if (condition)
            {
                error.WriteLine(message);
                status = CommandLineExitCode.Incomplete;
            }
        }

        Warn(skippedLinks, AppStrings.CommandLine_FindLinks);
        Warn(result.Truncated, AppStrings.SearchResults_MatchLimit);
        Warn(result.SkippedKeys > 0, string.Format(AppStrings.SearchResults_SkippedInaccessibleKeyCount, result.SkippedKeys));
        Warn(result.SkippedKeyNameBranches > 0, string.Format(
            result.SkippedKeyNameBranches == 1 ? AppStrings.AnomalyScan_IncompleteBranchCheckSingular
                : AppStrings.AnomalyScan_IncompleteBranchCheckPlural, result.SkippedKeyNameBranches));
        Warn(result.SkippedJournalEntries > 0, string.Format(
            AppStrings.SearchResults_SkippedUnreadableJournalCount, result.SkippedJournalEntries).TrimEnd(' ', '·'));
        Warn(result.SkippedUnknownTimestamps > 0, string.Format(
            AppStrings.SearchResults_SkippedMissingTimestampCount, result.SkippedUnknownTimestamps).TrimEnd(' ', '·'));
        return status;
    }
}

internal sealed record FindRow(string Path, int View, string? ValueName, string Match);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(FindRow))]
internal sealed partial class FindJsonContext : JsonSerializerContext;

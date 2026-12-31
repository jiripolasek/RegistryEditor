// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.Text.Json;
using JPSoftworks.Regedit.Core.Registry;
using JPSoftworks.Regedit.Core.Search;
using JPSoftworks.Regedit.Services;
using Microsoft.Win32;

namespace JPSoftworks.Regedit.Tests.Application;

internal static class CommandLineFindTests
{
    internal static void Run(Action<bool, string> check)
    {
        const string address = @"HKCU\Software\Žluťoučký kůň";
        const string query = "proxy match:names";
        var location = RegistryLocation.Parse(address, RegistryView.Registry32);
        var text = CommandLineFind.Parse([address, query, "--32"]);
        var json = CommandLineFind.Parse([address, query, "--format", "json", "--32"]);
        var links = CommandLineFind.Parse([RegistryLaunch.FormatUri(location)!, query, "--64", "--format=links"]);
        var gui = RegistryLaunch.ParseArguments([address, "--search", query, "--32"]).Single().Search!;
        foreach (var command in new[] { text, json, links })
        {
            check(command.Search.Roots.SequenceEqual(gui.Roots) && command.Search.Options == gui.Options,
                "Console and editor searches use the same scope, view and query semantics for " + command.Format);
        }

        check(CommandLineFind.Parse(["Computer", "activity:inspected within:7d"]).Search is
                { Roots.Length: 5, Options.Activity: SearchActivity.Inspected },
            "Inspection searches use the editor's Computer scope");
        check(CommandLineFind.Parse([@"\\server\HKLM\Software", "modified:24h", "--format", "text"]).Search is
                { Roots: [{ Machine: "server", View: RegistryView.Registry64 }], Options.KeyModified: not null },
            "Text searches accept remote keys and modification filters");
        foreach (var literal in new[] { "--tab", "--new-window", "--clipboard", "--no-sandbox", "--format=json" })
        {
            var parsed = CommandLineFind.Parse(["HKCU", literal, "--32"]);
            check(parsed is { Search.Options.Text: var textQuery, Format: "text", Target.Location.View: RegistryView.Registry32 }
                  && textQuery == literal,
                "The positional find query keeps leading dashes in " + literal);
        }

        foreach (string[] arguments in new string[][]
                 {
                     [], ["HKCU"], ["HKCU", ""], ["HKCU", "match:bogus"], ["--watch", "query"],
                     ["HKCU", query, "--32", "--64"], ["HKCU", query, "--format"], ["HKCU", query, "--format", "csv"],
                     ["HKCU", query, "--format=json", "--format", "text"], ["HKCU", query, "unexpected"],
                     ["HKCU", query, "--new-tab"], ["HKCU", query, "--workspace", "Name"], ["HKCU", query, "--find-dialog"],
                     ["regedit2://HKCU?value=", query], [@"\\server\HKLM", query, "--format", "links"]
                 })
        {
            try
            {
                CommandLineFind.Parse(arguments);
                check(false, "Unexpectedly accepted find arguments " + string.Join(' ', arguments));
            }
            catch (ArgumentException)
            {
                check(true, "Rejected find arguments " + string.Join(' ', arguments));
            }
        }

        const string name = "Přehled\t& A/B\n\u001b";
        const string excerpt = "quoted \"text\"\n日";
        var result = new RegistrySearchResults(
            [
                new(location, null, null, "Key", location.Name),
                new(location, "", null, "Data", excerpt),
                new(location, name, null, "Name", name)
            ], 0, false);
        var plain = Write(text, result);
        check(plain is { Code: CommandLineExitCode.Success, Error: "" } && plain.Output.Split(Environment.NewLine) is
                [var key, var unnamed, var named, ""] && key == location.Address && unnamed == key + "\t"
                && named == key + "\t" + @"Přehled\u0009& A/B\u000A\u001B",
            "Text prints one line per key or value and escapes terminal control characters");
        var data = Write(json, result);
        using var document = JsonDocument.Parse(data.Output);
        var rows = document.RootElement;
        check(data is { Code: CommandLineExitCode.Success, Error: "" } && rows.GetArrayLength() == 3
              && rows[0].GetProperty("path").GetString() == location.Address && rows[0].GetProperty("view").GetInt32() == 32
              && rows[0].GetProperty("valueName").ValueKind == JsonValueKind.Null && rows[1].GetProperty("valueName").GetString() == ""
              && rows[1].GetProperty("match").GetString() == excerpt && rows[2].GetProperty("valueName").GetString() == name,
            "JSON retains key, default and named value identities and arbitrary match text");
        var urls = Write(links, result);
        check(urls is { Code: CommandLineExitCode.Success, Error: "" }
              && urls.Output.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries)
                  .Select(link => RegistryLaunch.ParseUri(link)).SequenceEqual(result.Matches.Select(
                      match => new RegistryLaunchTarget(location, match.ValueName))),
            "Each output link reopens the exact key or value in the selected view");
        var empty = Write(json, new RegistrySearchResults([], 0, false));
        check(empty is { Code: CommandLineExitCode.Success, Error: "" } && empty.Output.TrimEnd() == "[]",
            "An empty search returns a successful empty JSON array");
        var partial = Write(json, result with { SkippedKeys = 1, Truncated = true });
        check(partial.Code == CommandLineExitCode.Incomplete && partial.Output == data.Output
              && partial.Error.Contains(AppStrings.SearchResults_MatchLimit, StringComparison.Ordinal),
            "Partial results stay parseable and warnings go only to stderr");
        var malformed = Write(links, new RegistrySearchResults([new(location, "bad\0name", null, "", "")], 0, false));
        check(malformed.Code == CommandLineExitCode.Incomplete && malformed.Output.Length == 0 && malformed.Error.Length > 0,
            "Unavailable links do not silently redirect to a parent key");
        using var canceled = new StringWriter();
        try
        {
            json.WriteResults(result, canceled, TextWriter.Null, new CancellationToken(true));
            check(false, "Canceled output must stop");
        }
        catch (OperationCanceledException)
        {
            check(canceled.ToString().Length == 0, "Cancellation before writing does not leave a partial JSON document");
        }
    }

    private static (CommandLineExitCode Code, string Output, string Error) Write(CommandLineFind command, RegistrySearchResults result)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = command.WriteResults(result, output, error, default);
        return (code, output.ToString(), error.ToString());
    }
}

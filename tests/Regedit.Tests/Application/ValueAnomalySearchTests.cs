// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.ComponentModel;
using System.Security.Principal;
using System.Text;
using JPSoftworks.Regedit.Core.Registry;
using JPSoftworks.Regedit.Core.Search;
using JPSoftworks.Regedit.Models.Registry;
using JPSoftworks.Regedit.Models.Tools;
using JPSoftworks.Regedit.ViewModels.Browser;
using Microsoft.Win32;

namespace JPSoftworks.Regedit.Tests.Application;

internal static class ValueAnomalySearchTests
{
    internal static async Task RunAsync(Action<bool, string> check, bool useRegistry)
    {
        var fixtures = new (RegistryValue Value, string? Finding)[]
        {
            (new("ShortDword", RegistryValueType.DWord, [1, 2]), "REG_DWORD requires 4 bytes. Found 2."),
            (new("ShortBigEndian", RegistryValueType.DWordBigEndian, [1]), "REG_DWORD_BIG_ENDIAN requires 4 bytes. Found 1."),
            (new("LongQword", RegistryValueType.QWord, new byte[9]), "REG_QWORD requires 8 bytes. Found 9."),
            (new("Unknown", (RegistryValueType)99, [1]), "Unknown registry value type (99)."),
            (new("Unterminated", RegistryValueType.String, Encoding.Unicode.GetBytes("text")), "REG_SZ is missing its terminating NUL."),
            (new("OddString", RegistryValueType.ExpandString, [65]), "REG_EXPAND_SZ has an odd byte count (1)."),
            (new("EmptyPayload", RegistryValueType.String, []), "REG_SZ is missing its terminating NUL."),
            (new("UnterminatedMulti", RegistryValueType.MultiString, Encoding.Unicode.GetBytes("first\0")), "REG_MULTI_SZ is missing its final double NUL."),
            (new("EarlyEnd", RegistryValueType.MultiString, Encoding.Unicode.GetBytes("\0item\0\0")), "REG_MULTI_SZ contains data after an empty item."),
            (new("Gap", RegistryValueType.MultiString, Encoding.Unicode.GetBytes("a\0\0b\0\0")), "REG_MULTI_SZ contains data after an empty item."),
            (new("UInt32", RegistryValueType.DWord, new byte[4]), null),
            (new("UInt64", RegistryValueType.QWord, new byte[8]), null),
            (new("EmptyText", RegistryValueType.String, [0, 0]), null),
            (new("EmptyList", RegistryValueType.MultiString, [0, 0]), null),
            (new("EmptyListWithPadding", RegistryValueType.MultiString, [0, 0, 0, 0]), null),
            (new("StringList", RegistryValueType.MultiString, Encoding.Unicode.GetBytes("alpha\0beta\0\0")), null),
            (new("Binary", RegistryValueType.Binary, [65]), null),
            (new("Link", RegistryValueType.Link, Encoding.Unicode.GetBytes(@"\Registry\Machine\Software")), null)
        };

        var location = RegistryLocation.Parse(@"HKCU\Software");
        var nulValue = "Prefix\0Suffix\0End";
        var valueNameMatch = RegistrySearch.FindValueNameAnomaly(location, nulValue)!;
        var valueNameRow = new InvestigationRow(valueNameMatch);
        check(valueNameMatch is { IsAnomaly: true, CanNavigate: false, Value: null }
              && valueNameMatch.ValueName == nulValue && valueNameRow is { Title: @"Prefix\0Suffix\0End", Kind: "Value" }
              && valueNameRow.TableSummary == "Embedded NUL in value name."
              && ResultText.Table([valueNameRow], row => row.Title).StartsWith(@"Prefix\0Suffix\0End", StringComparison.Ordinal)
              && RegistrySearch.FindValueNameAnomaly(location, "Prefix") is null,
            "A counted value name preserves each embedded NUL and cannot open a same-prefix value");

        var controlledName = RegistrySearch.FindValueNameAnomaly(location, " Name\tPart ")!;
        check(controlledName is { CanNavigate: true, AnomalyDisplayName: @"\u0020Name\u0009Part\u0020" }
              && controlledName.MatchedText.Contains("whitespace and contains control characters", StringComparison.Ordinal)
              && RegistrySearch.FindValueNameAnomaly(location, string.Empty) is null
              && RegistrySearch.FindValueNameAnomaly(location, "Interior space") is null,
            "Name findings show edge spaces and control characters while accepting default values and interior spaces");

        var virtualStore = RegistryLocation.Parse(@"HKCU\Software\Classes\VirtualStore\MACHINE\SOFTWARE\WOW6432Node\App");
        var perUser = RegistryLocation.Parse(@"HKU\S-1-5-21-1-2-3-1001_Classes\VirtualStore\Machine\Software\App", RegistryView.Registry32)
            with { Machine = "server" };
        check(RegistrySearch.VirtualStoreSource(virtualStore) == RegistryLocation.Parse(@"HKLM\SOFTWARE\WOW6432Node\App")
              && RegistrySearch.VirtualStoreSource(perUser) == new RegistryLocation(RegistryHive.LocalMachine, @"Software\App", "server", RegistryView.Registry32)
              && RegistrySearch.VirtualStoreSource(RegistryLocation.Parse(@"HKLM\Software\Classes\VirtualStore\Machine\Software\App")) is null
              && RegistrySearch.VirtualStoreSource(RegistryLocation.Parse(@"HKU\Unknown_Classes\VirtualStore\Machine\Software\App")) is null
              && RegistrySearch.VirtualStoreSource(RegistryLocation.Parse(@"HKCU\Software\Classes\VirtualStore\Machine\SoftwareOther\App")) is null,
            "VirtualStore recognizes the per-user classes roots and maps their machine path without matching similar prefixes");

        foreach (var (value, finding) in fixtures)
        {
            var row = RegistryEntry.ForValue(value, null, location);
            check(value.GetAnomaly() == finding && row.Warning == (finding ?? string.Empty)
                  && (finding is null || row.AccessibleName.Contains(finding, StringComparison.Ordinal)),
                $"{value.Name} uses the same structural check for scan and browsing warnings");
        }

        var unnamed = RegistryEntry.ForValue(new RegistryValue(string.Empty, RegistryValueType.DWord, [1]), null, location);
        check(unnamed.HasWarning && unnamed.AccessibleName.Contains("unnamed default value", StringComparison.Ordinal)
              && new ValueInspectorViewModel(unnamed).Warning == unnamed.Warning,
            "The inspector and accessible name expose the stored default value's warning");
        unnamed.SetValue(new RegistryValue(string.Empty, RegistryValueType.DWord, new byte[4]));
        check(!unnamed.HasWarning && !unnamed.AccessibleName.Contains("requires 4 bytes", StringComparison.Ordinal),
            "Refreshing a repaired value clears its cached browsing warning");
        unnamed.SetValue(null);
        check(unnamed.IsDefaultPlaceholder && !unnamed.HasWarning, "An unset default value has no warning");

        var browser = new BrowserSearchViewModel(() => location) { Query = "typed text" };
        var searches = new List<SavedSearch>();
        bool? allHives = false;
        RegistryLocation? offeredBranch = null;
        browser.AnomalyScopeRequested += branch =>
        {
            offeredBranch = branch;
            return Task.FromResult(allHives);
        };
        browser.ResultsRequested += searches.Add;
        await browser.FindAnomaliesCommand.ExecuteAsync(null);
        var selected = searches.Single();
        check(offeredBranch == location && selected.Roots is [var scoped] && scoped == location
              && selected.Options is { FindAnomalies: true, Text: "", Types: null } &&
              SearchQueryText.Parse(SearchQueryText.Format(selected.Options)) == selected.Options && browser.Query == "typed text",
            "Find anomalies uses the chosen branch and leaves the ordinary query intact");
        allHives = null;
        await browser.FindAnomaliesCommand.ExecuteAsync(null);
        check(searches.Count == 1, "Canceling the anomaly scope dialog starts no search");
        allHives = true;
        await browser.FindAnomaliesCommand.ExecuteAsync(null);
        check(searches.Count == 2 && searches[1].Roots.SequenceEqual(location.GetScopeRoots(allHives: true)),
            "The anomaly dialog can also search all hives in the same registry view");
        allHives = false;
        var contextKey = location.Child("Context key");
        await browser.FindAnomaliesCommand.ExecuteAsync(contextKey);
        check(offeredBranch == contextKey && searches.Count == 3 && searches[2].Roots is [var contextScope] && contextScope == contextKey,
            "The unified anomaly command uses the target key when invoked from a context menu");
        check(SearchQueryText.Parse(SearchQueryText.Format(new SearchOptions("find:anomalies"))) is
              { FindAnomalies: false, Text: "find:anomalies" },
            "The copied anomaly query syntax can still be searched literally");

        var form = new FindOptionsViewModel(location, "text", null);
        var filterHeaders = new List<string> { form.MoreFiltersHeader };
        form.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(form.MoreFiltersHeader))
            {
                filterHeaders.Add(form.MoreFiltersHeader);
            }
        };
        form.Types = "REG_SZ";
        form.KeyModifiedIndex = 1;
        form.ActivityIndex = (int)SearchActivity.Edited;
        check(filterHeaders.SequenceEqual(["More filters", "More filters (1 active)", "More filters (2 active)", "More filters (3 active)"]),
            "More filters counts types, key modification dates, and activity as they are configured");

        if (!useRegistry)
        {
            return;
        }

        var registry = new RegistryService();
        var root = location.Child("!Regedit.Anomalies." + Guid.NewGuid().ToString("N"));
        registry.CreateKey(location, root.Name);
        try
        {
            var child = root.Child("Child");
            registry.CreateKey(root, child.Name);
            var stored = fixtures[..^1].Select((fixture, index) =>
                (Location: index % 2 == 0 ? root : child, fixture.Value, fixture.Finding)).ToArray();
            foreach (var (owner, value, _) in stored)
            {
                using var key = registry.Open(owner, writable: true);
                // A nonzero guard keeps RegSetValueExW from extending a string past the requested byte count.
                byte[] buffer = [.. value.Data, (byte)'X', 0];
                var error = RegistryNative.SetValue(key.Handle, value.Name, 0, (uint)value.Type, buffer, (uint)value.Data.Length);
                if (error != 0)
                {
                    throw new Win32Exception(error);
                }
            }

            var progress = new List<RegistrySearchMatch>();
            var search = selected with { Roots = [root] };
            var result = RegistrySearch.FindAll(registry, search, default, progress: progress.AddRange);
            var expected = stored.Where(item => item.Finding is not null).ToDictionary(item => item.Value.Name);
            check(result is { SkippedKeys: 0, SkippedKeyNameBranches: 0, Truncated: false } && result.Matches.Length == expected.Count
                  && progress.SequenceEqual(result.Matches)
                  && result.Matches.All(match => expected.TryGetValue(match.ValueName ?? string.Empty, out var item)
                      && match.Location == item.Location && match.AnomalousValueType == item.Value.Type && match.MatchedText == item.Finding
                      && new InvestigationRow(match).TableSummary == item.Finding && match.Value is null),
                "A real branch scan returns only findings with the same reasons, streams them, and keeps payloads out of the results");
            var limited = RegistrySearch.FindAll(registry, search, default, limit: 1);
            check(limited is { Truncated: true, Matches.Length: 1 }
                  && stored.All(item => item.Value.SameData(registry.ReadValue(item.Location, item.Value.Name))),
                "The scan honors the result limit and preserves the exact stored data");

            var spaced = root.Child(" Spaced key ");
            registry.CreateKey(root, spaced.Name);
            var controlName = new RegistryValue("Line\nBreak", RegistryValueType.Binary, [42]);
            registry.Write(spaced, controlName, null);
            using var identity = WindowsIdentity.GetCurrent();
            var targetPath = $@"\Registry\User\{identity.User!.Value}\{root.SubKey}";
            var present = new RegistryValue("PresentLink", RegistryValueType.Link, Encoding.Unicode.GetBytes(targetPath));
            var missing = new RegistryValue("MissingLink", RegistryValueType.Link, Encoding.Unicode.GetBytes(targetPath + @"\Absent"));
            registry.Write(spaced, present, null);
            registry.Write(spaced, missing, null);
            var namesAndLinks = RegistrySearch.FindAll(registry, selected with { Roots = [spaced] }, default);
            check(namesAndLinks is { SkippedKeys: 0, Truncated: false, Matches.Length: 3 }
                  && namesAndLinks.Matches.All(match => match.Location == spaced && match.IsAnomaly)
                  && namesAndLinks.Matches.Any(match => match is { ValueName: null, AnomalyDisplayName: @"\u0020Spaced key\u0020" })
                  && namesAndLinks.Matches.Any(match => match.ValueName == controlName.Name && match.AnomalyDisplayName == @"Line\u000ABreak")
                  && namesAndLinks.Matches.Any(match => match.ValueName == missing.Name && match.MatchedText.Contains(@"HKCU\" + root.SubKey + @"\Absent", StringComparison.Ordinal))
                  && registry.ReadValue(spaced, missing.Name)?.SameData(missing) == true,
                "The same read-only branch scan finds unusual key and value names and reports only the missing link");
        }
        finally
        {
            registry.DeleteKey(root);
        }
    }
}

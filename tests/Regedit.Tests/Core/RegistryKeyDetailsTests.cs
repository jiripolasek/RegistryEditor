// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using JPSoftworks.Regedit.Core.Registry;
using JPSoftworks.Regedit.Core.Search;


namespace JPSoftworks.Regedit.Tests.Core;

internal static class RegistryKeyDetailsTests
{
    internal static void Run(RegistryService service, RegistryLocation fixture, Action<bool, string> check)
    {
        var branch = fixture.Child("KeyDetails");
        service.CreateKey(fixture, branch.Name);
        try
        {
            var child = branch.Child("Child");
            service.CreateKey(branch, child.Name);
            service.CreateKey(child, "Grandchild");
            service.Write(branch, new RegistryValue(string.Empty, RegistryValueType.Binary, []), null);
            service.Write(
                branch,
                new RegistryValue(
                    "SymbolicLinkValue", RegistryValueType.String,
                    RegistryValue.ParseData(RegistryValueType.String, @"\Registry\Machine\Software")), null);
            var details = service.ReadKeyDetails(branch, true);
            check(
                details is { SubKeyCount: 1, ValueCount: 2, LinkTarget: null },
                "Key details count immediate children and the stored default and ignore a text value named SymbolicLinkValue");
            check(
                details.LastWriteTimeUtc is { } time
                && time.Offset == TimeSpan.Zero
                && time > DateTimeOffset.UnixEpoch
                && time <= DateTimeOffset.UtcNow, "Key details expose the registry's UTC last-write time");
            check(
                service.ReadKeyDetails(child.Child("Grandchild"), false) is { SubKeyCount: 0, ValueCount: 0 },
                "An empty key reports zero counts");

            var link = RegistryLocation.Parse(@"HKLM\SYSTEM\CurrentControlSet");
            var source = service.ReadKeyDetails(link, true);
            check(
                source.SubKeyCount == 0
                && source.LinkTarget?.StartsWith(@"\Registry\Machine\System\ControlSet", StringComparison.OrdinalIgnoreCase) == true,
                "The local CurrentControlSet link reports its own counts and its native target path");
            check(
                service.ReadKeyDetails(link, false) == source with { LinkTarget = null },
                "Hiding the link target keeps the link's own counts and timestamp");
            using (var anomalyKey = service.OpenAnomalyKey(link, default)!)
            {
                check(anomalyKey.SubKeyCount == 0 && RegistryService.ReadNames(anomalyKey, link, subKeys: false).Contains("SymbolicLinkValue"),
                    "Find anomalies reads the symbolic link's stored value without walking into its target");
            }
            var target = RegistryLocation.Parse(@"HKLM\" + source.LinkTarget![@"\Registry\Machine\".Length..]);
            check(
                service.Read(link, true).LastWriteTimeUtc == service.ReadKeyDetails(target, false).LastWriteTimeUtc,
                "Values reached through a registry link use the timestamp of the key that holds those values");
            var found = RegistrySearch.FindAll(service,
                new SavedSearch("Link timestamp", [link], SearchQueryText.Parse("modified:1601-01-02..")), default, limit: 1);
            check(found.Matches is [var match] && match.Location.IsSameLocation(link) && match.KeyLastModifiedUtc == source.LastWriteTimeUtc,
                "Date-only search uses the symbolic link's own last-write timestamp for its key result");
        }
        finally
        {
            service.DeleteKey(branch);
        }
    }
}

// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

namespace JPSoftworks.Regedit.Core.Search;

public sealed record RegistrySearchResults(RegistrySearchMatch[] Matches, int SkippedKeys, bool Truncated)
{
    public int SkippedKeyNameBranches { get; init; }

    public int UncheckedLinkTargets { get; init; }

    public int SkippedJournalEntries { get; init; }

    public int SkippedUnknownTimestamps { get; init; }
}

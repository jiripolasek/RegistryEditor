// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using JPSoftworks.Regedit.Core.Registry;
using JPSoftworks.Regedit.Core.Search;

namespace JPSoftworks.Regedit.Services;

internal sealed class RegistrySearchRunner(RegistryService registry, InspectionHistoryStore? inspections, NotesStore notes)
{
    internal void CheckRoot(RegistryLocation location)
    {
        using var root = registry.Open(location);
    }

    internal async Task<RegistrySearchResults> FindAsync(
        SavedSearch search,
        Action<RegistrySearchMatch[]>? progress,
        CancellationToken token)
    {
        IEnumerable<RegistryValueInspection>? visits = null;
        if (search.Options.Activity is SearchActivity.Inspected or SearchActivity.Either && inspections is not null)
        {
            var history = await inspections.ReadAsync().WaitAsync(token).ConfigureAwait(false);
            visits = history.Visits.Select(visit => new RegistryValueInspection(visit.Location, visit.ValueName, visit.LastInspectedUtc));
        }

        return RegistrySearch.FindAll(
            registry, search, token, visits, progress: progress, notes: search.Options.Notes ? notes.SavedNotes : null);
    }
}

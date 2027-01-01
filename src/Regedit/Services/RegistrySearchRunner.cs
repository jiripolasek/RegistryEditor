// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using JPSoftworks.Regedit.Core.Registry;
using JPSoftworks.Regedit.Core.Search;
using JPSoftworks.Regedit.Core.Workspaces;

namespace JPSoftworks.Regedit.Services;

internal delegate Task<RegistrySearchResults> RegistrySearchScan(Action<RegistrySearchMatch[]> progress, CancellationToken token);

internal sealed class RegistrySearchRunner(RegistryService registry, InspectionHistoryStore? inspections, NotesStore notes)
{
    internal void CheckRoot(RegistryLocation location)
    {
        using var root = registry.Open(location);
    }

    internal RegistrySearchScan Prepare(SavedSearch search) => this.CreateScan(search).FindAsync;

    internal Task<RegistrySearchResults> FindAsync(SavedSearch search, CancellationToken token) =>
        this.CreateScan(search).FindAsync(null, token);

    // A running scan can outlive the window that owns the notes store.
    private Scan CreateScan(SavedSearch search) => new(registry, inspections, search, search.Options.Notes ? notes.SavedNotes : null);

    private sealed class Scan(
        RegistryService registry, InspectionHistoryStore? inspections, SavedSearch search, IReadOnlyList<KeyNote>? savedNotes)
    {
        internal async Task<RegistrySearchResults> FindAsync(Action<RegistrySearchMatch[]>? progress, CancellationToken token)
        {
            IEnumerable<RegistryValueInspection>? visits = null;
            if (search.Options.Activity is SearchActivity.Inspected or SearchActivity.Either && inspections is not null)
            {
                var history = await inspections.ReadAsync().WaitAsync(token).ConfigureAwait(false);
                visits = history.Visits.Select(visit => new RegistryValueInspection(visit.Location, visit.ValueName, visit.LastInspectedUtc));
            }

            return RegistrySearch.FindAll(registry, search, token, visits, progress: progress, notes: savedNotes);
        }
    }
}

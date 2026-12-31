// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using JPSoftworks.Regedit.Core.Registry;

namespace JPSoftworks.Regedit.Core.Search;

public sealed record SavedSearch(string Name, RegistryLocation[] Roots, SearchOptions Options)
{
    public static SavedSearch FromQuery(RegistryLocation location, string query)
    {
        var options = SearchQueryText.Parse(query);
        var roots = location.GetScopeRoots(location.IsComputer, includeAliases: options.Activity != SearchActivity.None);
        return new SavedSearch(query, roots, options);
    }
}

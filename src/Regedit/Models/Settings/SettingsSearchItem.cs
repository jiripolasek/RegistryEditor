// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

namespace JPSoftworks.Regedit.Models.Settings;

internal sealed class SettingsSearchResults(
    SettingsSearchItem[] items,
    string[] terms,
    Dictionary<SettingsSearchItem, string[]>? corrections = null)
{
    internal SettingsSearchItem[] Items { get; } = items;

    // Highlight the matched words and explain matching dropdown choices without rewriting the user's query.
    internal string[] TermsFor(SettingsSearchItem item) => corrections?.GetValueOrDefault(item) ?? terms;
}

/// <summary>Index fixed, localized text only. Never include user-entered values.</summary>
internal sealed class SettingsSearchItem(
    SettingsTarget target,
    string title,
    string location,
    string keywords,
    string? description = null,
    string[]? options = null)
{
    private readonly string _title = Normalize(title);
    private readonly string _location = Normalize(location);
    private readonly string _keywords = Normalize(keywords + " " + string.Join(' ', options ?? []));
    private readonly string _description = Normalize(description ?? "");

    private readonly string[] _options = options ?? [];
    private string[]? _words;

    // Field order breaks ties between equally close spellings of the same word.
    private string[] Words => this._words ??= string.Concat(this._title, this._keywords, this._description, this._location)
        .Split(' ', StringSplitOptions.RemoveEmptyEntries);

    public SettingsTarget Target { get; } = target;

    public string Title { get; } = title;

    public string Location { get; } = location;

    public string? Description { get; } = description;

    internal bool IsHeading { get; init; }

    internal SettingsSearchItem? Group { get; init; }

    internal SettingsSearchItem? Prerequisite { get; init; }

    public string AutomationId => this.IsHeading ? $"SettingsResult{this.Target}" : $"SettingsResult{this.Target}Card";

    public string AccessibleName => $"{this.Title}, {this.Location}";

    public string HeadingLabel => this.Location.Length == 0
        ? this.Title
        : string.Format(AppStrings.SettingsSearch_LocationFormat, this.Location, this.Title);

    // Keep the rank of the best match in each group. A heading can be both a match and context for its children.
    internal static IEnumerable<SettingsSearchItem> GroupMatches(
        IEnumerable<SettingsSearchItem> matches,
        Func<SettingsTarget, bool>? needsPrerequisite = null)
    {
        foreach (var group in matches.GroupBy(item => item.Group ?? item))
        {
            if (group.Key.IsHeading)
            {
                yield return group.Key;
            }

            var shown = new HashSet<SettingsSearchItem>();
            foreach (var item in group)
            {
                if (item.Prerequisite is { } prerequisite
                    && needsPrerequisite?.Invoke(prerequisite.Target) == true
                    && shown.Add(prerequisite))
                {
                    yield return prerequisite;
                }

                if (!item.IsHeading && shown.Add(item))
                {
                    yield return item;
                }
            }
        }
    }

    internal static SettingsSearchResults Find(
        IReadOnlyCollection<SettingsSearchItem> items,
        string query,
        Func<SettingsTarget, bool>? filter = null)
    {
        if (filter is not null)
        {
            var filtered = items.Where(item => !item.IsHeading && filter(item.Target)).ToArray();
            if (string.IsNullOrWhiteSpace(query))
            {
                return new(filtered, []);
            }

            items = filtered;
        }

        var terms = Terms(query);
        if (terms.Length == 0 || items.Count == 0)
        {
            return new([], []);
        }

        var normalized = JoinTerms(terms);
        var shortcut = terms.Length > 1 && query.Contains('+');
        var matches = items.Select(item => (Item: item, Score: item.Score(normalized, terms, shortcut))).Where(match => match.Score > 0)
            .OrderByDescending(match => match.Score).Select(match => match.Item).ToArray();
        return matches.Length > 0 ? new(matches, terms) : FindFuzzy(items, terms);
    }

    private bool ContainsShortcut(string query)
    {
        // The normalized query starts with a space. Also check the end so Ctrl+F cannot match Ctrl+F1.
        return Contains(this._keywords) || Contains(this._description) || Contains(this._title);

        bool Contains(string field) => field.EndsWith(query, StringComparison.CurrentCultureIgnoreCase)
                                       || field.Contains(query + " ", StringComparison.CurrentCultureIgnoreCase);
    }

    private int Score(string query, string[] terms, bool shortcut = false)
    {
        var exact = this._title.Equals(query, StringComparison.CurrentCultureIgnoreCase) || (shortcut && this.ContainsShortcut(query));
        var score = exact ? 100 : 0;
        foreach (var term in terms)
        {
            var weight = this.PrefixWeight(term);
            if (weight == 0)
            {
                return 0;
            }

            score += weight;
        }

        return score;
    }

    private int PrefixWeight(string term)
    {
        // A word prefix lets "fav" find Favorites without matching "bar" inside "toolbar".
        var word = " " + term;
        if (this._title.Contains(word, StringComparison.CurrentCultureIgnoreCase))
        {
            return 8;
        }

        if (this._keywords.Contains(word, StringComparison.CurrentCultureIgnoreCase))
        {
            return 4;
        }

        if (this._description.Contains(word, StringComparison.CurrentCultureIgnoreCase))
        {
            return 2;
        }

        return this._location.Contains(word, StringComparison.CurrentCultureIgnoreCase) ? 1 : 0;
    }

    private static SettingsSearchResults FindFuzzy(IReadOnlyCollection<SettingsSearchItem> items, string[] terms)
    {
        var matchers = terms.Select(SettingsFuzzyTerm.Create).ToArray();
        if (matchers.All(matcher => matcher is null))
        {
            return new([], terms);
        }

        var corrections = new Dictionary<SettingsSearchItem, string[]>();
        var matches = new List<(SettingsSearchItem Item, int Cost, int Score)>();
        foreach (var item in items)
        {
            var resolved = item.ResolveTerms(terms, matchers, out var cost);
            if (resolved is null)
            {
                continue;
            }

            corrections.Add(item, resolved);
            matches.Add((item, cost, item.Score(JoinTerms(resolved), resolved)));
        }

        var ranked = matches.OrderBy(match => match.Cost).ThenByDescending(match => match.Score).Select(match => match.Item);
        return new(ranked.ToArray(), terms, corrections);
    }

    private string[]? ResolveTerms(string[] terms, SettingsFuzzyTerm?[] matchers, out int cost)
    {
        cost = 0;
        string[]? resolved = null;
        for (var index = 0; index < terms.Length; index++)
        {
            if (this.PrefixWeight(terms[index]) > 0)
            {
                continue;
            }

            if (matchers[index]?.BestMatch(this.Words) is not { } match)
            {
                return null;
            }

            resolved ??= [.. terms];
            resolved[index] = match.Word;
            cost += match.Cost;
        }

        return resolved;
    }

    // Explain matches that would otherwise be hidden inside a closed dropdown.
    internal string? MatchingOption(string[] terms)
    {
        if (this._options.Length == 0 || terms.Length == 0)
        {
            return null;
        }

        var words = terms.Select(term => " " + term).ToArray();
        var hidden = words.Where(word => !this._title.Contains(word, StringComparison.CurrentCultureIgnoreCase)
                                         && !this._description.Contains(word, StringComparison.CurrentCultureIgnoreCase)).ToArray();
        return hidden.Length == 0
            ? null
            : this._options.Select(option => (Label: option, Text: Normalize(option)))
                .Where(option => hidden.Any(word => option.Text.Contains(word, StringComparison.CurrentCultureIgnoreCase)))
                .OrderByDescending(option => words.Count(word => option.Text.Contains(word, StringComparison.CurrentCultureIgnoreCase)))
                .Select(option => option.Label).FirstOrDefault();
    }

    // Measure against the original string so punctuation and repeated spaces don't shift the highlights.
    internal static IEnumerable<(int Start, int Length)> Highlights(string text, string[] terms)
    {
        for (var index = 0; index < text.Length; index++)
        {
            if (!char.IsLetterOrDigit(text[index]))
            {
                continue;
            }

            var start = index;
            while (index < text.Length && char.IsLetterOrDigit(text[index]))
            {
                index++;
            }

            var length = 0;
            foreach (var term in terms)
            {
                if (term.Length > length
                    && term.Length <= index - start
                    && text.AsSpan(start, index - start).StartsWith(term, StringComparison.CurrentCultureIgnoreCase))
                {
                    length = term.Length;
                }
            }

            if (length > 0)
            {
                yield return (start, length);
            }
        }
    }

    private static string Normalize(string text) => JoinTerms(Terms(text));

    private static string JoinTerms(string[] terms) => " " + string.Join(' ', terms);

    internal static string[] Terms(string text)
    {
        var words = new string(text.Select(c => char.IsLetterOrDigit(c) ? c : ' ').ToArray());
        return words.Split(' ', StringSplitOptions.RemoveEmptyEntries);
    }
}

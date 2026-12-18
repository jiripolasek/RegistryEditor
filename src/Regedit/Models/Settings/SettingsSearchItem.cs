// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

namespace JPSoftworks.Regedit.Models.Settings;

/// <summary>Index fixed, localized labels and keywords only. Never include user-entered values.</summary>
internal sealed class SettingsSearchItem(SettingsTarget target, string title, string location, string keywords)
{
    private readonly string _title = Normalize(title);
    private readonly string _location = Normalize(location);
    private readonly string _keywords = Normalize(keywords);

    public SettingsTarget Target { get; } = target;

    public string Title { get; } = title;

    public string Location { get; } = location;

    public string AutomationId => $"SettingsResult{this.Target}Card";

    public string AccessibleName => $"{this.Title}, {this.Location}";

    internal static SettingsSearchItem[] Find(IEnumerable<SettingsSearchItem> items, string query)
    {
        var normalized = Normalize(query);
        var terms = normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (terms.Length == 0)
        {
            return [];
        }

        return items.Select(item => (Item: item, Score: item.Score(normalized, terms))).Where(match => match.Score > 0)
            .OrderByDescending(match => match.Score).Select(match => match.Item).ToArray();
    }

    private int Score(string query, string[] terms)
    {
        var score = this._title.Equals(query, StringComparison.CurrentCultureIgnoreCase) ? 100 : 0;
        foreach (var term in terms)
        {
            // A word prefix lets "fav" find Favorites without matching "bar" inside "toolbar".
            var word = " " + term;
            if (this._title.Contains(word, StringComparison.CurrentCultureIgnoreCase))
            {
                score += 4;
            }
            else if (this._keywords.Contains(word, StringComparison.CurrentCultureIgnoreCase))
            {
                score += 2;
            }
            else if (this._location.Contains(word, StringComparison.CurrentCultureIgnoreCase))
            {
                score++;
            }
            else
            {
                return 0;
            }
        }

        return score;
    }

    private static string Normalize(string text)
    {
        var words = new string(text.Select(c => char.IsLetterOrDigit(c) ? c : ' ').ToArray());
        return " " + string.Join(' ', words.Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }
}

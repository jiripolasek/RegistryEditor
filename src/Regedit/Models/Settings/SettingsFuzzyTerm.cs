// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using JPSoftworks.Regedit.Models.Tools;

namespace JPSoftworks.Regedit.Models.Settings;

internal sealed class SettingsFuzzyTerm(string term)
{
    private readonly FuzzyStringMatcher _matcher = new(term, foldSlashes: false);

    // Keep short prefixes and shortcuts such as F1 exact.
    internal static SettingsFuzzyTerm? Create(string term) => term.Length >= 3 && term.All(char.IsLetter) ? new(term) : null;

    internal (string Word, int Cost)? BestMatch(string[] words)
    {
        (string Word, int Cost)? best = null;
        foreach (var word in words)
        {
            var difference = word.Length - term.Length;
            if (difference < -1)
            {
                continue;
            }

            // Correcting "thme" to "the" would match almost every description.
            if (word.Length >= 4 && difference <= 0 && IsTypingError(term, word))
            {
                return (word, 1);
            }

            var (_, positions) = this._matcher.Match(word);
            if (positions.Length == 0)
            {
                continue;
            }

            // Inside a word, accept only a contiguous fragment such as "erminal".
            var skipped = positions[^1] + 1 - term.Length;
            if (term.Length >= 4 && skipped == positions[0])
            {
                return (word, 1);
            }

            // Abbreviations must start the word and stay compact, so "fnt" finds "font".
            if (positions[0] == 0 && skipped <= term.Length && (best is null || skipped < best.Value.Cost))
            {
                if (skipped <= 1)
                {
                    return (word, 1);
                }

                best = (word, skipped);
            }
        }

        return best;
    }

    // The ordered matcher already handles missing letters. Allow one extra, replaced or transposed letter too.
    private static bool IsTypingError(ReadOnlySpan<char> term, ReadOnlySpan<char> word)
    {
        while (!word.IsEmpty && char.ToUpperInvariant(term[0]) == char.ToUpperInvariant(word[0]))
        {
            term = term[1..];
            word = word[1..];
        }

        if (term.Length > word.Length)
        {
            return term[1..].Equals(word, StringComparison.CurrentCultureIgnoreCase);
        }

        return term.IsEmpty
               || term[1..].Equals(word[1..], StringComparison.CurrentCultureIgnoreCase)
               || (term.Length >= 2
                   && char.ToUpperInvariant(term[0]) == char.ToUpperInvariant(word[1])
                   && char.ToUpperInvariant(term[1]) == char.ToUpperInvariant(word[0])
                   && term[2..].Equals(word[2..], StringComparison.CurrentCultureIgnoreCase));
    }
}

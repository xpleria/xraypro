using System.Collections.Immutable;
using System.Globalization;
using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.Geo.Rules;

// Counts what was skipped or assumed, so that each kind gives one notice with its number and one example.
internal sealed class NoticeCounts
{
    private readonly SortedDictionary<string, (int Count, string Text, string One, string? Example)> _counts = new(StringComparer.Ordinal);

    // For a measuring run: told the object, key and value of every tag that could not be read.
    public Action<string, string, string>? Rejected { get; init; }

    // "{0}" in the text stands for the number; "one" is the text for the number 1.
    // The example kept is the smallest identifier in ordinal order, so the order of the calls does not change the text.
    public void Add(string code, string text, string one, int count = 1, string? example = null)
    {
        (int before, _, _, string? kept) = _counts.GetValueOrDefault(code);
        if (kept is not null && (example is null || string.CompareOrdinal(kept, example) < 0))
        {
            example = kept;
        }

        _counts[code] = (before + count, text, one, example);
    }

    public int Count(string code) => _counts.TryGetValue(code, out var entry) ? entry.Count : 0;

    public ImmutableArray<Notice> ToNotices() =>
        [.. _counts.Select(pair => new Notice(pair.Key,
            string.Format(CultureInfo.InvariantCulture, pair.Value.Count == 1 ? pair.Value.One : pair.Value.Text, pair.Value.Count)
            + (pair.Value.Example is string example ? $", for example {example}." : ".")))];
}

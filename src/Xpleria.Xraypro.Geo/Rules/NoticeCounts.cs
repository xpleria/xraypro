using System.Collections.Immutable;
using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.Geo.Rules;

// Counts what was skipped or assumed, so that each kind gives one notice with its number.
internal sealed class NoticeCounts
{
    private readonly SortedDictionary<string, (int Count, string Text, string One)> _counts = new(StringComparer.Ordinal);

    // For a measuring run: told the object, key and value of every tag that could not be read.
    public Action<string, string, string>? Rejected { get; init; }

    // The text says what was counted and follows the number, for example "building tags could not be read".
    // Where the text does not read well after the number 1, "one" is the text for that number.
    public void Add(string code, string text, int count = 1, string? one = null) =>
        _counts[code] = ((_counts.TryGetValue(code, out var old) ? old.Count : 0) + count, text, one ?? text);

    public int Count(string code) => _counts.TryGetValue(code, out var entry) ? entry.Count : 0;

    public ImmutableArray<Notice> ToNotices() =>
        [.. _counts.Select(pair => new Notice(pair.Key, FormattableString.Invariant(
            $"{pair.Value.Count} {(pair.Value.Count == 1 ? pair.Value.One : pair.Value.Text)}")))];
}

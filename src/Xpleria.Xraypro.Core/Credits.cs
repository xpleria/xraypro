using System.Collections;
using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Xpleria.Xraypro.Core;

/// <summary>What a licence asks for.</summary>
[Flags]
public enum LicenceDuties
{
    /// <summary>Nothing.</summary>
    None = 0,

    /// <summary>The source is named.</summary>
    Attribution = 1,

    /// <summary>Data made from the data are passed on under the same licence.</summary>
    ShareAlikeData = 2,

    /// <summary>Changes are marked.</summary>
    NoteChanges = 4,
}

/// <summary>The credit one data set asks for.</summary>
public sealed record DataCredit
{
    /// <summary>Short identity of the source, for example "osm".</summary>
    public required string SourceId { get; init; }

    /// <summary>Text exactly as the publisher asks.</summary>
    public required string AttributionText { get; init; }

    /// <summary>Other text for changed data, if the publisher sets one.</summary>
    public string? AdaptedAttributionText { get; init; }

    /// <summary>What was changed; null means unchanged.</summary>
    public string? ChangeNote { get; init; }

    /// <summary>Needed when the data themselves are passed on.</summary>
    public string? RedistributionNotice { get; init; }

    /// <summary>Name of the licence.</summary>
    public required string LicenceName { get; init; }

    /// <summary>Where the licence can be read.</summary>
    public required Uri LicenceUrl { get; init; }

    /// <summary>Where the data can be found.</summary>
    public Uri? DatasetUrl { get; init; }

    /// <summary>Date or edition of the data.</summary>
    public required string DatasetVersion { get; init; }

    /// <summary>What the licence asks for.</summary>
    public required LicenceDuties Duties { get; init; }
}

/// <summary>
/// Credits without duplicates that cannot be changed. One source, version and licence is held
/// once: the changed form wins over the unchanged one, the duties of all forms are kept, and so
/// are all change notes, joined by "; " in character code order.
/// </summary>
[JsonConverter(typeof(CreditSetJsonConverter))]
public sealed class CreditSet : IReadOnlyCollection<DataCredit>
{
    private readonly ImmutableArray<DataCredit> _credits;

    /// <summary>Creates a set.</summary>
    public CreditSet(IEnumerable<DataCredit> credits)
    {
        ArgumentNullException.ThrowIfNull(credits);
        var bySource = new SortedDictionary<(string Source, string Version, string Licence), DataCredit>(
            Comparer<(string Source, string Version, string Licence)>.Create(Ordinal));
        foreach (DataCredit credit in credits)
        {
            ArgumentNullException.ThrowIfNull(credit, nameof(credits));
            (string, string, string) key = (credit.SourceId, credit.DatasetVersion, credit.LicenceUrl?.ToString() ?? credit.LicenceName);
            bySource[key] = bySource.TryGetValue(key, out DataCredit? held) ? United(held, credit) : credit;
        }

        _credits = [.. bySource.Values];
    }

    /// <summary>No credits, for a result made from synthetic input only.</summary>
    public static CreditSet None { get; } = new([]);

    /// <inheritdoc/>
    public int Count => _credits.Length;

    /// <summary>Everything in this set and in the other.</summary>
    public CreditSet Union(CreditSet other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return new CreditSet(_credits.Concat(other._credits));
    }

    /// <summary>The line a frontend shows beside the image.</summary>
    public string ToDisplayText() => string.Join("; ", _credits.Select(Text).Distinct(StringComparer.Ordinal));

    /// <inheritdoc/>
    public IEnumerator<DataCredit> GetEnumerator() => ((IEnumerable<DataCredit>)_credits).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    // The result does not depend on which of the two came first.
    private static DataCredit United(DataCredit a, DataCredit b)
    {
        int order = (a.ChangeNote is not null).CompareTo(b.ChangeNote is not null);
        if (order == 0)
        {
            order = string.CompareOrdinal(Whole(a), Whole(b));
        }

        string[] notes =
        [
            .. new[] { a.ChangeNote, b.ChangeNote }
                .OfType<string>()
                .SelectMany(note => note.Split("; "))
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal),
        ];
        return (order >= 0 ? a : b) with
        {
            ChangeNote = notes.Length == 0 ? null : string.Join("; ", notes),
            Duties = a.Duties | b.Duties,
        };
    }

    private static string Whole(DataCredit credit) => JsonSerializer.Serialize(credit with { ChangeNote = null });

    // The same order and the same identities on every server, whatever its language.
    private static int Ordinal(
        (string Source, string Version, string Licence) a, (string Source, string Version, string Licence) b)
    {
        int order = string.CompareOrdinal(a.Source, b.Source);
        if (order == 0)
        {
            order = string.CompareOrdinal(a.Version, b.Version);
        }

        return order != 0 ? order : string.CompareOrdinal(a.Licence, b.Licence);
    }

    private static string Text(DataCredit credit)
    {
        if (credit.ChangeNote is null)
        {
            return credit.AttributionText;
        }

        if (credit.AdaptedAttributionText is not null)
        {
            return credit.AdaptedAttributionText;
        }

        return credit.Duties.HasFlag(LicenceDuties.NoteChanges)
            ? $"{credit.AttributionText} (changed: {credit.ChangeNote})"
            : credit.AttributionText;
    }

    private sealed class CreditSetJsonConverter : JsonConverter<CreditSet>
    {
        public override CreditSet Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            new(JsonSerializer.Deserialize<DataCredit[]>(ref reader, options) ?? []);

        public override void Write(Utf8JsonWriter writer, CreditSet value, JsonSerializerOptions options) =>
            JsonSerializer.Serialize(writer, value._credits.ToArray(), options);
    }
}

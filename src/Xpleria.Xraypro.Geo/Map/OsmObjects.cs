using System.Collections;

namespace Xpleria.Xraypro.Geo.Map;

internal enum OsmKind : byte
{
    Node,
    Way,
    Relation,
}

internal readonly record struct OsmTag(string Key, string Value);

/// <summary>One member of a relation. The role is empty where the map gives none.</summary>
internal readonly record struct OsmMember(OsmKind Kind, long Id, string Role);

/// <summary>The tags of one object in the order of the file. It never changes.</summary>
internal sealed class OsmTags(params OsmTag[] tags) : IReadOnlyList<OsmTag>
{
    public static OsmTags None { get; } = new();

    public int Count => tags.Length;

    public OsmTag this[int index] => tags[index];

    /// <summary>The value of the first tag with this key, or null.</summary>
    public string? Find(string key)
    {
        foreach (OsmTag tag in tags)
        {
            if (tag.Key == key)
            {
                return tag.Value;
            }
        }

        return null;
    }

    public bool Has(string key) => Find(key) is not null;

    public IEnumerator<OsmTag> GetEnumerator() => ((IEnumerable<OsmTag>)tags).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => tags.GetEnumerator();
}

/// <summary>One object of the map. It never changes, so several threads may read it.</summary>
internal abstract class OsmObject(long id, OsmTags tags)
{
    public long Id { get; } = id;

    /// <summary>The tags; <see cref="OsmTags.None"/> where there are none.</summary>
    public OsmTags Tags { get; } = tags;

    public abstract OsmKind Kind { get; }
}

internal sealed class OsmNode(long id, double latitude, double longitude, OsmTags tags) : OsmObject(id, tags)
{
    /// <summary>Degrees, WGS 84.</summary>
    public double Latitude { get; } = latitude;

    /// <summary>Degrees, WGS 84.</summary>
    public double Longitude { get; } = longitude;

    public override OsmKind Kind => OsmKind.Node;
}

internal sealed class OsmWay(long id, long[] nodes, OsmTags tags) : OsmObject(id, tags)
{
    /// <summary>The ids of its nodes, in order.</summary>
    public long[] Nodes { get; } = nodes;

    public override OsmKind Kind => OsmKind.Way;
}

internal sealed class OsmRelation(long id, OsmMember[] members, OsmTags tags) : OsmObject(id, tags)
{
    public OsmMember[] Members { get; } = members;

    public override OsmKind Kind => OsmKind.Relation;
}

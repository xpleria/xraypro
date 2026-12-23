using OsmSharp;
using OsmSharp.Streams;

namespace Xpleria.Xraypro.Geo.Map;

// Writes one tile after the other with the same OsmSharp target. A new target prepares its protobuf types anew,
// as a new source does (see PbfTileReader). For one thread at a time, and not to be used again after a failure.
internal sealed class PbfTileWriter
{
    private readonly MemoryStream _stream = new();
    private readonly PBFOsmStreamTarget _target;
    private readonly byte[] _header;

    public PbfTileWriter()
    {
        // The target must write its header once only: a second time it would add what is left of the last block.
        _target = new PBFOsmStreamTarget(_stream);
        _target.Initialize();
        _header = _stream.ToArray();
    }

    // The objects in the order of the file: nodes, ways, relations.
    public byte[] Write(IEnumerable<OsmGeo> objects)
    {
        _stream.SetLength(0);
        _stream.Write(_header);
        foreach (OsmGeo item in objects)
        {
            switch (item)
            {
                case Node node:
                    _target.AddNode(node);
                    break;
                case Way way:
                    _target.AddWay(way);
                    break;
                case Relation relation:
                    _target.AddRelation(relation);
                    break;
            }
        }

        _target.Flush();
        return _stream.ToArray();
    }
}

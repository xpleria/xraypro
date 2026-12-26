using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.Geo.Map;

// The objects of the extract. What is wrong with its content is named as a fault of the extract.
internal sealed class Extract : IDisposable
{
    private readonly ExtractStream _stream;
    private readonly PbfReader _reader;
    private readonly string _sourceId;

    public Extract(string path, string sourceId)
    {
        _sourceId = sourceId;
        _stream = ExtractStream.Open(path, sourceId);
        try
        {
            _reader = new PbfReader(_stream);
        }
        catch (Exception error)
        {
            _stream.Dispose();
            if (IsContent(error))
            {
                throw Unusable(error);
            }

            throw;
        }
    }

    public GeoBounds? Bounds => _reader.Bounds;

    public IEnumerable<OsmNode> Nodes() => Read(true, false, false).Cast<OsmNode>();

    public IEnumerable<OsmWay> Ways() => Read(false, true, false).Cast<OsmWay>();

    public IEnumerable<OsmRelation> Relations() => Read(false, false, true).Cast<OsmRelation>();

    public void Dispose() => _stream.Dispose();

    private static bool IsContent(Exception error) => error is InvalidDataException or NotSupportedException;

    private IEnumerable<OsmObject> Read(bool nodes, bool ways, bool relations)
    {
        using IEnumerator<OsmObject> objects = _reader.Read(nodes, ways, relations).GetEnumerator();
        while (Next(objects))
        {
            yield return objects.Current;
        }
    }

    private bool Next(IEnumerator<OsmObject> objects)
    {
        try
        {
            return objects.MoveNext();
        }
        catch (Exception error) when (IsContent(error))
        {
            throw Unusable(error);
        }
    }

    // Asking again does not help: the file itself must be replaced.
    private DataUnavailableException Unusable(Exception error) =>
        new(_sourceId, $"the map extract cannot be used. {error.Message}", false, error);
}

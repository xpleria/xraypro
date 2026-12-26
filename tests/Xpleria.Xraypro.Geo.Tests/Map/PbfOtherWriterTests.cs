using Xpleria.Xraypro.Geo.Map;

namespace Xpleria.Xraypro.Geo.Tests.Map;

/// <summary>A small file with invented data that another program wrote (OsmSharp 6.2.0): plain nodes, raw blocks.</summary>
public sealed class PbfOtherWriterTests
{
    private const string File =
        "AAAADQoJT1NNSGVhZGVyGB4KHCIOT3NtU2NoZW1hLVYwLjYiCkRlbnNlTm9kZXMAAAAMCgdPU01EYXRhGJsCCpUCCmcKAAoBdQoH" +
        "bmF0dXJhbAoEdHJlZQoEbmFtZQoPQsOkdW1lIGFtIEZsdcOfCgdoaWdod2F5CgdzZXJ2aWNlCgh3YXRlcndheQoFZGl0Y2gKBHR5" +
        "cGUKBHNpdGUKBW91dGVyCgRwYXJ0Ek4KGAgJEgAaACIECAAoAUCBx72/Aki/svqdBQoUCA4SAgIEGgIDBSIECAAoAUAASAAKHAiA" +
        "yK+gJRIAGgAiBAgAKAFA/qOn2gZI/sfOtA0SMBocCAsSAgYEGgIHBSICCABCDIDIr6Al8cevoCUXGBoQCAwSAQgaAQkiAggAQgIO" +
        "FxIoIiYIFRIBChoBCyICCABCBAwADQxKDBjox6+gJdPHr6AlFVIEAQACARCVAg==";

    [Fact]
    public void EveryObjectOfTheFileIsRead()
    {
        OsmObject[] all = PbfReader.ReadAll(Convert.FromBase64String(File));

        Assert.Equal(
            [
                "Node -5 () -33.5000001 -70.25",
                "Node 7 (natural=tree, name=Bäume am Fluß) 0 0",
                "Node 5000000000 () 89.9999999 179.9999999",
                "Way 11 (highway=service, name=Bäume am Fluß) 5000000000 7 -5 7",
                "Way 12 (waterway=ditch) 7 -5",
                "Relation 21 (type=site) Way 12 'outer', Node 5000000000 '', Relation 22 'part', Way 11 'outer'",
            ],
            all.Select(Text));
    }

    private static string Text(OsmObject item) => FormattableString.Invariant(
        $"{item.Kind} {item.Id} ({string.Join(", ", item.Tags.Select(t => $"{t.Key}={t.Value}"))}) ") + item switch
        {
            OsmNode n => FormattableString.Invariant($"{Math.Round(n.Latitude, 7)} {Math.Round(n.Longitude, 7)}"),
            OsmWay w => string.Join(' ', w.Nodes),
            OsmRelation r => string.Join(", ", r.Members.Select(m => $"{m.Kind} {m.Id} '{m.Role}'")),
            _ => "",
        };
}

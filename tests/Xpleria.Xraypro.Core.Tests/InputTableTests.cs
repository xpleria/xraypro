namespace Xpleria.Xraypro.Core.Tests;

public sealed class InputTableTests
{
    private static readonly DateTimeOffset Time = DateTimeOffset.UnixEpoch;

    private static PlatformState Radar(double? heading = null, double? region = null) => new(
        new GeoPosition(50, 9, 3000, VerticalReference.MeanSeaLevel), null, heading, Time)
    { RegionRadiusMetres = region };

    private static ScanInputs Scan() => new()
    {
        CentreDirectionDegrees = 30,
        DirectionReference = DirectionReference.AircraftNose,
        SectorAngleDegrees = 60,
        SectorBeamWidthDegrees = 10,
        MaximumRangeMetres = 1000,
    };

    private static void Refused(string field, Action action) =>
        Assert.Equal(field, Assert.Throws<InvalidRequestException>(action).Field);

    [Fact]
    public void DirectionFromTheNoseAddsTheHeading()
    {
        var defaults = new ScanDefaults(0, null);
        Scan scan = RequestConvention.Default.ToScan(Scan(), defaults, Radar(heading: 350)).Value;
        // Centre 30 from a nose at 350 is 20 from true north.
        Assert.Equal(20, scan.Sector.CentreAzimuthDegrees, 9);
        Refused("DirectionReference", () => RequestConvention.Default.ToScan(
            Scan() with { DirectionReference = 0 }, defaults, Radar(heading: 0)));
    }

    [Fact]
    public void SlantRangeThatPutsTheNearEdgeAtTheNadirIsRefused()
    {
        // 3000 m up, 3100 m slant: the centre is 781 m out, the near edge of 2000 m swath lies behind the radar.
        Refused("SlantRangeMetres", () => RequestConvention.Default.ToSarArea(
            new SarInputs
            {
                SlantRangeMetres = 3100,
                SwathWidthMetres = 2000,
                CentreDirectionDegrees = 90,
                DirectionReference = DirectionReference.TrueNorth,
            },
            Radar(),
            0));
    }

    [Fact]
    public void MinimumAtTheClippedMaximumIsRefused()
    {
        // A region of 4000 m seen from 3000 m up ends at a slant range of 5000.75 m.
        Refused("MinimumRangeMetres", () => RequestConvention.Default.ToScan(
            Scan() with { MinimumRangeMetres = 5000.76, MaximumRangeMetres = 9000 },
            new ScanDefaults(0, null),
            Radar(heading: 0, region: 4000)));
    }
}

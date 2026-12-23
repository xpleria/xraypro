using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.Guide.Tests.Examples;

internal static class ScanInputsExample
{
    public static Resolved<Scan> Run()
    {
        #region example
        // An aircraft that flies east. Its velocity is not needed here.
        var radar = new PlatformState(
            new GeoPosition(47.6, 9.4, 8000, VerticalReference.MeanSeaLevel),
            null, 90, new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero));

        // A sector of 60 degrees, 45 degrees to the left of the nose.
        var inputs = new ScanInputs
        {
            CentreDirectionDegrees = -45,
            DirectionReference = DirectionReference.AircraftNose,
            SectorAngleDegrees = 60,
            SectorBeamWidthDegrees = 2,
            MaximumRangeMetres = 100_000,
        };

        // The defaults are used for the elevation, because the inputs do not name one.
        Resolved<Scan> scan = RequestConvention.Default.ToScan(inputs, new ScanDefaults(0, 20), radar);
        Console.WriteLine($"{scan.Value.SpokeCount} beams around {scan.Value.Sector.CentreAzimuthDegrees} degrees");
        foreach (Notice notice in scan.Notices)
        {
            Console.WriteLine($"{notice.Code}: {notice.Text}");
        }
        #endregion

        return scan;
    }
}

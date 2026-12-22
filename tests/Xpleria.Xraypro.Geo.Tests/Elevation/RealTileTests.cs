using System.IO.Compression;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Geo.Elevation;

namespace Xpleria.Xraypro.Geo.Tests.Elevation;

/// <summary>Runs only where XRAYPRO_DATA names a folder with the tiles of the test place.</summary>
public sealed class RealTileTests
{
    [Fact]
    public async Task TheGroundTileAndTheSurfaceTileOfTheTestPlaceLoadAndBuild()
    {
        string? data = Environment.GetEnvironmentVariable("XRAYPRO_DATA");
        string? zip = data is null ? null : Path.Combine(data, "dgm1_32_533_5276_2_bw.zip");
        string? cop = data is null ? null : Path.Combine(data, "Copernicus_DSM_COG_10_N47_00_E009_00_DEM.tif");
        Assert.SkipUnless(File.Exists(zip) && File.Exists(cop), "The real tiles are not here.");

        string folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string ground = Directory.CreateDirectory(Path.Combine(folder, "ground")).FullName;
            string surface = Directory.CreateDirectory(Path.Combine(folder, "surface")).FullName;
            using (ZipArchive archive = ZipFile.OpenRead(zip!))
            {
                foreach (ZipArchiveEntry entry in archive.Entries.Where(e => e.Name.EndsWith(".xyz", StringComparison.Ordinal)))
                {
                    entry.ExtractToFile(Path.Combine(ground, entry.Name));
                }
            }

            File.Copy(cop!, Path.Combine(surface, Path.GetFileName(cop!)));

            // A place well inside the first ground tile.
            (double latitude, double longitude) = TransverseMercator.Wgs84Utm(32, north: true).Inverse(534500, 5277500);
            var frame = new LocalFrame(new GeoPosition(latitude, longitude, 450, VerticalReference.MeanSeaLevel));
            GeoPoint At(double east, double north) => frame.ToGeographic(new LocalPoint(east, north, 0)).Point;
            GeoPoint[] ring = [At(-250, -250), At(250, -250), At(250, 250), At(-250, 250)];
            var request = new SceneRequest
            {
                Frame = frame,
                RequestedArea = SceneFootprint.FromQuad(new GeoQuad(ring[0], ring[1], ring[2], ring[3])),
                LoadedArea = GeoBounds.From(ring),
                SmallestDetailMetres = 1,
                Time = DateTimeOffset.UnixEpoch,
                SurfacePolicy = SurfaceModelPolicy.UseWithoutObjects,
            };

            foreach ((string path, ElevationKind kind, ElevationCrs crs, double spacing) in new[]
            {
                (ground, ElevationKind.Ground, ElevationCrs.Utm(32, north: true), 1.0),
                (surface, ElevationKind.Surface, ElevationCrs.Wgs84, 30.0),
            })
            {
                var source = new ElevationTileSource(path, Descriptor(kind, crs, spacing));
                TerrainBuildResult result = await new TerrainBuilder([source]).BuildAsync(
                    request, [], TestContext.Current.CancellationToken);
                float[] heights = result.Terrain.Terrain.Heights.ToArray();

                // Lake Constance lies near 395 m; the hills around the test place stay below 700 m.
                Assert.All(heights, h => Assert.InRange(h, -70, 250));
                Assert.Equal(kind == ElevationKind.Ground, result.Terrain.Terrain is GroundGrid);
            }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static ElevationDescriptor Descriptor(ElevationKind kind, ElevationCrs crs, double spacing) => new(
        new SourceDescriptor(new DataCredit
        {
            SourceId = kind == ElevationKind.Ground ? "dgm1" : "glo30",
            AttributionText = "Local check only",
            LicenceName = "see the data folder",
            LicenceUrl = new Uri("https://example.org/licence"),
            DatasetUrl = new Uri("https://example.org/data"),
            DatasetVersion = "1",
            Duties = LicenceDuties.Attribution,
        }),
        kind, crs, spacing, new VerticalDatum(kind == ElevationKind.Ground ? "DHHN2016" : "EGM2008"), null);
}

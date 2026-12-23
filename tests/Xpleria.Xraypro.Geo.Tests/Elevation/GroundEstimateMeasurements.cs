using System.Globalization;
using System.IO.Compression;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Geo.Elevation;
using Xpleria.Xraypro.Geo.Map;
using Xpleria.Xraypro.Geo.Scenes;

namespace Xpleria.Xraypro.Geo.Tests.Elevation;

/// <summary>
/// The error of the estimated ground against the real ground model of the test place. A measuring run, not a check:
/// it runs only where XRAYPRO_DATA names the data folder and XRAYPRO_MEASURE the file for the figures. XRAYPRO_TILES
/// may name a folder that keeps the sorted map.
/// </summary>
public sealed class GroundEstimateMeasurements
{
    private const string Extract = "tuebingen-regbez-261221.osm.pbf";
    private const string Surface = "Copernicus_DSM_COG_10_N47_00_E009_00_DEM.tif";

    private static readonly GeoBounds Place = new(47.645, 9.460, 47.665, 9.500);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task MeasureTheErrorOfTheEstimate()
    {
        string? data = Environment.GetEnvironmentVariable("XRAYPRO_DATA");
        string? report = Environment.GetEnvironmentVariable("XRAYPRO_MEASURE");
        Assert.SkipUnless(!string.IsNullOrEmpty(report) && data is not null, "Measuring was not asked for.");
        void Say(FormattableString line) =>
            File.AppendAllText(report!, line.ToString(CultureInfo.InvariantCulture) + Environment.NewLine);

        string folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string groundFolder = Directory.CreateDirectory(Path.Combine(folder, "ground")).FullName;
            foreach (string zip in Directory.EnumerateFiles(data!, "dgm1_*.zip"))
            {
                using ZipArchive archive = ZipFile.OpenRead(zip);
                foreach (ZipArchiveEntry entry in archive.Entries.Where(e => e.Name.EndsWith(".xyz", StringComparison.Ordinal)))
                {
                    entry.ExtractToFile(Path.Combine(groundFolder, entry.Name), overwrite: true);
                }
            }

            string surfaceFolder = Directory.CreateDirectory(Path.Combine(folder, "surface")).FullName;
            File.Copy(Path.Combine(data!, Surface), Path.Combine(surfaceFolder, Surface));
            var ground = new ElevationTileSource(groundFolder, new ElevationDescriptor(
                Credit("dgm1"), ElevationKind.Ground, ElevationCrs.Utm(32, north: true), 1, new VerticalDatum("DHHN2016"), null));
            var surface = new ElevationTileSource(surfaceFolder, new ElevationDescriptor(
                Credit("glo30"), ElevationKind.Surface, ElevationCrs.Wgs84, 30, new VerticalDatum("EGM2008"), null));
            string? kept = Environment.GetEnvironmentVariable("XRAYPRO_TILES");
            var map = new PbfMapSource(
                Path.Combine(data!, Extract), Credit("osm"), string.IsNullOrEmpty(kept) ? Path.Combine(folder, "map") : kept);
            await map.PrepareAsync(Token);

            var clock = System.Diagnostics.Stopwatch.StartNew();
            GroundEstimate estimate = await new GroundEstimator(surface, map).EstimateAsync(Place, 30, -1, Token);
            Say($"estimate of the test place, first: {clock.Elapsed.TotalSeconds:F2} s");
            clock.Restart();
            await new GroundEstimator(surface, map).EstimateAsync(Place, 30, -1, Token);
            Say($"estimate of the test place, again: {clock.Elapsed.TotalSeconds:F2} s");
            Say($"cells {estimate.Cells}, near {estimate.Near}, far {estimate.Far}, none {estimate.None}");

            ElevationGrid grid = estimate.Grid;
            ElevationGrid raw = await surface.GetElevationAsync(Place, 30, Token);
            Assert.Equal((grid.Columns, grid.Rows, grid.WestX, grid.SouthY), (raw.Columns, raw.Rows, raw.WestX, raw.SouthY));
            (double[] real, bool[] water) = await RealAsync(ground, map, grid);

            // The two height datums differ by a constant here; it is taken from the open cells.
            int[] cells = [.. Enumerable.Range(0, real.Length).Where(i => !double.IsNaN(real[i]) && !water[i])];
            int[] open = [.. cells.Where(i => !estimate.Marked[i])], marked = [.. cells.Where(i => estimate.Marked[i])];
            double datum = Percentile([.. open.Select(i => raw.Heights.Span[i] - real[i])], 0.5);
            Say($"cells with real ground: {open.Length} open, {marked.Length} at buildings and woodland; median difference of the open ones {datum:F2} m, taken off below");
            (string Name, float[] Heights)[] variants =
            [
                .. from plane in new[] { false, true } from share in new[] { 0.2, 0.35, 0.5 }
                   select (FormattableString.Invariant($"{(plane ? "plane" : "level")} {share:P0}"),
                       Variant(grid, raw, estimate.Marked, water, share, plane)),
            ];
            void Kinds(string where, int[] some)
            {
                Errors($"{where}, surface as it is", [.. some.Select(i => raw.Heights.Span[i] - real[i] - datum)]);
                Errors($"{where}, ground/1", [.. some.Select(i => grid.Heights.Span[i] - real[i] - datum)]);
                foreach ((string name, float[] heights) in variants)
                {
                    Errors($"{where}, {name}", [.. some.Select(i => heights[i] - real[i] - datum)]);
                }
            }

            void Errors(string what, double[] errors) => Say(
                $"  {what}: n {errors.Length}, mean {errors.Average():F2}, median {Percentile(errors, 0.5):F2}, 5 % {Percentile(errors, 0.05):F2}, 95 % {Percentile(errors, 0.95):F2}, rms {Math.Sqrt(errors.Average(e => e * e)):F2} m");
            Errors("open cells", [.. open.Select(i => raw.Heights.Span[i] - real[i] - datum)]);
            Kinds("marked cells", marked);
            int[] order = [.. marked.OrderBy(i => i % grid.Columns)];
            Kinds("western half", order[..(order.Length / 2)]);
            Kinds("eastern half", order[(order.Length / 2)..]);
            double[] steep = [.. Enumerable.Range(0, real.Length).Select(i => Steepness(grid, real, i))];
            foreach ((double from, double to) in new[] { (0, 0.02), (0.02, 0.05), (0.05, 0.1), (0.1, 0.2), (0.2, 9) })
            {
                int[] some = [.. marked.Where(i => steep[i] >= from && steep[i] < to)];
                if (some.Length > 0)
                {
                    Kinds(FormattableString.Invariant($"marked, slope {from:P0} to {to:P0}"), some);
                }
            }

            // The scene of the test block as an application would ask for it.
            var scenes = new GeoSceneSource(map, [surface]);
            var middle = new GeoPosition(47.651, 9.481, 400, VerticalReference.MeanSeaLevel);
            var bounds = new GeoBounds(47.6465, 9.4743, 47.6555, 9.4877);
            var request = new SceneRequest
            {
                Frame = new LocalFrame(middle),
                RequestedArea = SceneFootprint.FromQuad(new GeoQuad(
                    new GeoPoint(47.6465, 9.4743), new GeoPoint(47.6465, 9.4877), new GeoPoint(47.6555, 9.4877), new GeoPoint(47.6555, 9.4743))),
                LoadedArea = bounds,
                SmallestDetailMetres = 1,
                Time = DateTimeOffset.UnixEpoch,
            };
            clock.Restart();
            Scene scene = await scenes.GetSceneAsync(request, Token);
            Say($"scene of the test block on estimated ground: {clock.Elapsed.TotalSeconds:F2} s, {scene.Solids.Length} solids");
            clock.Restart();
            HeightExtent extent = await scenes.GetHeightExtentAsync(request, Token);
            Say($"its height extent: {clock.Elapsed.TotalSeconds:F2} s, {extent}");
            foreach (Notice notice in scene.Report.Notices)
            {
                Say($"  notice {notice.Code}: {notice.Text}");
            }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // The mean of the ground model over each cell, where it fills most of the cell, and whether the cell lies in water.
    private static async Task<(double[] Heights, bool[] Water)> RealAsync(ElevationTileSource ground, PbfMapSource map, ElevationGrid grid)
    {
        ElevationGrid fine = await ground.GetElevationAsync(Place, 1, Token);
        var utm = new SourcePlane(fine.Descriptor.Crs);
        var sums = new double[grid.Columns * grid.Rows];
        var counts = new int[sums.Length];
        for (int row = 0; row < fine.Rows; row++)
        {
            for (int column = 0; column < fine.Columns; column++)
            {
                float height = fine.At(column, row);
                if (float.IsFinite(height))
                {
                    GeoPoint at = utm.ToGeographic(fine.WestX + column, fine.SouthY + row);
                    int c = (int)Math.Round((at.LongitudeDegrees - grid.WestX) / grid.SpacingX);
                    int r = (int)Math.Round((at.LatitudeDegrees - grid.SouthY) / grid.SpacingY);
                    if ((uint)c < (uint)grid.Columns && (uint)r < (uint)grid.Rows)
                    {
                        sums[(r * grid.Columns) + c] += height;
                        counts[(r * grid.Columns) + c]++;
                    }
                }
            }
        }

        var water = new bool[sums.Length];
        var raster = new CellRaster(grid, Lattice.Of(grid), new SourcePlane(grid.Descriptor.Crs));
        foreach (WaterBody body in (await map.GetFeaturesAsync(Place, MapLayers.Water, Token)).Water)
        {
            raster.Fill(body.Islands.Prepend(body.Outline), true, (column, row) => water[(row * grid.Columns) + column] = true);
        }

        // A cell is about 21 x 31 m here, so about 640 samples.
        return ([.. sums.Select((sum, i) => counts[i] > 500 ? sum / counts[i] : double.NaN)], water);
    }

    // The same search as ground/1, without its smoothing. With a plane, the percentile is taken of what lies above or
    // below a plane fitted to the open cells; the result is never below the lowest open cell found.
    private static float[] Variant(ElevationGrid grid, ElevationGrid raw, bool[] marked, bool[] water, double share, bool plane)
    {
        float[] result = raw.Heights.ToArray();
        for (int row = 0; row < grid.Rows; row++)
        {
            for (int column = 0; column < grid.Columns; column++)
            {
                int at = (row * grid.Columns) + column;
                for (int reach = 5; marked[at] && reach <= 20; reach++)
                {
                    var near = new List<(double X, double Y, double H)>();
                    for (int dy = -reach; dy <= reach; dy++)
                    {
                        for (int dx = -reach; dx <= reach; dx++)
                        {
                            int c = column + dx, r = row + dy;
                            if ((uint)c < (uint)grid.Columns && (uint)r < (uint)grid.Rows
                                && !marked[(r * grid.Columns) + c] && !water[(r * grid.Columns) + c] && float.IsFinite(raw.At(c, r)))
                            {
                                near.Add((dx, dy, raw.At(c, r)));
                            }
                        }
                    }

                    if (near.Count >= 8)
                    {
                        (double a, double b) = plane ? Plane(near) : (0, 0);
                        double height = Percentile([.. near.Select(p => p.H - (a * p.X) - (b * p.Y))], share);
                        result[at] = Math.Min(result[at], (float)Math.Max(height, near.Min(p => p.H)));
                        break;
                    }
                }
            }
        }

        return result;
    }

    // The slopes of the least-squares plane; none where the points lie on one line.
    private static (double East, double North) Plane(List<(double X, double Y, double H)> points)
    {
        double mx = points.Average(p => p.X), my = points.Average(p => p.Y), mh = points.Average(p => p.H);
        double xx = 0, xy = 0, yy = 0, xh = 0, yh = 0;
        foreach ((double x, double y, double h) in points)
        {
            xx += (x - mx) * (x - mx);
            xy += (x - mx) * (y - my);
            yy += (y - my) * (y - my);
            xh += (x - mx) * (h - mh);
            yh += (y - my) * (h - mh);
        }

        double d = (xx * yy) - (xy * xy);
        return d > 0.05 * xx * yy ? (((xh * yy) - (yh * xy)) / d, ((yh * xx) - (xh * xy)) / d) : (0, 0);
    }

    // Slope of the real ground over the neighbouring cells.
    private static double Steepness(ElevationGrid grid, double[] real, int at)
    {
        int column = at % grid.Columns, row = at / grid.Columns;
        if (column == 0 || row == 0 || column == grid.Columns - 1 || row == grid.Rows - 1)
        {
            return double.NaN;
        }

        double metres = grid.SpacingY * 111_195, width = metres * Math.Cos(47.65 * Math.PI / 180);
        return Math.Sqrt(
            Math.Pow((real[at + 1] - real[at - 1]) / (2 * width), 2)
            + Math.Pow((real[at + grid.Columns] - real[at - grid.Columns]) / (2 * metres), 2));
    }

    private static double Percentile(double[] values, double share)
    {
        double[] sorted = [.. values.Order()];
        return sorted[Math.Max(0, (int)Math.Ceiling(sorted.Length * share) - 1)];
    }

    private static SourceDescriptor Credit(string id) => new(new DataCredit
    {
        SourceId = id,
        AttributionText = "Local check only",
        LicenceName = "see the data folder",
        LicenceUrl = new Uri("https://example.org/licence"),
        DatasetUrl = new Uri("https://example.org/data"),
        DatasetVersion = "1",
        Duties = LicenceDuties.Attribution,
    });
}

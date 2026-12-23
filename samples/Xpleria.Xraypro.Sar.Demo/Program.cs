using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Geo.Scenes;
using Xpleria.Xraypro.Sar;
using Xpleria.Xraypro.Sar.Demo;
using Xpleria.Xraypro.Sar.Output;
using Xpleria.Xraypro.World;

const string Usage = """
    Makes a radar image of a real place from OpenStreetMap and elevation files.

      --data <folder>      one *.osm.pbf, and dgm1_*.zip or Copernicus_DSM_*.tif
      --place <lat,lon>    centre of the image in degrees, for example 47.651,9.481
      --out <file.png>     the image; <file>.info.json and <file>.placement.json are written beside it

      --cache <folder>     keeps unpacked and sorted data for the next run (default: <data>/cache)
      --size <metres>      side of the square (default 1000)
      --look <degrees>     direction in which the radar looks, from true north (default 90, north is up)
      --pixel <metres>     side of a pixel (default 0.5)
      --distance <metres>  from the point below the radar to the place (default 10000)
      --height <metres>    height of the radar above sea level (default 3000)
      --seed <number>      seed of the trees, cars and speckle (default 1)
      --speckle <on|off>   the grain of a real radar image (default on)
      --bits <8|16>        grey values (default 8)
      --marks <on|off>     north arrow, direction of the radar and scale bar in the image (default on)
      --map <file.svg>     also draws the map of the same area, pixel for pixel
      --series <file>      a placement.json written before; the image then matches that one
    """;

if (args.Length == 0 || args.Length % 2 != 0)
{
    Console.Error.WriteLine(Usage);
    return 2;
}

using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, pressed) =>
{
    pressed.Cancel = true;
    stop.Cancel();
};

try
{
    await RunAsync(new Arguments(args), stop.Token);
    return 0;
}
catch (Exception error) when (error is XrayproException or ArgumentException or IOException or JsonException)
{
    Console.Error.WriteLine(error.Message);
    return 1;
}
catch (OperationCanceledException)
{
    Console.Error.WriteLine("Cancelled.");
    return 1;
}

static async Task RunAsync(Arguments given, CancellationToken ct)
{
    string data = given.Text("data");
    string output = given.Text("out");
    GeoPoint place = given.Place("place");
    string cache = given.Text("cache", Path.Combine(data, "cache"));
    double size = given.Number("size", 1000);
    double look = given.Number("look", 90);
    double pixel = given.Number("pixel", 0.5);
    double distance = given.Number("distance", 10_000);
    double height = given.Number("height", 3000);
    ulong seed = given.Seed("seed", 1);
    bool speckle = given.OneOf("speckle", "on", "off") == "on";
    bool sixteen = given.OneOf("bits", "8", "16") == "16";
    bool marked = given.OneOf("marks", "on", "off") == "on";
    string? mapFile = given.TextOrNull("map");
    string? seriesFile = given.TextOrNull("series");
    given.CheckAllKnown();

    // The parts of the library. An application creates them once and keeps them.
    var clock = Stopwatch.StartNew();
    Say($"Reading the data folder. The first run with a map file sorts it, which can take several minutes.");
    DataFolder files = await DataFolder.OpenAsync(data, cache, ct);
    await files.Map.PrepareAsync(ct);
    var world = new RadarWorld(new WorldOptions { Seed = seed }, files.Map);
    var scenes = new GeoSceneSource(files.Map, files.Elevation, props: world, cacheFolder: cache);
    var imager = new SarImager(scenes, options: new SarOptions { Speckle = speckle });
    Report("data ready", clock);

    // From here on it is the request: the heights of the place, the scene and the image.
    clock.Restart();

    // Where the radar is and what it looks at.
    var inputs = new SarInputs { CentrePoint = place, SwathWidthMetres = size, AlongTrackLengthMetres = size };
    Resolved<SarArea> area;
    if (seriesFile is null)
    {
        GeoPoint below = Geodesy.From(place, look + 180, distance).Point;
        var radar = new PlatformState(
            new GeoPosition(below.LatitudeDegrees, below.LongitudeDegrees, height, VerticalReference.MeanSeaLevel),
            null, null, new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero));
        area = await imager.ResolveAsync(inputs, radar, ct);
    }
    else
    {
        using JsonDocument earlier = JsonDocument.Parse(await File.ReadAllTextAsync(seriesFile, ct));
        SarSeries series = earlier.RootElement.GetProperty("Placement").GetProperty("Series").Deserialize<SarSeries>()
            ?? throw new JsonException("The file names no series.");
        area = await imager.ResolveAsync(inputs, series, ct);
    }

    var request = new SarRequest { Area = area.Value, PixelSpacingMetres = pixel, MeasurementSeed = seed };

    // The image goes into the file row by row and is never in memory as a whole.
    if (Path.GetDirectoryName(Path.GetFullPath(output)) is string folder)
    {
        Directory.CreateDirectory(folder);
    }

    PlacementSink sink;
    MarksSink? marks;
    ProductInfo info;
    await using (FileStream file = File.Create(output))
    {
        var png = new PngWriter(file, new PngOptions { SixteenBits = sixteen });
        marks = marked ? new MarksSink(png) : null;
        sink = new PlacementSink(marks is null ? png : marks);
        info = await imager.RenderAsync(request, sink, ct);
    }

    Report("request to finished image", clock);
    SarImageHeader header = sink.Header!;
    var indented = new JsonSerializerOptions { WriteIndented = true };
    await File.WriteAllTextAsync(Path.ChangeExtension(output, ".info.json"), JsonSerializer.Serialize(info, indented), ct);
    await File.WriteAllTextAsync(
        Path.ChangeExtension(output, ".placement.json"),
        JsonSerializer.Serialize(new { header.Placement, header.Grid }, indented), ct);

    if (mapFile is not null)
    {
        MapData map = await files.Map.GetFeaturesAsync(GeoBounds.From(header.Grid.Corners.Corners), MapLayers.All, ct);
        await File.WriteAllTextAsync(mapFile, MapDrawing.Draw(map, header.Grid), ct);
    }

    if (marks is { Drawn: false })
    {
        Say($"The image is too small for the marks, so it has none.");
    }

    using Process process = Process.GetCurrentProcess();
    Say($"{header.Columns} x {header.Rows} pixels of {pixel} m; greatest memory of the process {process.PeakWorkingSet64 / 1_000_000} MB");
    if (info.BuildingHeights is HeightShares heights)
    {
        Say($"building heights: {heights.Tagged} from the map, {heights.FromLevels} from floor counts, {heights.Estimated} estimated");
    }

    foreach (Notice notice in area.Notices.Concat(info.Notices))
    {
        Say($"note {notice.Code}: {notice.Text}");
    }

    // Whoever shows the image shows this line with it.
    Say($"{info.Credits.ToDisplayText()}");
}

static void Report(string what, Stopwatch clock) => Say($"{what}: {clock.Elapsed.TotalSeconds:F1} s");

static void Say(FormattableString text) => Console.WriteLine(text.ToString(CultureInfo.InvariantCulture));

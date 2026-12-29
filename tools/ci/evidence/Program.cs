using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Geo.Scenes;
using Xpleria.Xraypro.Sar;
using Xpleria.Xraypro.Sar.Demo;
using Xpleria.Xraypro.Sar.Gpu;
using Xpleria.Xraypro.Sar.Gpu.Cards;
using Xpleria.Xraypro.Sar.Tracing;
using Xpleria.Xraypro.World;
using static System.FormattableString;

// Images with evidence: which batch, and what of it, if one is wrong.
//   <data> <cache> <folder for results> <reference> <threads> <images> <seconds of rest> <way>
// way, joined with commas: card | none (the processor plays the card)
//                          plain (images only, nothing kept) | marker | back (marker, and reads rays and scenes back)
//                          one (one queue) | spoil (none only: image 2 gets one wrong batch)
// Exit 0: every image good; 8: something wrong was found; 9: the card was lost; 10: the program could not work.
Power.FullSpeed();
(string data, string cache, string folder, string reference) = (args[0], args[1], args[2], args[3]);
(int threads, int images) = (int.Parse(args[4]), int.Parse(args[5]));
double rest = double.Parse(args[6], CultureInfo.InvariantCulture);
string[] way = args[7].Split(',');
Directory.CreateDirectory(folder);

DataFolder files = await DataFolder.OpenAsync(data, cache, default);
await files.Map.PrepareAsync(default);
var source = new GeoSceneSource(
    files.Map, files.Elevation, props: new RadarWorld(new WorldOptions { Seed = 1 }, files.Map), cacheFolder: cache);

var clock = new CardClock();
Func<string>? ask = null;
Func<bool> isSuspect = () => false;
Func<(long Batches, string[] Findings)> witnessed = () => (0, []);
VulkanRayTracer? card = null;
if (way.Contains("card"))
{
    var settings = new CardSettings { Clock = way.Contains("clock") ? clock : null };
#if MARKER
    if (way.Contains("marker") || way.Contains("back"))
    {
        var witness = new CardWitness { ReadsBack = way.Contains("back"), StopsAtFinding = true };
        settings = settings with { Witness = witness };
        isSuspect = () => witness.HasStopped;
        ask = () => witness.Ask();
        long before = 0;
        witnessed = () =>
        {
            var found = new List<string>();
            while (witness.Findings.TryDequeue(out string? finding))
            {
                found.Add(finding);
            }

            long batches = witness.Batches - before;
            before = witness.Batches;
            return (batches, [.. found]);
        };
    }

    if (way.Contains("one"))
    {
        settings = settings with { Queues = 1 };
    }
#else
    if (way.Contains("marker") || way.Contains("back") || way.Contains("one"))
    {
        Say("FAILED: this build has no marker and no choice of queues");
        return 10;
    }
#endif
    card = new VulkanRayTracer(settings, used => new VulkanCard(Vk.GetApi, null, used));
    Say($"card: {card.UnavailableReason ?? card.DeviceName}, way {args[7]}");
    if (card.UnavailableReason is not null)
    {
        return 10;
    }
}

// 25 images of the card on that day had this sum.
const string December = "29DEDB2BA09B36E0";
int image = 0;
IRayTracer tested = card is null ? new ProcessorRayTracer() : card;
Evidence? evidence = way.Contains("plain") ? null : new Evidence(tested, reference + ".batches", folder, Say, ask, isSuspect)
{
    Spoil = !way.Contains("spoil") ? null : (number, hits) =>
    {
        if (image == 2 && number == 300)
        {
            // Hit against miss, so that it shows with every query.
            RayHit was = hits.Span[hits.Length / 2];
            hits.Span[hits.Length / 2] = was with { PrimitiveId = was.IsMiss ? 0 : RayHit.None };
        }
    },
};

var processor = new ProcessorRayTracer();
string checks = reference + ".images";
string[] kept = File.Exists(checks) ? File.ReadAllLines(checks) : [];
string? fromProcessor = kept.Length > 1 ? kept[0] : null, fromCard = kept.Length > 1 ? kept[1] : null;
int code = 0;
for (image = 1; image <= images && code == 0; image++)
{
    // As in the run in which the card was lost: the card rests, while the processor makes the same image.
    if (rest > 0)
    {
        await Task.Delay(TimeSpan.FromSeconds(rest));
        string right = Check((await MakeAsync(processor)).Image);
        if (right != (fromProcessor ??= right))
        {
            Say($"WRONG: the processor's image {right} is not {fromProcessor}");
            code = 8;
            break;
        }
    }

    Say($"START image {image}");
    SarImage? made = null;
    double seconds = 0;
    try
    {
        (made, seconds) = await MakeAsync(evidence ?? tested);
    }
    catch (Exception exception)
    {
        Say($"FAILED image {image}: {exception}");
        code = 10;
    }

    (long batches, string[] findings) = witnessed();
    foreach (string finding in findings.Take(50))
    {
        Say("MARKER " + finding);
    }

    if (findings.Length > 0)
    {
        Say($"MARKER findings in all: {findings.Length}");
        code = 8;
    }

    if (evidence?.HasFailed == true)
    {
        code = 8;
    }

    if (made is null)
    {
        break;
    }

    if (made.Tracer != tested.Name)
    {
        Say(Invariant($"{(code == 0 ? "LOSS" : "STOPPED")} image {image}: made by {made.Tracer}, {seconds:F3} s, check {Check(made)}, the processor's is {fromProcessor}"));
        foreach (Notice notice in made.Info.Notices)
        {
            Say($"notice {notice.Code}: {notice.Text}");
        }

        code = code == 0 ? 9 : code;
        break;
    }

    string check = Check(made);
    Say(Invariant($"image {image}: {seconds:F3} s, check {check}, batches {evidence?.Batches}, new {evidence?.New}, different {evidence?.Different}, marked {batches}")
        + (way.Contains("clock") ? Invariant($", copying {Ms(clock.Copying):F1} ms, waiting {Ms(clock.Waiting):F1} ms") : ""));
    clock.Copying = clock.Waiting = 0;
    if (fromCard is null && card is not null && check != December)
    {
        Say($"WRONG or another scene: the first image {check} is not the one of 28 December, {December}");
        code = 8;
    }

    if (check != (fromCard ??= check))
    {
        Say($"WRONG: image {check} is not {fromCard}" + (evidence?.Different == 0 ? ", although every batch answered as before" : ""));
        code = 8;
    }

    if (evidence?.Different > 0)
    {
        code = 8;
    }

    if (code == 0 && kept.Length < 2 && fromProcessor is not null)
    {
        File.WriteAllLines(checks, kept = [fromProcessor, fromCard]);
    }

    if (code == 0 && evidence?.New > 0)
    {
        evidence.Save();
    }
}

// After a finding nothing is released: the card may still be at work. The process takes it along.
if (card is not null && code == 0)
{
    await card.DisposeAsync();
}

Say($"END {code}");
return code;

static double Ms(long ticks) => Stopwatch.GetElapsedTime(0, ticks).TotalMilliseconds;

static void Say(string text) => Console.WriteLine($"{DateTime.Now:HH:mm:ss.fff} {text}");

async Task<(SarImage Image, double Seconds)> MakeAsync(IRayTracer used)
{
    var centre = new GeoPoint(47.651, 9.481);
    var imager = new SarImager(source, options: new SarOptions { MaxDegreeOfParallelism = threads }, tracer: used);
    GeoPoint below = Geodesy.From(centre, 270, 10_000).Point;
    var radar = new PlatformState(
        new GeoPosition(below.LatitudeDegrees, below.LongitudeDegrees, 3000, VerticalReference.MeanSeaLevel),
        new Velocity(0, 100, 0), null, new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero));
    long begin = Stopwatch.GetTimestamp();
    SarArea area = (await imager.ResolveAsync(
        new SarInputs { CentrePoint = centre, SwathWidthMetres = 1000, AlongTrackLengthMetres = 1000 }, radar, default)).Value;
    SarImage result = await imager.RenderAsync(new SarRequest { Area = area, PixelSpacingMetres = 0.5, MeasurementSeed = 1 }, default);
    return (result, Stopwatch.GetElapsedTime(begin).TotalSeconds);
}

// The same sum as in the run of 28 December, so that its value can be compared.
static string Check(SarImage image)
{
    ulong c = 0xCBF29CE484222325;
    foreach (float v in image.Intensity.Span)
    {
        c = (c ^ BitConverter.SingleToUInt32Bits(v)) * 1099511628211;
    }

    foreach (byte v in image.Mask.Span)
    {
        c = (c ^ v) * 1099511628211;
    }

    return c.ToString("X16", CultureInfo.InvariantCulture);
}

// Windows slows a process without a window down to its efficiency cores.
internal static unsafe class Power
{
    [StructLayout(LayoutKind.Sequential)]
    private struct State
    {
        public uint Version, Control, Mask;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern int SetProcessInformation(nint process, int kind, State* state, int size);

    public static void FullSpeed()
    {
        var state = new State { Version = 1, Control = 1, Mask = 0 };
        Console.WriteLine("full speed set: " + SetProcessInformation(Process.GetCurrentProcess().Handle, 4, &state, sizeof(State)));
    }
}

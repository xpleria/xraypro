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
// Exit 0: every image good; 8: something wrong was found; 9: the card failed, the notice says how; 10: the program could not work,
// or data and scene are not those of 28 December.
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
Evidence? evidence = null;
Func<bool> isSuspect = () => false;
Func<(long Batches, string[] Findings)> witnessed = () => (0, []);
VulkanRayTracer? card = null;
if (way.Contains("card"))
{
    var settings = new CardSettings { Clock = way.Contains("clock") ? clock : null };
#if MARKER
    if (way.Contains("marker") || way.Contains("back"))
    {
        var witness = new CardWitness { ReadsBack = way.Contains("back"), StopsAtFinding = true, Keep = Catch };
        settings = settings with { Witness = witness };
        isSuspect = () =>
        {
            if (!witness.HasStopped)
            {
                return false;
            }

            // The thread that found something may still be saving it.
            if (!witness.WaitUntilNoted(TimeSpan.FromSeconds(10)))
            {
                Say("MARKER: a finding is not noted after 10 s, so it may be missing here");
            }

            return true;
        };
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
    if (card.UnavailableReason is not null || card.DeviceName?.Contains("RTX 3080") != true)
    {
        return 10;
    }
}

// The sums of that day: of all good images of the card, and of all images of the processor.
const string December = "29DEDB2BA09B36E0", DecemberProcessor = "701DBF9081CB2BE8";
int image = 0;
IRayTracer tested = card is null ? new ProcessorRayTracer() : card;
evidence = way.Contains("plain") ? null : new Evidence(tested, reference + ".batches", folder, Say, ask, isSuspect)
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
string expected = card is null ? DecemberProcessor : December;
int code = 0;

// Before the card gets anything: is it the scene of that day at all? Without this another scene would look like a wrong image.
string scene = Check((await MakeAsync(processor)).Image);
Say($"the processor's image: {scene}");
if (scene != DecemberProcessor)
{
    Say($"FAILED: that is not the one of 28 December, {DecemberProcessor}: other data or another scene");
    return 10;
}

for (image = 1; image <= images && code == 0; image++)
{
    // As in the run in which the card was lost: the card rests, while the processor makes the same image.
    if (rest > 0)
    {
        await Task.Delay(TimeSpan.FromSeconds(rest));
        string right = Check((await MakeAsync(processor)).Image);
        if (right != DecemberProcessor)
        {
            Say($"WRONG: the processor's image {right} is not {DecemberProcessor}");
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

    bool isStopped = isSuspect();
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

    if (isStopped || evidence?.HasFailed == true)
    {
        code = 8;
    }

    if (made is null)
    {
        break;
    }

    if (made.Tracer != tested.Name)
    {
        Say(Invariant($"{(code == 0 ? "THE CARD FAILED," : "STOPPED,")} image {image}: made by {made.Tracer}, {seconds:F3} s, check {Check(made)}, the processor's is {DecemberProcessor}"));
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
    if (check != expected)
    {
        Say($"WRONG: image {check} is not {expected}"
            + (evidence is null ? "" : $"; batches with another answer than before: {evidence.Different}, never seen before: {evidence.New}"));
        Save(made, $"wrong-{DateTime.Now:MMdd-HHmmss}.image");
        Say(File.Exists(Path.Combine(folder, "good.image")) ? "to compare with: good.image" : "there is no good image of this run to compare with");
        code = 8;
    }

    if (evidence?.Different > 0)
    {
        code = 8;
    }

    if (code == 0 && !File.Exists(Path.Combine(folder, "good.image")))
    {
        Save(made, "good.image");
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

// To see later which pixels differ: all intensities, then the whole mask, as in the sum. A file that cannot be written must not hide the finding.
void Save(SarImage image, string name)
{
    try
    {
        File.WriteAllBytes(Path.Combine(folder, name), [.. MemoryMarshal.AsBytes(image.Intensity.Span), .. image.Mask.Span]);
    }
    catch (Exception exception)
    {
        Say($"NOT SAVED: {name}: {exception.Message}");
    }
}

#if MARKER
void Catch(string name, byte[] sent, byte[] back, uint[] answer, int count, bool any)
{
    if (evidence is not null)
    {
        evidence.Catch(name, sent, back, answer, count, any);
    }
    else
    {
        Evidence.SaveCaught(folder, Say, name, sent, back, answer, any);
    }
}
#endif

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

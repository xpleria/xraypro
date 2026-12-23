using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Sar.Tracing;

namespace Xpleria.Xraypro.Sar.Tests;

/// <summary>Runs alone: it starts processes of its own, one of which needs a processor for some time.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class MemoryCollection
{
    public const string Name = "memory";
}

/// <summary>The memory counted for an image against what is really held while it is made.</summary>
[Collection(MemoryCollection.Name)]
public sealed class MemoryCountTests
{
    // Tells a process that this test has started what to measure: the kind, the memory allowed, the file for the result.
    private const string Order = "XRAYPRO_TEST_MEMORY_ORDER";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // The beam falls by 0.3 m per metre. Rough ground that falls nearly as fast is hit at long, uneven steps, so many
    // intervals are halved and wait. With "torn", on the same ground, most neighbouring hits do not agree, which fills the
    // waiting lists.
    [Theory]
    [InlineData("level")]
    [InlineData("steep")]
    [InlineData("torn")]
    public async Task TheCountIsNeverBelowTheRealUse(string kind)
    {
        if (Environment.GetEnvironmentVariable(Order) is string order)
        {
            await MeasureAsync(kind, order.Split('|', 3));
            return;
        }

        // The first runs only find the count: each refusal names it as far as it is known by then.
        long count = 1;
        for (int refusals = 0; ; refusals++)
        {
            Assert.InRange(refusals, 0, 5);
            try
            {
                await Render(kind, count, new Watch(0, false, false));
            }
            catch (AcceptedException)
            {
                break;
            }
            catch (RequestTooLargeException refusal)
            {
                string first = refusal.Message.Split(' ')[0];
                Assert.Contains("bytes of memory; MaxMemoryBytes", refusal.Message, StringComparison.Ordinal);
                count = long.Parse(first, CultureInfo.InvariantCulture);
            }
        }

        // Now with exactly that much allowed, in a process where no other test has left anything behind.
        (int exit, string result, string output) = await InOwnProcessAsync(kind, count);
        string all = $"{kind}: {count} bytes counted, exit code {exit}, result '{result}', output:\n{output}";
        long[] seen = [.. result.Split(' ').Select(value => long.TryParse(value, CultureInfo.InvariantCulture, out long number) ? number : -1)];
        Assert.True(exit == 0 && seen.Length == 5 && seen.All(value => value >= 0), $"The process has not measured. {all}");
        (long most, long before, long after) = (seen[0], seen[1], seen[2]);
        string report = $"{kind}: {count} bytes counted, {most} held, {before} before, {after} after, {seen[3]} rays in {seen[4]} calls";
        TestContext.Current.TestOutputHelper!.WriteLine(report);

        // What was in use before the image and is gone after it would hide as much of the image's own memory.
        Assert.True(before - after <= count / 100, $"The start value cannot be trusted, so nothing is measured. {report}\n{all}");

        // The arrays for one batch are always there. Less than them would mean that the measurement is wrong.
        long arrays = 32768L * 3 * (Unsafe.SizeOf<Ray>() + Unsafe.SizeOf<RayHit>());
        Assert.True(most >= arrays, $"Less is held than the {arrays} bytes for one batch. {report}\n{all}");
        Assert.True(most <= count, $"More is held than counted. {report}\n{all}");
    }

    private static async Task<(int Exit, string Result, string Output)> InOwnProcessAsync(string kind, long count)
    {
        string result = Path.GetTempFileName();
        try
        {
            string program = Path.Combine(AppContext.BaseDirectory, typeof(MemoryCountTests).Assembly.GetName().Name!);
            var start = new ProcessStartInfo(OperatingSystem.IsWindows() ? program + ".exe" : program)
            {
                ArgumentList = { "-noAutoReporters", "-method", $"{typeof(MemoryCountTests).FullName}.{nameof(TheCountIsNeverBelowTheRealUse)}" },
                Environment = { [Order] = FormattableString.Invariant($"{kind}|{count}|{result}") },
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using Process process = Process.Start(start)!;
            try
            {
                // Both at once: a full pipe that nobody reads would stop the process.
                string[] output = await Task.WhenAll(
                    process.StandardOutput.ReadToEndAsync(Token), process.StandardError.ReadToEndAsync(Token));
                await process.WaitForExitAsync(Token);
                return (process.ExitCode, await File.ReadAllTextAsync(result, Token), string.Concat(output));
            }
            finally
            {
                if (!process.HasExited)
                {
                    process.Kill();
                }
            }
        }
        finally
        {
            File.Delete(result);
        }
    }

    // The scene is made after the first look, so it is part of what is held.
    private static async Task MeasureAsync(string kind, string[] order)
    {
        if (kind != order[0])
        {
            return;
        }

        var watch = new Watch(await InUseAsync(), kind == "torn", true);
        await Render(kind, long.Parse(order[1], CultureInfo.InvariantCulture), watch);
        long after = await InUseAsync();
        await File.WriteAllTextAsync(
            order[2], FormattableString.Invariant($"{watch.Most} {watch.Before} {after} {watch.Rays} {watch.Calls}"), Token);
    }

    // What ran before may go on into this on the same stack, which would keep its arrays alive for now.
    private static async Task<long> InUseAsync()
    {
        await Task.Delay(50, Token).ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        for (int i = 0; i < 3; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        return GC.GetTotalMemory(true);
    }

    private static async Task Render(string kind, long bytes, Watch watch)
    {
        double fall = kind == "level" ? 0 : 0.29;
        FixedSceneSource scenes = SarImagerTests.Fixed(
            (east, north) => (-fall * Math.Clamp(east, -200, 200)) + (0.5 * Math.Sin(east / 3) * Math.Cos(north / 5)),
            Enumerable.Range(0, 25).Select(i =>
            {
                (float x, float y) = ((i % 5 * 40) - 85, (i / 5 * 40) - 85);
                return Imaging.LineTracerTests.Box(x, x + 10, y, y + 10, (float)(12 - (fall * x))) with { BaseUpMetres = -70 };
            }));
        var options = new SarOptions { MaxDegreeOfParallelism = 1, MaxMemoryBytes = bytes, MaxRays = long.MaxValue };
        await new SarImager(scenes, options: options, tracer: watch).RenderAsync(
            SarImagerTests.Request(200, SarImagerTests.Radar(10_000, 3000)), watch, Token);
    }

    /// <summary>Traces like the processor, takes the image and looks at the memory in use at every step.</summary>
    private sealed class Watch(long before, bool torn, bool looks) : IRayTracer, ISarImageSink
    {
        private readonly Lock _lock = new();

        public long Most { get; private set; }

        public long Before => before;

        public long Rays { get; private set; }

        public int Calls { get; private set; }

        public string Name => "watch";

        public async ValueTask<IRayScene> PrepareAsync(RayGeometry geometry, CancellationToken ct) =>
            new Watched(this, await new ProcessorRayTracer().PrepareAsync(geometry, ct));

        public ValueTask BeginAsync(SarImageHeader header, CancellationToken ct) => default;

        // Slow, so that finished blocks wait.
        public async ValueTask WriteRowsAsync(
            int firstRow, ReadOnlyMemory<float> intensity, ReadOnlyMemory<byte> mask, CancellationToken ct)
        {
            Look();
            await Task.Delay(looks ? 100 : 0, ct);
            Look();
        }

        public ValueTask CompleteAsync(ProductInfo info, CancellationToken ct) => default;

        public ValueTask AbortAsync(Exception reason) => default;

        private void Look()
        {
            if (looks)
            {
                lock (_lock)
                {
                    Most = Math.Max(Most, GC.GetTotalMemory(true) - before);
                }
            }
        }

        private sealed class Watched(Watch owner, IRayScene inner) : IRayScene
        {
            public int PreferredBatchSize => inner.PreferredBatchSize;

            public long SizeBytes => inner.SizeBytes;

            public async ValueTask TraceAsync(ReadOnlyMemory<Ray> rays, Memory<RayHit> hits, RayQuery query, CancellationToken ct)
            {
                if (!owner.Looks)
                {
                    throw new AcceptedException();
                }

                // A waiting list keeps the room it once had, so looking now and then is enough.
                if (owner.Calls++ % 8 == 0)
                {
                    owner.Look();
                }

                owner.Rays += rays.Length;
                await inner.TraceAsync(rays, hits, query, ct);
                for (int i = 0; owner.IsTorn && query == RayQuery.Nearest && i < rays.Length; i++)
                {
                    RayHit hit = hits.Span[i];
                    uint noise = BitConverter.SingleToUInt32Bits(rays.Span[i].Direction.Z) * 2654435761 >> 30;
                    if (!hit.IsMiss)
                    {
                        hits.Span[i] = hit with { Distance = hit.Distance + noise, PrimitiveId = hit.PrimitiveId ^ (noise & 1) };
                    }
                }
            }

            public ValueTask DisposeAsync() => inner.DisposeAsync();
        }

        private bool IsTorn => torn;

        private bool Looks => looks;
    }

    /// <summary>The image has passed all limits and begins; more is not needed to know its count.</summary>
    private sealed class AcceptedException : Exception;
}

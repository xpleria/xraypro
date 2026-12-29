using System.Buffers;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Xpleria.Xraypro.Sar.Tracing;
using static System.FormattableString;

/// <summary>
/// Passes everything on to a tracer and keeps the rays and hits of every batch until the image is traced. Then it compares
/// each batch with what the same rays gave before, in this process or an earlier one. The first batch that differs is saved
/// and traced again: on the same tree, on a new tree and by the processor.
/// </summary>
/// <remarks>
/// The scene is released after the last batch and before the image goes out, so the comparison takes place there: the tree
/// still exists, and none of our work is on the card. The order of the batches changes from image to image, their contents
/// do not: each block of rows is traced from the start by one thread.
/// </remarks>
internal sealed class Evidence(IRayTracer tested, string reference, string folder, Action<string> say, Func<string>? ask, Func<bool> isSuspect) : IRayTracer
{
    private readonly ProcessorRayTracer _processor = new();

    // What the rays of a batch, by their hash, gave when they were traced for the first time.
    private readonly ConcurrentDictionary<UInt128, UInt128> _known = Load(reference);

    public string Name => tested.Name;

    /// <summary>Batches with another answer than before, in all images.</summary>
    public int Different { get; private set; }

    /// <summary>Batches whose rays were never seen before, in the last image.</summary>
    public int New { get; private set; }

    public int Batches { get; private set; }

    /// <summary>Whether the card did not answer the question after the last batch, or a first answer is far from the processor's.</summary>
    public bool HasFailed { get; private set; }

    /// <summary>Answers to change on purpose, to test this program without a card.</summary>
    public Action<int, Memory<RayHit>>? Spoil { get; init; }

    public async ValueTask<IRayScene> PrepareAsync(RayGeometry geometry, CancellationToken ct) =>
        new Scene(this, geometry, await tested.PrepareAsync(geometry, ct));

    // Batches of up to this many rays never go to the card.
    private const int ProcessorBatch = 1024;

    private readonly ConcurrentQueue<(string Name, byte[] Rays, uint[] Answer, int Count, bool Any)> _caught = new();

    /// <summary>Called by the library when the marker finds something: saves it before that batch's memory is looked at again.</summary>
    public void Catch(string name, byte[] sent, byte[] back, uint[] answer, int count, bool any)
    {
        if (count > 0)
        {
            _caught.Enqueue((name, sent, answer, count, any));
            SaveCaught(folder, say, name, sent, back, answer, any);
            return;
        }

        // A scene that came back different. A tree must not be built from it, and its memory must not be released, whatever
        // becomes of the files.
        try
        {
            SaveCaught(folder, say, name, sent, back, answer, any);
        }
        catch (Exception exception)
        {
            say("NOT SAVED: " + exception.Message);
        }
        finally
        {
            say("END 8");
            Environment.Exit(8);
        }
    }

    /// <summary>Tells it first, because writing may fail.</summary>
    public static void SaveCaught(string folder, Action<string> say, string name, byte[] sent, byte[] back, uint[] answer, bool any)
    {
        string file = Path.Combine(folder, Invariant($"caught-{DateTime.Now:MMdd-HHmmss-fff}-{Guid.NewGuid():N}"));
        say($"CAUGHT {name}{(any ? ", any hit" : "")}, to be saved as {Path.GetFileName(file)}");
        File.WriteAllBytes(file + ".sent", sent);
        File.WriteAllBytes(file + ".back", back);
        File.WriteAllBytes(file + ".answer", MemoryMarshal.AsBytes<uint>(answer).ToArray());
    }

    private static ConcurrentDictionary<UInt128, UInt128> Load(string path)
    {
        var known = new ConcurrentDictionary<UInt128, UInt128>();
        if (File.Exists(path))
        {
            foreach (ReadOnlyMemory<UInt128> pair in Pairs(File.ReadAllBytes(path)))
            {
                known[pair.Span[0]] = pair.Span[1];
            }
        }

        return known;
    }

    private static IEnumerable<ReadOnlyMemory<UInt128>> Pairs(byte[] bytes)
    {
        UInt128[] all = MemoryMarshal.Cast<byte, UInt128>(bytes).ToArray();
        for (int i = 0; i + 1 < all.Length; i += 2)
        {
            yield return all.AsMemory(i, 2);
        }
    }

    /// <summary>Keeps what is known for the next process. Only after an image that is known to be good.</summary>
    public void Save()
    {
        UInt128[] all = [.. _known.SelectMany(pair => new[] { pair.Key, pair.Value })];
        File.WriteAllBytes(reference + ".new", MemoryMarshal.AsBytes<UInt128>(all).ToArray());
        File.Move(reference + ".new", reference, overwrite: true);
    }

    private static UInt128 Hash(ReadOnlySpan<byte> bytes, byte query)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData([query]);
        hash.AppendData(bytes);
        return MemoryMarshal.Read<UInt128>(hash.GetHashAndReset());
    }

    // For "any hit" only the question whether something was hit has an answer.
    private static bool Same(RayHit a, RayHit b, RayQuery query) => query == RayQuery.AnyHit
        ? a.IsMiss == b.IsMiss
        : MemoryMarshal.AsBytes(new ReadOnlySpan<RayHit>(in a)).SequenceEqual(MemoryMarshal.AsBytes(new ReadOnlySpan<RayHit>(in b)));

    private sealed class Batch(int number, int count, RayQuery query) : IDisposable
    {
        public readonly Ray[] Rays = ArrayPool<Ray>.Shared.Rent(count);
        public readonly RayHit[] Hits = ArrayPool<RayHit>.Shared.Rent(count);

        public int Number => number;

        public RayQuery Query => query;

        public DateTime Begun { get; } = DateTime.Now;

        public DateTime Ended;

        public bool IsComplete;

        public ReadOnlySpan<Ray> TheRays => Rays.AsSpan(0, count);

        public Span<RayHit> TheHits => Hits.AsSpan(0, count);

        public int Count => count;

        public UInt128 RayHash() => Hash(MemoryMarshal.AsBytes(TheRays), (byte)query);

        public UInt128 HitHash()
        {
            if (query == RayQuery.Nearest)
            {
                return Hash(MemoryMarshal.AsBytes<RayHit>(TheHits), 0);
            }

            var misses = new byte[count];
            for (int i = 0; i < count; i++)
            {
                misses[i] = Hits[i].IsMiss ? (byte)1 : (byte)0;
            }

            return Hash(misses, 1);
        }

        public void Dispose()
        {
            ArrayPool<Ray>.Shared.Return(Rays);
            ArrayPool<RayHit>.Shared.Return(Hits);
        }
    }

    private sealed class Scene(Evidence all, RayGeometry geometry, IRayScene inner) : IRayScene
    {
        private readonly ConcurrentQueue<Batch> _batches = new();
        private int _number, _failed;
        private bool _isLeft;

        public int PreferredBatchSize => inner.PreferredBatchSize;

        public long SizeBytes => inner.SizeBytes;

        public async ValueTask TraceAsync(ReadOnlyMemory<Ray> rays, Memory<RayHit> hits, RayQuery query, CancellationToken ct)
        {
            var batch = new Batch(Interlocked.Increment(ref _number), rays.Length, query);
            rays.Span.CopyTo(batch.Rays);
            _batches.Enqueue(batch);
            try
            {
                await inner.TraceAsync(rays, hits, query, ct);
            }
            catch (RayTracerException exception)
            {
                if (Interlocked.Exchange(ref _failed, 1) == 0)
                {
                    all.Say($"batch {batch.Number}, {batch.Count} rays, begun {batch.Begun:HH:mm:ss.fff}, failed: {exception.Message} {exception.InnerException?.Message}");
                }

                throw;
            }

            all.Spoil?.Invoke(batch.Number, hits[..rays.Length]);
            hits.Span[..rays.Length].CopyTo(batch.Hits);
            batch.Ended = DateTime.Now;
            batch.IsComplete = true;
        }

        public async ValueTask DisposeAsync()
        {
            try
            {
                if (all.Question is { } question && !all.IsSuspect && _failed == 0)
                {
                    // On a thread of its own: this call is not watched by the library.
                    Task<string> asked = Task.Factory.StartNew(question, default, TaskCreationOptions.LongRunning, TaskScheduler.Default);
                    string answer = await Task.WhenAny(asked, Task.Delay(20_000)) == asked ? await asked : "no answer within 20 s";
                    if (answer != "It answers.")
                    {
                        all.Say("QUESTION after the last batch: " + answer);
                        (all.HasFailed, _isLeft) = (true, true);
                    }
                }

                await CompareAsync();
            }
            finally
            {
                while (_batches.TryDequeue(out Batch? batch))
                {
                    batch.Dispose();
                }

                // The card may still use what an incomplete answer belongs to. The process ends soon and takes it along.
                if (!all.IsSuspect && !_isLeft)
                {
                    await inner.DisposeAsync();
                }
            }
        }

        private async Task CompareAsync()
        {
            // Waits until everything that was caught is here.
            _ = all.IsSuspect;
            await JudgeCaughtAsync();
            Batch[] done = [.. _batches.Where(batch => batch.IsComplete).OrderBy(batch => batch.Number)];
            var different = new ConcurrentBag<Batch>();
            var unknown = new ConcurrentBag<Batch>();
            Parallel.ForEach(done, batch =>
            {
                UInt128 hits = batch.HitHash(), known = all._known.GetOrAdd(batch.RayHash(), _ =>
                {
                    unknown.Add(batch);
                    return hits;
                });
                if (known != hits)
                {
                    different.Add(batch);
                }
            });
            (all.New, all.Batches) = (unknown.Count, done.Length);
            await JudgeNewAsync(unknown);
            all.Different += different.Count;
            if (different.IsEmpty)
            {
                return;
            }

            Batch first = different.MinBy(batch => batch.Number)!;
            all.Say($"DIFFERENT: {different.Count} of {done.Length} batches answer otherwise than before, {unknown.Count} have rays never seen before; "
                + $"numbers {string.Join(' ', different.Select(batch => batch.Number).Order().Take(40))}");
            all.Say($"the first is batch {first.Number}, {first.Count} rays, {first.Query}, {first.Begun:HH:mm:ss.fff} to {first.Ended:HH:mm:ss.fff}"
                + ByWhom(first));
            all.Keep(first.Number, first.TheRays, first.TheHits);

            // The processor first: it needs no card, whatever has become of that.
            RayHit[]? right = await AgainAsync("by the processor", first, async () =>
            {
                await using IRayScene scene = await all._processor.PrepareAsync(geometry, default);
                return await TraceAsync(scene, first);
            }, onCard: false);

            // The card only if it has not failed and has finished every batch as far as the marker can tell, and only until
            // the first failure: after that another start of the card would answer.
            RayHit[]? proven = null;
            bool isSmall = first.Count <= ProcessorBatch, mayAsk = !isSmall && !all.IsSuspect && !_isLeft && _failed == 0;
            if (!mayAsk)
            {
                all.Say(isSmall
                    ? "AGAIN: not on the card, because this batch never went there"
                    : "AGAIN: not on the card, because it has failed or may still be at work");
            }

            for (int i = 1; i <= 3 && mayAsk; i++)
            {
                RayHit[]? same = await AgainAsync($"on the same tree, {i}", first, () => TraceAsync(inner, first), onCard: true);
                mayAsk = same is not null;
                proven = same is not null && IsKnown(first, same) ? same : proven;
            }

            if (mayAsk)
            {
                RayHit[]? other = await AgainAsync("on a new tree", first, async () =>
                {
                    // Not released after a failure or an incomplete answer: the card may still use it.
                    IRayScene scene = await all.Tested.PrepareAsync(geometry, default);
                    RayHit[] hits = await TraceAsync(scene, first);
                    if (!all.IsSuspect)
                    {
                        await scene.DisposeAsync();
                    }

                    return hits;
                }, onCard: true);
                proven ??= other is not null && IsKnown(first, other) ? other : null;

                // The old tree lives only as long as its card. If it no longer answers, the new one may be on another start.
                if (other is not null && await AgainAsync("on the same tree, after the new one", first, () => TraceAsync(inner, first), onCard: true) is null)
                {
                    all.Say(all.IsSuspect
                        ? "AGAIN: the old tree gave no complete answer, see MARKER"
                        : "AGAIN: the old tree is gone, so the answer on the new tree says nothing about the tree");
                }
            }

            // Hits that belong to another batch show that this one's never came.
            if ((proven ?? right) is { } better && first.Query == RayQuery.Nearest)
            {
                FindOrigin(first, better, done, proven is not null);
            }
        }

        private static string ByWhom(Batch batch) =>
            batch.Count <= ProcessorBatch ? ", so small that the processor traced it, not the card" : "";

        private bool IsKnown(Batch batch, RayHit[] hits) => all._known[batch.RayHash()] == HashOf(batch, hits);

        // By the processor only: the card may still be at work on them.
        private async Task JudgeCaughtAsync()
        {
            if (all._caught.IsEmpty)
            {
                return;
            }

            await using IRayScene scene = await all._processor.PrepareAsync(geometry, default);
            while (all._caught.TryDequeue(out var caught))
            {
                using var batch = new Batch(0, caught.Count, caught.Any ? RayQuery.AnyHit : RayQuery.Nearest);
                MemoryMarshal.Cast<byte, Ray>(caught.Rays)[..caught.Count].CopyTo(batch.Rays);
                MemoryMarshal.Cast<uint, RayHit>(caught.Answer)[..caught.Count].CopyTo(batch.Hits);
                RayHit[] right = await TraceAsync(scene, batch);

                // An empty place looks like a miss, but it is no answer.
                int[] there = [.. Enumerable.Range(0, batch.Count).Where(i => !caught.Answer.AsSpan(4 * i, 4)[..1].Contains(uint.MaxValue)
                    && !caught.Answer.AsSpan((4 * i) + 2, 2).Contains(uint.MaxValue))];
                int[] far = [.. there.Where(i => IsFar(batch.Hits[i], right[i], batch.Query))];
                all.Say($"CAUGHT {caught.Name}: {batch.Count - there.Length} of {batch.Count} places are empty, {far.Length} of the other {there.Length} hits are far from the processor's"
                    + (far.Length == 0 ? "" : $", the first is {far[0]}, the last {far[^1]}"));
            }
        }

        // What is new becomes the measure for all later images, so the processor looks at it first. Hits at the edge of a
        // surface may differ between the two, a whole batch may not.
        private async Task JudgeNewAsync(IReadOnlyCollection<Batch> unknown)
        {
            if (unknown.Count == 0)
            {
                return;
            }

            await using IRayScene scene = await all._processor.PrepareAsync(geometry, default);
            var judged = new ConcurrentBag<(double Share, int Far, Batch Batch)>();
            await Parallel.ForEachAsync(unknown, async (batch, _) =>
            {
                RayHit[] right = await TraceAsync(scene, batch);
                int far = Enumerable.Range(0, batch.Count).Count(i => IsFar(batch.Hits[i], right[i], batch.Query));
                judged.Add(((double)far / Math.Max(1, batch.Count), far, batch));
            });
            (double share, int most, Batch worst) = judged.MaxBy(one => one.Share);
            all.Say(Invariant($"NEW: {unknown.Count} batches, {judged.Sum(one => (long)one.Far)} of {unknown.Sum(one => (long)one.Count)} hits are far from the processor's, ")
                + Invariant($"most in batch {worst.Number}: {most} of {worst.Count}"));
            if (share > 0.05)
            {
                all.Say("SUSPECT: a batch without an earlier answer is far from the processor's" + ByWhom(worst));
                all.HasFailed = true;
                all.Keep(worst.Number, worst.TheRays, worst.TheHits);
            }
        }

        private static bool IsFar(RayHit a, RayHit b, RayQuery query) => a.IsMiss != b.IsMiss
            || (query == RayQuery.Nearest && !a.IsMiss && !(MathF.Abs(a.Distance - b.Distance) <= 0.001f));

        private static async Task<RayHit[]> TraceAsync(IRayScene scene, Batch batch)
        {
            var hits = new RayHit[batch.Count];
            await scene.TraceAsync(batch.Rays.AsMemory(0, batch.Count), hits, batch.Query, default);
            return hits;
        }

        // Null if there was no answer, or on the card none that is complete.
        private async Task<RayHit[]?> AgainAsync(string where, Batch batch, Func<Task<RayHit[]>> trace, bool onCard)
        {
            RayHit[] hits;
            try
            {
                hits = await trace();
            }
            catch (RayTracerException exception)
            {
                all.Say($"AGAIN {where}: {exception.Message} {exception.InnerException?.Message}");
                return null;
            }

            if (onCard && all.IsSuspect)
            {
                all.Say($"AGAIN {where}: the answer is not complete, see MARKER");
                return null;
            }

            // Card and processor differ in the last bits of the distance, so the greater differences are counted as well.
            int other = 0, far = 0, first = -1, last = -1;
            for (int i = 0; i < batch.Count; i++)
            {
                if (Same(batch.Hits[i], hits[i], batch.Query))
                {
                    continue;
                }

                other++;
                (first, last) = (first < 0 ? i : first, i);
                far += IsFar(batch.Hits[i], hits[i], batch.Query) ? 1 : 0;
            }

            all.Say($"AGAIN {where}: {other} of {batch.Count} hits differ from the first answer, {far} by more than 1 mm or in hit against miss; "
                + $"the first is {first}, the last {last}; the new answer is {(IsKnown(batch, hits) ? "the known one" : "not the known one")}");
            return hits;
        }

        private static UInt128 HashOf(Batch batch, RayHit[] hits)
        {
            using var other = new Batch(batch.Number, batch.Count, batch.Query);
            hits.CopyTo(other.Hits.AsSpan());
            return other.HitHash();
        }

        private void FindOrigin(Batch batch, RayHit[] right, Batch[] done, bool isProven)
        {
            // Against the processor also right hits differ in the last bits, so only those that are far count.
            int[] wrong = [.. Enumerable.Range(0, batch.Count).Where(i => isProven
                ? !Same(batch.Hits[i], right[i], batch.Query)
                : IsFar(batch.Hits[i], right[i], batch.Query))];
            string against = isProven ? "differ from the known answer" : "are far from the processor's, the known answer did not come again";
            int[] telling = [.. wrong.Where(i => !batch.Hits[i].IsMiss)];
            (int Same, Batch? Of) best = (0, null);
            foreach (Batch other in done.Where(other => other != batch && other.Query == RayQuery.Nearest))
            {
                int same = telling.Count(i => i < other.Count && Same(batch.Hits[i], other.Hits[i], RayQuery.Nearest));
                best = same > best.Same ? (same, other) : best;
            }

            all.Say(best.Of is { } from
                ? $"ORIGIN: {wrong.Length} hits {against}; {telling.Length} of them are not misses, {best.Same} equal those of batch {from.Number} at the same places ({from.Begun:HH:mm:ss.fff} to {from.Ended:HH:mm:ss.fff})"
                : $"ORIGIN: {wrong.Length} hits {against}; {telling.Length} of them are not misses, none of them known from another batch of this image");
            foreach (int i in wrong.Take(5))
            {
                all.Say($"EXAMPLE ray {i}: {batch.Rays[i]} | {batch.Hits[i]} | {(isProven ? "known" : "processor")} {right[i]}");
            }
        }
    }

    private IRayTracer Tested => tested;

    private string Folder => folder;

    private Func<string>? Question => ask;

    private bool IsSuspect => isSuspect();

    private void Keep(int number, ReadOnlySpan<Ray> rays, ReadOnlySpan<RayHit> hits)
    {
        string file = Path.Combine(folder, Invariant($"batch-{DateTime.Now:MMdd-HHmmss}-{number}"));
        File.WriteAllBytes(file + ".rays", MemoryMarshal.AsBytes(rays).ToArray());
        File.WriteAllBytes(file + ".hits", MemoryMarshal.AsBytes(hits).ToArray());
    }

    private void Say(string text) => say(text);
}

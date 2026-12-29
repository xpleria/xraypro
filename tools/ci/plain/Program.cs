using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

// The same rhythm of work as an image of the library, without the library, and with answers that are known beforehand.
//   <plain|tree> <images> <seconds of rest> <threads> <queues> [part of the card's name]
// PLAIN_BATCHES: batches per image; PLAIN_SPOIL: number of a batch that gets one wrong bit, to prove the check.
// Exit 0: every answer right; 8: a wrong answer; 9: the card was lost or did not answer; 10: the program could not work.
if (args.Length < 5)
{
    Say("usage: <plain|tree> <images> <seconds of rest> <threads> <queues> [part of the card's name]");
    return 10;
}

const int Greatest = 32_768;
bool withTree = args[0] == "tree";
int images = int.Parse(args[1], CultureInfo.InvariantCulture), threads = int.Parse(args[3], CultureInfo.InvariantCulture);
double rest = double.Parse(args[2], CultureInfo.InvariantCulture);
int queues = Math.Clamp(int.Parse(args[4], CultureInfo.InvariantCulture), 1, 8);
int batches = int.TryParse(Environment.GetEnvironmentVariable("PLAIN_BATCHES"), out int fewer) ? fewer : 1263;
uint spoiled = uint.TryParse(Environment.GetEnvironmentVariable("PLAIN_SPOIL"), out uint spoil) ? spoil : 0;

// The same sizes in every image, about 18,300 on average as in an image of the library.
var random = new Random(1);
int[] sizes = [.. Enumerable.Range(0, batches).Select(_ => Math.Min(random.Next(1_025, 35_620), Greatest))];

Card card;
Work work = withTree ? new TreeWork() : new PlainWork();
try
{
    card = new Card(withTree, threads, queues, args.Length > 5 ? args[5] : null, Greatest);
}
catch (Exception exception)
{
    Say("FAILED at the start: " + exception.Message);
    return exception is CardGoneException ? 9 : 10;
}

Say($"card: {card.Name}; {args[0]}, {threads} threads, {batches} batches, {sizes.Sum(size => (long)size)} inputs per image, rest {rest} s");
int wrong = 0, reported = 0, ended = 0;
var watcher = new Thread(Watch) { IsBackground = true, Priority = ThreadPriority.AboveNormal };
watcher.Start();

for (int image = 1; image <= images && wrong == 0; image++)
{
    Thread.Sleep(TimeSpan.FromSeconds(rest));
    Say($"START image {image}");
    int current = image;
    long begin = Stopwatch.GetTimestamp();
    Exception? failure = null;
    try
    {
        Trees? trees = work is TreeWork scene
            ? card.Build(scene.SmallCorners, scene.SmallIndices, scene.GroundCorners, scene.GroundIndices)
            : null;
        double built = Stopwatch.GetElapsedTime(begin).TotalSeconds;
        int next = -1;
        Thread[] all = [.. card.Slots.Select(slot => new Thread(() =>
        {
            try
            {
                var inputs = new uint[Greatest * 8];
                for (int i; Volatile.Read(ref failure) is null && (i = Interlocked.Increment(ref next)) < batches;)
                {
                    One(slot, current, i, inputs.AsSpan(0, sizes[i] * 8), trees);
                }
            }
            catch (Exception exception)
            {
                Interlocked.CompareExchange(ref failure, exception, null);
            }
        }))];
        Array.ForEach(all, thread => thread.Start());
        Array.ForEach(all, thread => thread.Join());
        if (failure is null)
        {
            if (trees is not null)
            {
                card.Release(trees);
            }

            Say(string.Create(CultureInfo.InvariantCulture,
                $"image {image}: {Stopwatch.GetElapsedTime(begin).TotalSeconds:F3} s, trees {built:F3} s, batches {batches}, wrong {wrong}"));
        }
    }
    catch (Exception exception)
    {
        failure = exception;
    }

    if (failure is not null)
    {
        return Gone(failure);
    }
}

try
{
    card.Close();
}
catch (Exception exception)
{
    return Gone(exception);
}

Volatile.Write(ref ended, 1);
Say($"END {(wrong > 0 ? 8 : 0)}");
return wrong > 0 ? 8 : 0;

void One(Slot slot, int image, int index, Span<uint> inputs, Trees? trees)
{
    int count = inputs.Length / 8;
    uint number = (uint)(((image - 1) * batches) + index + 1);
    work.Fill(((ulong)image << 32) | (uint)index, inputs);
    DateTime from = DateTime.Now;
    card.Compute(slot, inputs, number, trees);
    DateTime to = DateTime.Now;
    if (number == spoiled)
    {
        Card.Spoil(slot, count);
    }

    ReadOnlySpan<uint> answer = Card.Answer(slot, count);
    string proof = Proof(answer, count, number);
    (int bad, int first, int last) = Judge(inputs, answer);
    if (bad == 0 && proof == "complete")
    {
        return;
    }

    // Kept before anything else: what came late would change it.
    uint[] kept = answer.ToArray();
    Interlocked.Increment(ref wrong);
    string which = $"batch {number} in image {image}, place {slot.Number}, queue {slot.Queue}, {from:HH:mm:ss.fff} to {to:HH:mm:ss.fff}, "
        + $"{bad} of {count} answers, first {first}, last {last}, marker: {proof}";
    if (Interlocked.Exchange(ref reported, 1) != 0)
    {
        Say("WRONG as well: " + which);
        return;
    }

    Say("WRONG: " + which);
    File.WriteAllBytes($"wrong-{number}.inputs", MemoryMarshal.AsBytes(inputs).ToArray());
    File.WriteAllBytes($"wrong-{number}.answers", MemoryMarshal.AsBytes<uint>(kept).ToArray());
    for (int i = 0, shown = 0; i < count && shown < 3; i++)
    {
        if (work.Judge(inputs.Slice(8 * i, 8), kept.AsSpan(4 * i, 4)) is { } right)
        {
            Say($"EXAMPLE {i}: input {Hex(inputs.Slice(8 * i, 8))} | right {right} | found {Hex(kept.AsSpan(4 * i, 4))}");
            shown++;
        }
    }

    // An answer that only came late is there now.
    Thread.Sleep(100);
    ReadOnlySpan<uint> later = Card.Answer(slot, count);
    Say("later, the same memory: " + (later.SequenceEqual(kept) ? "the same" : Judge(inputs, later).Bad == 0 ? "complete" : "changed, but still wrong"));
    card.Compute(slot, inputs, number, trees);
    ReadOnlySpan<uint> again = Card.Answer(slot, count);
    Say($"the same inputs once more: {Judge(inputs, again).Bad} wrong, marker: {Proof(again, count, number)}");
}

(int Bad, int First, int Last) Judge(ReadOnlySpan<uint> inputs, ReadOnlySpan<uint> answer)
{
    (int bad, int first, int last) = (0, -1, -1);
    for (int i = 0; i < inputs.Length / 8; i++)
    {
        if (work.Judge(inputs.Slice(8 * i, 8), answer.Slice(4 * i, 4)) is not null)
        {
            (bad, first, last) = (bad + 1, first < 0 ? i : first, i);
        }
    }

    return (bad, first, last);
}

// What each group wrote behind the answers: the batch's number from the commands and twice from behind the inputs.
static string Proof(ReadOnlySpan<uint> answer, int count, uint number)
{
    int missing = 0, old = 0, inputs = 0, groups = (count + 63) / 64;
    for (int group = 0; group < groups; group++)
    {
        ReadOnlySpan<uint> proof = answer.Slice(4 * (count + group), 4);
        if (proof.Contains(uint.MaxValue))
        {
            missing++;
        }
        else if (proof[0] != number || proof[3] != group)
        {
            old++;
        }
        else if (proof[1] != number || proof[2] != number)
        {
            inputs++;
        }
    }

    return missing + old + inputs == 0
        ? "complete"
        : $"of {groups} groups {missing} not copied back, {old} not computed (an older batch's), {inputs} without their inputs";
}

int Gone(Exception exception)
{
    // Nothing is released: after a wait that ended too early the card may still use it.
    Volatile.Write(ref ended, 1);
    Say($"{(exception is CardGoneException ? "LOSS" : "FAILED")}: {exception.Message}");
    foreach (Slot slot in card.AllSlots.Where(slot => slot.Submitted != 0))
    {
        Say(string.Create(CultureInfo.InvariantCulture,
            $"place {slot.Number}, queue {slot.Queue}: last submission {Stopwatch.GetElapsedTime(slot.Submitted).TotalMilliseconds:F1} ms ago"));
    }

    int code = exception is CardGoneException ? 9 : 10;
    Say($"END {code}");
    return code;
}

void Watch()
{
    bool told = false;
    while (Volatile.Read(ref ended) == 0)
    {
        Thread.Sleep(500);
        string[] slow = [.. card.AllSlots.Select(slot => slot.Hangs(5)).OfType<string>()];
        if (slow.Length > 0 && !told)
        {
            told = true;
            Array.ForEach(slow, line => Say("SLOW " + line));
        }

        if (card.AllSlots.Any(slot => slot.Hangs(60) is not null))
        {
            Array.ForEach(slow, line => Say("HANGS " + line));
            Say("END 9");

            // Not a normal end, which could wait for the driver.
            Environment.FailFast("a call to the driver hangs");
        }
    }
}

static string Hex(ReadOnlySpan<uint> words) => string.Join(' ', words.ToArray().Select(word => word.ToString("X8", CultureInfo.InvariantCulture)));

static void Say(string text) => Console.WriteLine($"{DateTime.Now:HH:mm:ss.fff} {text}");

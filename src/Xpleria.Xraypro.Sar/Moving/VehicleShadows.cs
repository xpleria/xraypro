using System.Numerics;
using System.Runtime.CompilerServices;
using Xpleria.Xraypro.Sar.Imaging;

namespace Xpleria.Xraypro.Sar.Moving;

/// <summary>A vehicle in one step of the exposure, as an upright box in the coordinates of an <see cref="ImageFrame"/>.</summary>
/// <param name="Step">Number of the step.</param>
/// <param name="Middle">Its middle.</param>
/// <param name="Ahead">From the middle to its front.</param>
/// <param name="Left">From the middle to its left side.</param>
/// <param name="Low">A height below which the ground hides it.</param>
/// <param name="Top">Its highest place.</param>
internal readonly record struct VehicleBox(
    int Step, (double Across, double Along) Middle, (double Across, double Along) Ahead, (double Across, double Along) Left,
    double Low, double Top);

/// <summary>
/// What moving vehicles hide of the scene. A vehicle never changes what the radar sees of the ground or a wall, only whether
/// it sees it. So the scene is traced once, and each echo keeps the share of the steps in which no vehicle stands in front.
/// </summary>
internal sealed class VehicleShadows
{
    private readonly ImageFrame _frame;
    private readonly int _steps;
    private readonly int _firstLine;
    private readonly int[] _starts;
    private Cut[] _cuts = [];

    private VehicleShadows(ImageFrame frame, int steps)
    {
        _frame = frame;
        _steps = steps;
        _firstLine = -frame.BorderRows * ImageFrame.Density;
        _starts = new int[LinesOf(frame) + 1];
    }

    /// <summary>Number of vehicles that hide something.</summary>
    public int Count { get; private set; }

    /// <summary>Number of vehicles whose shadow may be in the image but is left out.</summary>
    public int LeftOut { get; private set; }

    /// <summary>Memory of the shadows.</summary>
    public long SizeBytes { get; private set; }

    /// <summary>Finds the lines that each vehicle crosses, in the order given.</summary>
    /// <param name="frame">Where the image lies.</param>
    /// <param name="steps">Steps of the exposure, at most 64.</param>
    /// <param name="vehicles">The steps in which each one stands on the ground of the scene.</param>
    /// <param name="most">Greatest number of vehicles.</param>
    /// <param name="mostBytes">Memory for them. It must not depend on the number of threads, or the image would.</param>
    /// <param name="ct">Cancels the work.</param>
    /// <returns>Null if no vehicle can hide anything.</returns>
    public static VehicleShadows? Create(
        ImageFrame frame, int steps, IEnumerable<IReadOnlyList<VehicleBox>> vehicles, int most, long mostBytes, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(steps, 64);
        VehicleShadows? shadows = null;
        var chosen = new List<IReadOnlyList<VehicleBox>>();
        var lines = new List<int>();
        long cuts = 0;
        foreach (IReadOnlyList<VehicleBox> boxes in vehicles)
        {
            ct.ThrowIfCancellationRequested();
            shadows ??= new VehicleShadows(frame, steps);
            lines.Clear();
            foreach (VehicleBox box in boxes)
            {
                (int first, int end) = shadows.LinesOf(box);
                for (int line = first; line < end; line++)
                {
                    if (shadows.CutOf(box, line) is not null)
                    {
                        lines.Add(line);
                    }
                }
            }

            if (lines.Count == 0)
            {
                continue;
            }

            long bytes = ((cuts + lines.Count) * Unsafe.SizeOf<Cut>()) + ((long)sizeof(int) * shadows._starts.Length)
                + ((long)Unsafe.SizeOf<VehicleBox>() * steps * (chosen.Count + 1));
            if (chosen.Count >= most || bytes > mostBytes || cuts + lines.Count > Array.MaxLength)
            {
                shadows.LeftOut++;
                continue;
            }

            chosen.Add(boxes);
            cuts += lines.Count;
            shadows.SizeBytes = bytes;
            foreach (int line in lines)
            {
                shadows._starts[line + 1]++;
            }
        }

        if (shadows is null || (chosen.Count == 0 && shadows.LeftOut == 0))
        {
            return null;
        }

        shadows.Count = chosen.Count;
        shadows.Fill(chosen, (int)cuts, ct);
        return shadows;
    }

    /// <summary>The share of the exposure in which the radar sees a place; exactly 1 if no vehicle ever hides it.</summary>
    /// <param name="line">Line of the image; negative in the rows before it.</param>
    /// <param name="angle">Angle of the ray from straight down.</param>
    /// <param name="range">Distance of the place from the radar.</param>
    public double SeenShare(int line, double angle, double range)
    {
        int own = line - _firstLine;
        ReadOnlySpan<Cut> cuts = _cuts.AsSpan(_starts[own].._starts[own + 1]);

        // Those that begin after the ray cannot hold it.
        (int low, int high) = (0, cuts.Length);
        while (low < high)
        {
            int middle = (low + high) / 2;
            (low, high) = cuts[middle].From <= angle ? (middle + 1, high) : (low, middle);
        }

        // Two vehicles in front of a place in the same step hide it once.
        ulong hidden = 0;
        for (int i = low - 1; i >= 0 && cuts[i].Reach >= angle; i--)
        {
            if (cuts[i].Hides(angle, range))
            {
                hidden |= 1UL << cuts[i].Step;
            }
        }

        return 1 - ((double)BitOperations.PopCount(hidden) / _steps);
    }

    private static int LinesOf(ImageFrame frame) => (frame.Rows + (2 * frame.BorderRows)) * ImageFrame.Density;

    private void Fill(List<IReadOnlyList<VehicleBox>> vehicles, int count, CancellationToken ct)
    {
        for (int line = 1; line < _starts.Length; line++)
        {
            _starts[line] += _starts[line - 1];
        }

        _cuts = new Cut[count];
        int[] next = _starts[..^1];
        foreach (VehicleBox box in vehicles.SelectMany(boxes => boxes))
        {
            ct.ThrowIfCancellationRequested();
            (int first, int end) = LinesOf(box);
            for (int line = first; line < end; line++)
            {
                if (CutOf(box, line) is Cut cut)
                {
                    _cuts[next[line]++] = cut;
                }
            }
        }

        for (int line = 0; line + 1 < _starts.Length; line++)
        {
            Span<Cut> cuts = _cuts.AsSpan(_starts[line].._starts[line + 1]);
            cuts.Sort((a, b) => a.From.CompareTo(b.From));
            double reach = double.NegativeInfinity;
            foreach (ref Cut cut in cuts)
            {
                reach = Math.Max(reach, cut.To);
                cut = cut with { Reach = reach };
            }
        }
    }

    // Lines that may cross a box, counted from the first one before the image. One more on each side is room for rounding.
    private (int First, int End) LinesOf(in VehicleBox box)
    {
        double start = _frame.Line(_firstLine).Along;
        double around = Math.Abs(box.Ahead.Along) + Math.Abs(box.Left.Along);
        int lines = _starts.Length - 1;
        return (
            (int)Math.Clamp(Math.Floor((box.Middle.Along - around - start) / _frame.LineSpacingMetres), 0, lines),
            (int)Math.Clamp(Math.Ceiling((box.Middle.Along + around - start) / _frame.LineSpacingMetres) + 1, 0, lines));
    }

    // The walls of the box are upright, so the plane of a line cuts it in a rectangle. Null if it misses the box, or if no
    // ray of the line can meet it.
    private Cut? CutOf(in VehicleBox box, int line)
    {
        LinePlane plane = _frame.Line(_firstLine + line);
        (double near, double far) = (double.PositiveInfinity, double.NegativeInfinity);
        (double Across, double Along) from = Corner(box, 3);
        for (int i = 0; i < 4; i++)
        {
            (double Across, double Along) to = Corner(box, i);
            if ((from.Along <= plane.Along) != (to.Along <= plane.Along))
            {
                double across = from.Across
                    + ((to.Across - from.Across) * (plane.Along - from.Along) / (to.Along - from.Along)) - plane.RadarAcross;
                (near, far) = (Math.Min(near, across), Math.Max(far, across));
            }

            from = to;
        }

        double down = plane.RadarUp - box.Top;
        (int first, int end) = _frame.RaysOf(_firstLine + line);
        if (!(near > 0 && near < far && down > 0) || first >= end)
        {
            return null;
        }

        (double low, double high) = (Math.Atan2(near, plane.RadarUp - box.Low), Math.Atan2(far, down));
        return high >= plane.AngleTo(_frame.TargetAcross(first)) && low <= plane.AngleTo(_frame.TargetAcross(end - 1))
            ? new Cut(low, high, 0, near, down, box.Step)
            : null;
    }

    private static (double Across, double Along) Corner(in VehicleBox box, int number)
    {
        int ahead = number is 0 or 1 ? 1 : -1;
        int left = number is 1 or 2 ? 1 : -1;
        return (
            box.Middle.Across + (ahead * box.Ahead.Across) + (left * box.Left.Across),
            box.Middle.Along + (ahead * box.Ahead.Along) + (left * box.Left.Along));
    }

    /// <summary>A vehicle in one step, cut by the plane of a line.</summary>
    /// <param name="From">Smallest angle from straight down at which a ray meets it.</param>
    /// <param name="To">Greatest angle.</param>
    /// <param name="Reach">Greatest <paramref name="To"/> of this one and those before it in the line.</param>
    /// <param name="Near">Distance of its near side from the radar, on the level.</param>
    /// <param name="Down">Depth of its top below the radar.</param>
    /// <param name="Step">Number of the step.</param>
    private readonly record struct Cut(double From, double To, double Reach, double Near, double Down, int Step)
    {
        /// <summary>Whether a ray meets it before the place at a distance. The ray enters through the top or the near side.</summary>
        public bool Hides(double angle, double range)
        {
            if (angle < From || angle > To)
            {
                return false;
            }

            (double sine, double cosine) = Trigonometry.SinCos(angle);
            return Math.Max(Near / sine, Down / cosine) < range;
        }
    }
}

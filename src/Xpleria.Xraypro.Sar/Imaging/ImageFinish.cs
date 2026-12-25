using System.Collections.Concurrent;
using System.Numerics;
using System.Runtime.InteropServices;
using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.Sar.Imaging;

/// <summary>
/// The last step of an image: noise floor, resolution and speckle in one filter. It takes the rows of a picture that is
/// wider than the image by a border on every side, and gives the rows of the image as soon as they are complete.
/// </summary>
internal sealed class ImageFinish : IPixelRows
{
    /// <summary>Resolution in pixels if a request names none.</summary>
    public const double UsualResolution = 1.5;

    // Rows taken at once at most.
    private const int MostRows = BlockRenderer.UsualRows;

    private readonly int _rows;
    private readonly int _made;
    private readonly int _border;
    private readonly float[] _weights;
    private readonly int _looks;
    private readonly int _planes;
    private readonly float _noise;
    private readonly PhiloxKey? _speckle;
    private readonly int _firstRow;
    private readonly int _firstColumn;

    // The rows that are still needed, in turn: filtered along the row, one part after the other, and their states.
    private readonly int _slots;
    private readonly float[] _filtered;
    private readonly byte[] _states;

    private readonly float[] _values;

    // Arrays of the workers, kept from call to call. New ones each time would be large garbage that .NET clears late:
    // about 1 GB over a picture of 10,000 x 10,000 pixels.
    private readonly ConcurrentBag<Buffers> _buffers = [];
    private SemaphoreSlim _cores = new(1);
    private int _taken;
    private int _given;
    private int _firstGiven;

    /// <param name="image">The finished image.</param>
    /// <param name="resolution">Width of the filter at half height in pixels; 0 leaves it out.</param>
    /// <param name="noise">Added to every pixel.</param>
    /// <param name="speckle">Key of the random numbers; null gives the mean that speckle would have.</param>
    /// <param name="looks">Independent patterns that are averaged; only with speckle.</param>
    public ImageFinish(ImageGrid image, double resolution, double noise, PhiloxKey? speckle, int looks)
        : this(image.Rows, image.Columns, image.FirstRow, image.FirstColumn, resolution, noise, speckle, looks)
    {
    }

    /// <summary>The same for an image whose first pixel is given as whole pixels from the anchor.</summary>
    internal ImageFinish(
        int rows, int columns, double firstRow, double firstColumn, double resolution, double noise, PhiloxKey? speckle, int looks)
    {
        (_rows, Columns) = (rows, columns);
        _border = Border(resolution);
        _made = columns + (2 * _border);
        _weights = Weights(resolution, speckle is not null);
        _looks = looks;
        _planes = Planes(speckle is not null, looks);
        _noise = (float)noise;
        _speckle = speckle;
        (_firstRow, _firstColumn) = ((int)firstRow - _border, (int)firstColumn - _border);
        _slots = MostRows + (2 * _border);
        _filtered = new float[checked(_slots * _planes * columns)];
        _states = new byte[checked(_slots * columns)];
        _values = new float[checked(MostRows * columns)];
    }

    /// <inheritdoc/>
    public int Columns { get; }

    /// <summary>Pixels that the picture needs around the image.</summary>
    /// <param name="resolution">Resolution in pixels.</param>
    public static int Border(double resolution) => (int)Math.Ceiling(2 * resolution);

    /// <summary>Memory that is held.</summary>
    /// <param name="columns">Columns of the image.</param>
    /// <param name="resolution">Resolution in pixels.</param>
    /// <param name="speckle">Whether there is speckle.</param>
    /// <param name="looks">Number of looks.</param>
    public static long HeldBytes(long columns, double resolution, bool speckle, int looks) =>
        ((MostRows + (2 * Border(resolution))) * columns * ((Planes(speckle, looks) * sizeof(float)) + 1))
        + (MostRows * columns * sizeof(float));

    /// <summary>Memory that each thread needs beside that.</summary>
    /// <param name="columns">Columns of the image.</param>
    /// <param name="resolution">Resolution in pixels.</param>
    /// <param name="speckle">Whether there is speckle.</param>
    /// <param name="looks">Number of looks.</param>
    public static long ThreadBytes(long columns, double resolution, bool speckle, int looks) =>
        (columns + (2 * Border(resolution))) * (((Planes(speckle, looks) + 1) * sizeof(float)) + 1);

    /// <summary>
    /// Weights of the filter along one direction. For speckle their squares add up to 1, so the mean brightness stays.
    /// Without it these squares are the weights.
    /// </summary>
    internal static float[] Weights(double resolution, bool speckle)
    {
        int border = Border(resolution);
        double[] weights = [.. Enumerable.Range(-border, (2 * border) + 1)
            .Select(k => k == 0 ? 1 : Math.Pow(2, -2.0 * k * k / (resolution * resolution)))];
        double sum = weights.Sum(weight => weight * weight);
        return [.. weights.Select(weight => (float)(speckle ? weight / Math.Sqrt(sum) : weight * weight / sum))];
    }

    /// <summary>
    /// Shares the cores with the tracing. One is waited for, more are taken only while they are free: if this work falls
    /// behind, the tracing waits for it and leaves its cores.
    /// </summary>
    public void Share(SemaphoreSlim cores) => _cores = cores;

    /// <summary>Takes rows of the picture, in order and without gaps, and gives those of the image that are complete.</summary>
    /// <returns>First row and number, perhaps 0. They can be read here until the next call.</returns>
    public async Task<(int FirstRow, int Rows)> TakeAsync(IPixelRows picture, int firstRow, int rows, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfNotEqual(firstRow, _taken);
        ArgumentOutOfRangeException.ThrowIfNotEqual(picture.Columns, _made);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(rows, MostRows);
        await EachAsync(
            firstRow, rows, (row, buffers) => Along(picture, row, buffers.Values, buffers.States, buffers.Parts), ct)
            .ConfigureAwait(false);
        _taken += rows;

        _firstGiven = _given;
        int ready = Math.Max(0, Math.Min(_rows, _taken - (2 * _border)) - _given);
        await EachAsync(
            _firstGiven, ready, (row, buffers) => Across(row, buffers.Values.AsSpan(0, Columns)), ct).ConfigureAwait(false);
        _given += ready;
        return (_firstGiven, ready);
    }

    /// <inheritdoc/>
    public void Read(int row, Span<float> values, Span<byte> states)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)(row - _firstGiven), (uint)(_given - _firstGiven), nameof(row));
        _values.AsSpan((row - _firstGiven) * Columns, Columns).CopyTo(values);

        // What a pixel shows does not depend on how sharp the image is.
        _states.AsSpan((row + _border) % _slots * Columns, Columns).CopyTo(states);
    }

    private static int Planes(bool speckle, int looks) => speckle ? 2 * looks : 1;

    // Does the rows on one core and on all others that are free now.
    private async Task EachAsync(int first, int count, Action<int, Buffers> make, CancellationToken ct)
    {
        if (count == 0)
        {
            return;
        }

        await _cores.WaitAsync(ct).ConfigureAwait(false);
        int next = first;
        var work = new List<Task> { Task.Run(Work, CancellationToken.None) };
        while (work.Count < count && _cores.Wait(0, CancellationToken.None))
        {
            work.Add(Task.Run(Work, CancellationToken.None));
        }

        await Task.WhenAll(work).ConfigureAwait(false);

        void Work()
        {
            Buffers? buffers = null;
            try
            {
                buffers = _buffers.TryTake(out Buffers? kept) ? kept : new Buffers(_made, _planes);
                for (int row = Interlocked.Increment(ref next) - 1; row < first + count; row = Interlocked.Increment(ref next) - 1)
                {
                    ct.ThrowIfCancellationRequested();
                    make(row, buffers);
                }
            }
            finally
            {
                if (buffers is not null)
                {
                    _buffers.Add(buffers);
                }

                _cores.Release();
            }
        }
    }

    // One row of the picture: noise, random numbers, and the filter along the row.
    private void Along(IPixelRows picture, int row, float[] values, byte[] states, float[] parts)
    {
        picture.Read(row, values, states);
        int slot = row % _slots;
        states.AsSpan(_border, Columns).CopyTo(_states.AsSpan(slot * Columns, Columns));
        for (int column = 0; column < _made; column++)
        {
            float power = values[column] + _noise;
            if (_speckle is PhiloxKey key)
            {
                Scatter(key, row, column, power, parts);
            }
            else
            {
                parts[column] = power;
            }
        }

        for (int plane = 0; plane < _planes; plane++)
        {
            Span<float> sum = _filtered.AsSpan(((slot * _planes) + plane) * Columns, Columns);
            sum.Clear();
            for (int k = 0; k < _weights.Length; k++)
            {
                AddScaled(sum, parts.AsSpan((plane * _made) + k, Columns), _weights[k]);
            }
        }
    }

    // For every look a complex number with independent normal parts, whose power has the given mean. The counter is the
    // pixel's place in the grid of the series, so the pattern goes on in the next image.
    private void Scatter(PhiloxKey key, int row, int column, float power, float[] parts)
    {
        uint down = unchecked((uint)(_firstRow + row));
        uint right = unchecked((uint)(_firstColumn + column));
        for (int look = 0; look < _looks; look += 2)
        {
            PhiloxBlock random = Philox.Generate(key, new PhiloxBlock(down, right, (uint)look / 2, 0));
            Put(look, random.Word0, random.Word1);
            if (look + 1 < _looks)
            {
                Put(look + 1, random.Word2, random.Word3);
            }
        }

        void Put(int look, uint size, uint turn)
        {
            const double Unit = 1.0 / 4294967296.0;
            float amplitude = MathF.Sqrt(-power * MathF.Log((float)((size + 1.0) * Unit)));
            (float sine, float cosine) = Trigonometry.SinCos((float)(turn * (2 * Math.PI * Unit)));
            parts[(2 * look * _made) + column] = amplitude * cosine;
            parts[(((2 * look) + 1) * _made) + column] = amplitude * sine;
        }
    }

    // One row of the image: the filter across the rows, then power and mean over the looks.
    private void Across(int row, Span<float> sum)
    {
        Span<float> result = _values.AsSpan((row - _firstGiven) * Columns, Columns);
        result.Clear();
        for (int plane = 0; plane < _planes; plane++)
        {
            sum.Clear();
            for (int k = 0; k < _weights.Length; k++)
            {
                int slot = (row + k) % _slots;
                AddScaled(sum, _filtered.AsSpan(((slot * _planes) + plane) * Columns, Columns), _weights[k]);
            }

            if (_speckle is null)
            {
                sum.CopyTo(result);
            }
            else
            {
                AddSquares(result, sum, 1f / _looks);
            }
        }
    }

    // Each value is calculated by itself with the same steps, so it does not matter how many are done at once.
    private static void AddScaled(Span<float> sum, ReadOnlySpan<float> values, float weight)
    {
        Span<Vector<float>> sums = MemoryMarshal.Cast<float, Vector<float>>(sum);
        ReadOnlySpan<Vector<float>> many = MemoryMarshal.Cast<float, Vector<float>>(values);
        for (int i = 0; i < sums.Length; i++)
        {
            sums[i] += many[i] * weight;
        }

        for (int i = sums.Length * Vector<float>.Count; i < sum.Length; i++)
        {
            sum[i] += values[i] * weight;
        }
    }

    private static void AddSquares(Span<float> sum, ReadOnlySpan<float> values, float weight)
    {
        Span<Vector<float>> sums = MemoryMarshal.Cast<float, Vector<float>>(sum);
        ReadOnlySpan<Vector<float>> many = MemoryMarshal.Cast<float, Vector<float>>(values);
        for (int i = 0; i < sums.Length; i++)
        {
            sums[i] += many[i] * many[i] * weight;
        }

        for (int i = sums.Length * Vector<float>.Count; i < sum.Length; i++)
        {
            sum[i] += values[i] * values[i] * weight;
        }
    }

    // What one worker needs for a row.
    private sealed class Buffers(int columns, int planes)
    {
        public float[] Values { get; } = new float[columns];

        public byte[] States { get; } = new byte[columns];

        public float[] Parts { get; } = new float[planes * columns];
    }
}

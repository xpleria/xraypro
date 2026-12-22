using System.Globalization;
using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.Sar.Imaging;

/// <summary>
/// Contributions that land in a row other than those being traced. Several threads may add. A row is taken out once
/// nothing more can land in it.
/// </summary>
internal sealed class DistantContributions
{
    // Three numbers of 64 bits, and as much again that a growing list keeps free.
    private const int EntryBytes = 48;

    // The list of a row, its first four places and its entry in the dictionary.
    private const int RowBytes = 200;

    private readonly int _rows;
    private readonly long _mostBytes;
    private long _bytes;
    private readonly Dictionary<int, List<(double From, double To, double Energy)>> _byRow = [];
    private readonly Lock _lock = new();

    /// <param name="rows">Rows of the image.</param>
    /// <param name="mostBytes">Memory they may take.</param>
    public DistantContributions(int rows, long mostBytes)
    {
        _rows = rows;
        _mostBytes = mostBytes;
    }

    /// <summary>
    /// Keeps energy for a row, spread evenly between two column coordinates like <see cref="RowSums.Add"/>. What lies
    /// outside the image is left out.
    /// </summary>
    /// <exception cref="RequestTooLargeException">There is no memory left for it.</exception>
    public void Add(int row, double from, double to, double energy)
    {
        if (row < 0 || row >= _rows)
        {
            return;
        }

        lock (_lock)
        {
            bool known = _byRow.TryGetValue(row, out List<(double From, double To, double Energy)>? kept);
            _bytes += EntryBytes + (known ? 0 : RowBytes);
            if (_bytes > _mostBytes)
            {
                throw new RequestTooLargeException(string.Create(
                    CultureInfo.InvariantCulture,
                    $"The reflections that land in other rows need {_bytes} bytes or more; MaxMemoryBytes leaves {_mostBytes} for them."));
            }

            if (kept is null)
            {
                _byRow.Add(row, kept = []);
            }

            kept.Add((from, to, energy));
        }
    }

    /// <summary>Moves what is kept for some rows into the sums. A second call finds nothing.</summary>
    public void MoveTo(RowSums sums, int firstRow, int rows)
    {
        lock (_lock)
        {
            if (_byRow.Count == 0)
            {
                return;
            }

            for (int row = firstRow; row < firstRow + rows; row++)
            {
                if (_byRow.Remove(row, out List<(double From, double To, double Energy)>? kept))
                {
                    _bytes -= RowBytes + ((long)kept.Count * EntryBytes);
                    foreach ((double from, double to, double energy) in kept)
                    {
                        sums.Add(row, from, to, energy);
                    }
                }
            }
        }
    }
}

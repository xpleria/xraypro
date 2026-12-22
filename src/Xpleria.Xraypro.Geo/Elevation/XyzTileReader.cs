using System.Globalization;
using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.Geo.Elevation;

/// <summary>Reads XYZ sample centres on a regular grid.</summary>
internal static class XyzTileReader
{
    internal static ElevationRaster Read(TextReader input, CancellationToken ct = default)
    {
        var points = new Dictionary<(double X, double Y), double>();
        var xs = new HashSet<double>();
        var ys = new HashSet<double>();
        var lineNumber = 0;
        while (input.ReadLine() is { } line)
        {
            if ((++lineNumber & 0xFFFF) == 0)
            {
                ct.ThrowIfCancellationRequested();
            }

            var remaining = line.AsSpan();
            if (!ReadNumber(ref remaining, out var x) || !ReadNumber(ref remaining, out var y)
                || !ReadNumber(ref remaining, out var z) || !remaining.Trim().IsEmpty
                || !double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(z)
                || z > float.MaxValue || z < -float.MaxValue)
            {
                throw Error($"Malformed XYZ line {lineNumber}.");
            }

            var key = (x, y);
            if (points.TryGetValue(key, out var previous) && previous != z)
            {
                throw Error($"Conflicting duplicate XYZ point on line {lineNumber}.");
            }
            points[key] = z;
            xs.Add(x);
            ys.Add(y);
        }

        if (points.Count == 0)
        {
            throw Error("XYZ file is empty.");
        }
        var (minX, spacingX, columns) = Axis(xs);
        var (minY, spacingY, rows) = Axis(ys);
        if (Math.Abs(spacingX - spacingY) > spacingX * 1e-3)
        {
            throw Error("XYZ coordinates do not form a grid of square cells.");
        }
        var count = (long)columns * rows;
        if (count > Array.MaxLength)
        {
            throw Error("XYZ grid is too large.");
        }
        var heights = new float[(int)count];
        Array.Fill(heights, float.NaN);
        foreach (var (point, height) in points)
        {
            var column = (int)Math.Round((point.X - minX) / spacingX);
            var row = (int)Math.Round((point.Y - minY) / spacingY);
            heights[(row * columns) + column] = (float)height;
        }
        return new ElevationRaster(columns, rows, minX, minY, spacingX, spacingY, heights);
    }

    private static (double Min, double Spacing, int Count) Axis(HashSet<double> values)
    {
        var coordinates = values.Order().ToArray();
        if (coordinates.Length < 2)
        {
            throw Error("XYZ spacing cannot be inferred from a single coordinate.");
        }
        // The largest step that all coordinates share: a gappy grid need not show it between neighbours.
        var spacing = double.PositiveInfinity;
        for (var i = 1; i < coordinates.Length; i++)
        {
            spacing = Math.Min(spacing, coordinates[i] - coordinates[i - 1]);
        }

        var slack = spacing * 1e-3;
        for (var i = 1; i < coordinates.Length; i++)
        {
            var other = coordinates[i] - coordinates[i - 1];
            while (other > slack)
            {
                (spacing, other) = (other, spacing % other);
                if (spacing - other < slack)
                {
                    other = 0;
                }
            }
        }

        // The whole width gives the step more exactly than one difference does.
        spacing = (coordinates[^1] - coordinates[0]) / Math.Round((coordinates[^1] - coordinates[0]) / spacing);
        var extent = (coordinates[^1] - coordinates[0]) / spacing;
        if (!double.IsFinite(extent) || extent >= int.MaxValue)
        {
            throw Error("XYZ grid is too large.");
        }
        foreach (var coordinate in coordinates)
        {
            var index = (coordinate - coordinates[0]) / spacing;
            if (Math.Abs(index - Math.Round(index)) > 1e-6)
            {
                throw Error("XYZ coordinates do not form a regular grid.");
            }
        }
        return (coordinates[0], spacing, checked((int)Math.Round(extent) + 1));
    }

    private static bool ReadNumber(ref ReadOnlySpan<char> remaining, out double value)
    {
        remaining = remaining.TrimStart();
        var length = 0;
        while (length < remaining.Length && !char.IsWhiteSpace(remaining[length]))
        {
            length++;
        }
        var token = remaining[..length];
        remaining = remaining[length..];
        return double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }

    private static DataUnavailableException Error(string message) => new("xyz", message, false);
}

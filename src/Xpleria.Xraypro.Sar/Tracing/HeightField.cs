using System.Numerics;

namespace Xpleria.Xraypro.Sar.Tracing;

/// <summary>
/// Terrain as a regular grid of corner heights. Columns run east and rows run north. Each cell is two triangles that
/// share the diagonal from corner (row, column) to corner (row + 1, column + 1).
/// </summary>
public sealed class HeightField
{
    /// <summary>Creates a height field. The heights are not copied and must not change afterwards.</summary>
    /// <param name="origin">East and north of corner (0, 0) in metres.</param>
    /// <param name="spacing">Side of a cell in metres.</param>
    /// <param name="rows">Number of cells from south to north.</param>
    /// <param name="columns">Number of cells from west to east.</param>
    /// <param name="heights">
    /// Corner heights in metres, row by row, (rows + 1) x (columns + 1) values. A cell with a corner that is
    /// <see cref="float.NaN"/> is without data and is never hit.
    /// </param>
    public HeightField(Vector2 origin, float spacing, int rows, int columns, ReadOnlyMemory<float> heights)
    {
        if (!float.IsFinite(origin.X) || !float.IsFinite(origin.Y))
        {
            throw new ArgumentException("The origin must be finite.", nameof(origin));
        }

        if (!float.IsFinite(spacing) || spacing <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(spacing), spacing, "The spacing must be finite and above 0.");
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(rows, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(columns, 1);
        if (heights.Length != (rows + 1L) * (columns + 1L))
        {
            throw new ArgumentException("There must be (rows + 1) x (columns + 1) heights.", nameof(heights));
        }

        foreach (float height in heights.Span)
        {
            if (float.IsInfinity(height))
            {
                throw new ArgumentException("Heights must be finite, or NaN where there is no data.", nameof(heights));
            }
        }

        Origin = origin;
        Spacing = spacing;
        Rows = rows;
        Columns = columns;
        Heights = heights;
    }

    /// <summary>East and north of corner (0, 0) in metres.</summary>
    public Vector2 Origin { get; }

    /// <summary>Side of a cell in metres.</summary>
    public float Spacing { get; }

    /// <summary>Number of cells from south to north.</summary>
    public int Rows { get; }

    /// <summary>Number of cells from west to east.</summary>
    public int Columns { get; }

    /// <summary>Corner heights in metres, row by row; NaN where there is no data.</summary>
    public ReadOnlyMemory<float> Heights { get; }
}

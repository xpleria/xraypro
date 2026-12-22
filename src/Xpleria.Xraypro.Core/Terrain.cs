namespace Xpleria.Xraypro.Core;

/// <summary>
/// Heights at the cell corners of a regular grid in a local frame, row 0 in the south, west to east in a row.
/// A height counts from the flat plane of the frame (its up axis), not from sea level: far from the origin level
/// ground lies below the plane. A height of NaN means no data. A grid cannot be changed.
/// </summary>
public abstract class TerrainGrid
{
    private readonly float[] _heights;

    private protected TerrainGrid(TerrainLayout layout, float[] heights, VerticalDatum datum)
    {
        Layout = layout;
        _heights = heights;
        Datum = datum;
    }

    /// <summary>Place and size of the grid.</summary>
    public TerrainLayout Layout { get; }

    /// <summary>Datum of the heights.</summary>
    public VerticalDatum Datum { get; }

    /// <summary>All heights, row by row: Columns x Rows corners, without a copy.</summary>
    public ReadOnlyMemory<float> Heights => _heights;

    internal static float[] Checked(TerrainLayout layout, float[] heights, VerticalDatum datum)
    {
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(datum);
        layout.Check();
        if (string.IsNullOrWhiteSpace(datum.Name))
        {
            throw new InvalidRequestException("Datum", "the name of the vertical datum is expected.");
        }

        if (heights.Length != (long)layout.Columns * layout.Rows)
        {
            throw new InvalidRequestException("Heights", "one height for each column and row is expected.");
        }

        if (heights.Any(float.IsInfinity))
        {
            throw new InvalidRequestException("Heights", "finite heights, or NaN for no data, are expected.");
        }

        return heights;
    }
}

/// <summary>Place and size of a terrain grid.</summary>
/// <param name="WestMetres">East coordinate of the first column.</param>
/// <param name="SouthMetres">North coordinate of the first row.</param>
/// <param name="SpacingMetres">Distance between neighbouring heights.</param>
/// <param name="Columns">Heights in a row, one more than the cells.</param>
/// <param name="Rows">Rows of heights, one more than the cells.</param>
public sealed record TerrainLayout(
    double WestMetres, double SouthMetres, double SpacingMetres, int Columns, int Rows)
{
    internal void Check()
    {
        Require.Finite(WestMetres, nameof(WestMetres));
        Require.Finite(SouthMetres, nameof(SouthMetres));
        Require.Positive(SpacingMetres, nameof(SpacingMetres));
        if (Columns < 2 || Rows < 2 || (long)Columns * Rows > int.MaxValue)
        {
            throw new InvalidRequestException(nameof(Columns), "at least two columns and rows are expected.");
        }
    }
}

/// <summary>Heights of bare ground.</summary>
public sealed class GroundGrid : TerrainGrid
{
    private GroundGrid(TerrainLayout layout, float[] heights, VerticalDatum datum)
        : base(layout, heights, datum)
    {
    }

    /// <summary>Creates a grid from a copy of the heights.</summary>
    public static GroundGrid Create(TerrainLayout layout, ReadOnlySpan<float> heights, VerticalDatum datum) =>
        Take(layout, heights.ToArray(), datum);

    internal static GroundGrid Take(TerrainLayout layout, float[] heights, VerticalDatum datum) =>
        new(layout, Checked(layout, heights, datum), datum);
}

/// <summary>Heights of a surface with its objects. A scene with buildings cannot stand on it.</summary>
public sealed class SurfaceGrid : TerrainGrid
{
    private SurfaceGrid(TerrainLayout layout, float[] heights, VerticalDatum datum)
        : base(layout, heights, datum)
    {
    }

    /// <summary>Creates a grid from a copy of the heights.</summary>
    public static SurfaceGrid Create(TerrainLayout layout, ReadOnlySpan<float> heights, VerticalDatum datum) =>
        Take(layout, heights.ToArray(), datum);

    internal static SurfaceGrid Take(TerrainLayout layout, float[] heights, VerticalDatum datum) =>
        new(layout, Checked(layout, heights, datum), datum);
}

/// <summary>Fills the heights of a grid and hands the memory over without a copy. It works once.</summary>
public sealed class TerrainGridBuilder
{
    private readonly TerrainLayout _layout;
    private readonly VerticalDatum _datum;
    private float[]? _heights;

    /// <summary>Creates a builder; every height is 0.</summary>
    public TerrainGridBuilder(TerrainLayout layout, VerticalDatum datum)
    {
        ArgumentNullException.ThrowIfNull(layout);
        layout.Check();
        ArgumentNullException.ThrowIfNull(datum);
        _layout = layout;
        _datum = datum;
        _heights = new float[layout.Columns * layout.Rows];
    }

    /// <summary>Sets one height.</summary>
    /// <exception cref="InvalidOperationException">The grid was already built.</exception>
    public void Set(int column, int row, float heightMetres)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)column, (uint)_layout.Columns, nameof(column));
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)row, (uint)_layout.Rows, nameof(row));
        Open()[(row * _layout.Columns) + column] = heightMetres;
    }

    /// <summary>Makes a ground grid.</summary>
    public GroundGrid ToGround()
    {
        GroundGrid grid = GroundGrid.Take(_layout, Open(), _datum);
        _heights = null;
        return grid;
    }

    /// <summary>Makes a surface grid.</summary>
    public SurfaceGrid ToSurface()
    {
        SurfaceGrid grid = SurfaceGrid.Take(_layout, Open(), _datum);
        _heights = null;
        return grid;
    }

    private float[] Open() => _heights ?? throw new InvalidOperationException("The grid was already built.");
}

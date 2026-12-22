using System.Collections.Immutable;
using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.Geo.Elevation;

/// <summary>A data source and its credit.</summary>
/// <param name="Credit">The credit as if the data were unchanged.</param>
public sealed record SourceDescriptor(DataCredit Credit)
{
    /// <summary>Identity of the source.</summary>
    public string Id => Credit.SourceId;
}

/// <summary>
/// Horizontal system of an elevation source: WGS 84 degrees, or metres in a UTM zone. ETRS89 is
/// treated as WGS 84; the two differ by less than about 1 m, which is a known limit.
/// </summary>
public readonly record struct ElevationCrs
{
    private ElevationCrs(int zone, bool north)
    {
        UtmZone = zone;
        IsNorth = north;
    }

    /// <summary>Longitude and latitude in degrees.</summary>
    public static ElevationCrs Wgs84 => default;

    /// <summary>The UTM zone, or 0 for degrees.</summary>
    public int UtmZone { get; }

    /// <summary>True for a northern zone; false for a southern zone and for degrees.</summary>
    public bool IsNorth { get; }

    /// <summary>A UTM zone.</summary>
    public static ElevationCrs Utm(int zone, bool north) => zone is >= 1 and <= 60
        ? new ElevationCrs(zone, north)
        : throw new InvalidRequestException(nameof(zone), "a zone from 1 to 60 is expected.");
}

/// <summary>What an elevation source holds.</summary>
/// <param name="Source">Identity and credit.</param>
/// <param name="Kind">Bare ground or surface; there is no default.</param>
/// <param name="Crs">Horizontal system of the source's grid.</param>
/// <param name="NativeSpacingMetres">Distance between the samples.</param>
/// <param name="Datum">Height reference.</param>
/// <param name="StandardErrorMetres">Standard error of the heights, if known.</param>
public sealed record ElevationDescriptor(
    SourceDescriptor Source, ElevationKind Kind, ElevationCrs Crs, double NativeSpacingMetres, VerticalDatum Datum,
    double? StandardErrorMetres);

/// <summary>
/// Heights in the source's own grid. A sample stands at the centre of its cell; rows run from south
/// to north; NaN means no data. X is the longitude or easting, Y the latitude or northing.
/// </summary>
public sealed class ElevationGrid
{
    private readonly float[] _heights;

    /// <summary>Creates a grid; the heights are copied.</summary>
    public ElevationGrid(
        ElevationDescriptor descriptor, double westX, double southY, double spacingX, double spacingY,
        int columns, int rows, ReadOnlySpan<float> heights)
        : this(descriptor, westX, southY, spacingX, spacingY, columns, rows, heights.ToArray())
    {
    }

    private ElevationGrid(
        ElevationDescriptor descriptor, double westX, double southY, double spacingX, double spacingY,
        int columns, int rows, float[] heights)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        if (!double.IsFinite(westX) || !double.IsFinite(southY) || !(spacingX > 0) || !(spacingY > 0)
            || columns < 1 || rows < 1 || (long)columns * rows != heights.Length)
        {
            throw new InvalidRequestException(nameof(heights), "a grid with one height for each cell is expected.");
        }

        (Descriptor, WestX, SouthY, SpacingX, SpacingY, Columns, Rows, _heights) =
            (descriptor, westX, southY, spacingX, spacingY, columns, rows, heights);
    }

    /// <summary>What the heights are.</summary>
    public ElevationDescriptor Descriptor { get; }

    /// <summary>X of the westernmost samples.</summary>
    public double WestX { get; }

    /// <summary>Y of the southernmost samples.</summary>
    public double SouthY { get; }

    /// <summary>Distance between columns, in degrees or metres.</summary>
    public double SpacingX { get; }

    /// <summary>Distance between rows, in degrees or metres.</summary>
    public double SpacingY { get; }

    /// <summary>Number of columns.</summary>
    public int Columns { get; }

    /// <summary>Number of rows.</summary>
    public int Rows { get; }

    /// <summary>Heights in metres, row by row from south to north.</summary>
    public ReadOnlyMemory<float> Heights => _heights;

    /// <summary>One height; NaN outside the grid.</summary>
    public float At(int column, int row) =>
        (uint)column < (uint)Columns && (uint)row < (uint)Rows ? _heights[((long)row * Columns) + column] : float.NaN;

    internal static ElevationGrid Take(
        ElevationDescriptor descriptor, double westX, double southY, double spacingX, double spacingY,
        int columns, int rows, float[] heights) =>
        new(descriptor, westX, southY, spacingX, spacingY, columns, rows, heights);
}

/// <summary>A source of heights.</summary>
public interface IElevationSource
{
    /// <summary>What the source holds.</summary>
    ElevationDescriptor Descriptor { get; }

    /// <summary>
    /// The cells that cover the bounds. A source may answer with whole blocks of its cells averaged,
    /// at most as coarse as asked for; block edges lie at fixed multiples in its own system.
    /// </summary>
    ValueTask<ElevationGrid> GetElevationAsync(GeoBounds bounds, double spacingMetres, CancellationToken ct);
}

/// <summary>Terrain of a scene and what a report needs besides.</summary>
/// <param name="Terrain">The answer for a scene source.</param>
/// <param name="FilledMarginShare">Share of the margin's cells whose height was filled from farther away.</param>
public sealed record TerrainBuildResult(TerrainResult Terrain, double FilledMarginShare);

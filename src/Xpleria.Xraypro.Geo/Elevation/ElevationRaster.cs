namespace Xpleria.Xraypro.Geo.Elevation;

/// <summary>Samples in rows from south to north; missing heights are NaN.</summary>
internal sealed record ElevationRaster(
    int Columns, int Rows, double SouthWestX, double SouthWestY,
    double SpacingX, double SpacingY, float[] Heights, int? EpsgCode = null, int? VerticalEpsgCode = null);

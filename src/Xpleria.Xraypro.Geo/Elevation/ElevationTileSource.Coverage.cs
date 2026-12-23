using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.Geo.Elevation;

public sealed partial class ElevationTileSource : IElevationCoverageSource
{
    async ValueTask<ElevationCoverage> IElevationCoverageSource.CoverageAsync(
        GeoBounds bounds, double spacingMetres, CancellationToken ct)
    {
        Index index = await IndexAsync(ct).ConfigureAwait(false);
        var plane = new SourcePlane(Descriptor.Crs);
        Cells cells = CellsOf(index.Tiles, plane, plane.Envelope(bounds).South, spacingMetres);
        double offset = (cells.Block - 1) / 2.0;
        return new ElevationCoverage(
            cells.PhaseX + (offset * cells.X), cells.PhaseY + (offset * cells.Y),
            cells.Block * cells.X, cells.Block * cells.Y,
            (west, south, east, north) => Array.Exists(index.Tiles, tile =>
            {
                double x = plane.Near(tile.West, (west + east) / 2);
                return x <= east && x + ((tile.Columns - 1) * tile.SpacingX) >= west
                    && tile.South <= north && tile.South + ((tile.Rows - 1) * tile.SpacingY) >= south;
            }));
    }

    // The lattice of the samples and how many of them, each way, make a cell of the answer.
    private Cells CellsOf(Tile[] tiles, SourcePlane plane, double south, double spacingMetres)
    {
        // A folder without tiles answers with no data, so that the next source can be tried.
        double nominal = Math.Max(spacingMetres, Descriptor.NativeSpacingMetres) / (Descriptor.Crs.UtmZone == 0 ? SourcePlane.MetresPerDegree : 1);
        double sx = tiles.Length > 0 ? tiles[0].SpacingX : nominal, sy = tiles.Length > 0 ? tiles[0].SpacingY : nominal;
        double phaseX = tiles.Length > 0 ? tiles[0].West - (Math.Floor(tiles[0].West / sx) * sx) : 0;
        double phaseY = tiles.Length > 0 ? tiles[0].South - (Math.Floor(tiles[0].South / sy) * sy) : 0;

        // Whole blocks, counted from the same place for every request.
        double cell = sy * plane.MetresPerUnit(south).Y;
        int block = tiles.Length == 0 ? 1 : (int)Math.Clamp(Math.Floor((spacingMetres / cell) + 1e-6), 1, 4096);
        if (Descriptor.Crs.UtmZone == 0)
        {
            // Blocks must be the same on both sides of the 180 degree meridian.
            long turn = (long)Math.Round(360 / sx);
            while (turn % block != 0)
            {
                block--;
            }
        }

        return new Cells(sx, sy, phaseX, phaseY, block);
    }

    private readonly record struct Cells(double X, double Y, double PhaseX, double PhaseY, int Block);
}

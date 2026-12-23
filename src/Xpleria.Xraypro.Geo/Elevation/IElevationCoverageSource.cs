using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.Geo.Elevation;

// A source that can say without loading heights where its files have none.
internal interface IElevationCoverageSource : IElevationSource
{
    ValueTask<ElevationCoverage> CoverageAsync(GeoBounds bounds, double spacingMetres, CancellationToken ct);
}

// The cells a request for these bounds and spacing answers with: the centre of one of them and their size, in
// the source's X and Y. HasFile is false only if no file has a sample in the rectangle.
internal sealed record ElevationCoverage(
    double CentreX, double CentreY, double CellX, double CellY,
    Func<double, double, double, double, bool> HasFile);

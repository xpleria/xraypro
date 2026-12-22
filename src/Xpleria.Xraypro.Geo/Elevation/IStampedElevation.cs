namespace Xpleria.Xraypro.Geo.Elevation;

/// <summary>A source that can say what its heights depend on, so that what was found from them can be kept.</summary>
internal interface IStampedElevation
{
    Task<string> StampAsync(CancellationToken ct);
}

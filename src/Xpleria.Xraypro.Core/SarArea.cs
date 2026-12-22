using System.Collections.Immutable;

namespace Xpleria.Xraypro.Core;

/// <summary>The version of one data set.</summary>
/// <param name="SourceId">Source.</param>
/// <param name="DatasetVersion">Edition of the data.</param>
public sealed record DataVersion(string SourceId, string DatasetVersion);

/// <summary>What fixes the scene of a series of images.</summary>
public sealed record SceneSettings
{
    /// <summary>Terrain source and method; null until the terrain is known.</summary>
    public TerrainOrigin? Terrain { get; init; }

    /// <summary>Policy for surface models, if one was set.</summary>
    public SurfaceModelPolicy? SurfacePolicy { get; init; }

    /// <summary>Rules and tables with their versions.</summary>
    public ImmutableArray<string> Profiles { get; init; } = [];

    /// <summary>Versions of the data used.</summary>
    public ImmutableArray<DataVersion> DataVersions { get; init; } = [];
}

/// <summary>The straight path an image is made from.</summary>
/// <param name="Radar">The radar with its time and region.</param>
/// <param name="PathDirectionDegrees">Direction of the path from true north.</param>
/// <param name="LooksRight">True if the radar looks to the right of the path.</param>
/// <param name="Anchor">Point the pixel grid counts from.</param>
/// <param name="ReferenceHeightMetres">Height of the reference surface.</param>
/// <param name="PathSpeedMetresPerSecond">Speed over ground of the aircraft; null if not known.</param>
public sealed record SarGeometry(
    PlatformState Radar,
    double PathDirectionDegrees, bool LooksRight,
    GeoPoint Anchor, double ReferenceHeightMetres, double? PathSpeedMetresPerSecond);

/// <summary>What neighbouring images share so that they match.</summary>
public sealed record SarSeries
{
    /// <summary>Path and reference surface.</summary>
    public required SarGeometry Geometry { get; init; }

    /// <summary>Terrain, policy, rules and data versions.</summary>
    public required SceneSettings Scene { get; init; }
}

/// <summary>A placed area of a radar image. Made by <see cref="RequestConvention"/>.</summary>
public sealed class SarArea
{
    internal SarArea()
    {
    }

    /// <summary>Corners of the picture's rectangle: upper left, upper right, lower right, lower left.</summary>
    public required GeoQuad Corners { get; init; }

    /// <summary>The polygon of the request, if the area was given as one.</summary>
    public GeoQuad? Polygon { get; init; }

    /// <summary>Centre of the rectangle.</summary>
    public required GeoPoint Centre { get; init; }

    /// <summary>Direction of the picture's upper edge from true north.</summary>
    public required double OrientationDegrees { get; init; }

    /// <summary>The orientation of the request; null means the radar's own grid.</summary>
    public double? RequestedOrientationDegrees { get; init; }

    /// <summary>Direction from the radar to the area.</summary>
    public required double LookDirectionDegrees { get; init; }

    /// <summary>Calculated distance from the radar to the centre on the reference height.</summary>
    public required double SlantRangeMetres { get; init; }

    /// <summary>Slant range of the request, if one was given.</summary>
    public double? RequestedSlantRangeMetres { get; init; }

    /// <summary>Requested minus calculated slant range.</summary>
    public double? SlantRangeDifferenceMetres => RequestedSlantRangeMetres - SlantRangeMetres;

    /// <summary>Requested minus calculated direction, -180 to 180.</summary>
    public double? DirectionDifferenceDegrees { get; init; }

    /// <summary>Side in the direction "up".</summary>
    public required double LengthMetres { get; init; }

    /// <summary>Side to the right.</summary>
    public required double WidthMetres { get; init; }

    /// <summary>Radar, path, reference height and scene settings.</summary>
    public required SarSeries Series { get; init; }

    /// <summary>A copy with other scene settings, for example with the terrain filled in.</summary>
    public SarArea WithScene(SceneSettings scene)
    {
        ArgumentNullException.ThrowIfNull(scene);
        return new SarArea
        {
            Corners = Corners,
            Polygon = Polygon,
            Centre = Centre,
            OrientationDegrees = OrientationDegrees,
            RequestedOrientationDegrees = RequestedOrientationDegrees,
            LookDirectionDegrees = LookDirectionDegrees,
            SlantRangeMetres = SlantRangeMetres,
            RequestedSlantRangeMetres = RequestedSlantRangeMetres,
            DirectionDifferenceDegrees = DirectionDifferenceDegrees,
            LengthMetres = LengthMetres,
            WidthMetres = WidthMetres,
            Series = Series with { Scene = scene },
        };
    }
}

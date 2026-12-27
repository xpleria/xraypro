using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Xpleria.Xraypro.Core;

/// <summary>Kind of a moving target. 0 is refused.</summary>
public enum TargetType
{
    /// <summary>Aircraft.</summary>
    Air = 1,

    /// <summary>Vehicle on the ground.</summary>
    Ground = 2,

    /// <summary>Vessel.</summary>
    Maritime = 3,
}

/// <summary>Size of a target.</summary>
/// <param name="LengthMetres">Length.</param>
/// <param name="WidthMetres">Width.</param>
/// <param name="HeightMetres">Height.</param>
public sealed record TargetSize(double LengthMetres, double WidthMetres, double HeightMetres);

/// <summary>A target at one time.</summary>
/// <remarks>
/// Speeds and accelerations are along east, north and up at <paramref name="Position"/>. The height of the position
/// means nothing for a target with <see cref="Target.StandsOnGround"/>.
/// </remarks>
/// <param name="Position">Position.</param>
/// <param name="Velocity">Velocity.</param>
/// <param name="Acceleration">Acceleration.</param>
/// <param name="HeadingDegrees">Direction of the front from true north.</param>
public sealed record TargetState(
    GeoPosition Position,
    Velocity Velocity,
    Acceleration Acceleration,
    double HeadingDegrees)
{
    /// <summary>
    /// The road is not on the terrain here, or leaves it close by: on a bridge, in a tunnel, and just before and behind
    /// them. The terrain then says nothing about the climb of the vehicle, see <see cref="GroundMotion"/>.
    /// </summary>
    public bool RoadLeavesTerrain { get; init; }
}

/// <summary>A moving thing with one state for each time asked for.</summary>
/// <param name="Id">Identity; text in JSON, because it can exceed what a JavaScript number holds.</param>
/// <param name="Type">Kind.</param>
/// <param name="Size">Size.</param>
/// <param name="States">One state per time.</param>
public sealed record Target(
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString | JsonNumberHandling.WriteAsString)]
    ulong Id,
    TargetType Type, TargetSize Size, IReadOnlyList<TargetState> States)
{
    /// <summary>
    /// The target stands on the ground, and its source knows no terrain: the height of its positions is 0 and means
    /// nothing. Take the ground of your own terrain instead.
    /// </summary>
    public bool StandsOnGround { get; init; }
}

/// <summary>What a source answers, with the credits and notices that go into the product.</summary>
/// <typeparam name="T">Kind of the items.</typeparam>
/// <param name="Items">The answer.</param>
/// <param name="Credits">Credits of the data used.</param>
/// <param name="Notices">Limits of the answer.</param>
public sealed record SourceResult<T>(
    ImmutableArray<T> Items, CreditSet Credits, ImmutableArray<Notice> Notices);

/// <summary>What targets are asked for.</summary>
/// <param name="Area">Area; a target counts if it is inside at any of the times.</param>
/// <param name="Type">Kind.</param>
/// <param name="Times">Times.</param>
/// <param name="Radar">The radar, if the answer depends on it.</param>
public sealed record TargetQuery(
    GeoBounds Area, TargetType Type, IReadOnlyList<DateTimeOffset> Times, PlatformState? Radar);

/// <summary>Gives moving things.</summary>
public interface ITargetSource
{
    /// <summary>Seeds that have an influence on the answers.</summary>
    IReadOnlyList<SeedUse> Seeds { get; }

    /// <summary>The targets of a query, each with an identity that no other target of the answer has.</summary>
    ValueTask<SourceResult<Target>> GetTargetsAsync(TargetQuery query, CancellationToken ct);
}

/// <summary>Gives standing objects without a height above sea level.</summary>
public interface IPropSource
{
    /// <summary>Seeds that have an influence on the answers.</summary>
    IReadOnlyList<SeedUse> Seeds { get; }

    /// <summary>The props of an area.</summary>
    ValueTask<SourceResult<Prop>> GetPropsAsync(GeoBounds area, CancellationToken ct);
}

/// <summary>What bounds on the heights of an area need from props.</summary>
/// <param name="GreatestHeightMetres">No prop of the area is higher above its base.</param>
/// <param name="GreatestTopMetres">No prop that states its own base reaches higher above mean sea level; null where none does.</param>
public sealed record PropExtent(double GreatestHeightMetres, double? GreatestTopMetres);

/// <summary>A prop source that knows how high its props are without giving them.</summary>
public interface IPropExtentSource : IPropSource
{
    /// <summary>Bounds that may be too wide, never too narrow.</summary>
    ValueTask<PropExtent> GetExtentAsync(GeoBounds area, CancellationToken ct);
}

/// <summary>Gives the state of radar aircraft.</summary>
public interface IPlatformSource
{
    /// <summary>The state at a time.</summary>
    /// <exception cref="InvalidRequestException">The aircraft is not known.</exception>
    PlatformState GetState(string platformId, DateTimeOffset time);
}

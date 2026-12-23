using System.Collections.Immutable;
using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.Sar.Moving;

/// <summary>
/// The ground vehicles of an image, in the order of their identity. The order decides which ones are left out if there
/// are too many, so it must not depend on the source.
/// </summary>
/// <param name="Waiting">Those that stand still during the whole exposure. They belong to the scene, like parked cars.</param>
/// <param name="Moving">All others, with a state for each moment.</param>
/// <param name="Credits">Credits of the source.</param>
/// <param name="Notices">Notices of the source.</param>
internal sealed record FoundVehicles(
    ImmutableArray<Target> Waiting, ImmutableArray<Target> Moving, CreditSet Credits, ImmutableArray<Notice> Notices)
{
    /// <summary>Asks for the vehicles of an area.</summary>
    /// <param name="source">Gives the vehicles.</param>
    /// <param name="area">A vehicle counts if it is inside at any moment.</param>
    /// <param name="radar">The radar at the centre time. Its region limits the vehicles, at that time as in a scan.</param>
    /// <param name="exposure">The exposure.</param>
    /// <param name="ct">Cancels the work.</param>
    /// <exception cref="InvalidRequestException">
    /// The source gives another number of states than it was asked for, or a vehicle without a usable size, direction or
    /// velocity.
    /// </exception>
    public static async Task<FoundVehicles> FindAsync(
        ITargetSource source, GeoBounds area, PlatformState radar, Exposure exposure, CancellationToken ct)
    {
        DateTimeOffset[] times =
            [.. Enumerable.Range(0, exposure.Moments).Select(i => radar.Time + TimeSpan.FromSeconds(exposure.Offset(i)))];
        SourceResult<Target> found = await source.GetTargetsAsync(
            new TargetQuery(area, TargetType.Ground, times, radar), ct).ConfigureAwait(false);
        ImmutableArray<Target>.Builder waiting = ImmutableArray.CreateBuilder<Target>();
        ImmutableArray<Target>.Builder moving = ImmutableArray.CreateBuilder<Target>();
        foreach (Target vehicle in found.Items.Where(item => item.Type == TargetType.Ground).OrderBy(item => item.Id))
        {
            ct.ThrowIfCancellationRequested();
            if (vehicle.States.Count != times.Length)
            {
                throw new InvalidRequestException(
                    nameof(Target.States), $"one state for each of the {times.Length} times is expected from the target source.");
            }

            if (radar.IsInRegion(vehicle.States[exposure.CentreMoment].Position.Point))
            {
                Check(vehicle);
                (IsWaiting(vehicle) ? waiting : moving).Add(vehicle);
            }
        }

        return new FoundVehicles(waiting.ToImmutable(), moving.ToImmutable(), found.Credits, found.Notices);
    }

    /// <summary>How high the vehicles reach, waiting and moving ones.</summary>
    /// <returns>
    /// The greatest height of those that stand on the ground, 0 without any; and the highest top at any moment of those with
    /// a height of their own, above mean sea level, negative infinity without any.
    /// </returns>
    public (double HeightMetres, double TopMetres) Reach()
    {
        (double height, double top) = (0, double.NegativeInfinity);
        foreach (Target vehicle in Waiting.Concat(Moving))
        {
            double own = vehicle.Size!.HeightMetres;
            if (vehicle.StandsOnGround)
            {
                height = Math.Max(height, own);
                continue;
            }

            foreach (TargetState state in vehicle.States.Where(state => double.IsFinite(state.Position.HeightMetres)))
            {
                top = Math.Max(top, state.Position.HeightMetres + own);
            }
        }

        return (height, top);
    }

    private static void Check(Target vehicle)
    {
        if (!(vehicle.Size is { } size && IsLength(size.LengthMetres) && IsLength(size.WidthMetres) && IsLength(size.HeightMetres)))
        {
            throw new InvalidRequestException(nameof(Target.Size), "sizes above 0 are expected from the target source.");
        }

        foreach (TargetState state in vehicle.States)
        {
            Velocity velocity = state.Velocity;
            if (!(double.IsFinite(state.HeadingDegrees) && double.IsFinite(velocity.EastMetresPerSecond)
                && double.IsFinite(velocity.NorthMetresPerSecond) && double.IsFinite(velocity.UpMetresPerSecond)))
            {
                throw new InvalidRequestException(
                    nameof(Target.States), "finite directions and velocities are expected from the target source.");
            }
        }

        static bool IsLength(double metres) => metres > 0 && double.IsFinite(metres);
    }

    // One that stops or starts during the exposure is moving.
    private static bool IsWaiting(Target vehicle) => vehicle.States.All(
        state => state.Velocity.Vector == default && state.Position == vehicle.States[0].Position);
}

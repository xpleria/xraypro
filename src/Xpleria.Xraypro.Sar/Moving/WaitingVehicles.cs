using System.Collections.Immutable;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Sar.Imaging;

namespace Xpleria.Xraypro.Sar.Moving;

/// <summary>Puts vehicles that stand still during the whole exposure into the scene, like parked cars.</summary>
internal static class WaitingVehicles
{
    /// <summary>
    /// Room for vehicles above the ground when a scene is loaded, before the vehicles are known (start value). A lorry is
    /// 4 m high. If one reaches higher, the area is chosen again.
    /// </summary>
    public const double RoomMetres = 10;

    /// <summary>How high some vehicles reach.</summary>
    /// <returns>
    /// The greatest height of those that stand on the ground, 0 without any; and the highest top of those with a height of
    /// their own, above mean sea level, negative infinity without any.
    /// </returns>
    /// <exception cref="InvalidRequestException">A vehicle has no usable size.</exception>
    public static (double HeightMetres, double TopMetres) Reach(ImmutableArray<Target> vehicles)
    {
        (double height, double top) = (0, double.NegativeInfinity);
        foreach (Target vehicle in vehicles)
        {
            double own = Size(vehicle).HeightMetres;
            if (vehicle.StandsOnGround)
            {
                height = Math.Max(height, own);
            }
            else if (double.IsFinite(vehicle.States[0].Position.HeightMetres))
            {
                top = Math.Max(top, vehicle.States[0].Position.HeightMetres + own);
            }
        }

        return (height, top);
    }

    /// <summary>The vehicles as objects of a scene. One beside its terrain is left out.</summary>
    /// <exception cref="InvalidRequestException">A vehicle has no usable size, direction or place.</exception>
    public static ImmutableArray<Prop> On(Scene scene, ImmutableArray<Target> vehicles)
    {
        if (vehicles.IsEmpty)
        {
            return [];
        }

        var terrain = new TerrainResult(scene.Frame, scene.Terrain, scene.Report.Terrain, scene.Credits, []);
        ImmutableArray<Prop>.Builder props = ImmutableArray.CreateBuilder<Prop>(vehicles.Length);
        foreach (Target vehicle in vehicles)
        {
            TargetState state = vehicle.States[0];
            TargetSize size = Size(vehicle);
            if (!double.IsFinite(state.HeadingDegrees))
            {
                throw new InvalidRequestException(nameof(TargetState.HeadingDegrees), "a finite number is expected.");
            }

            // Refuses a place that is none, or a height that is not above sea level.
            _ = scene.Frame.ToLocal(state.Position);
            double ground = GroundSearch.HeightAt(terrain, state.Position.Point);
            if (double.IsNaN(ground))
            {
                continue;
            }

            props.Add(new Prop
            {
                Kind = PropKind.Car,
                Position = state.Position.Point,
                BaseHeightMetres = vehicle.StandsOnGround ? ground : state.Position.HeightMetres,
                OrientationDegrees = state.HeadingDegrees,
                LengthMetres = size.LengthMetres,
                WidthMetres = size.WidthMetres,
                HeightMetres = size.HeightMetres,
                SizeOrigin = ValueOrigin.Estimated,
            });
        }

        return props.ToImmutable();
    }

    private static TargetSize Size(Target vehicle) =>
        vehicle.Size is { } size && IsLength(size.LengthMetres) && IsLength(size.WidthMetres) && IsLength(size.HeightMetres)
            ? size
            : throw new InvalidRequestException(nameof(Target.Size), "sizes above 0 are expected from the target source.");

    private static bool IsLength(double metres) => metres > 0 && double.IsFinite(metres);
}

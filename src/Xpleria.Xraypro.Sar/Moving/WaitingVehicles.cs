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

    /// <summary>The vehicles as objects of a scene. One beside its terrain is left out.</summary>
    /// <exception cref="InvalidRequestException">A vehicle has no usable place.</exception>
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
            TargetSize size = vehicle.Size!;
            double height = BaseHeight(terrain, vehicle, state);
            if (double.IsNaN(height))
            {
                continue;
            }

            props.Add(new Prop
            {
                Kind = PropKind.Car,
                Position = state.Position.Point,
                BaseHeightMetres = height,
                OrientationDegrees = state.HeadingDegrees,
                LengthMetres = size.LengthMetres,
                WidthMetres = size.WidthMetres,
                HeightMetres = size.HeightMetres,
                SizeOrigin = ValueOrigin.Estimated,
            });
        }

        return props.ToImmutable();
    }

    /// <summary>Height of a vehicle's underside above mean sea level; NaN beside the terrain.</summary>
    /// <exception cref="InvalidRequestException">Its place is none, or its height is not above sea level.</exception>
    public static double BaseHeight(TerrainResult terrain, Target vehicle, TargetState state)
    {
        _ = terrain.Frame.ToLocal(state.Position);
        double ground = GroundSearch.HeightAt(terrain, state.Position.Point);
        return double.IsNaN(ground) || vehicle.StandsOnGround ? ground : state.Position.HeightMetres;
    }
}

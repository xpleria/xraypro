using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.World;

/// <summary>
/// How the world is filled. The values are invented for a plausible picture, not taken from statistics, and
/// all may change between versions.
/// </summary>
public sealed record WorldOptions
{
    /// <summary>The world seed: what exists and how it moves.</summary>
    public ulong Seed { get; init; }

    /// <summary>Side of the cells that are home to air targets.</summary>
    public double AirCellMetres { get; init; } = 100_000;

    /// <summary>Air targets per square kilometre; at most 1,000 per cell.</summary>
    public double AirTargetsPerSquareKilometre { get; init; } = 0.0005;

    /// <summary>Lowest speed of an air target in metres per second.</summary>
    public double MinimumAirSpeed { get; init; } = 60;

    /// <summary>Highest speed of an air target in metres per second.</summary>
    public double MaximumAirSpeed { get; init; } = 250;

    /// <summary>Lowest mean height of an air target's loop above mean sea level.</summary>
    public double MinimumAirHeightMetres { get; init; } = 2_000;

    /// <summary>Highest mean height of an air target's loop above mean sea level.</summary>
    public double MaximumAirHeightMetres { get; init; } = 11_000;

    /// <summary>How far the height goes above and below the mean over one loop, at most.</summary>
    public double AirHeightSwingMetres { get; init; } = 500;

    /// <summary>How far from their home points the corners of local loops lie, at most.</summary>
    public double LocalAirReachMetres { get; init; } = 30_000;

    /// <summary>How far from their home points the corners of long loops lie, at most.</summary>
    public double LongAirReachMetres { get; init; } = 300_000;

    /// <summary>Share of the air targets that fly long loops.</summary>
    public double LongLoopShare { get; init; } = 0.25;

    /// <summary>Bank angle of air targets in turns; with the speed it gives the turn radius.</summary>
    public double BankAngleDegrees { get; init; } = 25;

    /// <summary>Side of a home cell of ground targets.</summary>
    public double GroundCellMetres { get; init; } = 10_000;

    /// <summary>Vehicles for each square kilometre.</summary>
    public double GroundTargetsPerSquareKilometre { get; init; } = 0.05;

    /// <summary>Share of trucks among the vehicles.</summary>
    public double TruckShare { get; init; } = 0.15;

    /// <summary>A vehicle stays within this distance of the centre of its home cell.</summary>
    public double GroundReachMetres { get; init; } = 10_000;

    /// <summary>Length of the period of one trip and the wait after it; at least 100 s.</summary>
    public TimeSpan GroundPeriod { get; init; } = TimeSpan.FromMinutes(20);

    /// <summary>Side of a home cell of maritime targets.</summary>
    public double MaritimeCellMetres { get; init; } = 20_000;

    /// <summary>Vessels for each square kilometre of water.</summary>
    public double MaritimeTargetsPerSquareKilometre { get; init; } = 0.01;

    /// <summary>A vessel stays within this distance of the centre of its home cell.</summary>
    public double MaritimeReachMetres { get; init; } = 20_000;

    /// <summary>Length of the period of one trip and the wait after it; at least 300 s.</summary>
    public TimeSpan MaritimePeriod { get; init; } = TimeSpan.FromMinutes(60);

    /// <summary>Lowest speed of a vessel in metres per second.</summary>
    public double MinimumVesselSpeed { get; init; } = 2;

    /// <summary>Highest speed of a vessel in metres per second.</summary>
    public double MaximumVesselSpeed { get; init; } = 15;

    /// <summary>
    /// Estimated bytes of water networks and allowed places kept for later requests. The vessels of the cells
    /// asked for are kept besides.
    /// </summary>
    public long MaxCachedWaterBytes { get; init; } = 256L << 20;

    /// <summary>
    /// A request for ground or maritime targets whose routes are not ready in this time ends with
    /// <see cref="DataUnavailableException"/>; finished routes are kept for the next attempt. A map that has to be
    /// prepared first should be prepared before.
    /// </summary>
    public TimeSpan RouteTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Estimated bytes of road networks and allowed points kept for later requests. The vehicles of the cells
    /// asked for are kept besides, a few hundred bytes for each cell.
    /// </summary>
    public long MaxCachedRoadBytes { get; init; } = 256L << 20;

    /// <summary>
    /// Estimated bytes of planned routes kept for later requests, a few kilobytes for each, for vehicles and for
    /// vessels apart. A request whose routes are all kept builds no network.
    /// </summary>
    public long MaxCachedRouteBytes { get; init; } = 128L << 20;

    internal void Check()
    {
        static void Require(bool holds, string option, string expected)
        {
            if (!holds)
            {
                throw new ArgumentException($"{option}: {expected} is expected.", option);
            }
        }

        Require(AirCellMetres is >= 10_000 and <= 1_000_000, nameof(AirCellMetres), "a side from 10 to 1,000 km");
        Require(AirTargetsPerSquareKilometre >= 0 && AirTargetsPerSquareKilometre * AirCellMetres * AirCellMetres / 1e6 <= 1_000,
            nameof(AirTargetsPerSquareKilometre), "0 or more, and at most 1,000 targets per cell,");
        Require(MinimumAirSpeed >= 1 && MaximumAirSpeed >= MinimumAirSpeed && MaximumAirSpeed <= 1_000,
            nameof(MaximumAirSpeed), "speeds from 1 to 1,000 m/s, the lowest first,");
        Require(double.IsFinite(MinimumAirHeightMetres) && double.IsFinite(MaximumAirHeightMetres)
            && MaximumAirHeightMetres >= MinimumAirHeightMetres,
            nameof(MaximumAirHeightMetres), "finite heights, the lowest first,");
        Require(AirHeightSwingMetres >= 0 && double.IsFinite(AirHeightSwingMetres),
            nameof(AirHeightSwingMetres), "0 or more");
        Require(LocalAirReachMetres is >= 1_000 and <= 1_000_000, nameof(LocalAirReachMetres), "1 to 1,000 km");
        Require(LongAirReachMetres is >= 1_000 and <= 1_000_000, nameof(LongAirReachMetres), "1 to 1,000 km");
        Require(LongLoopShare is >= 0 and <= 1, nameof(LongLoopShare), "a share from 0 to 1");
        Require(BankAngleDegrees is >= 5 and <= 60, nameof(BankAngleDegrees), "an angle from 5 to 60 degrees");
        Require(GroundCellMetres is >= 1_000 and <= 100_000, nameof(GroundCellMetres), "a side from 1 to 100 km");
        Require(GroundTargetsPerSquareKilometre >= 0
            && GroundTargetsPerSquareKilometre * GroundCellMetres * GroundCellMetres / 1e6 <= 1_000,
            nameof(GroundTargetsPerSquareKilometre), "0 or more, and at most 1,000 targets per cell,");
        Require(TruckShare is >= 0 and <= 1, nameof(TruckShare), "a share from 0 to 1");
        Require(GroundReachMetres is >= 1_000 and <= 50_000, nameof(GroundReachMetres), "1 to 50 km");

        // A route takes at most 0.8 of the period, and starting and stopping add 20 s.
        Require(GroundPeriod >= TimeSpan.FromSeconds(100) && GroundPeriod <= TimeSpan.FromDays(1),
            nameof(GroundPeriod), "a period from 100 s to a day");
        Require(MaritimeCellMetres is >= 1_000 and <= 100_000, nameof(MaritimeCellMetres), "a side from 1 to 100 km");
        Require(MaritimeTargetsPerSquareKilometre >= 0
            && MaritimeTargetsPerSquareKilometre * MaritimeCellMetres * MaritimeCellMetres / 1e6 <= 1_000,
            nameof(MaritimeTargetsPerSquareKilometre), "0 or more, and at most 1,000 targets per cell,");
        Require(MaritimeReachMetres is >= 1_000 and <= 50_000, nameof(MaritimeReachMetres), "1 to 50 km");

        // A route takes at most 0.4 of the period, twice that at half speed, and starting and stopping add 60 s.
        Require(MaritimePeriod >= TimeSpan.FromSeconds(300) && MaritimePeriod <= TimeSpan.FromDays(1),
            nameof(MaritimePeriod), "a period from 300 s to a day");
        Require(MinimumVesselSpeed >= 0.5 && MaximumVesselSpeed >= MinimumVesselSpeed && MaximumVesselSpeed <= 50,
            nameof(MaximumVesselSpeed), "speeds from 0.5 to 50 m/s, the lowest first,");
        Require(MaxCachedWaterBytes >= 0, nameof(MaxCachedWaterBytes), "0 or more");
        Require(RouteTimeout > TimeSpan.Zero && RouteTimeout <= TimeSpan.FromDays(1),
            nameof(RouteTimeout), "a time above 0 and at most a day");
        Require(MaxCachedRoadBytes >= 0, nameof(MaxCachedRoadBytes), "0 or more");
        Require(MaxCachedRouteBytes >= 0, nameof(MaxCachedRouteBytes), "0 or more");
    }
}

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
    }
}

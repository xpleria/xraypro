namespace Xpleria.Xraypro.Core;

/// <summary>Finds bounds above mean sea level for the heights of a scene, which count from the plane of its frame.</summary>
internal static class SceneHeights
{
    // The Earth is curved between these two radii everywhere, with room for heights of 30 km. The formula puts the plane
    // above a sphere along the radius, not upright in the frame: up to 600 km from the origin the small radius makes up
    // for that; at 700 km the upper bound is some 20 m too low.
    private const double SmallRadius = 6_300_000;
    private const double GreatRadius = 6_450_000;

    /// <summary>Bounds of a whole scene.</summary>
    /// <exception cref="DataUnavailableException">No place of the terrain has a height.</exception>
    public static HeightExtent Of(Scene scene)
    {
        TerrainLayout layout = scene.Terrain.Layout;
        ReadOnlySpan<float> heights = scene.Terrain.Heights.Span;
        double origin = scene.Frame.Origin.HeightMetres;
        double lowest = double.PositiveInfinity;
        double highest = double.NegativeInfinity;
        for (int row = 0; row < layout.Rows; row++)
        {
            double north = layout.SouthMetres + (row * layout.SpacingMetres);
            for (int column = 0; column < layout.Columns; column++)
            {
                double up = heights[(row * layout.Columns) + column];
                double east = layout.WestMetres + (column * layout.SpacingMetres);
                double squared = (east * east) + (north * north);

                // Comparisons with NaN, a height without data, are false.
                double low = up + Rise(squared, GreatRadius);
                double high = up + Rise(squared, SmallRadius);
                lowest = low < lowest ? low : lowest;
                highest = high > highest ? high : highest;
            }
        }

        if (lowest > highest)
        {
            throw new DataUnavailableException(scene.Report.Terrain.SourceId, "the terrain has no data.", false);
        }

        // A flat triangle lies a little lower in its middle than at its corners, seen from the curved Earth.
        lowest -= layout.SpacingMetres * layout.SpacingMetres / SmallRadius;

        // The objects of a built-up area stand on the ground.
        double top = highest + scene.Surfaces.Max(patch => (double?)patch.MeanObjectHeightMetres).GetValueOrDefault();
        foreach (Solid solid in scene.Solids)
        {
            foreach (PlanePoint point in solid.Outline)
            {
                Reach(point.EastMetres, point.NorthMetres, solid.TopUpMetres.Value);
            }
        }

        foreach (BridgeDeck bridge in scene.Bridges)
        {
            foreach (DeckSection section in bridge.Sections.Value)
            {
                Reach(section.Left.EastMetres, section.Left.NorthMetres, section.UpMetres);
                Reach(section.Right.EastMetres, section.Right.NorthMetres, section.UpMetres);
            }
        }

        foreach (Prop prop in scene.Props)
        {
            GeoPoint at = prop.Position;
            LocalPoint foot = scene.Frame.ToLocal(new GeoPosition(
                at.LatitudeDegrees, at.LongitudeDegrees, prop.BaseHeightMetres!.Value, VerticalReference.MeanSeaLevel));

            // Its parts stand upright in the frame, some of them beside the foot.
            double away = Math.Sqrt((foot.EastMetres * foot.EastMetres) + (foot.NorthMetres * foot.NorthMetres))
                + prop.LengthMetres + prop.WidthMetres;
            Reach(away, 0, foot.UpMetres + prop.HeightMetres);
        }

        return new HeightExtent(origin + lowest, origin + highest, origin + top);

        void Reach(double east, double north, double up) =>
            top = Math.Max(top, up + Rise((east * east) + (north * north), SmallRadius));
    }

    // How far the frame's plane lies above a sphere, at a distance from the origin given as its square.
    private static double Rise(double squared, double radius) =>
        squared / (radius + Math.Sqrt((radius * radius) + squared));
}

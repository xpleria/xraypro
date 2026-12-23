using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Geo.Elevation;
using Xpleria.Xraypro.Geo.Map;
using Xpleria.Xraypro.Geo.Scenes;

namespace Xpleria.Xraypro.Guide.Tests.Examples;

internal static class GeoExample
{
    public static async Task<Scene> RunAsync()
    {
        #region example
        CancellationToken ct = CancellationToken.None;

        // The map, with the credit that its licence asks for.
        var map = new PbfMapSource("data/region.osm.pbf", new SourceDescriptor(new DataCredit
        {
            SourceId = "osm",
            AttributionText = "© OpenStreetMap contributors",
            LicenceName = "ODbL 1.0",
            LicenceUrl = new Uri("https://opendatacommons.org/licenses/odbl/1-0/"),
            DatasetUrl = new Uri("https://www.openstreetmap.org/copyright"),
            DatasetVersion = "2026-12-21",
            Duties = LicenceDuties.Attribution | LicenceDuties.ShareAlikeData,
        }), "cache");

        // A folder of elevation tiles. The descriptor says what is in them; the library does not guess.
        const string Holders = "© DLR e.V. 2010-2014 and © Airbus Defence and Space GmbH 2014-2018 provided under COPERNICUS "
            + "by the European Union and ESA; all rights reserved";
        var elevation = new ElevationTileSource("data/glo30", new ElevationDescriptor(
            new SourceDescriptor(new DataCredit
            {
                SourceId = "cop-dem-glo30",
                AttributionText = Holders + ".",
                AdaptedAttributionText = "produced using Copernicus WorldDEM-30 " + Holders,
                LicenceName = "Licence for Copernicus DEM instance COP-DEM-GLO-30-F",
                LicenceUrl = new Uri("https://documentation.dataspace.copernicus.eu/APIs/SentinelHub/Data/DEM/resources/license/License-COPDEM-30.pdf"),
                DatasetUrl = new Uri("https://dataspace.copernicus.eu/explore-data/data-collections/copernicus-contributing-missions/collections-description/COP-DEM"),
                DatasetVersion = "2021",
                Duties = LicenceDuties.Attribution | LicenceDuties.NoteChanges,
            }),
            Kind: ElevationKind.Surface, Crs: ElevationCrs.Wgs84, NativeSpacingMetres: 30,
            Datum: new VerticalDatum("EGM2008"), StandardErrorMetres: null), new ElevationCacheOptions("cache"));

        // Once after the start: sort the map and list the tiles.
        await map.PrepareAsync(ct);
        await elevation.PrepareAsync(ct);

        // The products take this object. Further elevation sources can follow in the list; the first that covers an area is used.
        var scenes = new GeoSceneSource(map, [elevation], cacheFolder: "cache");

        // A product asks for scenes by itself. This is how to look into one.
        var area = new GeoQuad(new(48.002, 8.998), new(48.002, 9.002), new(47.998, 9.002), new(47.998, 8.998));
        Scene scene = await scenes.GetSceneAsync(new SceneRequest
        {
            Frame = new LocalFrame(new GeoPosition(48, 9, 0, VerticalReference.MeanSeaLevel)),
            RequestedArea = SceneFootprint.FromQuad(area),
            LoadedArea = GeoBounds.From(area.Corners),
            SmallestDetailMetres = 5,
            Time = new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero),
        }, ct);
        Console.WriteLine($"{scene.Solids.Length} buildings; {scene.Credits.ToDisplayText()}");
        #endregion

        return scene;
    }
}

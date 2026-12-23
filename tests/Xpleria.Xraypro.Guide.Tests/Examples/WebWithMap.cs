using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Geo.Elevation;
using Xpleria.Xraypro.Geo.Map;
using Xpleria.Xraypro.Ppi;
using Xpleria.Xraypro.World;

namespace Xpleria.Xraypro.Guide.Tests.Examples;

internal static class WebWithMap
{
    public static async Task RunAsync(string[] args)
    {
        #region example
        var builder = WebApplication.CreateBuilder(args);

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

        var radar = new RadarService(map, [elevation], cacheFolder: "cache", seed: 1);
        radar.World.AddOrUpdate(new RadarPlatform(
            "radar-1",
            new RacetrackTrajectory(
                // The place is an example. It should lie well inside your map and terrain, by more than the range you ask for.
                centre: new GeoPoint(47.85, 9), heightMetres: 8000, speedMetresPerSecond: 150, legHeadingDegrees: 90,
                legLengthMetres: 10_000, turnRadiusMetres: 5_000, start: new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero)),
            RegionRadiusMetres: 200_000));
        builder.Services.AddSingleton(radar);

        var app = builder.Build();

        // Before the first user comes: sort the map and list the tiles.
        await map.PrepareAsync(app.Lifetime.ApplicationStopping);
        await elevation.PrepareAsync(app.Lifetime.ApplicationStopping);

        RadarErrors.Answer(app);
        app.MapGet("/ground/{aircraft}", async (RadarService service, string aircraft, CancellationToken ct) =>
        {
            Scan scan = PpiRequest.TallBeam(
                centreAzimuthDegrees: 0, azimuthOpeningDegrees: 360, beamWidthDegrees: 1,
                minimumRangeMetres: 0, maximumRangeMetres: 20_000);
            SpokeSet spokes = await service.GroundAsync(aircraft, scan, ct);
            double height = await Heights.AboveGroundAsync(elevation, spokes.Info.Radar!, ct);
            return Results.Ok(new { heightAboveGroundMetres = height, spokes });
        });

        await app.RunAsync();
        #endregion
    }
}

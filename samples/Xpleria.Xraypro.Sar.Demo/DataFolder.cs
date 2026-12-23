using System.Globalization;
using System.IO.Compression;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Geo.Elevation;
using Xpleria.Xraypro.Geo.Map;

namespace Xpleria.Xraypro.Sar.Demo;

/// <summary>The files of a data folder as sources, each with the credit its publisher asks for.</summary>
internal sealed record DataFolder(PbfMapSource Map, IReadOnlyList<IElevationSource> Elevation)
{
    public static async Task<DataFolder> OpenAsync(string data, string cache, CancellationToken ct)
    {
        string[] extracts = Directory.GetFiles(data, "*.osm.pbf");
        if (extracts.Length != 1)
        {
            throw new ArgumentException("The data folder must hold exactly one *.osm.pbf file.");
        }

        var map = new PbfMapSource(extracts[0], OpenStreetMap(Path.GetFileName(extracts[0])), cache);

        // Bare ground comes first; the surface model only serves places without it.
        var elevation = new List<IElevationSource>();
        string ground = Path.Combine(cache, "dgm1");
        foreach (string zip in Directory.GetFiles(data, "dgm1_*.zip"))
        {
            await UnpackAsync(zip, ground, ct);
        }

        if (Newest(ground, "*.xyz") is string groundDate)
        {
            elevation.Add(new ElevationTileSource(ground, new ElevationDescriptor(
                Dgm1(groundDate), ElevationKind.Ground, ElevationCrs.Utm(32, north: true), 1,
                new VerticalDatum("DHHN2016"), null), new ElevationCacheOptions(cache)));
        }

        string surface = Path.Combine(cache, "glo30");
        foreach (string tile in Directory.GetFiles(data, "Copernicus_DSM_*.tif"))
        {
            Directory.CreateDirectory(surface);
            string copy = Path.Combine(surface, Path.GetFileName(tile));
            if (!File.Exists(copy))
            {
                File.Copy(tile, copy);
            }
        }

        if (Newest(surface, "*.tif") is string surfaceDate)
        {
            elevation.Add(new ElevationTileSource(surface, new ElevationDescriptor(
                Glo30(surfaceDate), ElevationKind.Surface, ElevationCrs.Wgs84, 30, new VerticalDatum("EGM2008"), null),
                new ElevationCacheOptions(cache)));
        }

        return elevation.Count > 0
            ? new DataFolder(map, elevation)
            : throw new ArgumentException("The data folder must hold dgm1_*.zip or Copernicus_DSM_*.tif files.");
    }

    // A file gets its name only when it is complete, so a run that was stopped leaves no half tile.
    private static async Task UnpackAsync(string zip, string folder, CancellationToken ct)
    {
        Directory.CreateDirectory(folder);
        using ZipArchive archive = ZipFile.OpenRead(zip);
        foreach (ZipArchiveEntry entry in archive.Entries.Where(e => e.Name.EndsWith(".xyz", StringComparison.Ordinal)))
        {
            string target = Path.Combine(folder, entry.Name);
            if (!File.Exists(target))
            {
                await entry.ExtractToFileAsync(target + ".part", overwrite: true, ct);
                File.Move(target + ".part", target);
            }
        }
    }

    // The publishers name no edition in the files, so the date of the newest one stands for it.
    private static string? Newest(string folder, string pattern)
    {
        string[] files = Directory.Exists(folder) ? Directory.GetFiles(folder, pattern) : [];
        return files.Length == 0
            ? null
            : "files saved on " + files.Max(File.GetLastWriteTimeUtc).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    private static SourceDescriptor OpenStreetMap(string version) => new(new DataCredit
    {
        SourceId = "osm",
        AttributionText = "© OpenStreetMap contributors",
        LicenceName = "ODbL 1.0",
        LicenceUrl = new Uri("https://opendatacommons.org/licenses/odbl/1-0/"),
        DatasetUrl = new Uri("https://www.openstreetmap.org/copyright"),
        DatasetVersion = version,
        Duties = LicenceDuties.Attribution | LicenceDuties.ShareAlikeData,
    });

    private static SourceDescriptor Dgm1(string version) => new(new DataCredit
    {
        SourceId = "dgm1-bw",
        AttributionText = "Datenquelle: LGL, www.lgl-bw.de, dl-de/by-2-0",
        LicenceName = "Datenlizenz Deutschland - Namensnennung - Version 2.0",
        LicenceUrl = new Uri("https://www.govdata.de/dl-de/by-2-0"),
        DatasetUrl = new Uri("https://opengeodata.lgl-bw.de/"),
        DatasetVersion = version,
        Duties = LicenceDuties.Attribution | LicenceDuties.NoteChanges,
    });

    private static SourceDescriptor Glo30(string version)
    {
        const string Holders =
            "© DLR e.V. 2010-2014 and © Airbus Defence and Space GmbH 2014-2018 provided under COPERNICUS by the European Union and ESA; all rights reserved";
        return new SourceDescriptor(new DataCredit
        {
            SourceId = "cop-dem-glo30",
            AttributionText = Holders + ".",
            AdaptedAttributionText = "produced using Copernicus WorldDEM-30 " + Holders,
            RedistributionNotice =
                "The organisations in charge of the Copernicus programme by law or by delegation do not incur any liability for any use of the Copernicus WorldDEM-30",
            LicenceName = "Licence for Copernicus DEM instance COP-DEM-GLO-30-F",
            LicenceUrl = new Uri(
                "https://documentation.dataspace.copernicus.eu/APIs/SentinelHub/Data/DEM/resources/license/License-COPDEM-30.pdf"),
            DatasetUrl = new Uri(
                "https://dataspace.copernicus.eu/explore-data/data-collections/copernicus-contributing-missions/collections-description/COP-DEM"),
            DatasetVersion = version,
            Duties = LicenceDuties.Attribution | LicenceDuties.NoteChanges,
        });
    }
}

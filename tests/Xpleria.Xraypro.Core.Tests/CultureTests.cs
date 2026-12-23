using System.Globalization;

namespace Xpleria.Xraypro.Core.Tests;

public sealed class CultureTests
{
    private static DataCredit Credit(string source) => new()
    {
        SourceId = source, DatasetVersion = "1", AttributionText = source, LicenceName = "L",
        LicenceUrl = new Uri("https://example.org/licence"), Duties = LicenceDuties.Attribution,
    };

    private static T In<T>(string culture, Func<T> make)
    {
        CultureInfo before = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
        try
        {
            return make();
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    [Theory]
    [InlineData("en-US")]
    [InlineData("da-DK")]
    [InlineData("cs-CZ")]
    public void CreditsAreOrderedAndToldApartByCharacterCodes(string culture)
    {
        // Ordinal order: the hyphen before letters; a soft hyphen makes another identity.
        string[] sources = ["osm", "hrdem", "co-op", "aa", "chm", "os\u00ADm"];
        string[] ordered = In(culture, () => new CreditSet(sources.Select(Credit)).Select(c => c.SourceId).ToArray());
        Assert.Equal(["aa", "chm", "co-op", "hrdem", "osm", "os\u00ADm"], ordered);
    }

    [Theory]
    [InlineData("de-DE")]
    [InlineData("ar-SA")]
    public void NoticesReadTheSameOnEveryServer(string culture)
    {
        var radar = new PlatformState(
            new GeoPosition(50, 9, 3000, VerticalReference.MeanSeaLevel), null, null, DateTimeOffset.UnixEpoch)
        {
            RegionRadiusMetres = 4000,
        };
        var inputs = new ScanInputs
        {
            CentreDirectionDegrees = 0, DirectionReference = DirectionReference.TrueNorth,
            SectorAngleDegrees = 60, SectorBeamWidthDegrees = 10, MaximumRangeMetres = 9000,
        };
        string[] texts = In(culture, () => RequestConvention.Default
            .ToScan(inputs, new ScanDefaults(-1.5, null), radar).Notices.Select(n => n.Text).ToArray());
        Assert.Contains("Elevation angles that were not given were filled in: centre -1.5, opening 10 degrees.", texts);

        // 5,000 m on a flat Earth. A point 3,000 m up is farther from the Earth's centre, which adds 0.75 m.
        Assert.Contains("The range ends at the edge of the aircraft's region, 5001 m away.", texts);
    }

    [Fact]
    public void GridsWithoutACellAndABuilderWithoutADatumAreRefused()
    {
        var datum = new VerticalDatum("test");
        Assert.Equal("Columns", Assert.Throws<InvalidRequestException>(
            () => GroundGrid.Create(new TerrainLayout(0, 0, 1, 1, 2), [0, 0], datum)).Field);
        Assert.Equal("Columns", Assert.Throws<InvalidRequestException>(
            () => SurfaceGrid.Create(new TerrainLayout(0, 0, 1, 2, 1), [0, 0], datum)).Field);
        Assert.Throws<ArgumentNullException>(() => new TerrainGridBuilder(new TerrainLayout(0, 0, 1, 2, 2), null!));
    }

    [Fact]
    public void TwoFormsOfOneCreditKeepAllDutiesAndNotesInEitherOrder()
    {
        DataCredit cut = Credit("dgm") with { ChangeNote = "resampled", Duties = LicenceDuties.Attribution };
        DataCredit filled = Credit("dgm") with { ChangeNote = "gaps filled", Duties = LicenceDuties.NoteChanges };
        DataCredit plain = Credit("dgm") with { Duties = LicenceDuties.ShareAlikeData };

        DataCredit one = Assert.Single(new CreditSet([cut, filled, plain]));
        Assert.Equal("gaps filled; resampled", one.ChangeNote);
        Assert.Equal(
            LicenceDuties.Attribution | LicenceDuties.NoteChanges | LicenceDuties.ShareAlikeData, one.Duties);
        Assert.Equal(one, Assert.Single(new CreditSet([plain, filled, cut])));
        Assert.Equal(one, Assert.Single(new CreditSet([one, cut])));
    }
}

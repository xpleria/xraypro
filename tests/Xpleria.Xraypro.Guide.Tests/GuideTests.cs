using Xpleria.Xraypro.Guide.Tests.Examples;
using Xpleria.Xraypro.Sar;

namespace Xpleria.Xraypro.Guide.Tests;

/// <summary>The code on the pages is the code that is compiled here, and it does what the pages say.</summary>
[Collection("Current folder")]
public sealed class GuideTests
{
    private static readonly string Pages = Path.Combine(AppContext.BaseDirectory, "Pages");

    private static string[] Examples() =>
        [.. Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Examples"), "*.cs")
            .Select(file => GuideCode.InSource(File.ReadAllText(file)))];

    [Fact]
    public void EveryCodeBlockOnAPageIsAnExample()
    {
        string[] examples = Examples();
        string[] pages = Directory.GetFiles(Pages, "*.md", SearchOption.AllDirectories);
        Assert.Contains(Path.Combine(Pages, "docs", "README.md"), pages);
        Assert.All(pages, page => Assert.All(
            GuideCode.OnPage(File.ReadAllText(page)), block => Assert.Contains(block, examples)));
    }

    [Fact]
    public void EveryExampleIsOnAPage()
    {
        string[] blocks = [.. Directory.GetFiles(Pages, "*.md", SearchOption.AllDirectories)
            .SelectMany(page => GuideCode.OnPage(File.ReadAllText(page)))];
        string[] examples = Examples();
        Assert.NotEmpty(examples);
        Assert.All(examples, example => Assert.Contains(example, blocks));
    }

    // docs/README.md: the folder of the readers never links into the working folder.
    [Fact]
    public void NoPageLinksIntoTheWorkingDocuments() =>
        Assert.All(
            Directory.GetFiles(Path.Combine(Pages, "docs"), "*.md", SearchOption.AllDirectories),
            page => Assert.DoesNotMatch(@"\]\([^)]*agent-docs/", File.ReadAllText(page)));

    [Fact]
    public void AChangedLineOnThePageIsNoticed()
    {
        string page = File.ReadAllText(Path.Combine(Pages, "README.md"));
        string changed = page.Replace("SwathWidthMetres = 200", "SwathWidthMetres = 300", StringComparison.Ordinal);
        Assert.NotEqual(page, changed);
        Assert.Contains(Assert.Single(GuideCode.OnPage(page)), Examples());
        Assert.DoesNotContain(Assert.Single(GuideCode.OnPage(changed)), Examples());
    }

    [Fact]
    public async Task TheFirstImageShowsTheShadowOfTheBuilding()
    {
        string before = Environment.CurrentDirectory;
        string folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            // The example writes into the current folder.
            Environment.CurrentDirectory = folder;
            SarImage image = await FirstImage.RunAsync();

            Assert.Equal((400, 400), (image.Grid.Rows, image.Grid.Columns));
            Assert.True(new FileInfo(Path.Combine(folder, "first-image.png")).Length > 10_000);

            // The middle row, in metres to the right of the centre. The far edge of the roof stands at 10 and appears
            // 15 x 0.3 = 4.5 nearer to the radar, at 5.5. The shadow on the ground ends at 10 + (15 / 0.3) = 60. So the
            // strip goes from pixel 211 to pixel 319. The curvature of the Earth moves both by less than a pixel.
            byte[] row = image.Mask.Slice(200 * 400, 400).ToArray();
            int first = Array.IndexOf(row, (byte)SarPixelState.Shadow);
            int last = Array.LastIndexOf(row, (byte)SarPixelState.Shadow);
            Assert.InRange(first, 210, 212);
            Assert.InRange(last, 318, 320);
            Assert.Equal(-1, row.AsSpan(first, last - first + 1).IndexOfAnyExcept((byte)SarPixelState.Shadow));
        }
        finally
        {
            Environment.CurrentDirectory = before;
            Directory.Delete(folder, true);
        }
    }
}

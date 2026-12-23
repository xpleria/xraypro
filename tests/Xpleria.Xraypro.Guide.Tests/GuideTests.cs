using Xpleria.Xraypro.Guide.Tests.Examples;
using Xpleria.Xraypro.Sar;

namespace Xpleria.Xraypro.Guide.Tests;

/// <summary>The code on the pages is the code that is compiled here, and it does what the pages say.</summary>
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

            // The middle row: 15 m x 10 / 3 = 50 m of shadow, 100 pixels, which begin at the far wall, 10 m to the right
            // of the centre. The curvature of the Earth and the change of the angle move the end by less than a metre.
            byte[] row = image.Mask.Slice(200 * 400, 400).ToArray();
            int first = Array.IndexOf(row, (byte)SarPixelState.Shadow);
            int last = Array.LastIndexOf(row, (byte)SarPixelState.Shadow);
            Assert.InRange(first, 218, 222);
            Assert.InRange(last - first + 1, 97, 103);
        }
        finally
        {
            Environment.CurrentDirectory = before;
            Directory.Delete(folder, true);
        }
    }
}

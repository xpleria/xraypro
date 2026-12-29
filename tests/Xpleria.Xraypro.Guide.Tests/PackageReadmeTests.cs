using System.Reflection;
using System.Text.RegularExpressions;
using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.Guide.Tests;

/// <summary>
/// The readmes in the packages. nuget.org shows them apart from the repository, so a link must be a whole address, and one
/// into the repository names a version that has been released. That their code compiles is tested with the other pages.
/// </summary>
public sealed partial class PackageReadmeTests
{
    private const string Repository = "https://github.com/xpleria/xraypro";

    private static readonly string[] Modules = ["Core", "Geo", "Mti", "Ppi", "Sar", "Weather", "World"];

    private static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "Pages", "packages");

    [Fact]
    public void EveryModuleHasAReadmeThatInstallsIt()
    {
        Assert.Equal(
            Modules.Select(module => $"Xpleria.Xraypro.{module}"),
            Directory.GetDirectories(Folder).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.All(Modules, module =>
        {
            string[] lines = Read(module).Split('\n');
            Assert.Equal($"# Xpleria.Xraypro.{module}", lines[0]);
            Assert.Contains($"dotnet add package Xpleria.Xraypro.{module}", lines);
        });
    }

    [Fact]
    public void LinksAreWholeAddressesOfTheNewestReleasedVersion()
    {
        string start = $"{Repository}/blob/v{NewestReleased()}/";
        string[] others = [Repository, $"{Repository}/issues"];
        Assert.All(Modules, module =>
        {
            string page = Read(module);
            string[] links = [.. Link().Matches(page).Select(match => match.Groups[1].Value)];
            Assert.All(links.Except(others), link => Assert.StartsWith(start, link, StringComparison.Ordinal));
            Assert.Contains($"{start}docs/06-user-guide/90-known-limits.md", links);
            Assert.Contains($"{start}CHANGELOG.md", links);
            Assert.Contains($"{start}LICENSE", links);

            // Every address of a file here, also one that is not written as a link with a text.
            Assert.All(FileAddress().Matches(page), match => Assert.StartsWith(start, match.Value, StringComparison.Ordinal));

            // Links by name would escape the check above. The only definition is the hidden line for the public gate.
            Assert.Equal("[//]:", Assert.Single(Definition().Matches(page)).Value);
        });
    }

    // On the way to a version ("0.3.0-dev") its tag does not exist yet, so the readmes keep to the one before. For the release
    // the change list gets its date, and then the test above asks for the new links.
    [Fact]
    public void AReleaseIsTheNewestVersionOfTheChangeList()
    {
        string version = typeof(GeoPoint).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!
            .InformationalVersion.Split('+')[0];
        if (version.EndsWith("-dev", StringComparison.Ordinal))
        {
            Assert.NotEqual(version[..^"-dev".Length], NewestReleased());
        }
        else
        {
            Assert.Equal(version, NewestReleased());
        }
    }

    // The part behind the version is a file of this repository, as far as the tests have it at hand.
    [Fact]
    public void LinkedPagesOfTheGuideExist() =>
        Assert.All(Modules, module =>
        {
            string[] pages = [.. Link().Matches(Read(module)).Select(match => match.Groups[1].Value)
                .Where(link => link.Contains("/docs/", StringComparison.Ordinal))
                .Select(link => link[link.IndexOf("/docs/", StringComparison.Ordinal)..].Split('#')[0])];
            Assert.NotEmpty(pages);
            Assert.All(pages, page => Assert.True(File.Exists(Path.Combine(AppContext.BaseDirectory, "Pages") + page), page));
        });

    // A released version has its date behind it; the others say "not released yet".
    private static string NewestReleased() =>
        Released().Match(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Pages", "CHANGELOG.md"))).Groups[1].Value;

    private static string Read(string module) =>
        File.ReadAllText(Path.Combine(Folder, $"Xpleria.Xraypro.{module}", "README.md")).ReplaceLineEndings("\n");

    [GeneratedRegex(@"\]\(([^)]+)\)")]
    private static partial Regex Link();

    [GeneratedRegex(@"https?://(?:raw\.githubusercontent|(?:www\.)?github)\.com/xpleria/xraypro/(?!issues\b)[^\s)>]+", RegexOptions.IgnoreCase)]
    private static partial Regex FileAddress();

    [GeneratedRegex(@"^ {0,3}##[ \t]+(\d+\.\d+\.\d+) \(\d{4}-\d{2}-\d{2}\)", RegexOptions.Multiline)]
    private static partial Regex Released();

    [GeneratedRegex(@"^ {0,3}\[[^\]]+\]:", RegexOptions.Multiline)]
    private static partial Regex Definition();
}

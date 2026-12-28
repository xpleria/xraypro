using System.Text.Json;

namespace Xpleria.Xraypro.Guide.Tests;

/// <summary>THIRD-PARTY-NOTICES.md names the packages that the modules really bring along, no more and no fewer.</summary>
public sealed class NoticesTests
{
    [Fact]
    public void TheNoticesNameThePackagesOfTheBuild()
    {
        string page = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Pages", "THIRD-PARTY-NOTICES.md"));
        string[] named = [.. page.ReplaceLineEndings("\n").Split('\n')
            .Where(line => line.StartsWith("| ", StringComparison.Ordinal))
            .Select(line => line.Split('|', StringSplitOptions.TrimEntries))
            .Where(cells => cells[1] is not ("Package" or "---"))
            .Where(cells => Environment.Version.Major == 8 || !cells[4].EndsWith("on .NET 8 only", StringComparison.Ordinal))
            .Select(cells => $"{cells[1]}/{cells[2]}")
            .Order(StringComparer.Ordinal)];

        Assert.Equal(Resolved(), named);
        Assert.All(named, package => Assert.Contains($"\n## {package.Split('/')[0]}\n", page.ReplaceLineEndings("\n"), StringComparison.Ordinal));
    }

    // The packages that the modules reach, as the build wrote them down beside the program.
    private static string[] Resolved()
    {
        using JsonDocument file = JsonDocument.Parse(File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory, "Xpleria.Xraypro.Guide.Tests.deps.json")));
        string target = file.RootElement.GetProperty("runtimeTarget").GetProperty("name").GetString()!;
        var libraries = file.RootElement.GetProperty("targets").GetProperty(target).EnumerateObject()
            .ToDictionary(library => library.Name.Split('/')[0], StringComparer.OrdinalIgnoreCase);
        string[] modules = [.. libraries.Keys.Where(name =>
            name.StartsWith("Xpleria.Xraypro.", StringComparison.Ordinal) && !name.EndsWith(".Tests", StringComparison.Ordinal))];
        Assert.Equal(8, modules.Length);

        var open = new Queue<string>(modules);
        var seen = new HashSet<string>(modules, StringComparer.OrdinalIgnoreCase);
        var packages = new List<string>();
        while (open.TryDequeue(out string? name))
        {
            JsonProperty library = libraries[name];
            if (!modules.Contains(name))
            {
                packages.Add(library.Name);
            }

            if (library.Value.TryGetProperty("dependencies", out JsonElement needed))
            {
                foreach (JsonProperty next in needed.EnumerateObject().Where(next => seen.Add(next.Name)))
                {
                    open.Enqueue(next.Name);
                }
            }
        }

        return [.. packages.Order(StringComparer.Ordinal)];
    }
}

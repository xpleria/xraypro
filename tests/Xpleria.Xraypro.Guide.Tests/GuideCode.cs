namespace Xpleria.Xraypro.Guide.Tests;

/// <summary>
/// The C# code on the pages and in the example files. An example is the using lines of its file, an empty line and the
/// region named "example".
/// </summary>
internal static class GuideCode
{
    private const string Fence = "```";

    /// <summary>All blocks of a page that are marked as C#.</summary>
    public static IReadOnlyList<string> OnPage(string markdown)
    {
        var blocks = new List<string>();
        List<string>? block = null;
        bool other = false;
        foreach (string line in markdown.ReplaceLineEndings("\n").Split('\n'))
        {
            if (!line.TrimStart().StartsWith(Fence, StringComparison.Ordinal))
            {
                block?.Add(line);
            }
            else if (block is not null)
            {
                blocks.Add(string.Join('\n', block));
                block = null;
            }
            else if (other)
            {
                other = false;
            }
            else if (line.Trim() is Fence + "csharp" or Fence + "cs" or Fence + "c#")
            {
                block = [];
            }
            else
            {
                other = true;
            }
        }

        return blocks;
    }

    /// <summary>The example in a source file, as a page shows it.</summary>
    public static string InSource(string source)
    {
        string[] lines = source.ReplaceLineEndings("\n").Split('\n');
        int start = Array.FindIndex(lines, line => line.Trim() == "#region example");
        int end = Array.FindIndex(lines, line => line.Trim() == "#endregion");
        if (start < 0 || end < start)
        {
            throw new FormatException("A region named \"example\" is expected.");
        }

        int indent = lines[start].Length - lines[start].TrimStart().Length;
        IEnumerable<string> usings = lines.TakeWhile(line => !line.StartsWith("namespace", StringComparison.Ordinal))
            .Where(line => line.StartsWith("using ", StringComparison.Ordinal));
        IEnumerable<string> body = lines[(start + 1)..end].Select(line => line.Length == 0 ? line : line[indent..]);
        return string.Join('\n', [.. usings, string.Empty, .. body]);
    }
}

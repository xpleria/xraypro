using Xpleria.Xraypro.Shared;

namespace Xpleria.Xraypro.Core.Tests;

/// <summary>Every supported .NET version must give the same positions, or the same request gets other noise.</summary>
public sealed class TrigonometryTests
{
    [Fact]
    public void Sine_and_cosine_together_equal_the_single_functions_bit_for_bit()
    {
        var random = new Random(9);
        for (int i = 0; i < 200_000; i++)
        {
            double angle = (random.NextDouble() * 20) - 10;
            Assert.Equal((Math.Sin(angle), Math.Cos(angle)), Trigonometry.SinCos(angle));
            Assert.Equal((MathF.Sin((float)angle), MathF.Cos((float)angle)), Trigonometry.SinCos((float)angle));
        }
    }

    [Fact]
    public void No_module_calls_the_methods_that_differ_between_versions()
    {
        string root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "Xpleria.Xraypro.slnx")))
        {
            root = Path.GetDirectoryName(root) ?? throw new InvalidOperationException("The repository was not found.");
        }

        string[] differ = ["Math.SinCos(", "MathF.SinCos(", "Vector3.Reflect("];
        string[] replacements = ["Trigonometry.cs", "Reflection.cs"];
        string[] files = [.. Directory.EnumerateFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(file => !replacements.Contains(Path.GetFileName(file)))];

        Assert.NotEmpty(files);
        Assert.DoesNotContain(files, file =>
        {
            string text = File.ReadAllText(file);
            return differ.Any(method => text.Contains(method, StringComparison.Ordinal));
        });
    }
}

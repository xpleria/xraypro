using System.Diagnostics;

namespace Xpleria.Xraypro.Core.Tests.Build;

/// <summary>Builds small throwaway projects under the repository's own build settings.</summary>
public sealed class ModuleRulesTests
{
#if DEBUG
    private const string Configuration = "Debug";
#else
    private const string Configuration = "Release";
#endif

    private static readonly string Root = FindRoot();

    [Fact]
    public async Task Module_that_refers_to_Core_builds()
    {
        (int exitCode, string output) = await BuildAsync("Xpleria.Xraypro.Weather", ProjectReference("Core"), "");

        Assert.True(exitCode == 0, output);
    }

    [Fact]
    public async Task Graphics_card_package_may_refer_to_Sar()
    {
        (int exitCode, string output) = await BuildAsync("Xpleria.Xraypro.Sar.Gpu", ProjectReference("Sar"), "");

        Assert.True(exitCode == 0, output);
    }

    [Theory]
    [InlineData("Xpleria.Xraypro.Weather", "Mti")]
    [InlineData("Xpleria.Xraypro.NewModule", "World")]
    [InlineData("Xpleria.Xraypro.Sar.Gpu", "Geo")]
    [InlineData("Xpleria.Xraypro.Weather", "Sar")]
    public async Task Project_reference_to_another_module_breaks_the_build(string project, string target)
    {
        (int exitCode, string output) = await BuildAsync(project, ProjectReference(target), "");

        Assert.NotEqual(0, exitCode);
        Assert.Contains($"error XRP0001: {project} must not refer to Xpleria.Xraypro.{target}.", output, StringComparison.Ordinal);
    }

    // Core is tested this way because NuGet already refuses the cycle that a project reference would make.
    [Theory]
    [InlineData("Xpleria.Xraypro.Weather", "Mti")]
    [InlineData("Xpleria.Xraypro.Core", "Geo")]
    public async Task Assembly_reference_to_another_module_breaks_the_build(string project, string target)
    {
        (int exitCode, string output) = await BuildAsync(
            project, $"""<Reference Include="libs/Xpleria.Xraypro.{target}.dll" />""", "");

        Assert.NotEqual(0, exitCode);
        Assert.Contains($"error XRP0001: {project} must not refer to Xpleria.Xraypro.{target}.", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Public_type_missing_from_the_API_file_breaks_the_build()
    {
        (int exitCode, string output) = await BuildAsync(
            "Xpleria.Xraypro.Weather", "", "/// <summary>Not listed.</summary>\npublic static class Unlisted;\n");

        Assert.NotEqual(0, exitCode);
        Assert.Contains("error RS0016", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Public_member_that_is_listed_but_gone_breaks_the_build()
    {
        // The type is listed and declared; the method is listed only, as after removing it.
        (int exitCode, string output) = await BuildAsync(
            "Xpleria.Xraypro.Weather", "",
            "namespace Xpleria.Xraypro.Weather;\n\n/// <summary>Listed.</summary>\npublic static class Listed;\n",
            "Xpleria.Xraypro.Weather.Listed\nstatic Xpleria.Xraypro.Weather.Listed.Gone() -> void\n");

        Assert.NotEqual(0, exitCode);
        Assert.Contains("error RS0017", output, StringComparison.Ordinal);
        Assert.DoesNotContain("RS0016", output, StringComparison.Ordinal);
    }

    // Take the graphics card package out of here when it is ready for use.
    [Theory]
    [InlineData("Sar", "true")]
    [InlineData("Sar.Gpu", "false")]
    public async Task Graphics_card_package_is_not_packed_yet(string module, string packed)
    {
        (int exitCode, string output) = await RunAsync(
            Root, TestContext.Current.CancellationToken,
            "msbuild", $"{Root}/src/Xpleria.Xraypro.{module}/Xpleria.Xraypro.{module}.csproj", "-p:Configuration=Release", "-getProperty:IsPackable", "-nodeReuse:false");

        Assert.True(exitCode == 0, output);
        Assert.Equal(packed, output.Trim());
    }

    private static string ProjectReference(string module) =>
        $"""<ProjectReference Include="{Root}/src/Xpleria.Xraypro.{module}/Xpleria.Xraypro.{module}.csproj" />""";

    private static async Task<(int ExitCode, string Output)> BuildAsync(
        string project, string references, string source, string listed = "")
    {
        // Inside the repository, so that Directory.Build.* applies; artifacts/ is ignored by Git.
        string folder = Path.Combine(Root, "artifacts", "module-rules", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            CancellationToken ct = TestContext.Current.CancellationToken;
            string file = Path.Combine(folder, project + ".csproj");
            await File.WriteAllTextAsync(
                file, $"""<Project Sdk="Microsoft.NET.Sdk"><ItemGroup>{references}</ItemGroup></Project>""", ct);
            await File.WriteAllTextAsync(Path.Combine(folder, "Source.cs"), source, ct);
            await File.WriteAllTextAsync(Path.Combine(folder, "PublicAPI.Shipped.txt"), "#nullable enable\n", ct);
            await File.WriteAllTextAsync(Path.Combine(folder, "PublicAPI.Unshipped.txt"), "#nullable enable\n" + listed, ct);

            // Without reused nodes and compiler server nothing keeps the output streams open.
            return await RunAsync(
                folder, ct, "build", file, "-c", Configuration, "-nodeReuse:false", "-p:UseSharedCompilation=false", "-tl:off");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static async Task<(int ExitCode, string Output)> RunAsync(string folder, CancellationToken ct, params string[] arguments)
    {
        var start = new ProcessStartInfo("dotnet", arguments)
        {
            WorkingDirectory = folder,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (string name in start.Environment.Keys.Where(IsBuildVariable).ToList())
        {
            start.Environment.Remove(name);
        }

        start.Environment["DOTNET_CLI_UI_LANGUAGE"] = "en";

        using Process process = Process.Start(start)!;
        Task<string> output = process.StandardOutput.ReadToEndAsync(ct);
        Task<string> error = process.StandardError.ReadToEndAsync(ct);
        await process.WaitForExitAsync(ct);
        return (process.ExitCode, await output + await error);
    }

    // Set by an outer "dotnet test" and wrong for a build of its own.
    private static bool IsBuildVariable(string name) => name.StartsWith("MSBUILD", StringComparison.OrdinalIgnoreCase);

    private static string FindRoot()
    {
        DirectoryInfo? folder = new(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "Xpleria.Xraypro.slnx")))
        {
            folder = folder.Parent;
        }

        return folder?.FullName ?? throw new InvalidOperationException("The tests must run inside the repository.");
    }
}

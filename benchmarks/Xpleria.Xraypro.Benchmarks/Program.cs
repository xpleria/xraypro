using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Running;
using Xpleria.Xraypro.Benchmarks;

// Run from the root of the repository.
// Rays and search structures:
//   dotnet run -c Release --project benchmarks/Xpleria.Xraypro.Benchmarks -- --filter "*"
// Whole images, with side and pixel in metres, threads, and number of images; then, if wanted, the top of a mast, how far
// north it stands, and the direction of the upper edge of a turned picture:
//   dotnet run -c Release --project benchmarks/Xpleria.Xraypro.Benchmarks -- image 1000 0.5 19 6
// A full circle of weather to 100 km, first and repeated:
//   dotnet run -c Release --project benchmarks/Xpleria.Xraypro.Benchmarks -- weather
if (args is ["weather", ..])
{
    await WeatherMeasurement.RunAsync();
    return;
}

if (args is ["image", ..])
{
    await ImageMeasurement.RunAsync(args[1..]);
    return;
}

IConfig config = DefaultConfig.Instance
    .WithArtifactsPath(Path.Combine("artifacts", "benchmarks"))
    .AddColumn(new RaysPerSecondColumn());
BenchmarkSwitcher.FromAssembly(typeof(Town).Assembly).Run(args, config);

using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Running;
using Xpleria.Xraypro.Benchmarks;

// Run from the root of the repository:
//   dotnet run -c Release --project benchmarks/Xpleria.Xraypro.Benchmarks -- --filter "*"
IConfig config = DefaultConfig.Instance
    .WithArtifactsPath(Path.Combine("artifacts", "benchmarks"))
    .AddColumn(new RaysPerSecondColumn());
BenchmarkSwitcher.FromAssembly(typeof(Town).Assembly).Run(args, config);

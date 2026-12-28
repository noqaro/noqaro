using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Jobs;
using BenchmarkDotNet.Running;
using BenchmarkDotNet.Toolchains.InProcess.NoEmit;
using Noqaro.Editor.Benchmarks;

// .NET 11 is newer than BenchmarkDotNet 0.15.8's RuntimeMoniker table, so run in-process without emit.
IConfig config = ManualConfig.Create(DefaultConfig.Instance)
    .AddJob(Job.Default
        .WithToolchain(InProcessNoEmitToolchain.Instance)
        .WithWarmupCount(3)
        .WithIterationCount(10));

BenchmarkSwitcher.FromAssembly(typeof(EditorHeadlessBenchmarks).Assembly).Run(args, config);

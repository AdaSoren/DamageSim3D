using DamageSim3D.Core.GasFire;
using Xunit.Abstractions;

namespace DamageSim3D.Tests;

/// <summary>A [Fact] that is skipped unless DAMAGESIM_BENCH=1 (keeps the default test run fast).</summary>
public sealed class BenchmarkFactAttribute : FactAttribute
{
    public BenchmarkFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("DAMAGESIM_BENCH") != "1")
            Skip = "Benchmark: set DAMAGESIM_BENCH=1 to run (or use the viewer's --gasbench option).";
    }
}

[Trait("Category", "Benchmark")]
public class GasFireBenchmarkTests(ITestOutputHelper output)
{
    [BenchmarkFact]
    public void GasFire_AllPresetsAllWarheads_SettleWithinBudget()
    {
        output.WriteLine(GasFireBenchmark.Header);
        var rows = GasFireBenchmark.RunAll(60, r => output.WriteLine(GasFireBenchmark.Format(r)));
        Assert.All(rows, r => Assert.Equal("exact", r.Conservation));
        Assert.All(rows, r => Assert.True(r.PeakFineBlocks <= new GasFireConfig().MaxActiveFineBlocks));
        Assert.True(rows.Average(r => r.MeanStepUs) < 5000, "mean step cost should be millisecond-scale");
    }
}

using System.Diagnostics;
using System.Numerics;
using DamageSim3D.Core.Ballistics;
using DamageSim3D.Core.Geometry;
using Xunit.Abstractions;

namespace DamageSim3D.Tests;

public class PerformanceTests(ITestOutputHelper output)
{
    [Fact]
    public void ThousandShots_OnXerxes_AverageWellUnderOneMillisecond()
    {
        var ship = TestUtil.Ship("xerxes");
        var solver = new BallisticSolver3D();
        var rng = new DetRng(2024);
        ShotRequest Next(int i) => new(WeaponPresets.All[i % WeaponPresets.All.Count], rng.Range(0, 360), rng.Range(-35, 35),
            new Vector3(rng.Range(-22, 22), rng.Range(-3, 3), rng.Range(-3, 3)), (ulong)i);

        // Warm-up (JIT).
        var warm = new ShipDamageState(ship);
        for (int i = 0; i < 200; i++) solver.Fire(ship, warm, Next(i));

        var state = new ShipDamageState(ship);
        long fragments = 0;
        var sw = Stopwatch.StartNew();
        for (int i = 0; i < 1000; i++)
        {
            if (i % 50 == 0) state = new ShipDamageState(ship); // fresh hull every 50 shots, damage accumulates in between
            var r = solver.Fire(ship, state, Next(i));
            fragments += r.SpallFragmentCount + r.BurstFragmentCount;
        }
        sw.Stop();
        double avgUs = sw.Elapsed.TotalMilliseconds * 1000.0 / 1000.0;
        output.WriteLine($"1000 shots on {ship.Spec.Name}: {avgUs:F1} µs/shot average, {fragments} fragments traced");
        Assert.True(avgUs < 1000.0, $"average {avgUs:F1} µs/shot");
    }
}

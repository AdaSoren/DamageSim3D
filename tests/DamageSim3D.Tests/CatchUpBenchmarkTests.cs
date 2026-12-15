using System.Diagnostics;
using System.Numerics;
using DamageSim3D.Core.Ballistics;
using DamageSim3D.Core.GasFire;
using DamageSim3D.Core.Geometry;
using Xunit.Abstractions;

namespace DamageSim3D.Tests;

/// <summary>
/// Opt-in (DAMAGESIM_BENCH=1) benchmark behind docs/catchup-benchmark.txt: catch-up cost, chopping consistency, accuracy
/// against plain fixed steps, and snapshot size against a replay log.
/// </summary>
[Trait("Category", "Benchmark")]
public class CatchUpBenchmarkTests(ITestOutputHelper output)
{
    private static readonly string[] Ships = { "xerxes", "tachi", "leonidas", "tynan" };

    private static IEnumerable<(string Name, Func<DamageSession> Make)> Scenarios()
    {
        foreach (var id in Ships)
        {
            yield return ($"{id} burning", () => ElapsedTimeScenarios.Hit(id));
            yield return ($"{id} burned out", () => { var s = ElapsedTimeScenarios.Hit(id); s.AdvanceTo(600); return s; });
        }
        yield return ("xerxes smoulder", () => ElapsedTimeScenarios.Smoulder());
        yield return ("xerxes pool+leak", () => ElapsedTimeScenarios.PoolFire("xerxes"));
    }

    private void Line(string s) => output.WriteLine(s);

    [BenchmarkFact]
    public void CatchUp_Timing_Consistency_Accuracy()
    {
        ElapsedTimeScenarios.Hit("xerxes").AdvanceTo(3600); // JIT warm-up

        Line("== Catch-up cost (wall clock, one call, Release, 1 thread) ==");
        Line($"{"Scenario",-20} {"Gap",4} {"wall ms",8} {"fine",6} {"coarse",6} {"fire",5} {"idle",4} {"pending",7}  state at end");
        foreach (var (name, make) in Scenarios())
        {
            foreach (var (label, gap) in new[] { ("1 h", 3600.0), ("24 h", 86_400.0) })
            {
                var s = make();
                var r = s.AdvanceTo(s.LastUpdatedS + gap);
                var g = s.Gas!;
                Line($"{name,-20} {label,4} {r.WallMilliseconds,8:F1} {r.FineSteps,6} {r.MacroSteps,6} {r.FireMacroSteps,5} {(r.SkippedIdle ? "yes" : "no"),4} {r.PendingTicks,7}  " +
                     $"burning {g.Stats.BurningCells}, fine blocks {g.Stats.ActiveFineBlocks}, active holes {g.Stats.ActiveHoles}, burned {GasUnits.ToKg(g.Ledger.BurnedFuel):F2} kg");
            }
        }

        Line("");
        Line("== Chopping consistency: one call vs many (differences; 0 = bit-identical) ==");
        Line($"{"Scenario",-20} {"Compare",-18} {"max |dHP|",9} {"dO2 kg",8} {"dInert kg",9} {"dFuel kg",8} {"dVent kg",8} {"dBurning",8} {"snapshot",8}");
        foreach (var (name, make) in Scenarios())
        {
            foreach (var (label, total, parts) in new[] { ("1 h vs 12 x 5 min", 3600.0, 12), ("24 h vs 24 x 1 h", 86_400.0, 24) })
            {
                var a = make();
                double t0 = a.LastUpdatedS;
                a.AdvanceTo(t0 + total);
                var b = make();
                for (int i = 1; i <= parts; i++) b.AdvanceTo(t0 + total * i / parts);
                var ma = ElapsedTimeScenarios.Measure(a);
                var mb = ElapsedTimeScenarios.Measure(b);
                bool same = a.SaveSnapshot().AsSpan().SequenceEqual(b.SaveSnapshot());
                Line($"{name,-20} {label,-18} {ma.MaxHpDiff(mb),9:G3} {GasUnits.ToKg(ma.O2 - mb.O2),8:G3} {GasUnits.ToKg(ma.Inert - mb.Inert),9:G3} " +
                     $"{GasUnits.ToKg(ma.Fuel - mb.Fuel),8:G3} {GasUnits.ToKg(ma.Vented - mb.Vented),8:G3} {ma.BurningCells - mb.BurningCells,8} {(same ? "equal" : "DIFFER"),8}");
                Assert.True(same, $"{name} {label}");
            }
        }

        Line("");
        Line("== Accuracy: catch-up vs plain fixed 20 ms steps over the same simulated time ==");
        Line($"{"Scenario",-20} {"Gap",5} {"HP lost (cu/fixed)",19} {"max |dHP|",9} {"burned kg (cu/fixed)",21} {"vented kg (cu/fixed)",22} {"O2 kg (cu/fixed)",19} {"wall ms (cu/fixed)",19}");
        foreach (var (name, make) in Scenarios())
        {
            double gap = name.Contains("smoulder") ? 1800 : 3600;
            var a = make();
            var r = a.AdvanceTo(a.LastUpdatedS + gap);
            var b = make();
            var sw = Stopwatch.StartNew();
            while (b.Gas!.Tick < a.Gas!.Tick) b.Step();
            double fixedMs = sw.Elapsed.TotalMilliseconds;
            var ma = ElapsedTimeScenarios.Measure(a);
            var mb = ElapsedTimeScenarios.Measure(b);
            var max = a.State.MaxHp;
            Line($"{name,-20} {gap / 60,3:F0}m {ma.TotalHpLost(max),9:F1}/{mb.TotalHpLost(max),-9:F1} {ma.MaxHpDiff(mb),9:F2} " +
                 $"{GasUnits.ToKg(ma.Burned),10:F2}/{GasUnits.ToKg(mb.Burned),-10:F2} {GasUnits.ToKg(ma.Vented),10:F1}/{GasUnits.ToKg(mb.Vented),-11:F1} " +
                 $"{GasUnits.ToKg(ma.O2),9:F1}/{GasUnits.ToKg(mb.O2),-9:F1} {r.WallMilliseconds,9:F0}/{fixedMs,-9:F0}");
        }
    }

    [BenchmarkFact]
    public void SnapshotSize_VersusReplayLog()
    {
        var ship = TestUtil.Ship("xerxes");
        var s = new DamageSession(ship, true, null, 0);
        var rng = new DetRng(11);
        float half = ship.Spec.LengthM * 0.4f;
        Line("== Snapshot size vs replay log (Xerxes, one hit every 0.2 s of game time) ==");
        Line("Log estimate: 80 B per shot (serialised ShotRequest) + 1 B per Step op if the wrapper ticks every 20 ms of game time.");
        Line($"{"Hits",5} {"snap now",9} {"snap +1h",9} {"fine blks",9} {"holes",5} {"log shots",9} {"log +steps",10} {"save µs",8} {"load µs",8} {"catch-up 1h ms",14}");
        int fired = 0;
        foreach (int n in new[] { 1, 10, 100, 1000 })
        {
            for (; fired < n; fired++)
            {
                var shot = new ShotRequest(WeaponPresets.All[fired % 6], rng.Range(0, 360), rng.Range(-20, 20), new Vector3(rng.Range(-half, half), 0, 0), (ulong)fired);
                s.Fire(shot, fired * 0.2);
            }
            var sw = Stopwatch.StartNew();
            var now = s.SaveSnapshot();
            double saveUs = sw.Elapsed.TotalMilliseconds * 1000;
            sw.Restart();
            Assert.True(DamageSession.TryLoadSnapshot(ship, now, null, out var copy, out string err), err);
            double loadUs = sw.Elapsed.TotalMilliseconds * 1000;
            var r = copy!.AdvanceTo(copy.LastUpdatedS + 3600);
            var later = copy.SaveSnapshot();
            double gameS = (n - 1) * 0.2 + 3600;
            long logShots = 80L * n, logSteps = logShots + (long)Math.Round(gameS / 0.02);
            Line($"{n,5} {now.Length,9} {later.Length,9} {s.Gas!.Blocks.Sum(b => b.Patch?.Count ?? 0) + s.Gas.Holes.Sum(h => h.Plume?.CellCount ?? 0),9} {s.Gas.Holes.Count,5} {logShots,9} {logSteps,10} {saveUs,8:F0} {loadUs,8:F0} {r.WallMilliseconds,14:F0}");
        }
    }
}

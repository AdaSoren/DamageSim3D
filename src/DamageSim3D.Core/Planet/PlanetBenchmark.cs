using System.Diagnostics;
using System.Globalization;

namespace DamageSim3D.Core.Planet;

/// <summary>Headless driver for planet-impact runs (viewer --planet and the opt-in benchmark test).</summary>
public static class PlanetBenchmark
{
    /// <summary>
    /// Runs one impact to the end (dynamic phase, landing of the remaining ejecta, settle). Real time is in the result.
    /// <paramref name="onFrozen"/> sees the grid when it froze, before the late landings and the settle (for pictures; not timed).
    /// </summary>
    public static PlanetRunResult Run(PlanetConfig cfg, Action<string>? log = null, double printEverySimS = 5, Action<PlanetImpactSim>? onFrozen = null)
    {
        var sw = Stopwatch.StartNew();
        var sim = new PlanetImpactSim(cfg);
        double initS = sw.Elapsed.TotalSeconds;
        log?.Invoke($"[{cfg.Name}] init {initS:F2} s, nodes {sim.Count}, finest block {cfg.BlockSize(cfg.MaxLevel):F0} m, threads {cfg.EffectiveThreads}");
        double nextPrint = 0;
        while (sim.Step())
        {
            if (log != null && sim.Time >= nextPrint)
            {
                nextPrint += printEverySimS;
                var c = sim.MeasureCrater();
                log($"t={sim.Time,7:F2} dt={sim.LastDt:E2} steps={sim.Steps} leaves={sim.Stats.Leaves} awake={sim.Stats.Awake} " +
                    $"faces={sim.Stats.Faces} KE={sim.Stats.KeGridJ:E2} ratio={sim.EnergyBudgetRatio():F3} " +
                    $"crater d={c.DepthM:F0} r={c.RadiusM:F0} V={c.VolumeKm3:F1} flying={sim.FlyingCount} wall={sw.Elapsed.TotalSeconds:F1}");
            }
        }
        double dynS = sw.Elapsed.TotalSeconds;
        log?.Invoke($"stop: {sim.StopReason}: {sim.StopMessage}");
        if (onFrozen != null)
        {
            sw.Stop();
            onFrozen(sim);
            sw.Start();
        }
        sim.Finish();
        double totalS = sw.Elapsed.TotalSeconds;
        using var proc = Process.GetCurrentProcess();
        var r = new PlanetRunResult(cfg, sim, initS, dynS - initS, totalS - dynS, totalS, sim.CheckLedgers(), proc.PeakWorkingSet64);
        if (log != null)
        {
            log("phases ms: " + string.Join(", ", PlanetStats.PhaseNames.Select((n, i) => $"{n} {sim.Stats.PhaseMs[i]:F0}")));
            foreach (var line in Describe(r)) log(line);
        }
        return r;
    }

    public static IEnumerable<string> Describe(PlanetRunResult r)
    {
        var s = r.Sim;
        var st = s.Stats;
        yield return $"REAL TIME {r.TotalS:F1} s (init {r.InitS:F1}, dynamic {r.DynamicS:F1}, finish {r.FinishS:F1}) at {r.Config.EffectiveThreads} threads; peak memory {r.PeakMemoryBytes / 1e9:F2} GB";
        yield return $"simulated {s.Time:F1} s in {s.Steps} steps; stop: {s.StopReason}; crater stable at {(double.IsNaN(s.StableTime) ? "never" : $"{s.StableTime:F1} s")}";
        yield return $"  {s.StopMessage}";
        yield return $"leaves peak {st.PeakLeaves}, final {st.Leaves}; by level (peak): {LevelList(st.PeakByLevel)}";
        yield return $"leaves by level (final): {LevelList(st.LeavesByLevel)}; peak awake {st.PeakAwake}";
        yield return $"ejecta: launched {st.Launched} parcels ({st.LaunchedMassKg:E2} kg), landed {st.Landed}, escaped {st.Escaped} ({st.EscapedMassKg:E2} kg), peak in flight {st.PeakFlying}";
        var t = s.TransientCrater; var f = s.FinalCrater;
        yield return $"transient crater: depth {t.DepthM:F0} m, radius {t.RadiusM / 1000:F2} km, volume {t.VolumeKm3:F1} km³, rim {t.RimHeightM:F0} m, deepest column {t.MaxColumnDepthM:F0} m";
        yield return $"final crater:     depth {f.DepthM:F0} m, radius {f.RadiusM / 1000:F2} km, volume {f.VolumeKm3:F1} km³, rim {f.RimHeightM:F0} m, deepest column {f.MaxColumnDepthM:F0} m";
        var se = s.Settled;
        yield return $"settle: {se.Columns} columns, {se.Sweeps} sweeps, {se.Moves} moves, {se.MovedKm3:F1} km³ moved, heat {se.HeatJ:E2} J, converged {se.Converged}; grid kinetic energy at freeze {s.FrozenKineticJ:E2} J ({s.FrozenKineticJ / s.ImpactEnergyJ:P1} of impact)";
        foreach (var (label, e) in new[] { ("at freeze", s.EnergyAtFreeze), ("at end", s.MeasureEnergy()) })
        {
            double E = e.ImpactJ;
            yield return $"energy {label} (share of impact {E:E3} J): heat {e.HeatJ / E:P1}, kinetic {e.KineticJ / E:P1}, elastic {e.ElasticJ / E:P1}, far field {e.FarFieldJ / E:P1}, " +
                         $"ejecta in flight {e.ParcelJ / E:P1}, escaped {e.EscapedJ / E:P2}, potential ledger {e.PotentialLedgerJ / E:P1}, negative heat {e.NegativeHeatJ / E:P2}";
        }
        yield return $"ledgers: {(r.Ledger.Length == 0 ? "exact (mass and energy drift 0)" : r.Ledger)}; energy budget ratio max {st.MaxBudgetRatio:F3}, final {s.EnergyBudgetRatio():F3}; energy split error (negative heat) max {st.MaxNegativeHeatFraction:P1} of impact";
    }

    public const string TableHeader =
        "| preset | finest block | REAL time (s) | sim time (s) | crater stable at (s) | steps | peak blocks | peak blocks by level | final blocks | ejecta launched / escaped | transient depth / radius / volume | final depth / radius / volume | ledger drift | energy ratio max / final | energy split error | peak memory |\n" +
        "|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|";

    /// <summary>One markdown table row (see <see cref="TableHeader"/>).</summary>
    public static string TableRow(PlanetRunResult r)
    {
        var s = r.Sim; var st = s.Stats; var t = s.TransientCrater; var f = s.FinalCrater;
        string stable = double.IsNaN(s.StableTime) ? "never" : s.StableTime.ToString("F1", CultureInfo.InvariantCulture);
        return string.Create(CultureInfo.InvariantCulture,
            $"| {r.Config.Name} | {r.Config.BlockSize(r.Config.MaxLevel):F0} m | **{r.TotalS:F1}** | {s.Time:F1} | {stable} | {s.Steps} | " +
            $"{st.PeakLeaves:N0} | {LevelList(st.PeakByLevel)} | {st.Leaves:N0} | {st.Launched:N0} / {st.Escaped:N0} | " +
            $"{t.DepthM / 1000:F2} km / {t.RadiusM / 1000:F2} km / {t.VolumeKm3:F1} km³ | {f.DepthM / 1000:F2} km / {f.RadiusM / 1000:F2} km / {f.VolumeKm3:F1} km³ | " +
            $"{(r.Ledger.Length == 0 ? "0" : "DRIFT")} | {st.MaxBudgetRatio:F3} / {s.EnergyBudgetRatio():F3} | {st.MaxNegativeHeatFraction:P1} | {r.PeakMemoryBytes / 1e9:F2} GB |");
    }

    /// <summary>Crater over time as a markdown table (about every <paramref name="everyS"/> of simulated time, plus the last sample).</summary>
    public static IEnumerable<string> HistoryTable(PlanetImpactSim sim, double everyS = 2)
    {
        yield return "| sim time (s) | real time (s) | depth (m) | radius (km) | volume (km³) | grid KE / impact | energy ratio | energy split error | blocks | awake | ejecta in flight |";
        yield return "|---|---|---|---|---|---|---|---|---|---|---|";
        double next = 0;
        for (int i = 0; i < sim.History.Count; i++)
        {
            var h = sim.History[i];
            if (h.Time + 1e-9 < next && i != sim.History.Count - 1) continue;
            next = h.Time + everyS;
            yield return string.Create(CultureInfo.InvariantCulture,
                $"| {h.Time:F1} | {h.WallS:F1} | {h.DepthM:F0} | {h.RadiusM / 1000:F2} | {h.VolumeKm3:F1} | {h.KeFraction:P1} | {h.BudgetRatio:F3} | {h.NegativeHeatFraction:P1} | {h.Leaves:N0} | {h.Awake:N0} | {h.Flying:N0} |");
        }
    }

    /// <summary>
    /// Runs the same short simulation at 1 thread and at <paramref name="threads"/> threads for a fixed number of steps
    /// and compares the full state bytes.
    /// </summary>
    public static (string Hash1, string HashN, bool Same) Determinism(PlanetConfig cfg, int steps, int threads = PlanetConfig.ThreadCap)
    {
        string RunWith(int t)
        {
            var c = cfg.Clone();
            c.Threads = t;
            c.MaxSimSeconds = double.MaxValue;
            c.MinCraterSeconds = double.MaxValue;
            var sim = new PlanetImpactSim(c);
            for (int i = 0; i < steps && sim.Step(); i++) { }
            return sim.StateHash();
        }
        string a = RunWith(1), b = RunWith(threads);
        return (a, b, a == b);
    }

    private static string LevelList(int[] by)
    {
        var parts = new List<string>();
        for (int l = 0; l < by.Length; l++) if (by[l] > 0) parts.Add($"L{l}:{by[l]}");
        return string.Join(" ", parts);
    }
}

/// <summary>Everything a report needs from one run.</summary>
public sealed record PlanetRunResult(PlanetConfig Config, PlanetImpactSim Sim, double InitS, double DynamicS, double FinishS, double TotalS, string Ledger, long PeakMemoryBytes);

using System.Diagnostics;
using System.Numerics;
using DamageSim3D.Core.Ballistics;
using DamageSim3D.Core.Model;

namespace DamageSim3D.Core.GasFire;

/// <summary>One benchmarked hit: a single shot, then gas / fire steps until the fine blocks have settled (or a time cap).</summary>
public sealed record GasFireBenchRow(
    string Ship, string Warhead, string Target, string Verdict, int Holes, int PeakFineBlocks, int Steps, double SimSecondsToSettle,
    bool Settled, double MeanStepUs, double MaxStepUs, double WallMsToSettle, double VentedKg, double BurnedFuelKg, double FireDamageHp,
    int Ignitions, string Conservation);

/// <summary>Benchmark driver shared by the viewer's <c>--gasbench</c> option and the opt-in benchmark test.</summary>
public static class GasFireBenchmark
{
    /// <summary>The shot used for the "fuel tank" target: broadside from the tank's side, aimed at the first fuel tank.</summary>
    public static ShotRequest FuelTankShot(ShipModel ship, ProjectileSpec p, ulong seed = 42)
    {
        var tank = ship.Modules.First(m => m.Category == ComponentCategory.FuelTank);
        var c = tank.Box.Center;
        return new ShotRequest(p, c.Y >= 0 ? 90f : 270f, 5f, c, seed);
    }

    public static ShotRequest SmokeShot(ProjectileSpec p, ulong seed = 42) => new(p, 75f, 10f, Vector3.Zero, seed);

    public static GasFireBenchRow RunOne(ShipModel ship, ProjectileSpec p, ShotRequest shot, string target, double maxSimSeconds = 60,
        GasFireConfig? config = null)
    {
        var session = new DamageSession(ship, adaptive: true, config);
        var gas = session.Gas!;
        var sw = Stopwatch.StartNew();
        var r = session.Fire(shot);
        int steps = 0;
        double end = gas.Time + maxSimSeconds;
        while (!gas.IsSettled && gas.Time < end)
        {
            session.Step();
            steps++;
        }
        sw.Stop();
        var st = gas.Stats;
        string cons = gas.CheckConservation();
        int paren = p.Name.IndexOf('(');
        string label = (paren > 0 ? p.Name[..paren] : p.Name).Trim();
        return new GasFireBenchRow(ship.Spec.Name, label, target, r.Verdict.ToString(), gas.Holes.Count, st.PeakActiveFineBlocks,
            steps, gas.Time, gas.IsSettled, st.Steps > 0 ? st.TotalStepMicroseconds / st.Steps : 0, st.MaxStepMicroseconds,
            sw.Elapsed.TotalMilliseconds, GasUnits.ToKg(gas.Ledger.VentedTotal), GasUnits.ToKg(gas.Ledger.BurnedFuel), st.FireDamageHp,
            st.Ignitions, cons.Length == 0 ? "exact" : cons);
    }

    /// <summary>Every preset × every warhead, at the fuel tank and with the smoke-test shot.</summary>
    public static List<GasFireBenchRow> RunAll(double maxSimSeconds = 60, Action<GasFireBenchRow>? onRow = null)
    {
        // JIT warm-up.
        var warm = ShipLayout3DBuilder.Build(ShipPresets.Xerxes());
        RunOne(warm, WeaponPresets.He, FuelTankShot(warm, WeaponPresets.He), "warm-up", 2);

        var rows = new List<GasFireBenchRow>();
        foreach (var spec in ShipPresets.All)
        {
            var ship = ShipLayout3DBuilder.Build(spec);
            foreach (var p in WeaponPresets.All)
            {
                foreach (var (target, shot) in new[] { ("fuel tank", FuelTankShot(ship, p)), ("smoke aim", SmokeShot(p)) })
                {
                    var row = RunOne(ship, p, shot, target, maxSimSeconds);
                    rows.Add(row);
                    onRow?.Invoke(row);
                }
            }
        }
        return rows;
    }

    public static string Header =>
        $"{"Ship",-26} {"Weapon",-13} {"Target",-9} {"Verdict",-15} {"Holes",5} {"PeakFB",6} {"Steps",5} {"SimS",6} {"Set",3} " +
        $"{"µs/step",8} {"max µs",7} {"wall ms",8} {"Vent kg",8} {"Burn kg",7} {"FireHP",6} {"Ign",3} Mass";

    public static string Format(GasFireBenchRow r) =>
        $"{r.Ship,-26} {r.Warhead,-13} {r.Target,-9} {r.Verdict,-15} {r.Holes,5} {r.PeakFineBlocks,6} {r.Steps,5} {r.SimSecondsToSettle,6:F2} " +
        $"{(r.Settled ? "yes" : "no"),3} {r.MeanStepUs,8:F1} {r.MaxStepUs,7:F0} {r.WallMsToSettle,8:F1} {r.VentedKg,8:F1} {r.BurnedFuelKg,7:F2} " +
        $"{r.FireDamageHp,6:F1} {r.Ignitions,3} {r.Conservation}";
}

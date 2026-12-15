using System.Numerics;
using DamageSim3D.Core.Ballistics;
using DamageSim3D.Core.GasFire;
using DamageSim3D.Core.Model;

namespace DamageSim3D.Tests;

/// <summary>
/// The elapsed-time and snapshot tests are CPU-heavy (several seconds of fixed steps each); they run after the parallel
/// tests, on their own, so they do not distort timing-sensitive tests such as <see cref="PerformanceTests"/>.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class HeavySimCollection
{
    public const string Name = "Heavy gas/fire simulations";
}

/// <summary>Damaged-ship scenarios shared by the elapsed-time, snapshot and benchmark tests.</summary>
internal static class ElapsedTimeScenarios
{
    /// <summary>
    /// A preset ship hit by three shots in the first second of game time: a HEAT round and an APHE round into a fuel tank
    /// (fire, module wall and hull breaches) and an autocannon round through the hull. Fire is burning at t = 1 s.
    /// </summary>
    public static DamageSession Hit(string id, double t0 = 0)
    {
        var ship = TestUtil.Ship(id);
        var s = new DamageSession(ship, true, null, t0);
        s.Fire(GasFireBenchmark.FuelTankShot(ship, WeaponPresets.Heat, 42), t0);
        s.Fire(GasFireBenchmark.FuelTankShot(ship, WeaponPresets.Aphe, 7), t0 + 0.5);
        s.Fire(GasFireBenchmark.SmokeShot(WeaponPresets.AutocannonAp, 3), t0 + 1.0);
        return s;
    }

    /// <summary>
    /// The worst case found: <see cref="Hit"/> on the Xerxes, 15 min of game time (tanks leak fuel into the midship space),
    /// then an APHE round lights the spilled fuel at t = 1001 s. The fire smoulders (O₂-limited, flickering) for about
    /// 7 min in a 1500-cell patch.
    /// </summary>
    public static DamageSession Smoulder(GasFireConfig? config = null)
    {
        var ship = TestUtil.Ship("xerxes");
        var s = new DamageSession(ship, true, config, 0);
        s.Fire(GasFireBenchmark.FuelTankShot(ship, WeaponPresets.Heat, 42), 0);
        s.Fire(GasFireBenchmark.FuelTankShot(ship, WeaponPresets.Aphe, 7), 0.5);
        s.Fire(GasFireBenchmark.SmokeShot(WeaponPresets.AutocannonAp, 3), 1.0);
        s.AdvanceTo(901);
        s.Fire(new ShotRequest(WeaponPresets.Aphe, 200f, 5f, new Vector3(4, 0, 0), 99), 1001);
        return s;
    }

    /// <summary>
    /// A pool fire (400 kg of fuel spilled in the midship space next to a fuel tank, lit) plus a 1 cm hull hole. The fire
    /// starves within seconds; the slow leak then runs for many hours (big coarse steps).
    /// </summary>
    public static DamageSession PoolFire(string id, double t0 = 0)
    {
        var ship = TestUtil.Ship(id);
        var s = new DamageSession(ship, true, null, t0);
        var g = s.Gas!;
        var space = g.SpaceBlock(2);
        var target = ship.Modules.First(m => m.Compartment == Compartment.Midship && m.Category == ComponentCategory.FuelTank);
        var c = target.Box.Center;
        var pos = new Vector3(c.X, c.Y > 0 ? target.Box.Max.Y + 0.2f : target.Box.Min.Y - 0.2f, c.Z);
        g.AddFuel(space, 400);
        g.Refine(space, pos, 1.2f);
        g.Ignite(space, pos, 0.6f);
        float x = -ship.Spec.LengthM * 0.5f + 0.5f * (ShipLayout3DBuilder.EngineeringEnd + ShipLayout3DBuilder.MidshipEnd) * ship.Spec.LengthM;
        var (hy, _, zc) = ShipLayout3DBuilder.SectionAt(ship.Spec, x);
        g.AddBreach(new BreachRecord(BreachKind.Hull, new Vector3(x + 3, hy, zc), Vector3.UnitY, 0.01f, -1, -1, false, SegmentKind.Shell, 0f));
        return s;
    }

    public sealed record Metrics(float[] Hp, long O2, long Inert, long Fuel, long Vented, long Burned, int BurningCells, int FineBlocks,
        int ActiveHoles, double SimTime)
    {
        public double MaxHpDiff(Metrics o) => Hp.Zip(o.Hp, (a, b) => (double)Math.Abs(a - b)).DefaultIfEmpty(0).Max();
        public double TotalHpLost(float[] max) => Hp.Select((h, i) => (double)(max[i] - h)).Sum();

        public string Describe(float[] max) =>
            $"t={SimTime:F2}s hpLost={TotalHpLost(max):F2} O2={GasUnits.ToKg(O2):F4}kg inert={GasUnits.ToKg(Inert):F4}kg " +
            $"fuel={GasUnits.ToKg(Fuel):F4}kg vented={GasUnits.ToKg(Vented):F4}kg burned={GasUnits.ToKg(Burned):F4}kg " +
            $"burningCells={BurningCells} fine={FineBlocks} activeHoles={ActiveHoles}";
    }

    public static Metrics Measure(DamageSession s)
    {
        var g = s.Gas!;
        var (o2, inert, fuel) = g.Totals();
        return new Metrics((float[])s.State.Hp.Clone(), o2, inert, fuel, g.Ledger.VentedTotal, g.Ledger.BurnedFuel, g.Stats.BurningCells,
            g.Stats.ActiveFineBlocks, g.Stats.ActiveHoles, g.Time);
    }

    /// <summary>Relative difference |a − b| / max(|a|, |b|, floor).</summary>
    public static double Rel(long a, long b, double floorKg = 1e-3) =>
        Math.Abs(GasUnits.ToKg(a) - GasUnits.ToKg(b)) / Math.Max(Math.Max(Math.Abs(GasUnits.ToKg(a)), Math.Abs(GasUnits.ToKg(b))), floorKg);
}

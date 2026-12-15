using System.Numerics;
using DamageSim3D.Core.Ballistics;
using DamageSim3D.Core.GasFire;
using DamageSim3D.Core.Model;
using Xunit.Abstractions;

namespace DamageSim3D.Tests;

/// <summary>Oxygen level, leaked oxidiser and metal fires in the gas / fire sim (docs/fire.md).</summary>
[Collection(HeavySimCollection.Name)]
public class FireOxygenTests(ITestOutputHelper output)
{
    /// <summary>Sets a block's O₂ mass fraction by swapping O₂ and inert gas (same mass, so the same pressure), keeping the ledger exact.</summary>
    private static void SetO2Fraction(GasFireSim g, CoarseBlock b, double frac)
    {
        long gas = b.O2 + b.Inert;
        long o2 = (long)(gas * frac);
        long d = o2 - b.O2;
        b.O2 = o2; b.Inert -= d;
        g.Ledger.InitialO2 += d; g.Ledger.InitialInert -= d;
    }

    /// <summary>A sealed hull space with a 300 kg fuel pool lit at its middle, in air of the given O₂ mass fraction.</summary>
    private static GasFireSim PoolFire(double o2Frac, double seconds)
    {
        var ship = TestUtil.Ship("xerxes");
        var g = new GasFireSim(ship);
        var space = g.SpaceBlock(2);
        SetO2Fraction(g, space, o2Frac);
        g.AddFuel(space, 300);
        var c = space.Box.Center;
        var pos = new Vector3(c.X, 0f, ShipLayout3DBuilder.SectionAt(ship.Spec, c.X).ZCentre);
        g.Ignite(space, pos, 0.6f);
        int n = (int)Math.Round(seconds / g.Config.Dt);
        for (int i = 0; i < n; i++) g.Step();
        Assert.Equal("", g.CheckConservation());
        return g;
    }

    private static HitReplay3D Record(ContentsLossRecord r)
    {
        var h = new HitReplay3D();
        h.ContentsLost.Add(r);
        return h;
    }

    private static (ShipModel Model, Module Tank, ContentsBlock Lox) Tanker()
    {
        var model = TankerFixture.Model;
        var tank = model.Modules.Single(m => m.ContentsBlocks is { Count: 2 });
        var lox = tank.ContentsBlocks!.Single(b => b.MaterialKey == "lox");
        return (model, tank, lox);
    }

    /// <summary>A point of a space's free air: inside the hull, at least 1 m from every module box (nearest the space's middle).</summary>
    private static Vector3 FreePoint(ShipModel model, int space)
    {
        float x0 = model.SpaceBoundsX[space] + 0.6f, x1 = model.SpaceBoundsX[space + 1] - 0.6f, xm = 0.5f * (x0 + x1);
        Vector3? best = null;
        for (float x = x0; x <= x1; x += 0.5f)
            for (float y = model.Bounds.Min.Y; y <= model.Bounds.Max.Y; y += 0.5f)
                for (float z = model.Bounds.Min.Z; z <= model.Bounds.Max.Z; z += 0.5f)
                {
                    var p = new Vector3(x, y, z);
                    if (!ShipLayout3DBuilder.InsideHull(model.Spec, p, 0.8f)) continue;
                    if (model.Modules.Any(m => m.Box.DistanceTo(p) < 1f)) continue;
                    if (best == null || MathF.Abs(x - xm) < MathF.Abs(best.Value.X - xm)) best = p;
                }
        Assert.NotNull(best);
        return best!.Value;
    }

    [Fact]
    public void LowOxygen_FireStarvesAndGoesOut_AndBelowTheLimitNeverLights()
    {
        var air = PoolFire(0.232, 8);
        var lean = PoolFire(0.13, 8);
        var tooLean = PoolFire(0.10, 8);
        output.WriteLine($"burned fuel after 8 s: air {GasUnits.ToKg(air.Ledger.BurnedFuel):F3} kg, Y=0.13 {GasUnits.ToKg(lean.Ledger.BurnedFuel):F3} kg, Y=0.10 {GasUnits.ToKg(tooLean.Ledger.BurnedFuel):F3} kg; " +
                         $"lean: starved {lean.Stats.Starved}, burning now {lean.Stats.BurningCells}");
        Assert.True(air.Ledger.BurnedFuel > 0);
        Assert.True(lean.Ledger.BurnedFuel < air.Ledger.BurnedFuel * 0.5, "a lean fire burns much less");
        Assert.True(lean.Stats.Starved > 0, "cells starve below the O2 limit");
        Assert.Equal(0, lean.Stats.BurningCells);
        Assert.Contains(lean.Events, e => e.Kind == GasFireEventKind.FireStarved);
        Assert.Equal(0, tooLean.Ledger.BurnedFuel);
    }

    [Fact]
    public void EnrichedOxygen_BurnsFasterAndHotter()
    {
        var air = PoolFire(0.232, 2);
        var rich = PoolFire(0.45, 2);
        double tAir = air.Blocks[2].Patch!.CellSpan.ToArray().Max(c => c.T), tRich = rich.Blocks[2].Patch!.CellSpan.ToArray().Max(c => c.T);
        output.WriteLine($"2 s: air burned {GasUnits.ToKg(air.Ledger.BurnedFuel):F3} kg (peak {tAir:F0} K), Y=0.45 {GasUnits.ToKg(rich.Ledger.BurnedFuel):F3} kg (peak {tRich:F0} K)");
        Assert.True(rich.Ledger.BurnedFuel > air.Ledger.BurnedFuel * 1.4, "enriched air burns faster");
        Assert.True(tRich > tAir, "and hotter");
        // The factor itself: 1 in air, (Y / Y_air) otherwise, capped.
        Assert.Equal(1.0, air.OxygenBurnFactor(0.232), 9);
        Assert.Equal(0.45 / 0.232, air.OxygenBurnFactor(0.45), 9);
        Assert.Equal(air.Config.MaxOxygenBurnFactor, air.OxygenBurnFactor(1.0), 9);
    }

    [Fact]
    public void LoxLeak_IntoASealedSpace_FeedsTheFireThere()
    {
        var (model, tank, lox) = Tanker();
        GasFireSim Run(bool leak)
        {
            var g = new GasFireSim(model);
            var space = g.SpaceBlock(tank.Space);
            g.AddFuel(space, 400);
            var pos = FreePoint(model, tank.Space);
            g.Ignite(space, pos, 0.6f);
            for (int i = 0; i < 10; i++) g.Step();   // the leak arrives 0.2 s into the fire
            if (leak) g.ApplyShot(Record(new ContentsLossRecord(tank.Index, tank.Id, lox.Index, "lox", 0f, 4000f, 0f, 0f)));
            for (int i = 0; i < 150; i++) g.Step();
            Assert.Equal("", g.CheckConservation());
            return g;
        }
        var dry = Run(false);
        var fed = Run(true);
        var s = fed.SpaceBlock(tank.Space);
        output.WriteLine($"space {s.Name}: O2 {GasUnits.ToKg(s.TotalO2):F0} kg of {GasUnits.ToKg(s.TotalGas):F0} kg, p {s.Pressure / 1000:F0} kPa; " +
                         $"burned with leak {GasUnits.ToKg(fed.Ledger.BurnedFuel):F2} kg, without {GasUnits.ToKg(dry.Ledger.BurnedFuel):F2} kg");
        Assert.Contains(fed.Events, e => e.Kind == GasFireEventKind.OxidiserLeak);
        Assert.DoesNotContain(fed.Events, e => e.Kind == GasFireEventKind.OxidiserVented);
        Assert.Equal(0, fed.Ledger.VentedO2);
        Assert.True(s.TotalO2 > dry.SpaceBlock(tank.Space).TotalO2 + GasUnits.ToUnits(3000), "the LOX is in the space's air");
        Assert.True(fed.Ledger.BurnedFuel > dry.Ledger.BurnedFuel * 1.3, "and the fire burns faster on it");
        Assert.True(s.Pressure <= fed.Config.LeakMaxPressure * 1.05);
    }

    [Fact]
    public void LoxLeak_IntoASpaceOpenToVacuum_Vents()
    {
        var (model, tank, lox) = Tanker();
        var g = new GasFireSim(model);
        var space = g.SpaceBlock(tank.Space);
        float x = tank.Box.Center.X;
        var sec = ShipLayout3DBuilder.SectionOf(model.Spec, x);
        g.AddBreach(new BreachRecord(BreachKind.Hull, new Vector3(x, sec.YPort, sec.ZCentre), Vector3.UnitY, 2.0f, -1, -1, false, SegmentKind.Shell, 0f));
        g.CatchUpTo(g.Tick + (long)(300 / g.Config.Dt), exact: true);
        Assert.True(space.Pressure < g.Config.LeakVentBelowPressure, $"space still at {space.Pressure:F0} Pa");
        long o2Before = space.TotalO2, ventedBefore = g.Ledger.VentedO2;
        g.ApplyShot(Record(new ContentsLossRecord(tank.Index, tank.Id, lox.Index, "lox", 0f, 2000f, 0f, 0f)));
        output.WriteLine($"vented O2 +{GasUnits.ToKg(g.Ledger.VentedO2 - ventedBefore):F1} kg");
        Assert.Equal(GasUnits.ToUnits(2000), g.Ledger.VentedO2 - ventedBefore);
        Assert.Equal(o2Before, space.TotalO2);
        Assert.Contains(g.Events, e => e.Kind == GasFireEventKind.OxidiserVented);
        Assert.Equal("", g.CheckConservation());
    }

    [Fact]
    public void NonOxidiserLeak_IsIgnoredByTheGasSim()
    {
        var (model, tank, _) = Tanker();
        var fuel = tank.ContentsBlocks!.Single(b => b.MaterialKey == "lch4");
        var g = new GasFireSim(model);
        var before = g.Totals();
        g.ApplyShot(Record(new ContentsLossRecord(tank.Index, tank.Id, fuel.Index, "lch4", 0f, 2000f, 0f, 0f)));
        Assert.Equal(before, g.Totals());
    }

    [Fact]
    public void MetalFire_BurnsOverTime_ConsumesO2_AndStarves()
    {
        var model = TankerFixture.Model;
        var raptor = model.Modules.Single(m => m.BurnableMassKg > 0);
        var g = new GasFireSim(model);
        var space = g.SpaceBlock(raptor.Space);
        long o2Start = space.TotalO2;
        g.ApplyShot(Record(new ContentsLossRecord(raptor.Index, raptor.Id, -1, "magnesium", 0f, 0f, 30f, 0f)));
        Assert.True(g.MetalBurning(raptor.Index));
        Assert.Equal(270.0, g.MetalKg(raptor.Index), 3);
        Assert.True(g.IsActive);
        for (int i = 0; i < 500; i++) g.Step();       // 10 s
        double burned = GasUnits.ToKg(g.Ledger.BurnedMetal);
        output.WriteLine($"metal fire, 10 s: burned {burned:F3} kg, O2 bound {GasUnits.ToKg(g.Ledger.BoundO2):F3} kg, space T {space.T:F1} K");
        Assert.Equal(g.Config.MetalBurnRate * 10, burned, 2);
        Assert.Equal(burned * g.Config.MetalStoichO2PerKg, GasUnits.ToKg(g.Ledger.BoundO2), 2);
        Assert.True(space.TotalO2 < o2Start);
        Assert.True(space.T > g.Config.AmbientTemperature);
        Assert.Equal("", g.CheckConservation());

        // Thin the air below the metal limit: the fire goes out.
        SetO2Fraction(g, space, 0.05);
        g.Step();
        Assert.False(g.MetalBurning(raptor.Index));
        Assert.Contains(g.Events, e => e.Kind == GasFireEventKind.MetalFireOut);
        Assert.Equal("", g.CheckConservation());
    }

    [Fact]
    public void MetalFire_FasterInEnrichedAir_AndSelfOxidisedShareBurnsWithoutAir()
    {
        var model = TankerFixture.Model;
        var raptor = model.Modules.Single(m => m.BurnableMassKg > 0);
        double Burn(ShipModel ship, double o2)
        {
            var g = new GasFireSim(ship);
            SetO2Fraction(g, g.SpaceBlock(raptor.Space), o2);
            g.ApplyShot(Record(new ContentsLossRecord(raptor.Index, raptor.Id, -1, "magnesium", 0f, 0f, 1f, 0f)));
            for (int i = 0; i < 250; i++) g.Step();
            Assert.Equal("", g.CheckConservation());
            return GasUnits.ToKg(g.Ledger.BurnedMetal);
        }
        double air = Burn(model, 0.232), rich = Burn(model, 0.464), none = Burn(model, 0.0);
        Assert.Equal(2 * air, rich, 2);
        Assert.Equal(0, none);

        var spec = TankerFixture.Spec;
        var sofSpec = spec with { Components = spec.Components.Select(c => c.Id == raptor.Id ? c with { SelfOxidisedFraction = 0.5f } : c).ToList() };
        var sofModel = TestTargets.Build(sofSpec);
        double sofNone = Burn(sofModel, 0.0), sofAir = Burn(sofModel, 0.232);
        output.WriteLine($"5 s: air {air:F3}, enriched {rich:F3}, no O2 {none:F3}; self-oxidised 0.5: no O2 {sofNone:F3}, air {sofAir:F3} kg");
        Assert.Equal(0.5 * air, sofNone, 2);
        Assert.Equal(air, sofAir, 2);
    }

    [Fact]
    public void MetalFire_CatchUp_IsChopIndependent_AndBurnsOut()
    {
        var model = TankerFixture.Model;
        var raptor = model.Modules.Single(m => m.BurnableMassKg > 0);
        GasFireSim Lit()
        {
            var g = new GasFireSim(model);
            g.ApplyShot(Record(new ContentsLossRecord(raptor.Index, raptor.Id, -1, "magnesium", 0f, 0f, 290f, 0f)));
            return g;
        }
        long target = (long)(600 / 0.02);
        var one = Lit();
        while (one.Tick < target) { var r = one.CatchUpTo(target); if (r.TicksAdvanced == 0) break; }
        var many = Lit();
        for (long t = 6000; t <= target; t += 6000)
            while (many.Tick < t) { var r = many.CatchUpTo(t); if (r.TicksAdvanced == 0) break; }
        output.WriteLine($"10 min: metal left {one.MetalKg(raptor.Index):F3} kg, burned {GasUnits.ToKg(one.Ledger.BurnedMetal):F3} kg, macro steps {one.Stats.MacroSteps}, fixed {one.Stats.Steps}");
        Assert.Equal(one.ToDeterministicBytes(), many.ToDeterministicBytes());
        Assert.Equal(0, one.MetalKg(raptor.Index));
        Assert.False(one.MetalBurning(raptor.Index));
        Assert.Equal("", one.CheckConservation());
    }

    [Fact]
    public void MetalFire_InASession_SyncsTheDamageState_AndSurvivesASnapshot()
    {
        var model = TankerFixture.Model;
        var raptor = model.Modules.Single(m => m.BurnableMassKg > 0);
        var s = new DamageSession(model, adaptive: true);
        HitReplay3D? lit = null;
        for (ulong seed = 1; seed < 40 && lit == null; seed++)
        {
            var r = s.Fire(new ShotRequest(WeaponPresets.Heat, 90f, 0f, raptor.Box.Center, seed));
            if (s.State.MetalFire![raptor.Index]) lit = r;
        }
        Assert.NotNull(lit);
        Assert.True(s.Gas!.MetalBurning(raptor.Index));
        float atHit = s.State.BurnableKg![raptor.Index];
        s.CatchUp(20);
        Assert.True(s.State.BurnableKg[raptor.Index] < atHit, "the structure keeps burning after the hit");
        Assert.Equal((float)s.Gas.MetalKg(raptor.Index), s.State.BurnableKg[raptor.Index]);
        Assert.Equal("", s.Gas.CheckConservation());

        var bytes = s.SaveSnapshot();
        Assert.True(DamageSession.TryLoadSnapshot(model, bytes, null, out var b, out string err), err);
        s.CatchUp(30); b!.CatchUp(30);
        Assert.Equal(s.SaveSnapshot(), b.SaveSnapshot());
        Assert.Equal(s.Gas.Totals(), b.Gas!.Totals());
    }
}

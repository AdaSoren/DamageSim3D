using System.Numerics;
using DamageSim3D.Core.Ballistics;
using DamageSim3D.Core.GasFire;
using DamageSim3D.Core.Model;
using Xunit.Abstractions;

namespace DamageSim3D.Tests;

public class GasFireTests(ITestOutputHelper output)
{
    private static (long O2, long Inert, long Fuel) Initial(GasFireSim g) => (g.Ledger.InitialO2, g.Ledger.InitialInert, g.Ledger.InitialFuel);

    private static void AssertLedger(GasFireSim g)
    {
        var (o2, inert, fuel) = g.Totals();
        var l = g.Ledger;
        Assert.Equal(l.InitialO2, o2 + l.VentedO2 + l.BurnedO2);
        Assert.Equal(l.InitialFuel, fuel + l.VentedFuel + l.BurnedFuel);
        Assert.Equal(l.InitialInert + l.ProducedInert, inert + l.VentedInert);
        Assert.Equal(l.BurnedFuel + l.BurnedO2, l.ProducedInert);
        // mass_in = remaining + vented (burned mass reappears as combustion products in the gas).
        Assert.Equal(l.InitialTotal, o2 + inert + fuel + l.VentedTotal);
        Assert.Equal("", g.CheckConservation());
    }

    private static BreachRecord HullBreach(ShipModel ship, float x, float d)
    {
        // Port belt at ship X: the outward hull point along +Y at the hull section's centre height.
        var (hy, _, zc) = ShipLayout3DBuilder.SectionAt(ship.Spec, x);
        return new BreachRecord(BreachKind.Hull, new Vector3(x, hy, zc), Vector3.UnitY, d, -1, -1, false, SegmentKind.Shell, 0f);
    }

    private static float MidshipX(ShipModel ship) =>
        -ship.Spec.LengthM * 0.5f + 0.5f * (ShipLayout3DBuilder.EngineeringEnd + ShipLayout3DBuilder.MidshipEnd) * ship.Spec.LengthM;

    // ------------------------------------------------------------------ cost / compatibility

    [Fact]
    public void UntouchedShip_StepsAreFree_AndNothingMoves()
    {
        var g = new GasFireSim(TestUtil.Ship("xerxes"));
        var before = g.Totals();
        for (int i = 0; i < 500; i++) g.Step();
        Assert.False(g.IsActive);
        Assert.Equal(0, g.Stats.Steps);
        Assert.Equal(before, g.Totals());
        Assert.Equal(0, g.Stats.ActiveFineBlocks);
        Assert.Equal(Initial(g), before);
    }

    [Fact]
    public void RecordingBreaches_DoesNotChangeTheClassicReplay()
    {
        foreach (var id in new[] { "xerxes", "tachi" })
        {
            var ship = TestUtil.Ship(id);
            foreach (var p in WeaponPresets.All)
            {
                var shot = GasFireBenchmark.FuelTankShot(ship, p, 7);
                var off = new BallisticSolver3D().Fire(ship, new ShipDamageState(ship), shot);
                var on = new BallisticSolver3D { RecordBreaches = true }.Fire(ship, new ShipDamageState(ship), shot);
                Assert.Equal(off.ToDeterministicBytes(), on.ToDeterministicBytes());
                Assert.False(off.HasBreaches);
                if (on.Verdict is ShotVerdict.Penetration or ShotVerdict.Overpenetration) Assert.True(on.HasBreaches, $"{id} {p.Name}");
            }
        }
    }

    [Fact]
    public void AdaptiveOff_Session_IsExactlyTheClassicModel()
    {
        var ship = TestUtil.Ship("xerxes");
        var session = new DamageSession(ship, adaptive: false);
        var classicState = new ShipDamageState(ship);
        var solver = new BallisticSolver3D();
        for (int i = 0; i < 12; i++)
        {
            var shot = new ShotRequest(WeaponPresets.All[i % 6], i * 31f, 5f, new Vector3(i - 6, 0, 0), (ulong)i);
            Assert.Equal(solver.Fire(ship, classicState, shot).ToDeterministicBytes(), session.Fire(shot).ToDeterministicBytes());
            Assert.Equal(0, session.Advance(1.0));
        }
        Assert.Equal(classicState.Hp, session.State.Hp);
        Assert.Equal(classicState.OnFire, session.State.OnFire);
    }

    // ------------------------------------------------------------------ exact conservation

    [Theory]
    [MemberData(nameof(TestUtil.PresetIds), MemberType = typeof(TestUtil))]
    public void SplitAndMerge_AreExactlyMassConserving(string id)
    {
        var ship = TestUtil.Ship(id);
        var g = new GasFireSim(ship);
        var before = g.Totals();
        var tank = g.BlockForModule(ship.Modules.First(m => m.Category == ComponentCategory.FuelTank).Index);
        var space = g.SpaceBlock(2);
        long tankFuel = tank.Fuel, tankGas = tank.O2 + tank.Inert;

        int a = g.Refine(tank, tank.Box.Center, 1.2f);
        int b = g.Refine(space, new Vector3(MidshipX(ship), 0f, 0f), 1.5f);
        Assert.True(a > 50 && b > 20, $"refined {a} / {b}");
        Assert.Equal(before, g.Totals());
        // The tank's own contents are split between remainder and cells, not lost.
        long cellFuel = 0, cellGas = 0;
        foreach (var c in tank.Patch!.CellSpan) { cellFuel += c.Fuel; cellGas += c.Gas; }
        Assert.Equal(tankFuel, tank.Fuel + cellFuel);
        Assert.Equal(tankGas, tank.O2 + tank.Inert + cellGas);

        g.MergeAll();
        Assert.Null(tank.Patch);
        Assert.Null(space.Patch);
        Assert.Equal(before, g.Totals());
        Assert.Equal(tankFuel, tank.Fuel);
        Assert.Equal(tankGas, tank.O2 + tank.Inert);
        AssertLedger(g);
    }

    [Theory]
    [MemberData(nameof(TestUtil.PresetIds), MemberType = typeof(TestUtil))]
    public void ShotsVentingAndFire_KeepTheLedgerExact(string id)
    {
        var ship = TestUtil.Ship(id);
        var s = new DamageSession(ship);
        var g = s.Gas!;
        foreach (var p in new[] { WeaponPresets.Aphe, WeaponPresets.AutocannonAp, WeaponPresets.He })
        {
            s.Fire(GasFireBenchmark.FuelTankShot(ship, p, 3));
            for (int k = 0; k < 5; k++)
            {
                s.Advance(1.0);
                AssertLedger(g);
            }
        }
        g.RunUntilSettled(60, s.State);
        AssertLedger(g);
        g.MergeAll();
        AssertLedger(g);
        var l = g.Ledger;
        output.WriteLine($"{id}: initial {GasUnits.ToKg(l.InitialTotal):F1} kg, vented {GasUnits.ToKg(l.VentedTotal):F2} kg, " +
                         $"burned fuel {GasUnits.ToKg(l.BurnedFuel):F3} kg + O2 {GasUnits.ToKg(l.BurnedO2):F3} kg; balance exact");
    }

    // ------------------------------------------------------------------ determinism

    [Fact]
    public void SameShots_GiveBitIdenticalGasFireState()
    {
        byte[] Run()
        {
            var ship = TestUtil.Ship("tynan");
            var s = new DamageSession(ship);
            for (int i = 0; i < 6; i++)
            {
                var p = WeaponPresets.All[i];
                s.Fire(i % 2 == 0 ? GasFireBenchmark.FuelTankShot(ship, p, (ulong)(i + 11)) : GasFireBenchmark.SmokeShot(p, (ulong)i));
                s.Advance(0.6);
            }
            s.Advance(5);
            using var ms = new MemoryStream();
            ms.Write(s.Gas!.ToDeterministicBytes());
            foreach (float hp in s.State.Hp) ms.Write(BitConverter.GetBytes(hp));
            return ms.ToArray();
        }
        var a = Run();
        var b = Run();
        Assert.True(a.Length > 1000);
        Assert.Equal(a, b);
    }

    // ------------------------------------------------------------------ physics behaviour

    [Fact]
    public void HullBreach_VentsToVacuum_WithAPlumeOfFineBlocks()
    {
        var ship = TestUtil.Ship("xerxes");
        var g = new GasFireSim(ship);
        var space = g.SpaceBlock(2);
        double p0 = space.Pressure;
        g.AddBreach(HullBreach(ship, MidshipX(ship), 0.8f));
        Assert.True(g.IsActive);
        Assert.NotNull(space.Patch);
        bool sawPlume = false;
        for (int i = 0; i < 400; i++) { g.Step(); sawPlume |= g.Stats.Plumes > 0; }
        Assert.True(sawPlume, "strong vent should spawn a cone of plume blocks");
        Assert.True(space.Pressure < p0 * 0.7, $"pressure {space.Pressure:F0} vs {p0:F0}");
        Assert.True(g.Ledger.VentedGas > 0);
        Assert.Equal(0, g.Ledger.VentedFuel);
        // Untouched spaces are unchanged.
        Assert.Equal(g.SpaceBlock(0).InitialPressure, g.SpaceBlock(0).Pressure);
        AssertLedger(g);
    }

    [Fact]
    public void BulkheadBreach_LetsTheNextCompartmentDepressuriseToo()
    {
        var ship = TestUtil.Ship("xerxes");
        var g = new GasFireSim(ship);
        var mid = g.SpaceBlock(2);
        var bow = g.SpaceBlock(3);
        var eng = g.SpaceBlock(1);
        double bow0 = bow.Pressure, eng0 = eng.Pressure;
        g.AddBreach(HullBreach(ship, MidshipX(ship), 0.5f));
        float xBulk = ship.BulkheadStations[2];
        g.AddBreach(new BreachRecord(BreachKind.Bulkhead, new Vector3(xBulk, 0f, 0f), Vector3.UnitX, 0.3f, -1, -1, false, SegmentKind.Shell, 0f));
        for (int i = 0; i < 1000; i++) g.Step();
        Assert.True(bow.Pressure < bow0 * 0.8, $"bow {bow.Pressure:F0} vs {bow0:F0}");
        Assert.True(mid.Pressure < bow.Pressure, "the vented space leads, the connected one follows");
        Assert.Equal(eng0, eng.Pressure);
        Assert.Contains(g.Holes, h => h.Kind == BreachKind.Bulkhead);
        AssertLedger(g);
    }

    [Fact]
    public void FireInSealedTank_StarvesOfOxygen()
    {
        var ship = TestUtil.Ship("xerxes");
        var g = new GasFireSim(ship);
        var tank = g.BlockForModule(ship.Modules.First(m => m.Category == ComponentCategory.FuelTank).Index);
        long tankO2Before = tank.TotalO2;
        g.Ignite(tank, tank.Box.Center, 0.6f);
        int maxBurning = 0;
        for (int i = 0; i < 1500 && !g.IsSettled; i++) { g.Step(); maxBurning = Math.Max(maxBurning, g.Stats.BurningCells); }
        Assert.True(maxBurning > 0, "fire should light");
        Assert.True(g.Ledger.BurnedFuel > 0);
        Assert.Equal(0, g.Stats.BurningCells);
        Assert.True(g.Stats.Starved > 0, "the fire must go out by starvation");
        Assert.Contains(g.Events, e => e.Kind == GasFireEventKind.FireStarved);
        Assert.Equal(0, g.Ledger.VentedTotal);
        // Sealed: every gram of O2 burned came out of the tank itself.
        Assert.True(g.Ledger.BurnedO2 <= tankO2Before);
        var (_, _, _) = g.Totals();
        long tankO2After = tank.O2 + (tank.Patch?.CellSpan.ToArray().Sum(c => c.O2) ?? 0);
        Assert.Equal(tankO2Before - g.Ledger.BurnedO2, tankO2After);
        AssertLedger(g);
    }

    [Fact]
    public void StrongVent_BlowsOutFireAtTheHole_WhileASealedPoolFireBurnsOn()
    {
        var ship = TestUtil.Ship("leonidas");
        float x = MidshipX(ship);
        var hb = HullBreach(ship, x, 0.8f);
        var firePos = hb.Position - hb.Normal * 0.3f;

        var vented = new GasFireSim(ship);
        vented.AddFuel(vented.SpaceBlock(2), 400);
        vented.AddBreach(hb);
        vented.Ignite(vented.SpaceBlock(2), firePos, 0.5f);
        for (int i = 0; i < 150; i++) vented.Step();

        var sealed_ = new GasFireSim(ship);
        sealed_.AddFuel(sealed_.SpaceBlock(2), 400);
        sealed_.Refine(sealed_.SpaceBlock(2), firePos, 1.5f);
        sealed_.Ignite(sealed_.SpaceBlock(2), firePos, 0.5f);
        for (int i = 0; i < 150; i++) sealed_.Step();

        output.WriteLine($"vented: blown {vented.Stats.BlownOut}, burned {GasUnits.ToKg(vented.Ledger.BurnedFuel):F3} kg; " +
                         $"sealed: blown {sealed_.Stats.BlownOut}, burned {GasUnits.ToKg(sealed_.Ledger.BurnedFuel):F3} kg");
        Assert.True(vented.Stats.BlownOut > 0, "fast venting flow should blow flames out");
        Assert.Equal(0, sealed_.Stats.BlownOut);
        Assert.True(sealed_.Ledger.BurnedFuel > vented.Ledger.BurnedFuel);
        AssertLedger(vented);
        AssertLedger(sealed_);
    }

    [Fact]
    public void Fire_DamagesAdjacentModules_OverTime_AndOwnsTheFireFlag()
    {
        var ship = TestUtil.Ship("xerxes");
        var s = new DamageSession(ship);
        var g = s.Gas!;
        var space = g.SpaceBlock(2);
        var target = ship.Modules.First(m => m.Compartment == Compartment.Midship && m.Category == ComponentCategory.FuelTank);
        // A point in the space just outboard of the module's side wall.
        var c = target.Box.Center;
        var pos = new Vector3(c.X, c.Y > 0 ? target.Box.Max.Y + 0.2f : target.Box.Min.Y - 0.2f, c.Z);
        g.AddFuel(space, 300);
        g.Refine(space, pos, 1.2f);
        g.Ignite(space, pos, 0.6f);
        float hp0 = s.State.Hp[target.Index];
        bool flagged = false;
        for (int i = 0; i < 250; i++) { s.Step(); flagged |= s.State.OnFire[target.Index]; }
        Assert.True(flagged, "the module next to the fire should be flagged as burning");
        Assert.True(s.State.Hp[target.Index] < hp0, $"hp {s.State.Hp[target.Index]} vs {hp0}");
        Assert.True(g.Stats.FireDamageHp > 0);
        s.Gas!.RunUntilSettled(120, s.State);
        Assert.False(s.State.OnFire[target.Index]);
        AssertLedger(g);
    }

    [Fact]
    public void FineBlockCap_IsNeverExceeded()
    {
        var ship = TestUtil.Ship("tachi");
        var cfg = new GasFireConfig { MaxActiveFineBlocks = 900, PlumeReserve = 200 };
        var s = new DamageSession(ship, true, cfg);
        var rng = new DamageSim3D.Core.Geometry.DetRng(5);
        int peak = 0;
        for (int i = 0; i < 15; i++)
        {
            s.Fire(new ShotRequest(WeaponPresets.All[i % 6], rng.Range(0, 360), rng.Range(-20, 20),
                new Vector3(rng.Range(-15, 15), 0, 0), (ulong)i));
            peak = Math.Max(peak, s.Gas!.Stats.ActiveFineBlocks);
            for (int k = 0; k < 20; k++) { s.Step(); peak = Math.Max(peak, s.Gas!.Stats.ActiveFineBlocks); }
        }
        Assert.True(peak <= 900, $"peak {peak}");
        Assert.True(s.Gas!.Stats.CapHits > 0, "this many hits should hit the cap");
        AssertLedger(s.Gas!);
    }

    [Fact]
    public void Patches_MergeBack_OnceSettled()
    {
        var ship = TestUtil.Ship("leonidas");
        var s = new DamageSession(ship);
        s.Fire(GasFireBenchmark.FuelTankShot(ship, WeaponPresets.Heat));
        Assert.True(s.Gas!.Stats.ActiveFineBlocks > 0 || s.Gas.Blocks.Any(b => b.Patch != null));
        s.Gas.RunUntilSettled(90, s.State);
        Assert.True(s.Gas.IsSettled);
        Assert.All(s.Gas.Blocks, b => Assert.Null(b.Patch));
        Assert.Equal(0, s.Gas.Stats.ActiveFineBlocks);
        Assert.Contains(s.Gas.Events, e => e.Kind == GasFireEventKind.Merged);
        AssertLedger(s.Gas);
    }
}

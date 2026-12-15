using DamageSim3D.Core.Ballistics;
using DamageSim3D.Core.GasFire;
using Xunit.Abstractions;

namespace DamageSim3D.Tests;

/// <summary>Elapsed-time catch-up: no regular tick, the ship is brought up to date when it is next looked at.</summary>
[Collection(HeavySimCollection.Name)]
public class ElapsedTimeTests(ITestOutputHelper output)
{
    private static void AssertSameState(DamageSession a, DamageSession b)
    {
        Assert.Equal(a.Gas!.Tick, b.Gas!.Tick);
        Assert.Equal(a.State.Hp, b.State.Hp);
        Assert.Equal(a.State.OnFire, b.State.OnFire);
        Assert.Equal(a.Gas.ToDeterministicBytes(), b.Gas.ToDeterministicBytes());
        Assert.Equal(a.SaveSnapshot(), b.SaveSnapshot());
    }

    [Fact]
    public void OneHourInOneGo_EqualsTwelveFiveMinuteCatchUps()
    {
        var one = ElapsedTimeScenarios.Hit("xerxes");
        Assert.True(one.Gas!.Stats.BurningCells > 0 || one.State.OnFire.Any(f => f), "the scenario should be burning when the catch-up starts");
        var r = one.AdvanceTo(3600);
        var twelve = ElapsedTimeScenarios.Hit("xerxes");
        for (int i = 1; i <= 12; i++) twelve.AdvanceTo(i * 300.0);

        var m1 = ElapsedTimeScenarios.Measure(one);
        var m12 = ElapsedTimeScenarios.Measure(twelve);
        output.WriteLine($"1 h: {r}");
        output.WriteLine($"one go : {m1.Describe(one.State.MaxHp)}");
        output.WriteLine($"12 x 5m: {m12.Describe(one.State.MaxHp)}");
        // Designed to be bit-identical (stated tolerance: zero).
        Assert.Equal(0, m1.MaxHpDiff(m12));
        Assert.Equal((m1.O2, m1.Inert, m1.Fuel, m1.Vented, m1.Burned, m1.BurningCells), (m12.O2, m12.Inert, m12.Fuel, m12.Vented, m12.Burned, m12.BurningCells));
        AssertSameState(one, twelve);
        Assert.True(m1.TotalHpLost(one.State.MaxHp) > 0);
        Assert.Equal("", one.Gas.CheckConservation());
    }

    [Fact]
    public void OneDayInOneGo_EqualsTwentyFourHourlyCatchUps()
    {
        var day = ElapsedTimeScenarios.PoolFire("xerxes");
        var r = day.AdvanceTo(86_400);
        var hourly = ElapsedTimeScenarios.PoolFire("xerxes");
        for (int i = 1; i <= 24; i++) hourly.AdvanceTo(i * 3600.0);
        output.WriteLine($"24 h: {r}");
        output.WriteLine(ElapsedTimeScenarios.Measure(day).Describe(day.State.MaxHp));
        AssertSameState(day, hourly);
        Assert.True(r.MacroSteps > 0, "a slow leak should be integrated with big steps");
        Assert.True(r.WallMilliseconds < 5000, $"24 h catch-up took {r.WallMilliseconds:F0} ms");
        Assert.Equal("", day.Gas!.CheckConservation());
    }

    [Fact]
    public void HitsBetweenIrregularQueries_GiveTheSameShipAsHitsAlone()
    {
        var ship = TestUtil.Ship("tachi");
        var shots = new (double T, ShotRequest Shot)[]
        {
            (10, GasFireBenchmark.FuelTankShot(ship, WeaponPresets.Heat, 1)),
            (700, GasFireBenchmark.SmokeShot(WeaponPresets.Aphe, 2)),
            (700.5, GasFireBenchmark.FuelTankShot(ship, WeaponPresets.Hesh, 3)),
            (5000, GasFireBenchmark.SmokeShot(WeaponPresets.RailgunAp, 4)),
        };
        var quiet = new DamageSession(ship, true, null, 0);
        foreach (var (t, s) in shots) quiet.Fire(s, t);
        quiet.AdvanceTo(20_000);

        var busy = new DamageSession(ship, true, null, 0);
        double q = 0;
        int k = 0;
        foreach (var (t, s) in shots)
        {
            // Query at odd times (including exactly at the hit time) before each hit.
            while (q + 37.3 < t) { q += 37.3 + (k++ % 5) * 11.1; busy.AdvanceTo(Math.Min(q, t)); }
            busy.AdvanceTo(t);
            busy.Fire(s, t);
        }
        for (double t = 5000; t < 20_000; t += 999) busy.AdvanceTo(t);
        busy.AdvanceTo(20_000);
        AssertSameState(quiet, busy);
    }

    [Fact]
    public void CatchUp_TracksTheFixedStepReference()
    {
        // The catch-up simplifies quiet phases (big coarse steps, early merge of cold patches); compare with plain Step().
        var a = ElapsedTimeScenarios.Hit("tachi");
        a.AdvanceTo(1800);
        var b = ElapsedTimeScenarios.Hit("tachi");
        while (b.Gas!.Tick < a.Gas!.Tick) b.Step();
        var ma = ElapsedTimeScenarios.Measure(a);
        var mb = ElapsedTimeScenarios.Measure(b);
        output.WriteLine($"catch-up : {ma.Describe(a.State.MaxHp)}");
        output.WriteLine($"fixed dt : {mb.Describe(a.State.MaxHp)}");
        Assert.True(ma.MaxHpDiff(mb) <= 1.0, $"max hp diff {ma.MaxHpDiff(mb)}");
        Assert.True(ElapsedTimeScenarios.Rel(ma.Vented, mb.Vented) < 0.05);
        Assert.True(ElapsedTimeScenarios.Rel(ma.O2, mb.O2) < 0.05);
        Assert.True(ElapsedTimeScenarios.Rel(ma.Inert, mb.Inert) < 0.05);
        Assert.True(ElapsedTimeScenarios.Rel(ma.Burned, mb.Burned) < 0.05);
        Assert.True(ElapsedTimeScenarios.Rel(ma.Fuel, mb.Fuel) < 1e-3);
    }

    [Fact]
    public void SteadyFire_BigSteps_AreChopIndependent_AndSnapshotSafe()
    {
        // A smouldering fire uses steady-fire big steps; a snapshot taken mid-smoulder (sampling window half full) must
        // continue exactly like the original, however the rest of the gap is chopped.
        var a = ElapsedTimeScenarios.Smoulder();
        a.AdvanceTo(1063.3);
        Assert.True(a.Gas!.Stats.FireMacroSteps > 0, "the smoulder should already be in steady-fire big steps");
        Assert.True(DamageSession.TryLoadSnapshot(a.Ship, a.SaveSnapshot(new SnapshotOptions { IncludeGasEvents = true }), null, out var b, out string err), err);
        var r = a.AdvanceTo(2800);
        for (double t = 1100; t <= 2800; t += 100) b!.AdvanceTo(t);
        output.WriteLine($"{r}; burned {GasUnits.ToKg(a.Gas.Ledger.BurnedFuel):F2} kg");
        AssertSameState(a, b!);
        Assert.True(r.FireMacroSteps > 10);
        Assert.Equal(0, a.Gas.Stats.BurningCells);
        Assert.True(GasUnits.ToKg(a.Gas.Ledger.BurnedFuel) > 7, "the smoulder burns for minutes (about 10 kg with fixed steps)");
        Assert.Equal("", a.Gas.CheckConservation());
    }

    [Fact]
    public void FireBurnsOut_AndTheRestOfALongGapIsSkipped()
    {
        var s = ElapsedTimeScenarios.Hit("xerxes");
        Assert.Contains(true, s.State.OnFire);
        float[] hp0 = (float[])s.State.Hp.Clone();
        var r = s.AdvanceTo(30 * 86_400.0);
        output.WriteLine(r.ToString());
        Assert.True(r.SkippedIdle, "once vented and burned out nothing changes: the rest is skipped");
        Assert.Equal(0, r.PendingTicks);
        Assert.DoesNotContain(true, s.State.OnFire);
        Assert.Equal(0, s.Gas!.Stats.BurningCells);
        Assert.True(s.Gas.IsSettled);
        Assert.False(s.Gas.IsActive);
        Assert.True(s.State.Hp.Zip(hp0).Any(p => p.First < p.Second), "the fire should have damaged something on the way");
        Assert.True(r.WallMilliseconds < 5000, $"{r.WallMilliseconds:F0} ms");
        Assert.Equal(s.TickAt(30 * 86_400.0), s.Gas.Tick);
        Assert.Equal("", s.Gas.CheckConservation());
    }

    [Fact]
    public void Clock_UntouchedShipAndClassicModeAndOldTimes()
    {
        var ship = TestUtil.Ship("leonidas");
        var s = new DamageSession(ship, true, null, 1000);
        var r = s.AdvanceTo(1000 + 86_400 * 365.0);
        Assert.True(r.SkippedIdle);
        Assert.Equal(0, r.FineSteps + r.MacroSteps);
        Assert.Equal(1000 + 86_400 * 365.0, s.LastUpdatedS);

        // Going back in time does nothing; a hit "in the past" lands now.
        var before = s.SaveSnapshot();
        Assert.Equal(default, s.AdvanceTo(5));
        Assert.Equal(before, s.SaveSnapshot());
        s.Fire(GasFireBenchmark.FuelTankShot(ship, WeaponPresets.Heat), 7);
        Assert.Equal(1000 + 86_400 * 365.0, s.LastUpdatedS);
        Assert.Equal(1, s.State.ShotsFired);

        var classic = new DamageSession(ship, adaptive: false);
        Assert.Equal(default, classic.AdvanceTo(50));
        Assert.Equal(50, classic.LastUpdatedS);
        classic.Fire(GasFireBenchmark.FuelTankShot(ship, WeaponPresets.Heat), 60);
        Assert.Equal(60, classic.LastUpdatedS);

        // Reset repairs at the current game time and restarts the gas clock there.
        s.Reset();
        Assert.Equal(s.LastUpdatedS, s.ClockOriginS);
        Assert.Equal(0, s.Gas!.Tick);
        Assert.Equal(0, s.State.ShotsFired);
    }

    [Fact]
    public void ExistingFixedStepApi_IsUnchangedByTheClock()
    {
        // Step()/Advance() keep their meaning; the catch-up never re-simulates ticks they already ran.
        var a = ElapsedTimeScenarios.Hit("xerxes");
        a.Advance(10);
        long tick = a.Gas!.Tick;
        Assert.Equal(550L, tick);
        Assert.Equal(1.0, a.LastUpdatedS);
        var r = a.AdvanceTo(5);
        Assert.Equal(0, r.TicksAdvanced);
        Assert.Equal(tick, a.Gas.Tick);
    }
}

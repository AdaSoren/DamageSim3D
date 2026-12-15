using System.Numerics;
using DamageSim3D.Core.Ballistics;
using DamageSim3D.Core.GasFire;
using DamageSim3D.Core.Model;
using Xunit.Abstractions;

namespace DamageSim3D.Tests;

/// <summary>Compact damage-state snapshots: exact round trip, deterministic continuation, clear refusal of bad data.</summary>
[Collection(HeavySimCollection.Name)]
public class SnapshotTests(ITestOutputHelper output)
{
    private static DamageSession Load(ShipModel ship, byte[] data, GasFireConfig? cfg = null)
    {
        Assert.True(DamageSession.TryLoadSnapshot(ship, data, cfg, out var s, out string err), err);
        return s!;
    }

    /// <summary>Both sessions do the same things and must stay bit-identical (gas state, damage state, snapshot bytes).</summary>
    private static void ContinueAndCompare(DamageSession a, DamageSession b, bool withEvents)
    {
        void Same()
        {
            Assert.Equal(a.State.Hp, b.State.Hp);
            Assert.Equal(a.State.OnFire, b.State.OnFire);
            Assert.Equal(a.State.PlateHits, b.State.PlateHits);
            Assert.Equal(a.LastUpdatedS, b.LastUpdatedS);
            if (a.Gas != null)
            {
                Assert.Equal(a.Gas.Tick, b.Gas!.Tick);
                Assert.Equal(a.Gas.Totals(), b.Gas.Totals());
                if (withEvents) Assert.Equal(a.Gas.ToDeterministicBytes(), b.Gas.ToDeterministicBytes());
            }
            var opt = new SnapshotOptions { IncludeGasEvents = withEvents };
            Assert.Equal(a.SaveSnapshot(opt), b.SaveSnapshot(opt));
        }
        Same();
        // Fixed steps through the live fire (fine cells, routing caches, plumes)...
        for (int i = 0; i < 60; i++) { a.Step(); b.Step(); }
        Same();
        // ... an elapsed-time catch-up, a new hit at a game time, and another catch-up.
        double t = a.LastUpdatedS;
        a.AdvanceTo(t + 900); b.AdvanceTo(t + 900);
        Same();
        var shot = new ShotRequest(WeaponPresets.Aphe, 200f, 5f, new Vector3(4, 0, 0), 99);
        a.Fire(shot, t + 1000); b.Fire(shot, t + 1000);
        Same();
        a.AdvanceTo(t + 5000); b.AdvanceTo(t + 5000);
        Same();
    }

    [Theory]
    [MemberData(nameof(TestUtil.PresetIds), MemberType = typeof(TestUtil))]
    public void FireInProgress_RoundTripsExactly_AndContinuesIdentically(string id)
    {
        var a = ElapsedTimeScenarios.Hit(id);
        Assert.True(a.Gas!.Stats.ActiveFineBlocks > 0, "fine blocks should be active mid-fire");
        foreach (bool events in new[] { false, true })
        {
            var opt = new SnapshotOptions { IncludeGasEvents = events };
            var bytes = a.SaveSnapshot(opt);
            var b = Load(a.Ship, bytes);
            Assert.Equal(bytes, b.SaveSnapshot(opt));
            output.WriteLine($"{id}: mid-fire snapshot {bytes.Length} B (events {events}), fine blocks {a.Gas.Stats.ActiveFineBlocks}, holes {a.Gas.Holes.Count}");
            if (!events) Assert.Empty(b.Gas!.Events);
            var a2 = Load(a.Ship, a.SaveSnapshot(opt)); // keep 'a' itself unchanged for the second pass
            ContinueAndCompare(a2, b, events);
        }
    }

    [Fact]
    public void Plates_Holes_Gas_AndSettledStates_RoundTrip()
    {
        var a = ElapsedTimeScenarios.Hit("leonidas");
        a.AdvanceTo(600);
        Assert.Contains(a.State.PlateHits, h => h > 0);
        Assert.True(a.Gas!.Holes.Count > 0);
        var bytes = a.SaveSnapshot();
        var b = Load(a.Ship, bytes);
        Assert.Equal(a.State.PlateHits, b.State.PlateHits);
        Assert.Equal(a.Gas.Holes.Select(h => (h.Area, h.Active, h.BlockA, h.BlockB, h.Position)), b.Gas!.Holes.Select(h => (h.Area, h.Active, h.BlockA, h.BlockB, h.Position)));
        Assert.Equal(a.Gas.Blocks.Select(x => (x.O2, x.Inert, x.Fuel, x.T, x.Pressure)), b.Gas.Blocks.Select(x => (x.O2, x.Inert, x.Fuel, x.T, x.Pressure)));
        Assert.Equal(a.ClockOriginS, b.ClockOriginS);
        Assert.Equal("", b.Gas.CheckConservation());
        ContinueAndCompare(a, b, false);
    }

    [Fact]
    public void ClassicMode_AndUntouchedShip_RoundTrip_Small()
    {
        var ship = TestUtil.Ship("tynan");
        var fresh = new DamageSession(ship, true, null, 123.5);
        var bytes = fresh.SaveSnapshot();
        output.WriteLine($"untouched adaptive: {bytes.Length} B");
        Assert.True(bytes.Length < 400, $"{bytes.Length} B");
        var b = Load(ship, bytes);
        Assert.Equal(123.5, b.LastUpdatedS);
        ContinueAndCompare(fresh, b, true);

        var classic = new DamageSession(ship, adaptive: false);
        classic.Fire(GasFireBenchmark.FuelTankShot(ship, WeaponPresets.He), 5);
        var cb = classic.SaveSnapshot();
        var c2 = Load(ship, cb);
        Assert.False(c2.AdaptiveEnabled);
        Assert.Equal(classic.State.Hp, c2.State.Hp);
        Assert.Equal(classic.State.Leaking, c2.State.Leaking);
        Assert.Equal(classic.State.ShotsFired, c2.State.ShotsFired);
        ContinueAndCompare(classic, c2, false);
    }

    [Fact]
    public void BadData_IsRefusedWithAReason_NeverThrows()
    {
        var a = ElapsedTimeScenarios.Hit("xerxes");
        var ok = a.SaveSnapshot();
        var ship = a.Ship;

        string Fail(byte[] data, ShipModel? s = null, GasFireConfig? cfg = null)
        {
            Assert.False(DamageSession.TryLoadSnapshot(s ?? ship, data, cfg, out var sess, out string err));
            Assert.Null(sess);
            Assert.False(string.IsNullOrEmpty(err));
            output.WriteLine(err);
            return err;
        }

        Assert.Contains("magic", Fail(new byte[] { 1, 2, 3 }));
        var newer = (byte[])ok.Clone();
        BitConverter.TryWriteBytes(newer.AsSpan(4, 2), (ushort)(DamageSnapshot.FormatVersion + 1));
        Assert.Contains("newer", Fail(newer));
        var flipped = (byte[])ok.Clone();
        flipped[^7] ^= 0x10;
        Assert.Contains("checksum", Fail(flipped));
        Assert.Contains("length", Fail(ok[..^5]));
        Assert.Contains("truncated", Fail(ok[..30]));
        Assert.Contains("different ship", Fail(ok, TestUtil.Ship("tachi")));
        Assert.Contains("config", Fail(ok, cfg: new GasFireConfig { Dt = 0.01 }));

        // Well-formed header around a truncated body: still a reason, not an exception.
        var body = DamageSnapshot.Unwrap(ok);
        var cut = DamageSnapshot.Wrap(1, DamageSnapshot.ModelFingerprint(ship), DamageSnapshot.ConfigFingerprint(new GasFireConfig()), 1.0, body.AsSpan(0, body.Length / 2));
        Assert.Contains("truncated", Fail(cut));
        var junk = DamageSnapshot.Wrap(1, DamageSnapshot.ModelFingerprint(ship), DamageSnapshot.ConfigFingerprint(new GasFireConfig()), 1.0, new byte[] { 0, 0, 0, 0, 0, 0, 0, 0, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0x7F });
        Fail(junk);

        // The instance load leaves the session untouched on failure.
        var before = a.SaveSnapshot();
        Assert.False(a.TryLoadSnapshot(flipped, out _));
        Assert.Equal(before, a.SaveSnapshot());

        Assert.True(DamageSnapshot.TryReadInfo(ok, out var info, out _));
        Assert.Equal(DamageSnapshot.FormatVersion, info.Version);
        Assert.Equal(DamageSnapshot.ModelFingerprint(ship), info.ModelFingerprint);
        Assert.Equal(a.LastUpdatedS, info.LastUpdatedS);
        Assert.True(info.Adaptive);
    }

    [Fact]
    public void SnapshotSize_DoesNotGrowWithTheNumberOfHits()
    {
        var ship = TestUtil.Ship("xerxes");
        var shot = new ShotRequest(WeaponPresets.AutocannonAp, 90f, 0f, new Vector3(3, 0, 0), 5);
        var s = new DamageSession(ship, true, null, 0);
        int[] sizes = new int[4];
        int fired = 0;
        foreach (var (n, i) in new[] { 5, 20, 80, 200 }.Select((n, i) => (n, i)))
        {
            for (; fired < n; fired++) s.Fire(shot, fired * 30.0);
            s.AdvanceTo(fired * 30.0 + 3600);
            sizes[i] = s.SaveSnapshot().Length;
        }
        output.WriteLine($"settled snapshot after 5/20/80/200 identical hits: {string.Join(" / ", sizes)} B; holes {s.Gas!.Holes.Count}");
        // The same hole hit again only enlarges it (the hole count stays put); the per-plate hit counters may gain a byte and
        // the compressed size jitters by a few dozen bytes.
        Assert.True(sizes[3] <= sizes[0] * 1.1 + 64, string.Join(",", sizes));
    }

    [Fact]
    public void RecentHits_AreABoundedRingBuffer_NotPartOfTheSnapshot()
    {
        var ship = TestUtil.Ship("tachi");
        var s = new DamageSession(ship, false);
        Assert.Equal(16, s.RecentHitsCapacity);
        s.RecentHitsCapacity = 3;
        for (int i = 0; i < 5; i++) s.Fire(new ShotRequest(WeaponPresets.He, 90f, 0f, Vector3.Zero, (ulong)i), i * 10.0);
        Assert.Equal(new[] { 20.0, 30.0, 40.0 }, s.RecentHits.Select(h => h.GameTimeS));
        Assert.Equal(new ulong[] { 2, 3, 4 }, s.RecentHits.Select(h => h.Replay.Seed));
        var withBuffer = s.SaveSnapshot();
        s.RecentHitsCapacity = 0;
        Assert.Empty(s.RecentHits);
        s.Fire(new ShotRequest(WeaponPresets.He, 90f, 0f, Vector3.Zero, 9), 50);
        Assert.Empty(s.RecentHits);
        Assert.True(DamageSession.TryLoadSnapshot(ship, withBuffer, null, out var loaded, out _));
        Assert.Empty(loaded!.RecentHits);
        s.RecentHitsCapacity = 2;
        s.Fire(new ShotRequest(WeaponPresets.He, 90f, 0f, Vector3.Zero, 10), 60);
        Assert.Single(s.RecentHits);
    }
}

using System.Numerics;
using DamageSim3D.Core.Ballistics;
using DamageSim3D.Core.GasFire;
using DamageSim3D.Core.Model;
using Xunit.Abstractions;

namespace DamageSim3D.Tests;

/// <summary>Internal detonations at a module (InternalDetonationSpec; docs/contact-bursts.md, "Internal detonations").</summary>
[Collection(HeavySimCollection.Name)]
public class InternalDetonationTests(ITestOutputHelper output)
{
    private static int Index(ShipModel s, Func<Module, bool> f) => s.Modules.First(f).Index;

    private void Print(string what, ShipModel ship, ShipDamageState st, HitReplay3D r)
    {
        int destroyed = st.Hp.Count(h => h <= 0f), damaged = st.Hp.Select((h, i) => h < ship.Modules[i].MaxHp && h > 0f).Count(x => x);
        int breached = r.Events.Count(e => e.Kind == EventKind.Perforation);
        output.WriteLine($"{what}: verdict {r.Verdict}, {r.ModuleHits.Count} module hits, {destroyed} destroyed, {damaged} damaged of {ship.Modules.Count}, " +
                         $"{breached} plates breached, {r.Breaches.Count} breach records, {r.Events.Count(e => e.Kind == EventKind.AmmoDetonation)} chained cook-offs, " +
                         $"{r.SolveMicroseconds:F0} µs");
    }

    [Fact]
    public void MagazineCookOff_InsideTheHull_AgainstTheSameChargeOnTheOuterHull()
    {
        var ship = TestUtil.Ship("xerxes");
        int mag = Index(ship, m => m.Category == ComponentCategory.Magazine);
        var c = ship.Modules[mag].Box.Center;

        var inside = new ShipDamageState(ship);
        var r = new BallisticSolver3D { RecordBreaches = true }.Detonate(ship, inside, new InternalDetonationSpec(mag, 651f, 3));
        Print("651 kg inside the magazine", ship, inside, r);
        Assert.Equal(ShotVerdict.InternalDetonation, r.Verdict);
        Assert.Equal(EventKind.InternalDetonation, r.Events[0].Kind);
        Assert.Equal(0f, inside.Hp[mag]);
        Assert.True(r.ModuleHits.Select(h => h.ModuleIndex).Distinct().Count() >= 3, "neighbours take the blast");
        Assert.Contains(r.Breaches, b => b.Kind is BreachKind.Bulkhead or BreachKind.Hull);

        // The old way: the same charge as an HE BlastHit fused on the outer hull straight above the magazine.
        var outside = new ShipDamageState(ship);
        var he = new ProjectileSpec("HE 651 kg", WarheadType.HE, 155f * MathF.Cbrt(651f / 7f), 651f * 43f / 7f, 500f, 4.5f, ExplosiveKg: 651f);
        var ro = new BallisticSolver3D { RecordBreaches = true }.Fire(ship, outside, new ShotRequest(he, 0f, 90f, c, 3));
        Print("651 kg HE on the outer hull above it (the wrapper's translation: 4 t round, 90 fragments of 27 kg)", ship, outside, ro);
        // Pulsar's own rule for this charge: destroyed within 2.5 ∛651 = 21.7 m, damaged within 43 m (plan distance between centres).
        int pulsarDestroyed = ship.Modules.Count(m => Vector3.Distance(m.Box.Center, c) <= 2.5f * MathF.Cbrt(651f));
        output.WriteLine($"Pulsar's distance rule would destroy {pulsarDestroyed} of {ship.Modules.Count}");
    }

    [Fact]
    public void SmallCharge_StaysInside_AndNeedNotDestroyTheModule()
    {
        var ship = TestUtil.Ship("xerxes");
        int mag = Index(ship, m => m.Category == ComponentCategory.Cargo);
        var st = new ShipDamageState(ship);
        var r = new BallisticSolver3D { RecordBreaches = true }.Detonate(ship, st, new InternalDetonationSpec(mag, 0.5f) { DestroysModule = false });
        Print("0.5 kg in the hold, hold not destroyed", ship, st, r);
        Assert.True(st.Hp[mag] > 0f);
        Assert.DoesNotContain(r.Breaches, b => b.Kind == BreachKind.Hull);
    }

    [Fact]
    public void Fragments_FlyFromTheBurst()
    {
        var ship = TestUtil.Ship("xerxes");
        int mag = Index(ship, m => m.Category == ComponentCategory.Cargo);
        var a = new ShipDamageState(ship);
        var plain = new BallisticSolver3D().Detonate(ship, a, new InternalDetonationSpec(mag, 5f, 9));
        var b = new ShipDamageState(ship);
        var frag = new BallisticSolver3D().Detonate(ship, b, new InternalDetonationSpec(mag, 5f, 9) { Fragments = new WarheadFragmentsSpec(800, 0.01f, 1500f) });
        Print("5 kg", ship, a, plain);
        Print("5 kg + 800 × 10 g", ship, b, frag);
        Assert.Equal(800, frag.BurstFragmentCount);
        Assert.True(frag.ModuleHits.Count > plain.ModuleHits.Count);
    }

    [Fact]
    public void Session_Snapshot_GasAndDeterminism()
    {
        var spec = ShipPresets.All.First(s => s.Id == "xerxes");
        var ship = TestUtil.Ship("xerxes");
        int mag = Index(ship, m => m.Category == ComponentCategory.Magazine);
        var det = new InternalDetonationSpec(mag, 200f, 5) { Fragments = new WarheadFragmentsSpec(300, 0.02f, 1400f) };
        var s1 = new DamageSession(ship, true, null, 0);
        var s2 = new DamageSession(ship, true, null, 0);
        var r1 = s1.Detonate(det, 10);
        var r2 = s2.Detonate(det, 10);
        Assert.Equal(r1.ToDeterministicBytes(), r2.ToDeterministicBytes());
        Assert.True(s1.Gas!.IsActive, "the breaches start the gas sim");
        Assert.Single(s1.RecentHits);
        var bytes = s1.SaveSnapshot();
        Assert.True(DamageSession.TryLoadSnapshot(ship, bytes, null, out var loaded, out string err), err);
        s1.AdvanceTo(40); loaded!.AdvanceTo(40);
        Assert.Equal(s1.State.Hp, loaded.State.Hp);
        Assert.Equal(s1.SaveSnapshot(), loaded.SaveSnapshot());
        output.WriteLine($"after 30 s: vented {s1.Gas.Ledger.VentedO2} µg O2");

        // Gas off works too.
        var off = new DamageSession(ship, false, null, 0);
        off.Detonate(det);
        Assert.Equal(0f, off.State.Hp[mag]);
    }

    [Fact]
    public void BadInputs_Throw()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new InternalDetonationSpec(0, 0f));
        Assert.Throws<ArgumentOutOfRangeException>(() => new InternalDetonationSpec(0, float.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => new InternalDetonationSpec(0, -5f));
        Assert.Throws<ArgumentOutOfRangeException>(() => new InternalDetonationSpec(0, 1f) { BlastRadiusM = 0f });
        Assert.Throws<ArgumentOutOfRangeException>(() => new InternalDetonationSpec(0, 1f) { BlastPeakDamage = float.NaN });
        var ship = TestUtil.Ship("xerxes");
        Assert.Throws<ArgumentOutOfRangeException>(() => new BallisticSolver3D().Detonate(ship, new ShipDamageState(ship), new InternalDetonationSpec(ship.Modules.Count, 1f)));
        Assert.Throws<ArgumentOutOfRangeException>(() => new BallisticSolver3D().Detonate(ship, new ShipDamageState(ship), new InternalDetonationSpec(-1, 1f)));
    }
}

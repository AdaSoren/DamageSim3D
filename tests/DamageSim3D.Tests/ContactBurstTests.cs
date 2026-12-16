using System.Numerics;
using DamageSim3D.Core.Ballistics;
using DamageSim3D.Core.Model;
using Xunit.Abstractions;

namespace DamageSim3D.Tests;

/// <summary>
/// Contact bursts on structures: a 10 kg fragmentation warhead going off on a warehouse roof, built the way the Pulsar
/// wrapper builds it (a placed hull with a thin roof and one large hold; a contact BlastHit becomes HESH, a burst at
/// standoff 0 becomes HE). See docs/contact-bursts.md.
/// </summary>
public class ContactBurstTests(ITestOutputHelper output)
{
    /// <summary>
    /// A 30 m × 20 m × 10 m warehouse with 3 mm structural-steel walls and roof; the stored goods (the hold) fill the floor
    /// 3 m high, so their top is 7 m under the roof.
    /// </summary>
    internal static ShipSpec Warehouse(float goodsHeightM = 3f)
    {
        var hold = new ComponentSpec("warehouse", "Warehouse", ComponentCategory.Cargo, 600_000f, 29f * 19f * goodsHeightM, 110f)
        {
            Solids = new[] { new SolidSpec(SolidShape.Box, new Vector3(0f, 0f, -5f + goodsHeightM / 2f), Vector2.UnitX, 29f, 19f, goodsHeightM) },
        };
        return new ShipSpec("warehouse", "Warehouse", "structure", 0f, 0f, 0f,
            ArmourSpec.Uniform(ZoneArmour.Of("structural-steel", 3f)), new[] { hold })
        {
            Stations = new[] { new HullStationSpec(-15f, -10f, 10f, 5f), new HullStationSpec(15f, -10f, 10f, 5f) },
        };
    }

    /// <summary>The fragmentation warhead of the request: 10 kg (taken as 10 kg TNT) with 1,000 fragments of 5 g at 1.8 km/s (this test's choice).</summary>
    internal static WarheadFragmentsSpec Frag10Kg => new(1000, 0.005f, 1800f);

    /// <summary>One of Pulsar's merged fragment KineticHits as the wrapper builds it: a steel ball of <paramref name="kg"/>.</summary>
    internal static ProjectileSpec WrapperFragment(float kg, float speed)
    {
        float r = MathF.Cbrt(3f * kg / (4f * MathF.PI * 7850f));
        float length = kg / 7850f / (MathF.PI * r * r);
        return new ProjectileSpec($"fragment {kg} kg", WarheadType.AP, Math.Clamp(r * 2000f, 1f, 5000f), kg, speed,
            Math.Clamp(length / (2f * r), 0.5f, 30f), ProjectileMaterial.Steel);
    }

    /// <summary>The wrapper's contact BlastHit for <paramref name="kg"/> of TNT: HESH, calibre 120 mm × ∛(kg/4), rating 150 mm × ∛(kg/4).</summary>
    internal static ProjectileSpec WrapperContact(float kg)
    {
        float calibre = Math.Clamp(120f * MathF.Cbrt(kg / 4f), 20f, 5000f);
        return new ProjectileSpec($"HESH ({kg} kg)", WarheadType.HESH, calibre, kg * 4.25f, 300f, 4f, ExplosiveKg: kg,
            HeshPenetrationMm: 150f * MathF.Cbrt(kg / 4f));
    }

    /// <summary>The wrapper's BlastHit at standoff 0 (not flagged contact): HE.</summary>
    internal static ProjectileSpec WrapperHe(float kg)
        => new($"HE ({kg} kg)", WarheadType.HE, Math.Clamp(155f * MathF.Cbrt(kg / 7f), 20f, 5000f), kg * 43f / 7f, 500f, 4.5f, ExplosiveKg: kg);

    private (float HpShare, int Hits, HitReplay3D R) Shot(ShipModel model, ProjectileSpec p, ShipDamageState? state = null, ulong seed = 7,
        float az = 0f, float el = 90f, Vector3? aim = null)
    {
        state ??= new ShipDamageState(model);
        var r = new BallisticSolver3D { RecordBreaches = true }.Fire(model, state, new ShotRequest(p, az, el, aim ?? new Vector3(2f, 1f, 0f), seed));
        int i = model.Modules.ToList().FindIndex(m => m.Id == "warehouse");
        output.WriteLine($"  {p.Name}{(p.Fragments is { } f ? $" + {f.Count} × {f.MassKg * 1000:F0} g at {f.SpeedMs:F0} m/s" : "")}: verdict {r.Verdict}, " +
                         $"{r.ModuleHits.Count} module hits, {r.SpallFragmentCount} spall + {r.BurstFragmentCount} burst fragments, " +
                         $"warehouse HP {model.Modules[i].MaxHp} -> {state.Hp[i]:F1} ({state.Hp[i] / model.Modules[i].MaxHp:P0}); {string.Join("; ", r.Events.Select(e => e.Note))}");
        return (state.Hp[i] / model.Modules[i].MaxHp, r.ModuleHits.Count, r);
    }

    [Fact]
    public void Reproduce_ContactBurstOnARoof_BeforeAndAfter()
    {
        var model = TestTargets.Build(Warehouse());
        output.WriteLine($"roof z {model.Modules[0].Box.Max.Z + 7f:F2}, goods top {model.Modules[0].Box.Max.Z:F2}");
        output.WriteLine("before (as the wrapper sends it today, no fragment spec):");
        var hesh = Shot(model, WrapperContact(10f));
        var he = Shot(model, WrapperHe(10f));
        // Today: the contact charge only scabs the roof (5 m cone); nothing reaches goods 7 m down.
        Assert.Equal(1f, hesh.HpShare);
        output.WriteLine("Pulsar's merged fragment hits (12 × 0.4 kg at 1.8 km/s, straight down):");
        var st = new ShipDamageState(model);
        for (int k = 0; k < 12; k++) Shot(model, WrapperFragment(0.4f, 1800f), st, (ulong)(100 + k), aim: new Vector3(-6f + k, -3f + (k % 4) * 2f, 0f));

        output.WriteLine("after (the warhead's fragments given):");
        var heshF = Shot(model, WrapperContact(10f) with { Fragments = Frag10Kg });
        var heF = Shot(model, WrapperHe(10f) with { Fragments = Frag10Kg });
        Assert.True(heshF.HpShare < 0.9f, $"contact charge with fragments left {heshF.HpShare:P0}");
        Assert.True(heF.HpShare < 0.9f);
        Assert.Equal(ShotVerdict.HeBreach, heshF.R.Verdict);
        Assert.Contains(heshF.R.Breaches, b => b.Kind == BreachKind.Hull);

        // A charge too small to breach 30 mm: the fragments must perforate the plate themselves.
        var thick = TestTargets.Build(Warehouse() with { Armour = ArmourSpec.Uniform(ZoneArmour.Of("structural-steel", 30f)) });
        var small = Shot(thick, WrapperContact(1f) with { Fragments = Frag10Kg });
        Assert.Equal(ShotVerdict.HeshSpall, small.R.Verdict);
    }

    [Fact]
    public void NoFragmentSpec_IsUnchanged_AndBadFragmentSpecsThrow()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new WarheadFragmentsSpec(0, 0.005f, 1800f));
        Assert.Throws<ArgumentOutOfRangeException>(() => new WarheadFragmentsSpec(10, 0f, 1800f));
        Assert.Throws<ArgumentOutOfRangeException>(() => new WarheadFragmentsSpec(10, 0.005f, float.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => new WarheadFragmentsSpec(10, float.PositiveInfinity, 1800f));
        // Fingerprint unchanged without fragments, different with.
        var p = WrapperContact(10f);
        Assert.Equal(p.Fingerprint(), (p with { Fragments = null }).Fingerprint());
        Assert.NotEqual(p.Fingerprint(), (p with { Fragments = Frag10Kg }).Fingerprint());
        // 10 g at 1.5 km/s: about 16 mm.
        Assert.InRange(new WarheadFragmentsSpec(1, 0.01f, 1500f).PenetrationMm(1500f), 14f, 18f);
    }
}

using System.Numerics;
using DamageSim3D.Core.Ballistics;
using DamageSim3D.Core.GasFire;
using DamageSim3D.Core.Model;
using Xunit.Abstractions;

namespace DamageSim3D.Tests;

/// <summary>
/// The six test materials as a host would pass them. Sources:
/// <list type="bullet">
/// <item>stainless steel, aluminium, plastic: Pulsar4X DamageBranch, GameEngine/Damage/ShipSceneBuilder.cs, DamageMaterials.KnownArmor
/// (the armour profiles Pulsar hands to engines; key prefix "armor:");</item>
/// <item>mild steel ("steel") and carbon fibre ("carbon-fibre"): Pulsar4X particleMaterials.json through MaterialProfile.FromShape
/// (HB = UTS / 3.45 MPa, Pulsar's own rule);</item>
/// <item>ceramic: Pulsar4X particleMaterials.json "ceramic" (density, c, k, melting point, yield = UTS = 300 MPa) with the
/// Brinell-equivalent hardness of 99.5 % alumina, HV ≈ 1500 → 1400 (handbook; Pulsar's rule would give 87);</item>
/// <item>armour steel: Pulsar has none yet; generic high-hardness armour steel (MIL-DTL-46100 class: HB 480, yield 1250 MPa,
/// UTS 1550 MPa, c 460, k 35, Tm 1770 K).</item>
/// </list>
/// </summary>
internal static class TestMaterials
{
    public static readonly MaterialSpec Steel = new("armor:stainless-steel", 7900, 500, 16.3, 1673, 215e6, 505e6, 201, 0.6);
    public static readonly MaterialSpec MildSteel = new("steel", 7850, 486, 50, 1723, 250e6, 400e6, 400 / 3.45, 0, 0.5);
    public static readonly MaterialSpec ArmourSteel = new("armor:armour-steel", 7850, 460, 35, 1770, 1250e6, 1550e6, 480, 0.55);
    public static readonly MaterialSpec Aluminium = new("armor:aluminium", 2700, 900, 167, 925, 276e6, 310e6, 95, 0.9);
    public static readonly MaterialSpec Plastic = new("armor:plastic", 1175, 1500, 0.2, 430, 50e6, 65e6, 20, 0.05);
    public static readonly MaterialSpec CarbonFibre = new("carbon-fibre", 1600, 1000, 5, 600, 600e6, 600e6, 600 / 3.45, 0, 0.5);
    public static readonly MaterialSpec Ceramic = new("ceramic", 3950, 880, 30, 2345, 300e6, 300e6, 1400, 0, 0.5);
    /// <summary>The same ceramic with the hardness Pulsar's UTS rule gives (for contrast only).</summary>
    public static readonly MaterialSpec CeramicPulsarRule = Ceramic with { Key = "ceramic (HB from UTS)", HardnessBrinell = 300 / 3.45 };

    public static readonly (string Name, MaterialSpec Spec)[] Six =
    {
        ("steel (stainless)", Steel), ("mild steel", MildSteel), ("armour steel", ArmourSteel), ("aluminium", Aluminium),
        ("plastic", Plastic), ("carbon fibre", CarbonFibre), ("ceramic", Ceramic),
    };

    /// <summary>120 mm-class tungsten long rod: 26 mm × 25 calibres (6.0 kg) at 1650 m/s.</summary>
    public static readonly ProjectileSpec LongRod = SampleMaterials.Resolve(new("120 mm-class W long rod", WarheadType.AP, 26f, 6.04f, 1650f, 25f, ProjectileMaterial.Tungsten));
    /// <summary>120 mm full-bore steel AP, 20 kg at 1600 m/s.</summary>
    public static readonly ProjectileSpec FullBoreAp = SampleMaterials.Resolve(new("120 mm steel AP", WarheadType.AP, 120f, 20f, 1600f, 4.5f));
    /// <summary>The lighter round: 40 mm steel autocannon AP at 1200 m/s (the preset).</summary>
    public static readonly ProjectileSpec Autocannon = SampleMaterials.Resolve(WeaponPresets.AutocannonAp);
    /// <summary>A slow 76 mm steel AP (900 m/s), below the shatter speed of a steel round on RHA.</summary>
    public static readonly ProjectileSpec SlowAp = SampleMaterials.Resolve(new("76 mm AP 900 m/s", WarheadType.AP, 76f, 6.8f, 900f, 4f));

    public static HitReplay3D Shoot(ShipModel target, ProjectileSpec p, ShipDamageState? state = null, ulong seed = 1, float az = 0f) =>
        new BallisticSolver3D { RecordBreaches = true }.Fire(target, state ?? new ShipDamageState(target), new ShotRequest(p, az, 0f, Vector3.Zero, seed));

    public static bool Perforates(MaterialSpec m, float mm, ProjectileSpec p) =>
        Hv.Perforated(Shoot(TestTargets.Stack(new[] { TargetPlate.Of(m, mm, 0f) }), p), 0);

    /// <summary>Thinnest plate (mm) that stops <paramref name="p"/> at normal incidence, by bisection through the solver.</summary>
    public static float LimitThicknessMm(MaterialSpec m, ProjectileSpec p)
    {
        float lo = 0.1f, hi = 50000f;
        for (int i = 0; i < 40; i++)
        {
            float mid = 0.5f * (lo + hi);
            if (Perforates(m, mid, p)) lo = mid; else hi = mid;
        }
        return hi;
    }
}

public class MaterialSpecTests(ITestOutputHelper output)
{
    [Fact]
    public void DefaultPath_WithPresetSpecs_IsByteIdenticalToTheReferenceRun()
    {
        static ZoneArmour Z(ZoneArmour z) => ZoneArmour.Of(SampleMaterials.Profile(z.Material), z.ThicknessMm);
        string h = MaterialRegressionReference.Run(
            spec => TestTargets.Build(spec with
            {
                Armour = new ArmourSpec(Z(spec.Armour.Bow), Z(spec.Armour.Broadside), Z(spec.Armour.Dorsal), Z(spec.Armour.Ventral), Z(spec.Armour.Stern)),
                BulkheadSpec = SampleMaterials.Profile(spec.BulkheadMaterial ?? ArmourMaterial.StructuralSteel),
            }),
            stack => TestTargets.Stack(stack.Select(t => TargetPlate.Of(SampleMaterials.Profile(t.Material), t.ThicknessMm, t.DepthM)).ToList()));
        Assert.Equal(MaterialRegressionReference.GoldenSha256, h);
    }

    [Fact]
    public void SampleEntries_GiveTheOriginalNumbers_AndRawProfilesGoThroughTheDerivation()
    {
        float[] rha = { 1.00f, 0.90f, 0.33f, 0.65f, 1.25f, 0.70f }, rho = { 7850f, 8000f, 2700f, 4500f, 3200f, 7850f }; // the old Materials.Get table
        foreach (var m in MaterialRegressionReference.AllMaterials)
        {
            var d = SampleMaterials.Table(m); // through the sample file's entry
            Assert.Equal(rha[(int)m], d.RhaFactor);
            Assert.Equal(rho[(int)m], d.DensityKgM3);
            Assert.Equal(m == ArmourMaterial.Composite ? MaterialClass.Ceramic : MaterialClass.Metal, d.Class); // from the entry's "armour.class"
            var raw = SampleMaterials.Profile(m); // the same profile with no database: derived
            Assert.Null(raw.Resolution);
            Assert.NotEqual(d, raw.Derived);
        }
        // RHA is the calibration reference: its copy maps back to exactly 1.
        Assert.Equal(1f, (SampleMaterials.Rha with { }).Derived.RhaFactor);
    }

    [Fact]
    public void DerivedPresetProfiles_StayCloseToTheOriginalTable()
    {
        // Stated tolerances (docs/materials.md): steels and aluminium within 6 %, titanium within 20 %. The notional
        // "composite" preset is not a physical material and is not compared.
        foreach (var (m, tol) in new[] { (ArmourMaterial.Rha, 1e-6), (ArmourMaterial.StainlessSteel, 0.06), (ArmourMaterial.StructuralSteel, 0.06),
                     (ArmourMaterial.Aluminium, 0.06), (ArmourMaterial.Titanium, 0.20) })
        {
            float legacy = SampleMaterials.Table(m).RhaFactor, derived = (SampleMaterials.Profile(m) with { }).Derived.RhaFactor;
            output.WriteLine($"{m,-16} legacy {legacy:F3} derived {derived:F3}");
            Assert.InRange(Math.Abs(derived / legacy - 1), 0, tol);
        }
        // Shock data: densities exact, Hugoniot C0 within 15 %, melt onset within 35 % for the metals.
        foreach (var m in new[] { ArmourMaterial.Rha, ArmourMaterial.Aluminium, ArmourMaterial.Titanium, ArmourMaterial.StainlessSteel })
        {
            var a = SampleMaterials.Table(m).Hypervelocity;
            var b = (SampleMaterials.Profile(m) with { }).Derived.Hypervelocity;
            output.WriteLine($"{m,-16} C0 {a.HugoniotC0KmS:F2}/{b.HugoniotC0KmS:F2} melt {a.MeltOnsetGPa:F0}/{b.MeltOnsetGPa:F0}-{a.MeltCompleteGPa:F0}/{b.MeltCompleteGPa:F0} GPa");
            Assert.Equal(a.DensityKgM3, b.DensityKgM3);
            Assert.InRange(Math.Abs(b.HugoniotC0KmS / a.HugoniotC0KmS - 1), 0, 0.15);
            Assert.InRange(Math.Abs(b.MeltOnsetGPa / a.MeltOnsetGPa - 1), 0, 0.35);
        }
    }

    [Fact]
    public void PerKg_AgainstKineticRounds_PlasticAndCarbonFibreAreWorseThanSteel_CeramicBest()
    {
        var rounds = new[] { TestMaterials.LongRod, TestMaterials.FullBoreAp, TestMaterials.Autocannon };
        var rhaLimit = rounds.Select(r => TestMaterials.LimitThicknessMm(SampleMaterials.Rha, r) * 7850f / 1000f).ToArray();
        output.WriteLine("Ballistic-limit areal density, kg/m² (and mass efficiency vs RHA = RHA kg/m² / material kg/m²):");
        output.WriteLine($"{"material",-24}{"RF",7}" + string.Concat(rounds.Select(r => $"{r.Name,30}")));
        var me = new Dictionary<string, float>();
        foreach (var (name, spec) in TestMaterials.Six.Append(("ceramic, HB from UTS", TestMaterials.CeramicPulsarRule)).Append(("RHA (preset)", SampleMaterials.Rha)))
        {
            string line = $"{name,-24}{spec.Derived.RhaFactor,7:F3}";
            float e = 0;
            for (int i = 0; i < rounds.Length; i++)
            {
                float ad = TestMaterials.LimitThicknessMm(spec, rounds[i]) * (float)spec.DensityKgM3 / 1000f;
                e = rhaLimit[i] / ad;
                line += $"{ad,18:F0} (×{e,5:F2})    ";
            }
            me[name] = e; // static factor: the same for every round
            output.WriteLine(line);
        }
        // What the old wrapper squash gave: the Pulsar thickness as the notional "Composite" preset.
        foreach (var (name, rho) in new[] { ("plastic as Composite", 1175f), ("carbon fibre as Composite", 1600f), ("ceramic as Composite", 3950f) })
        {
            string line = $"{name,-24}{1.25f,7:F3}";
            for (int i = 0; i < rounds.Length; i++)
            {
                float ad = TestMaterials.LimitThicknessMm(SampleMaterials.Composite, rounds[i]) * rho / 1000f;
                line += $"{ad,18:F0} (×{rhaLimit[i] / ad,5:F2})    ";
            }
            output.WriteLine(line);
        }

        Assert.True(me["plastic"] < me["mild steel"] && me["plastic"] < me["steel (stainless)"], "plastic must be worse per kg than steel");
        Assert.True(me["carbon fibre"] < me["mild steel"] && me["carbon fibre"] < me["steel (stainless)"], "carbon fibre must be worse per kg than steel");
        Assert.True(me["plastic"] < 1f && me["carbon fibre"] < 1f);
        Assert.True(TestMaterials.ArmourSteel.Derived.RhaFactor > TestMaterials.MildSteel.Derived.RhaFactor, "armour steel beats mild steel per mm");
        Assert.True(TestMaterials.ArmourSteel.Derived.RhaFactor > TestMaterials.Steel.Derived.RhaFactor);
        Assert.True(me["ceramic"] > 1.5f * me["armour steel"], "hard, light ceramic does well per kg against kinetic rounds");
        Assert.True(me["ceramic"] > me["aluminium"]);
    }

    [Fact]
    public void Ceramic_Shatters_CracksAndIsPoorAgainstRepeatedHits()
    {
        var round = TestMaterials.SlowAp;
        Assert.True(TestMaterials.Ceramic.Derived.Brittleness > 0.9f);
        Assert.Equal(0f, TestMaterials.ArmourSteel.Derived.Brittleness);
        Assert.Equal(0f, TestMaterials.CarbonFibre.Derived.Brittleness);

        foreach (var (spec, brittle) in new[] { (TestMaterials.Ceramic, true), (TestMaterials.MildSteel, false) })
        {
            float lim = TestMaterials.LimitThicknessMm(spec, round);
            var target = TestTargets.Stack(new[] { TargetPlate.Of(spec, lim * 1.3f, 0f) });
            var state = new ShipDamageState(target);
            var first = TestMaterials.Shoot(target, round, state);
            var second = TestMaterials.Shoot(target, round, state, seed: 2);
            Assert.False(Hv.Perforated(first, 0));
            // A steel round below its RHA shatter speed: stopped intact by soft mild steel, shattered by the hard face.
            Assert.Equal(brittle ? ShotVerdict.Shattered : ShotVerdict.NonPenetration, first.Verdict);
            Assert.Equal(brittle, first.Events.Any(e => e.Kind == EventKind.PlateFractured));
            // The cracked ceramic lets the second round through; the ductile steel stops it again.
            // (Hard armour steel, HB 480, also shatters this round: shatter speed × √(300/480).)
            Assert.Equal(brittle, Hv.Perforated(second, 0));
        }
    }

    [Fact]
    public void RicochetWindow_MovesWithHardness()
    {
        var p = TestMaterials.FullBoreAp; // window 70–80°
        var hard = TestTargets.Stack(new[] { TargetPlate.Of(TestMaterials.Ceramic, 50, 0) }).Plates[0];
        var soft = TestTargets.Stack(new[] { TargetPlate.Of(TestMaterials.Plastic, 50, 0) }).Plates[0];
        var rha = TestTargets.Stack(new[] { new TargetPlate(ArmourMaterial.Rha, 50, 0) }).Plates[0];
        Assert.Equal(BallisticSolver3D.RicochetProbability(p, 72f), BallisticSolver3D.RicochetProbability(p, 72f, rha));
        Assert.True(BallisticSolver3D.RicochetProbability(p, 72f, hard) > BallisticSolver3D.RicochetProbability(p, 72f, rha));
        Assert.True(BallisticSolver3D.RicochetProbability(p, 72f, soft) < BallisticSolver3D.RicochetProbability(p, 72f, rha));
    }

    [Fact]
    public void Hypervelocity_BumperMaterial_ChangesTheWhippleResultInTheExpectedDirection()
    {
        const float v = 7000f;
        float Crit(MaterialSpec bumper) =>
            Hv.CriticalDiameter(TestTargets.Whipple(bumper, Hv.Bumper, Hv.GapM, SampleMaterials.Aluminium, Hv.RearWall), 1, v);
        float al = Hv.CriticalDiameter(TestTargets.Whipple(Hv.Bumper, Hv.GapM, Hv.RearWall), 1, v);
        float alDerived = Crit(TestMaterials.Aluminium);
        float plastic = Crit(TestMaterials.Plastic);
        float steel = Crit(TestMaterials.Steel);
        output.WriteLine($"critical diameter at 7 km/s: Al preset {al:F2} mm, Al (Pulsar profile) {alDerived:F2}, plastic {plastic:F2}, stainless {steel:F2}");
        Assert.InRange(alDerived / al, 0.8, 1.25);
        Assert.True(plastic < alDerived, "a plastic bumper of the same thickness protects less");
        Assert.True(steel > plastic, "a denser, higher-melting bumper protects more than plastic");
    }

    [Fact]
    public void LayerStack_EqualsTheHandBuiltPlateStack_ForKineticAndHypervelocityShots()
    {
        var layers = new[]
        {
            new ArmourLayer(TestMaterials.Aluminium, 2f),
            new ArmourLayer(TestMaterials.Ceramic, 12f, 0.15f),
            new ArmourLayer(TestMaterials.ArmourSteel, 25f, 0.05f),
        };
        var byLayers = TestTargets.Layered(layers);
        var byHand = TestTargets.Stack(new[]
        {
            TargetPlate.Of(TestMaterials.Aluminium, 2f, 0f),
            TargetPlate.Of(TestMaterials.Ceramic, 12f, 2f / 1000f + 0.15f),
            TargetPlate.Of(TestMaterials.ArmourSteel, 25f, (2f / 1000f + 0.15f) + (12f / 1000f + 0.05f)), // depth of layer 1 + (t1 + gap2)
        });
        Assert.Equal(DamageSnapshot.ModelFingerprint(byHand), DamageSnapshot.ModelFingerprint(byLayers));
        foreach (var p in new[] { TestMaterials.Autocannon, Hv.AlSphere(4f, 7000f), WeaponPresets.RailgunAp })
            Assert.Equal(TestMaterials.Shoot(byHand, p).ToDeterministicBytes(), TestMaterials.Shoot(byLayers, p).ToDeterministicBytes());
    }

    [Fact]
    public void Robustness_MissingOrBadFields_NeverGiveNaNOrThrow()
    {
        var bad = new[]
        {
            new MaterialSpec("zeros", 0, 0, 0, 0, 0, 0, 0, 0, 0),
            new MaterialSpec("nan", double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN),
            new MaterialSpec("negative", -1, -5, -3, -100, -1e6, -1e6, -10, -1, -1),
            new MaterialSpec("inf", double.PositiveInfinity, double.PositiveInfinity, 1, double.PositiveInfinity, double.PositiveInfinity, 0, 0, 2, 2),
            new MaterialSpec("liquid", 810, 2010, 0.15, 225, 0, 0, 0) { HeatOfCombustionJKg = 43e6 },
            new MaterialSpec("loose contents", 1000, 800, 1, 1000, 0, 0, 0.1, 0.1),
            new MaterialSpec("huge", 1e7, 1e6, 1e4, 1e5, 1e12, 1e12, 1e5) { FractureStrain = -1, BulkSoundSpeedMs = double.NaN, YoungsModulusPa = 0 },
            new MaterialSpec(null!, 1, 1, 1, 1, 1, 1, 1),
        };
        foreach (var m in bad)
        {
            var d = m.Derived;
            var h = d.Hypervelocity;
            foreach (float x in new[] { d.RhaFactor, d.DensityKgM3, d.Brittleness, d.MultiHitLossPerHit, d.MultiHitFloor, d.ShatterSpeedScale,
                         d.RicochetShiftDeg, d.SpallCountScale, d.SpallPenetrationScale, d.MassEfficiency, d.FireVulnerability, d.HotGasThresholdScale,
                         d.VaporisationOnsetGPa, h.DensityKgM3, h.HugoniotC0KmS, h.HugoniotS, h.YieldMPa, h.BrinellHardness, h.BarSoundSpeedKmS,
                         h.MeltOnsetGPa, h.MeltCompleteGPa })
                Assert.True(float.IsFinite(x), $"{m.Key}: non-finite derived value");
            Assert.True(d.RhaFactor > 0 && d.DensityKgM3 > 0 && h.YieldMPa > 0 && h.BrinellHardness > 0 && h.BarSoundSpeedKmS > 0);
            foreach (var p in new[] { TestMaterials.Autocannon, Hv.AlSphere(3f, 7000f), WeaponPresets.Heat, WeaponPresets.Hesh })
            {
                var r = TestMaterials.Shoot(TestTargets.Stack(new[] { TargetPlate.Of(m, 20f, 0f), TargetPlate.Of(m, 20f, 0.2f) }), p);
                foreach (var e in r.Events)
                    Assert.True(float.IsFinite(e.EffectiveMm) && float.IsFinite(e.PenetrationMm) && float.IsFinite(e.VelocityAfter), $"{m.Key}: NaN in {e.Kind}");
            }
        }
    }

    [Fact]
    public void Determinism_SameResultTwiceAndAcrossThreads()
    {
        var spec = ShipPresets.All[0] with
        {
            Armour = ArmourSpec.Uniform(ZoneArmour.Layered(new ArmourLayer(TestMaterials.Aluminium, 3f),
                new ArmourLayer(TestMaterials.Ceramic, 20f, 0.2f), new ArmourLayer(TestMaterials.ArmourSteel, 30f, 0.05f))),
        };
        var ship = TestTargets.Build(spec);
        var shots = Enumerable.Range(0, 24).Select(i => new ShotRequest(WeaponPresets.All[i % WeaponPresets.All.Count], i * 15f, (i % 5) * 6f - 12f,
            new Vector3((i % 7 - 3) * 2f, 0, 0), (ulong)i)).ToArray();
        byte[] Run()
        {
            var st = new ShipDamageState(ship);
            var solver = new BallisticSolver3D { RecordBreaches = true };
            return shots.SelectMany(s => solver.Fire(ship, st, s).ToDeterministicBytes()).ToArray();
        }
        var a = Run();
        Assert.Equal(a, Run());
        var parallel = new byte[6][];
        Parallel.For(0, 6, new ParallelOptions { MaxDegreeOfParallelism = 6 }, i => parallel[i] = Run());
        foreach (var b in parallel) Assert.Equal(a, b);
    }

    [Fact]
    public void SerialisationAndRegistry_RoundTrip()
    {
        foreach (var (_, m) in TestMaterials.Six)
        {
            var withExtras = m with { FractureStrain = 0.2, HeatOfCombustionJKg = 1e6, ReflectivityFullNm = 400 };
            using var ms = new MemoryStream();
            using (var w = new BinaryWriter(ms, System.Text.Encoding.UTF8, true)) withExtras.WriteTo(w);
            ms.Position = 0;
            var back = MaterialSpec.ReadFrom(new BinaryReader(ms));
            Assert.Equal(withExtras, back);
            Assert.Equal(withExtras.ContentHash(), back.ContentHash());
        }
        var reg = MaterialRegistry.FromJson(
            "[{\"Key\":\"armor:plastic\",\"DensityKgM3\":1175,\"HeatCapacityJKgK\":1500,\"ThermalConductivityWmK\":0.2," +
            "\"MeltingPointK\":430,\"YieldStrengthPa\":50e6,\"TensileStrengthPa\":65e6,\"HardnessBrinell\":20,\"Reflectivity\":0.05}]");
        Assert.Equal(TestMaterials.Plastic, reg["armor:plastic"]);
        Assert.False(reg.TryGet("rha", out _)); // a registry starts empty: Core has no presets
        Assert.Equal(MaterialSpec.FromProfile("k", 1, 2, 3, 4, 5, 6, 7, 0.1, 0.2, 300, 500),
            new MaterialSpec("k", 1, 2, 3, 4, 5, 6, 7, 0.1, 0.2) { ReflectivityOnsetNm = 300, ReflectivityFullNm = 500 });
    }
}

/// <summary>Layered armour on a built ship, snapshots with materials, and gas / fire with module and fuel materials.</summary>
[Collection(HeavySimCollection.Name)]
public class MaterialShipTests(ITestOutputHelper output)
{
    private static readonly ArmourLayer[] Belt =
    {
        new(TestMaterials.Aluminium, 3f),
        new(TestMaterials.ArmourSteel, 90f, 0.3f),
    };

    private static ShipModel LayeredXerxes()
    {
        var x = ShipPresets.All.First(s => s.Id == "xerxes");
        return TestTargets.Build(x with { Armour = x.Armour with { Broadside = ZoneArmour.Layered(Belt) } });
    }

    [Fact]
    public void LayeredZone_BuildsABumperAndBelt_AndWorksForKineticAndHypervelocityShots()
    {
        var ship = LayeredXerxes();
        var plain = TestUtil.Ship("xerxes");
        var outer = ship.Plates.Where(p => p.Zone == ArmourZone.Broadside && p.Kind == PlateKind.Hull && p.LayerIndex == 0).ToList();
        var inner = ship.Plates.Where(p => p.LayerIndex == 1).ToList();
        Assert.Equal(outer.Count, inner.Count);
        Assert.All(outer, p => Assert.True(p.SpacedOuterLayer));
        Assert.All(inner, p => Assert.False(p.SpacedOuterLayer));
        // The belt sits 3 mm + 0.3 m behind the bumper, same orientation; the hull skin and earlier plate indices are unchanged.
        foreach (var (o, i) in outer.Zip(inner))
        {
            Assert.Equal(0.303f, Vector3.Dot(o.A - i.A, o.Normal), 3);
            Assert.Equal(o.Normal, i.Normal);
        }
        Assert.Equal(plain.HullVertices, ship.HullVertices);
        for (int k = 0; k < plain.Plates.Count; k++) Assert.Equal(plain.Plates[k].A, ship.Plates[k].A);

        // Kinetic: the autocannon round (92 mm RHA) goes through the bumper; the 90 mm armour-steel belt (≈107 mm RHA) stops it.
        var aim = new Vector3(0f, 0f, 0f);
        var kin = new BallisticSolver3D { RecordBreaches = true }.Fire(ship, new ShipDamageState(ship), new ShotRequest(WeaponPresets.AutocannonAp, 90f, 0f, aim, 3));
        var hits = kin.Events.Where(e => e.PlateIndex >= 0 && e.Kind is EventKind.Perforation or EventKind.NonPenetration or EventKind.Shatter).ToList();
        output.WriteLine(string.Join("\n", hits.Select(e => $"{e.Kind} {e.PlateName} eff {e.EffectiveMm:F0} pen {e.PenetrationMm:F0}")));
        Assert.Equal(EventKind.Perforation, hits[0].Kind);
        Assert.Equal(0, ship.Plates[hits[0].PlateIndex].LayerIndex);
        Assert.Equal(1, ship.Plates[hits[1].PlateIndex].LayerIndex);
        Assert.False(hits[1].Penetrated);
        // A bumper perforation opens no hole into the ship.
        Assert.DoesNotContain(kin.Breaches, b => b.PlateIndex >= 0 && ship.Plates[b.PlateIndex].SpacedOuterLayer);

        // Hypervelocity: a 4 mm aluminium sphere at 7 km/s breaks up on the bumper and the cloud attacks the belt.
        var hv = new BallisticSolver3D().Fire(ship, new ShipDamageState(ship), new ShotRequest(Hv.AlSphere(4f, 7000f), 90f, 0f, aim, 3));
        var cloud = Assert.Single(hv.DebrisClouds, c => c.Stage == 0);
        Assert.Equal(0, ship.Plates[cloud.PlateIndex].LayerIndex);
        Assert.Equal(1, ship.Plates[cloud.TargetPlateIndex].LayerIndex);
        Assert.Equal(DebrisCloudOutcome.Stopped, cloud.Outcome);
        Assert.Empty(hv.ModuleHits);
    }

    [Fact]
    public void Snapshot_DifferentMaterialsAreRefused_SameMaterialsRoundTripExactly()
    {
        var x = ShipPresets.All.First(s => s.Id == "xerxes");
        ShipModel Build(MaterialSpec m) => TestTargets.Build(x with { Armour = ArmourSpec.FromBelt(m, 45f) });
        var plastic = Build(TestMaterials.Plastic);
        var s = new DamageSession(plastic, true, null, 0);
        s.Fire(GasFireBenchmark.FuelTankShot(plastic, WeaponPresets.Aphe, 7), 0);
        s.Advance(0.5);
        var data = s.SaveSnapshot();

        // Same materials (a separately built, value-equal spec): loads and continues identically.
        var again = Build(TestMaterials.Plastic with { });
        Assert.Equal(DamageSnapshot.ModelFingerprint(plastic), DamageSnapshot.ModelFingerprint(again));
        Assert.True(DamageSession.TryLoadSnapshot(again, data, null, out var loaded, out string err), err);
        Assert.Equal(data, loaded!.SaveSnapshot());
        s.Advance(1); loaded.Advance(1);
        Assert.Equal(s.SaveSnapshot(), loaded.SaveSnapshot());

        // Different materials: refused.
        foreach (var other in new[] { Build(TestMaterials.CarbonFibre), Build(TestMaterials.Plastic with { HardnessBrinell = 21 }),
                     TestTargets.Build(x with { Armour = ArmourSpec.FromBelt(ArmourMaterial.Composite, 45f) }) })
        {
            Assert.False(DamageSession.TryLoadSnapshot(other, data, null, out _, out string why));
            Assert.Contains("different ship model", why);
        }
        // Module materials count too.
        var withModuleMat = TestTargets.Build(x with
        {
            Armour = ArmourSpec.FromBelt(TestMaterials.Plastic, 45f),
            Components = x.Components.Select(c => c with { Material = TestMaterials.Aluminium }).ToList(),
        });
        Assert.False(DamageSession.TryLoadSnapshot(withModuleMat, data, null, out _, out _));
        // Preset-only ships keep the fingerprint they had before materials existed (covered by the reference run).
        Assert.Equal(DamageSnapshot.ModelFingerprint(TestUtil.Ship("xerxes")),
            DamageSnapshot.ModelFingerprint(TestTargets.Build(x with { BulkheadSpec = SampleMaterials.StructuralSteel })));
    }

    /// <summary>A 400 kg pool fire next to a midship fuel tank (no shot, so module materials do not change the ballistics).</summary>
    private static (float HpLost, double Burned, double PeakT) PoolFire(Func<ComponentSpec, ComponentSpec> change, double seconds = 6)
    {
        var x = ShipPresets.All.First(s => s.Id == "xerxes");
        var ship = TestTargets.Build(x with { Components = x.Components.Select(change).ToList() });
        var s = new DamageSession(ship, true, null, 0);
        var g = s.Gas!;
        var space = g.SpaceBlock(2);
        var target = ship.Modules.First(m => m.Compartment == Compartment.Midship && m.Category == ComponentCategory.FuelTank);
        var c = target.Box.Center;
        var pos = new Vector3(c.X, c.Y > 0 ? target.Box.Max.Y + 0.2f : target.Box.Min.Y - 0.2f, c.Z);
        g.AddFuel(space, 400);
        g.Refine(space, pos, 1.2f);
        g.Ignite(space, pos, 0.6f);
        double peak = 0;
        int n = (int)Math.Round(seconds / g.Config.Dt);
        for (int i = 0; i < n; i++)
        {
            s.Step();
            if (space.Patch is { } patch)
                foreach (var cell in patch.CellSpan) peak = Math.Max(peak, cell.T);
        }
        float lost = 0;
        for (int i = 0; i < ship.Modules.Count; i++) lost += s.State.MaxHp[i] - s.State.Hp[i];
        return (lost, GasUnits.ToKg(g.Ledger.BurnedFuel), peak);
    }

    [Fact]
    public void Fire_ModuleMaterialAndFuel_ChangeBurnAndHeatInTheExpectedDirection()
    {
        var none = PoolFire(c => c);
        var plastic = PoolFire(c => c with { Material = TestMaterials.Plastic });
        var ceramic = PoolFire(c => c with { Material = TestMaterials.Ceramic });
        output.WriteLine($"HP lost to fire: built-in {none.HpLost:F2}, plastic modules {plastic.HpLost:F2}, ceramic modules {ceramic.HpLost:F2}");
        Assert.True(none.HpLost > 0);
        Assert.True(plastic.HpLost > none.HpLost * 1.5f);
        Assert.True(ceramic.HpLost < none.HpLost);
        Assert.Equal(none.Burned, plastic.Burned); // module material changes damage, not the fire itself

        // Fuel: kerosene-like contents with the config's own numbers change nothing; a fuel that needs more heat to light
        // than the ignition kernel gives never catches; a more energetic fuel burns hotter.
        static ComponentSpec Fuel(ComponentSpec c, MaterialSpec f) => c.Category == ComponentCategory.FuelTank ? c with { Contents = f } : c;
        var kero = new MaterialSpec("kerosene", 800, 2010, 0.15, 225, 0, 0, 0)
            { HeatOfCombustionJKg = 43e6, IgnitionTemperatureK = 600, StoichO2PerKg = 3.4 };
        var same = PoolFire(c => Fuel(c, kero));
        Assert.Equal(none, same);
        var hard = PoolFire(c => Fuel(c, kero with { Key = "hard to light", IgnitionTemperatureK = 1500 }));
        var hot = PoolFire(c => Fuel(c, kero with { Key = "energetic", HeatOfCombustionJKg = 120e6 }));
        output.WriteLine($"burned kg: kerosene {none.Burned:F2}, hard to light {hard.Burned:F2}, energetic {hot.Burned:F2}; peak K {none.PeakT:F0} / {hot.PeakT:F0}");
        Assert.True(none.Burned > 0);
        Assert.Equal(0, hard.Burned);
        Assert.True(hot.PeakT > none.PeakT);
        Assert.True(hot.HpLost > none.HpLost);
    }
}

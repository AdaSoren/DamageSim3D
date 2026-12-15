using System.Numerics;
using DamageSim3D.Core.Ballistics;
using DamageSim3D.Core.Model;
using Xunit.Abstractions;

namespace DamageSim3D.Tests;

/// <summary>Helpers: aluminium spheres fired at plate stacks, and the sim's critical diameter by bisection.</summary>
internal static class Hv
{
    /// <summary>Standard Whipple used throughout: 1.6 mm Al bumper, 10 cm gap, 3.2 mm Al 6061-T6 rear wall.</summary>
    public const float Bumper = 1.6f, GapM = 0.10f, RearWall = 3.2f;

    public static ProjectileSpec AlSphere(float dMm, float vMs) =>
        new($"Al sphere {dMm:F2} mm", WarheadType.AP, dMm, 2700f * MathF.PI / 6f * MathF.Pow(dMm / 1000f, 3), vMs,
            LengthCalibres: 2f / 3f, Material: ProjectileMaterial.Aluminium);

    public static HitReplay3D Shoot(ShipModel target, ProjectileSpec p, ulong seed = 1, float angleDeg = 0f, bool hv = true)
    {
        var solver = new BallisticSolver3D { HypervelocityBreakup = hv };
        return solver.Fire(target, new ShipDamageState(target), new ShotRequest(p, angleDeg, 0f, Vector3.Zero, seed));
    }

    /// <summary>True when the stack plate <paramref name="stackIndex"/> was perforated by anything (slug, fragment or cloud).</summary>
    public static bool Perforated(HitReplay3D r, int stackIndex) =>
        r.Events.Any(e => e.Penetrated && e.PlateIndex >= 0 && PlateTargets.StackIndexOf(e.PlateIndex) == stackIndex &&
                          e.Kind is EventKind.Perforation or EventKind.Exit);

    /// <summary>Smallest sphere diameter (mm) that perforates plate <paramref name="stackIndex"/>, by bisection.</summary>
    public static float CriticalDiameter(ShipModel target, int stackIndex, float vMs, float lo = 0.2f, float hi = 40f, float angleDeg = 0f, bool hv = true)
    {
        if (Perforated(Shoot(target, AlSphere(lo, vMs), angleDeg: angleDeg, hv: hv), stackIndex)) return lo;
        if (!Perforated(Shoot(target, AlSphere(hi, vMs), angleDeg: angleDeg, hv: hv), stackIndex)) return float.PositiveInfinity;
        for (int i = 0; i < 30; i++)
        {
            float mid = 0.5f * (lo + hi);
            if (Perforated(Shoot(target, AlSphere(mid, vMs), angleDeg: angleDeg, hv: hv), stackIndex)) hi = mid; else lo = mid;
        }
        return hi;
    }

    public static double Ble(float vMs, float angleDeg = 0f) =>
        WhippleBle.CriticalDiameterMm(vMs, angleDeg, Bumper, RearWall, GapM);
}

public class WhippleBleTests
{
    [Fact]
    public void Ble_IsContinuousAtRegimeBoundaries()
    {
        foreach (double v in new[] { 3.0, 7.0 })
        {
            double below = WhippleBle.CriticalDiameterCm(v - 1e-6, 0, 0.16, 0.32, 10);
            double above = WhippleBle.CriticalDiameterCm(v + 1e-6, 0, 0.16, 0.32, 10);
            // The published shatter-regime constants (1.248, 1.071) are rounded, so the joins match to ~0.1%.
            Assert.InRange(Math.Abs(below - above) / below, 0.0, 1e-3);
        }
        Assert.Equal(DebrisRegime.Ballistic, WhippleBle.Regime(2.9));
        Assert.Equal(DebrisRegime.Shatter, WhippleBle.Regime(5));
        Assert.Equal(DebrisRegime.Melt, WhippleBle.Regime(7.5));
    }

    [Fact]
    public void Ble_StandardWhipple_At7kms_IsAboutSixMillimetres()
    {
        // Hand evaluation: 3.918·0.32^(2/3)·2.7^(-1/3)·2.7^(-1/9)·7^(-2/3)·10^(1/3)·(40/70)^(1/3) = 0.576 cm.
        double d = WhippleBle.CriticalDiameterCm(7, 0, 0.16, 0.32, 10, 40, 2.7, 2.7);
        Assert.InRange(d, 0.57, 0.582);
        Assert.Equal(d * 10, WhippleBle.CriticalDiameterMm(7000, 0, 1.6, 3.2, 0.1, 40 * 6.894757), 6);
        Assert.True(WhippleBle.MinimumBumperCm(0.576, 10) <= 0.16);
    }
}

public class HypervelocityModelTests
{
    [Fact]
    public void Blend_IsZeroBelow2_5_OneAbove3_5_AndSmooth()
    {
        Assert.Equal(0f, HypervelocityModel.BlendWeight(2499f));
        Assert.Equal(1f, HypervelocityModel.BlendWeight(3501f));
        float prev = 0f;
        for (float v = 2500f; v <= 3500f; v += 10f)
        {
            float w = HypervelocityModel.BlendWeight(v);
            Assert.InRange(w - prev, 0f, 0.02f);
            prev = w;
        }
    }

    [Fact]
    public void Breakup_IsContinuousAcrossTheBlend()
    {
        var p = SampleMaterials.Resolve(Hv.AlSphere(4f, 3000f));
        float full = HypervelocityModel.Breakup(p with { VelocityMs = 3600f }, 3600f, 1f, SampleMaterials.Table(ArmourMaterial.Aluminium).Hypervelocity, 1.6f, 3564f).KineticEnergyJ;
        float prevF = 0f, prevE = 0f;
        for (float v = 2400f; v <= 3600f; v += 5f)
        {
            var b = HypervelocityModel.Breakup(p with { VelocityMs = v }, v, 1f, SampleMaterials.Table(ArmourMaterial.Aluminium).Hypervelocity, 1.6f, v * 0.99f);
            Assert.InRange(MathF.Abs(b.FragmentedFraction - prevF), 0f, 0.02f);
            Assert.InRange(MathF.Abs(b.KineticEnergyJ - prevE), 0f, 0.01f * full);
            prevF = b.FragmentedFraction; prevE = b.KineticEnergyJ;
        }
    }

    [Fact]
    public void AlOnAl_ShockPressure_MatchesHandImpedanceMatch()
    {
        var al = SampleMaterials.Table(ArmourMaterial.Aluminium).Hypervelocity;
        var (p, up) = HypervelocityModel.ShockState(al, al, 7f);
        // Symmetric impact: u_p = V/2 = 3.5 km/s, U_s = 5.35 + 1.34·3.5 = 10.04 km/s, P = 2.7·10.04·3.5 ≈ 94.9 GPa.
        Assert.Equal(3.5f, up, 2);
        Assert.InRange(p, 94f, 96f);
    }

    [Fact]
    public void Regimes_FollowSpeed_ForAlOnAl()
    {
        DebrisRegime At(float v) => HypervelocityModel.Breakup(SampleMaterials.Resolve(Hv.AlSphere(5f, v)), v, 1f, SampleMaterials.Table(ArmourMaterial.Aluminium).Hypervelocity, 1.6f, v).Regime;
        Assert.Equal(DebrisRegime.Ballistic, At(2800f));
        Assert.Equal(DebrisRegime.Shatter, At(4500f));
        Assert.Equal(DebrisRegime.Melt, At(7500f));
    }

    [Fact]
    public void ThinBumper_FragmentsLessThanAdequateBumper()
    {
        var p = SampleMaterials.Resolve(Hv.AlSphere(10f, 7000f));
        var thin = HypervelocityModel.Breakup(p, 7000f, 1f, SampleMaterials.Table(ArmourMaterial.Aluminium).Hypervelocity, 0.5f, 7000f);   // t/d = 0.05
        var adequate = HypervelocityModel.Breakup(p, 7000f, 1f, SampleMaterials.Table(ArmourMaterial.Aluminium).Hypervelocity, 2.5f, 7000f); // t/d = 0.25
        Assert.True(thin.FragmentedFraction < 0.5f);
        Assert.Equal(1f, adequate.FragmentedFraction, 3);
    }

    [Fact]
    public void AluminiumProjectileMaterial_HasPhysicalProperties()
    {
        var p = SampleMaterials.Resolve(Hv.AlSphere(5f, 7000f));
        Assert.Equal(2700f, p.DensityKgM3);
        Assert.True(p.DeMarreK > 2400f);
        Assert.True(p.PenetrationAt(7000f) > 0f);
        var al = SampleMaterials.Table(ArmourMaterial.Aluminium).Hypervelocity;
        Assert.InRange(al.YieldMPa, 270f, 360f);
        Assert.Equal(SampleMaterials.Table(ArmourMaterial.Aluminium).DensityKgM3, al.DensityKgM3);
    }
}

public class WhippleShieldSimTests(ITestOutputHelper output)
{
    private static readonly ShipModel Whipple = TestTargets.Whipple(Hv.Bumper, Hv.GapM, Hv.RearWall);

    private void Check(float vMs, double tolerance)
    {
        float sim = Hv.CriticalDiameter(Whipple, 1, vMs);
        double ble = Hv.Ble(vMs);
        double err = (sim - ble) / ble;
        output.WriteLine($"V = {vMs / 1000f:F1} km/s: sim d_c = {sim:F2} mm, BLE d_c = {ble:F2} mm, error {err * 100:+0.0;-0.0}%");
        Assert.InRange(err, -tolerance, tolerance);
    }

    [Fact]
    public void CriticalDiameter_At7kms_WithinTwentyPercentOfChristiansen() => Check(7000f, 0.20);

    [Theory]
    [InlineData(4000f)]
    [InlineData(5000f)]
    [InlineData(6000f)]
    public void CriticalDiameter_InShatterRegime_WithinThirtyPercent(float v) => Check(v, 0.30);

    [Theory]
    [InlineData(8000f)]
    [InlineData(10000f)]
    public void CriticalDiameter_AboveSevenKms_WithinThirtyPercent(float v) => Check(v, 0.30);

    [Fact]
    public void Whipple_StopsWhatPerforatesTheSameMetalAsOneSolidPlate()
    {
        var solid = TestTargets.Stack(new[] { new TargetPlate(ArmourMaterial.Aluminium, Hv.Bumper + Hv.RearWall, 0f) });
        float dSolid = Hv.CriticalDiameter(solid, 0, 7000f);
        float dWhipple = Hv.CriticalDiameter(Whipple, 1, 7000f);
        output.WriteLine($"7 km/s, 4.8 mm of Al: solid plate d_c = {dSolid:F2} mm, Whipple d_c = {dWhipple:F2} mm " +
                         $"(×{dWhipple / dSolid:F1} diameter, ×{MathF.Pow(dWhipple / dSolid, 3):F0} mass)");
        Assert.True(dWhipple > 2.5f * dSolid);

        // A 4 mm sphere at 7 km/s: holes the solid plate, but the Whipple's rear wall holds.
        var p = Hv.AlSphere(4f, 7000f);
        Assert.True(Hv.Perforated(Hv.Shoot(solid, p), 0));
        var w = Hv.Shoot(Whipple, p);
        Assert.True(Hv.Perforated(w, 0));
        Assert.False(Hv.Perforated(w, 1));
    }

    [Fact]
    public void Bumper_BreaksProjectileIntoRecordedDebrisCloud()
    {
        var r = Hv.Shoot(Whipple, Hv.AlSphere(5f, 7000f));
        var c = Assert.Single(r.DebrisClouds);
        Assert.Equal(0, c.Stage);
        Assert.Equal(DebrisRegime.Melt, c.Regime);
        Assert.Equal(0, PlateTargets.StackIndexOf(c.PlateIndex));
        Assert.Equal(1, PlateTargets.StackIndexOf(c.TargetPlateIndex));
        Assert.Equal(Hv.GapM, c.StandOffM, 3);
        Assert.InRange(c.HalfAngleDeg, 10f, 50f);
        Assert.True(c.TotalMassKg > c.ProjectileMassKg, "bumper debris joins the cloud");
        Assert.Equal(Hv.AlSphere(5f, 7000f).MassKg, c.ProjectileMassKg, 6);
        Assert.InRange(c.MeanSpeedMs, 3000f, 7000f);
        Assert.True(c.MaxSpeedMs >= c.MeanSpeedMs);
        Assert.True(c.LoadRadiusM > c.StandOffM * 0.15f);
        Assert.Contains(r.Events, e => e.Kind == EventKind.DebrisCloud);
        var tracks = r.Segments.Where(s => s.Kind == SegmentKind.DebrisCloud).ToList();
        Assert.True(tracks.Count >= 8);
        float cosMax = MathF.Cos((c.HalfAngleDeg + 0.5f) * MathF.PI / 180f);
        Assert.All(tracks, s => Assert.True(Vector3.Dot(Vector3.Normalize(s.End - s.Start), c.Axis) >= cosMax));
        // No intact slug continues behind the bumper.
        Assert.DoesNotContain(r.Segments, s => s.Kind == SegmentKind.Shell && s.End.X < -0.02f);

        var shatter = Assert.Single(Hv.Shoot(Whipple, Hv.AlSphere(3f, 5000f)).DebrisClouds);
        Assert.Equal(DebrisRegime.Shatter, shatter.Regime);
        Assert.True(shatter.FragmentCount > 1);
        Assert.True(shatter.HalfAngleDeg < c.HalfAngleDeg + 15f);
    }

    [Fact]
    public void InadequateBumper_LetsALargeResidualFragmentThrough()
    {
        // t_b/d = 0.04: far below the ~0.2 fragmentation threshold; most of the sphere survives as a slug.
        var thin = TestTargets.Whipple(0.2f, Hv.GapM, Hv.RearWall);
        var r = Hv.Shoot(thin, Hv.AlSphere(5f, 7000f));
        Assert.True(Hv.Perforated(r, 1));
        Assert.True(Hv.Perforated(Hv.Shoot(Whipple, Hv.AlSphere(5f, 7000f), hv: false), 1),
            "with the hypervelocity model off the intact slug walks through the Whipple too");
    }

    [Fact]
    public void SameSeed_SameReplay_DifferentSeed_DifferentTracks()
    {
        var p = Hv.AlSphere(5f, 7000f);
        Assert.Equal(Hv.Shoot(Whipple, p, 3).ToDeterministicBytes(), Hv.Shoot(Whipple, p, 3).ToDeterministicBytes());
        Assert.NotEqual(Hv.Shoot(Whipple, p, 3).ToDeterministicBytes(), Hv.Shoot(Whipple, p, 4).ToDeterministicBytes());
    }

    [Fact]
    public void Report_ObliqueAndBallisticPoints()
    {
        // Documentation only (numbers go to docs/hypervelocity.md); loose sanity bounds.
        foreach (var (v, a) in new[] { (3000f, 0f), (7000f, 45f) })
        {
            float sim = Hv.CriticalDiameter(Whipple, 1, v, angleDeg: a);
            double ble = Hv.Ble(v, a);
            output.WriteLine($"V = {v / 1000f:F1} km/s, θ = {a:F0}°: sim d_c = {sim:F2} mm, BLE d_c = {ble:F2} mm, ratio {sim / ble:F2}");
            Assert.InRange(sim / ble, 0.3, 3.0);
        }
    }
}

public class HypervelocityShipTests
{
    [Fact]
    public void RailgunOnShip_FormsDebrisCloud_AndIsDeterministic()
    {
        var ship = TestUtil.Ship("xerxes");
        var a = TestUtil.Fire(ship, WeaponPresets.RailgunAp, 90f, 0f, Vector3.Zero, seed: 9);
        var b = TestUtil.Fire(ship, WeaponPresets.RailgunAp, 90f, 0f, Vector3.Zero, seed: 9);
        Assert.Equal(a.ToDeterministicBytes(), b.ToDeterministicBytes());
        Assert.NotEmpty(a.DebrisClouds);
        Assert.Contains(a.Segments, s => s.Kind == SegmentKind.DebrisCloud);
        Assert.Contains(a.ModuleHits, h => h.Source == SegmentKind.DebrisCloud);
    }

    [Fact]
    public void BelowBlendSpeed_NoDebrisCloud_AndToggleOffMatchesClassic()
    {
        var ship = TestUtil.Ship("xerxes");
        var slow = WeaponPresets.RailgunAp with { VelocityMs = 2400f };
        var r = TestUtil.Fire(ship, slow, 90f, 0f, Vector3.Zero);
        Assert.Empty(r.DebrisClouds);
        Assert.DoesNotContain(r.Events, e => e.Kind == EventKind.DebrisCloud);
        var off = new BallisticSolver3D { HypervelocityBreakup = false }
            .Fire(ship, new ShipDamageState(ship), new ShotRequest(slow, 90f, 0f, Vector3.Zero, 1));
        Assert.Equal(r.ToDeterministicBytes(), off.ToDeterministicBytes());
    }
}

using DamageSim3D.Core.Planet;
using Xunit.Abstractions;

namespace DamageSim3D.Tests;

/// <summary>ImpactorSpec.Penetrator (elongated impactors): closed-form tests (fast). See docs/impactor-heading-airburst.md.</summary>
public class ImpactorRodTests(ITestOutputHelper output)
{
    /// <summary>The reference rod of the request: tungsten, 0.3 m across, 7.3 m long, 10 t, 10.5 km/s at the ground.</summary>
    internal static ImpactorSpec ReferenceRod(double angleDeg = 90, double yawDeg = 0) => ImpactorSpec.Rod(10_000, 7.3, 0.3, 10_500, angleDeg, yawDeg);

    /// <summary>The sphere of the same mass, speed and density.</summary>
    internal static ImpactorSpec SameSphere(double angleDeg = 90) => ReferenceRod(angleDeg) with { Penetrator = null };

    [Fact]
    public void NoPenetrator_LeavesClosedFormResultsUnchanged_BitForBit()
    {
        Assert.Equal(ImpactorHeadingAirBurstTests.ClosedFormGolden,
            ImpactorHeadingAirBurstTests.Hash(ImpactorHeadingAirBurstTests.ClosedFormFingerprint(i => i with { Penetrator = null })));
        var fx = new ImpactEffects(ImpactorSpec.Reference(45));
        Assert.Null(fx.Penetration);
        Assert.Equal(fx.EnergyJ, fx.AirCoupledEnergyJ);
    }

    [Fact]
    public void ShortOrBroadsideRod_IsExactlyTheSphere()
    {
        var sphere = new ImpactEffects(SameSphere());
        foreach (var imp in new[]
                 {
                     ImpactorSpec.Rod(10_000, 1.0, 1.0, 10_500, 90),        // L/D = 1
                     ReferenceRod(yawDeg: 90),                              // broadside
                     ReferenceRod(yawDeg: 30),                              // at the yaw limit
                 })
        {
            var fx = new ImpactEffects(imp);
            Assert.NotNull(fx.Penetration);
            Assert.Equal(0, fx.Penetration!.RodWeight);
            Assert.Equal(1, fx.Penetration.CraterFactor);
            Assert.Equal(1, fx.Penetration.SeismicEnergyFactor);
            Assert.Equal(1, fx.Penetration.AirCoupledFactor);
        }
        // The broadside reference rod has the same mass, radius and speed as the sphere: identical numbers.
        var broad = new ImpactEffects(ReferenceRod(yawDeg: 90));
        Assert.Equal(sphere.TransientCraterDiameterM, broad.TransientCraterDiameterM);
        Assert.Equal(sphere.SeismicMagnitude, broad.SeismicMagnitude);
        Assert.Equal(sphere.SurfaceBurstOverpressurePa(500), broad.SurfaceBurstOverpressurePa(500));
        Assert.Equal(sphere.SurfaceThermalExposure(500), broad.SurfaceThermalExposure(500));
    }

    [Fact]
    public void Tate_IsTheHydrodynamicLimit_WhenStrengthsBalance_AndZeroWhenTooSlow()
    {
        double p = ImpactEffects.TatePenetrationM(7.3, 19_300, 2_500, 10_500, 0, 0);
        Assert.Equal(7.3 * Math.Sqrt(19_300 / 2_500.0), p, 6);
        // Equal densities: L.
        Assert.Equal(2.0, ImpactEffects.TatePenetrationM(2, 2_500, 2_500, 5_000, 0, 0), 6);
        // Strong target, slow rod: the target does not yield, the rigid-body depth is small.
        double slow = ImpactEffects.TatePenetrationM(7.3, 19_300, 2_500, 85, 1e9, 1.5e9);
        Assert.InRange(slow, 0.3, 1.0);   // rigid-body (Poncelet) depth, about 0.5 m
        // Hypervelocity with the default strengths is within 1 % of the limit.
        double hv = ImpactEffects.TatePenetrationM(7.3, 19_300, 2_500, 10_500, 1e9, 1.5e9);
        Assert.InRange(hv / p, 0.99, 1.01);
    }

    [Fact]
    public void BadInputs_Throw()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new PenetratorSpec(0, 0.3));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PenetratorSpec(7.3, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PenetratorSpec(double.NaN, 0.3));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PenetratorSpec(7.3, double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PenetratorSpec(7.3, 0.3) { YawDeg = 91 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new PenetratorSpec(7.3, 0.3) { YawDeg = -1 });
        Assert.Throws<ArgumentOutOfRangeException>(() => PenetratorSpec.FromLengthAndRatio(7.3, 0));
        Assert.Equal(0.3, PenetratorSpec.FromLengthAndRatio(7.3, 7.3 / 0.3).DiameterM, 12);
    }

    [Fact]
    public void ReferenceRod_DigsIn_BiggerCraterAndShaking_LessBlastAndHeat()
    {
        var rodI = ReferenceRod();
        Assert.InRange(rodI.DensityKgM3, 19_300, 19_450);   // 10 t in 0.516 m³
        var rod = new ImpactEffects(rodI);
        var sph = new ImpactEffects(SameSphere());
        var pr = rod.Penetration!;
        Assert.Equal(1, pr.RodWeight);
        Assert.InRange(pr.PenetrationDepthM, 19, 22);       // ≈ 7.3 √(19.4/2.5) = 20.3 m
        Assert.True(rod.TransientCraterDiameterM > 1.2 * sph.TransientCraterDiameterM);
        Assert.True(rod.TransientCraterDepthM > sph.TransientCraterDepthM);
        Assert.True(rod.SeismicMagnitude > sph.SeismicMagnitude);
        Assert.True(rod.SurfaceBurstOverpressurePa(1000) < sph.SurfaceBurstOverpressurePa(1000));
        Assert.True(rod.SurfaceThermalExposure(300) < sph.SurfaceThermalExposure(300));
        Assert.True(rod.EjectaThicknessM(500) > sph.EjectaThicknessM(500));
        Assert.Contains("rod 7.3 m", ColonyImpactContext.ClosedForm(rodI).Source);

        // Oblique (45°): shallower, so less change; still bigger than the sphere.
        var rod45 = new ImpactEffects(ReferenceRod(45));
        Assert.True(rod45.Penetration!.PenetrationDepthM < pr.PenetrationDepthM);
        Assert.True(rod45.TransientCraterDiameterM > new ImpactEffects(SameSphere(45)).TransientCraterDiameterM);

        // Yaw between the limits blends.
        var yawed = new ImpactEffects(ReferenceRod(yawDeg: 15));
        Assert.InRange(yawed.Penetration!.RodWeight, 0.5, 0.7);
        Assert.InRange(yawed.TransientCraterDiameterM, sph.TransientCraterDiameterM, rod.TransientCraterDiameterM);

        // With an air burst the remnant keeps its diameter and loses length.
        var half = rodI with { AirBurst = AirBurstSpec.WithFraction(0, 0.5) };
        Assert.Equal(7.3 * 0.5, half.GroundRemnant()!.Penetrator!.LengthM, 9);
        Assert.Equal(rodI.DensityKgM3, half.GroundRemnant()!.DensityKgM3, 6);

        // Options are the caller's: no crater gain when the curve is flat.
        var flat = new ImpactEffects(rodI, options: ImpactEffectOptions.Default with { DepthOfBurstMaxCraterFactor = 1 });
        Assert.InRange(flat.TransientCraterDiameterM / sph.TransientCraterDiameterM, 0.99, 1.0 + 1e-12);
    }

    [Fact]
    public void Examples_ForTheReport()
    {
        foreach (double angle in new[] { 90.0, 45 })
        {
            foreach (var (name, imp) in new[] { ("rod", ReferenceRod(angle)), ("sphere", SameSphere(angle)) })
            {
                var ctx = ColonyImpactContext.ClosedForm(imp, 0, 0);
                var fx = ctx.Effects;
                var p = fx.Penetration;
                output.WriteLine($"{name} at {angle}°: E {fx.EnergyJ:G3} J ({fx.EnergyJ / 4.184e9:F0} t TNT), density {imp.DensityKgM3:F0}, " +
                                 $"D_tc {fx.TransientCraterDiameterM:F1} m, depth {fx.TransientCraterDepthM:F1} m, crater radius used {ctx.CraterRadiusM:F1} m, " +
                                 $"M {fx.SeismicMagnitude:F2}, air-coupled {fx.AirCoupledEnergyJ / fx.EnergyJ:P0}" +
                                 (p is null ? "" : $", path {p.PenetrationPathM:F1} m, depth {p.PenetrationDepthM:F1} m, coupling {p.CouplingDepthM:F1} m (λ {p.ScaledDepth:F3} vs {p.SphereScaledDepth:F3}), crater × {p.CraterFactor:F3}, seismic E × {p.SeismicEnergyFactor:F2}"));
                foreach (double m in new[] { 0.0, 100, 250, 500, 1000, 2000 })
                {
                    var r = ColonyDamageModel.Evaluate(ctx, ColonyPresets.Make("outpost", "o").PlaceAt(m, 0));
                    output.WriteLine($"  outpost at {m} m: destroyed {r.StructuresDestroyedFraction:P1}, damaged {r.StructuresDamagedFraction:P1}, killed {r.CasualtyFraction:P1}, " +
                                     $"cause {r.MainCause}, {r.Exposure.OverpressurePa / 1000:G4} kPa, ejecta {r.Exposure.EjectaThicknessM:G3} m, Mercalli {r.Exposure.Mercalli:F1}, crater share {r.Exposure.CraterShare:P0}");
                }
            }
        }
    }
}

using System.Diagnostics;
using System.Globalization;
using DamageSim3D.Core.Bodies;
using DamageSim3D.Core.Planet;
using Xunit.Abstractions;

namespace DamageSim3D.Tests;

/// <summary>Body scene 2: the Earth impact slice (GroundImpact). Closed form, fast.</summary>
public class GroundImpactTests(ITestOutputHelper output)
{
    /// <summary>A 300 m stony body (3,000 kg/m³, test input) at 17 km/s, 45°.</summary>
    internal static ImpactorSpec Stony300(double angle = 45)
    {
        double r = 150, rho = 3000;
        return new ImpactorSpec(rho * 4.0 / 3 * Math.PI * r * r * r, r, 17_000, angle);
    }

    private void Print(string name, GroundImpactResult g)
        => output.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"{name}: E {g.EnergyMt:G4} Mt; transient D {g.TransientDiameterM:F0} m, depth {g.TransientDepthM:F0} m; final D {g.FinalDiameterM:F0} m, depth {g.FinalDepthM:F0} m " +
            $"({(g.IsComplex ? "complex" : "simple")}), rim {g.RimHeightM:F1} m, fallback {g.FallbackThicknessM:F0} m, melt {g.MeltVolumeM3 / 1e9:G3} km³ ({g.MeltThicknessM:F0} m at the centre); " +
            $"ejecta {g.EjectaVolumeM3 / 1e9:G3} km³ = {g.EjectaMassKg:G3} kg, blanket to {g.ContinuousBlanketRadiusM / 1000:F1} km, 1 m at {g.EjectaOneMetreRadiusM / 1000:F1} km, " +
            $"10 cm at {g.EjectaTenCentimetreRadiusM / 1000:F1} km, 1 cm at {g.EjectaOneCentimetreRadiusM / 1000:F1} km, 1 mm at {g.EjectaOneMillimetreRadiusM / 1000:F1} km; " +
            $"fireball {g.Effects.FireballRadiusM / 1000:F1} km, valid {g.Validity.IsValid}"));

    [Fact]
    public void Examples_ForTheReport()
    {
        var target = GroundTargetSpec.EarthLike(2500);
        Print("300 m stony at 17 km/s, 45°, rock 2,500", GroundImpact.Resolve(Stony300(), target));
        Print("300 m stony at 17 km/s, 90°, rock 2,500", GroundImpact.Resolve(Stony300(90), target));
        Print("300 m stony at 17 km/s, 45°, under 1 km of water", GroundImpact.Resolve(Stony300(), target with { WaterDepthM = 1000 }));
        Print("reference asteroid, 45°", GroundImpact.Resolve(ImpactorSpec.Reference(45), target));
        Print("50 m iron (7,800) at 12 km/s, 60°", GroundImpact.Resolve(new ImpactorSpec(7800 * 4.0 / 3 * Math.PI * 25 * 25 * 25, 25, 12_000, 60), target));
        var g = GroundImpact.Resolve(Stony300(), target);
        foreach (var p in g.Profile(13))
            output.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"  r {p.RadiusM,7:F0} m: surface {p.SurfaceM,8:F1}, ejecta {p.EjectaThicknessM,6:F1}, fallback {p.FallbackThicknessM,6:F1}, melt {p.MeltThicknessM,5:F1}, bedrock top {p.BedrockTopM,8:F1}"));
    }

    [Fact]
    public void DefaultTarget_MatchesTheColonyModelsCollinsCrater()
    {
        foreach (var imp in new[] { Stony300(), Stony300(90), ImpactorSpec.Reference(45), ImpactorSpec.Reference(30) })
        {
            var fx = new ImpactEffects(imp);
            var g = GroundImpact.Resolve(imp, GroundTargetSpec.EarthLike(ImpactEffectConstants.TargetRockDensity));
            Assert.Equal(fx.TransientCraterDiameterM, g.TransientDiameterM, 9);
            Assert.Equal(ImpactEffects.CollinsFinalCraterDiameterM(fx.TransientCraterDiameterM), g.FinalDiameterM, 9);
            Assert.Equal(fx.EjectaAmplitudeM4, g.EjectaAmplitudeM4, 0);
            Assert.Equal(fx.TransientCraterDepthM, g.TransientDepthM, 9);
            Assert.Equal(fx.EnergyJ, g.EnergyJ);
        }
        // The reference asteroid against the documented Collins numbers: 10.4 / 14.2 km transient / final on rock.
        var r = GroundImpact.Resolve(ImpactorSpec.Reference(45), GroundTargetSpec.EarthLike(2500));
        Assert.InRange(r.TransientDiameterM, 10_300, 10_500);
        Assert.InRange(r.FinalDiameterM, 14_100, 14_300);
    }

    [Fact]
    public void Collins_SimpleCrater_FormulasHold()
    {
        // A 30 m stony body: a simple crater.
        var imp = new ImpactorSpec(3000 * 4.0 / 3 * Math.PI * 15 * 15 * 15, 15, 17_000, 45);
        var g = GroundImpact.Resolve(imp, GroundTargetSpec.EarthLike(2500));
        Assert.False(g.IsComplex);
        double dtc = g.TransientDiameterM, dfr = g.FinalDiameterM, dt = dtc / (2 * Math.Sqrt(2));
        Assert.Equal(1.25 * dtc, dfr, 9);
        double h = 0.07 * Math.Pow(dtc, 4) / Math.Pow(dfr, 3);
        Assert.Equal(h, g.RimHeightM, 6);
        Assert.Equal(g.EjectaThicknessAt(g.FinalRadiusM), h, h * 0.025);   // the ejecta law at the rim is within 2 %
        double tbr = 2.8 * 0.032 * dfr * dfr * dfr * (dt + h) / (dt * dfr * dfr);
        Assert.Equal(tbr, g.FallbackThicknessM, 6);
        Assert.Equal(dt + h - tbr, g.FinalDepthM, 6);
        Assert.Equal(8.9e-12 * g.EnergyJ * Math.Sin(Math.PI / 4), g.MeltVolumeM3, 3);
        // Profile: centre at the floor, continuous at the rim, the ejecta law outside.
        var c = g.ProfileAt(0);
        Assert.Equal(g.RimHeightM - g.FinalDepthM, c.SurfaceM, 9);
        Assert.Equal(g.FallbackThicknessM, c.FallbackThicknessM + c.MeltThicknessM, 9);
        Assert.Equal(g.RimHeightM, g.ProfileAt(g.FinalRadiusM * (1 - 1e-9)).SurfaceM, 4);
        Assert.Equal(g.EjectaThicknessAt(g.FinalRadiusM), g.ProfileAt(g.FinalRadiusM).SurfaceM, 9);
        Assert.Equal(g.EjectaAmplitudeM4 / Math.Pow(3 * g.FinalRadiusM, 3), g.ProfileAt(3 * g.FinalRadiusM).EjectaThicknessM, 9);
    }

    [Fact]
    public void Ejecta_VolumeAndRanges_AreConsistent()
    {
        var g = GroundImpact.Resolve(Stony300(), GroundTargetSpec.EarthLike(2500));
        Assert.True(g.IsComplex);
        // ∫ A / r³ 2πr dr from R_tc to ∞ = 2πA / R_tc.
        double rtc = g.TransientDiameterM / 2, sum = 0;
        for (double lr = Math.Log(rtc); lr < Math.Log(rtc * 1e4); lr += 1e-3)
        {
            double r = Math.Exp(lr + 5e-4);
            sum += g.EjectaAmplitudeM4 / (r * r * r) * 2 * Math.PI * r * r * 1e-3;
        }
        Assert.Equal(g.EjectaVolumeM3, sum, g.EjectaVolumeM3 * 1e-3);
        Assert.Equal(g.EjectaVolumeM3 * 2500, g.EjectaMassKg, 0);
        Assert.Equal(1, g.EjectaAmplitudeM4 / Math.Pow(g.EjectaOneMetreRadiusM, 3), 9);
        Assert.True(g.EjectaOneMetreRadiusM < g.EjectaTenCentimetreRadiusM && g.EjectaTenCentimetreRadiusM < g.EjectaOneCentimetreRadiusM);
        Assert.Equal(2 * g.FinalRadiusM, g.ContinuousBlanketRadiusM, 9);
        // A thickness above the rim value is never reached outside the crater.
        Assert.True(double.IsNaN(GroundImpact.Resolve(new ImpactorSpec(1, 0.05, 15_000, 45), GroundTargetSpec.EarthLike(2500)).EjectaOneMetreRadiusM));
    }

    [Fact]
    public void TargetAndInputs_ChangeTheCraterTheExpectedWay()
    {
        var earth = GroundTargetSpec.EarthLike(2500);
        var g = GroundImpact.Resolve(Stony300(), earth);
        var dense = GroundImpact.Resolve(Stony300(), earth with { DensityKgM3 = 3300 });
        var lowG = GroundImpact.Resolve(Stony300(), earth with { GravityMs2 = 1.62, SimpleToComplexDiameterM = 18_000 });
        var wet = GroundImpact.Resolve(Stony300(), earth with { WaterDepthM = 4000 });
        Assert.True(dense.TransientDiameterM < g.TransientDiameterM);
        Assert.True(lowG.TransientDiameterM > g.TransientDiameterM);
        Assert.False(lowG.IsComplex);
        Assert.True(wet.RockImpactSpeedMs < 17_000 && wet.TransientDiameterM < g.TransientDiameterM);
        Assert.True(wet.MeltVolumeM3 < g.MeltVolumeM3 && wet.MeltThicknessM <= wet.FinalDepthM);
        Assert.True(GroundImpact.Resolve(Stony300(90), earth).TransientDiameterM > g.TransientDiameterM);
        // Everything released in the air: no crater, no ejecta.
        var air = GroundImpact.Resolve(Stony300() with { AirBurst = AirBurstSpec.WithFraction(8000, 1) }, earth);
        Assert.Equal(0, air.TransientDiameterM);
        Assert.Equal(0, air.EjectaMassKg);
        Assert.True(double.IsNaN(air.EjectaOneMetreRadiusM));
        Assert.Equal(0, air.ProfileAt(100).SurfaceM);
        // From a colony context: the same crater as closed form.
        var ctx = ColonyImpactContext.ClosedForm(Stony300());
        var fromCtx = GroundImpact.FromEffects(ctx.Effects, earth);
        Assert.Equal(g.FinalDiameterM, fromCtx.FinalDiameterM, 9);
        Assert.Equal(ctx.CraterRadiusM, fromCtx.FinalRadiusM, 6);
        // Options are used.
        var steep = GroundImpact.Resolve(Stony300(), earth, GroundImpactOptions.Default with { ComplexDepthCoefficientKm = 0.8 });
        Assert.Equal(2 * g.FinalDepthM, steep.FinalDepthM, 6);
    }

    [Fact]
    public void SlowLightImpactor_IsFlaggedInvalid()
    {
        var g = GroundImpact.Resolve(new ImpactorSpec(25, 0.15, 85, 60), GroundTargetSpec.EarthLike(2500));
        Assert.False(g.Validity.IsValid);
        Assert.True(g.TransientDiameterM > 0);
    }

    [Fact]
    public void IsMicrosecondsPerCall_AndDeterministic()
    {
        var earth = GroundTargetSpec.EarthLike(2500);
        for (int i = 0; i < 100; i++) GroundImpact.Resolve(Stony300(), earth);
        const int n = 5000;
        var sw = Stopwatch.StartNew();
        for (int i = 0; i < n; i++) GroundImpact.Resolve(Stony300(), earth);
        double us = sw.Elapsed.TotalMilliseconds * 1000 / n;
        sw.Restart();
        var g = GroundImpact.Resolve(Stony300(), earth);
        var prof = g.Profile(347);
        double profUs = sw.Elapsed.TotalMilliseconds * 1000;
        output.WriteLine($"GroundImpact.Resolve {us:F2} µs per call; resolve + 347-point profile {profUs:F1} µs");
        Assert.True(us < 1000);
        var again = GroundImpact.Resolve(Stony300(), earth).Profile(347);
        Assert.Equal(prof, again);
    }

    [Fact]
    public void BadInputs_Throw()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new GroundTargetSpec(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => GroundTargetSpec.EarthLike(2500) with { GravityMs2 = double.NaN });
        Assert.Throws<ArgumentOutOfRangeException>(() => GroundTargetSpec.EarthLike(2500) with { WaterDepthM = -1 });
        Assert.Throws<ArgumentOutOfRangeException>(() => GroundTargetSpec.EarthLike(2500) with { SimpleToComplexDiameterM = 0 });
        var t = GroundTargetSpec.EarthLike(2500);
        Assert.Throws<ArgumentOutOfRangeException>(() => GroundImpact.Resolve(new ImpactorSpec(0, 1, 1000, 45), t));
        Assert.Throws<ArgumentOutOfRangeException>(() => GroundImpact.Resolve(new ImpactorSpec(1, -1, 1000, 45), t));
        Assert.Throws<ArgumentOutOfRangeException>(() => GroundImpact.Resolve(new ImpactorSpec(1, 1, double.NaN, 45), t));
        Assert.Throws<ArgumentOutOfRangeException>(() => GroundImpact.Resolve(new ImpactorSpec(1, 1, 1000, 0), t));
        Assert.Throws<ArgumentOutOfRangeException>(() => GroundImpact.Resolve(new ImpactorSpec(1, 1, 1000, 95), t));
        Assert.Throws<ArgumentNullException>(() => GroundImpact.Resolve(null!, t));
        Assert.Throws<ArgumentNullException>(() => GroundImpact.Resolve(Stony300(), null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => GroundImpact.Resolve(Stony300(), t, GroundImpactOptions.Default with { FloorRadiusFraction = 1 }));
        Assert.Throws<ArgumentException>(() => GroundImpact.Resolve(Stony300() with { AirBurst = new AirBurstSpec { HeightM = 100 } }, t));
        Assert.Throws<ArgumentOutOfRangeException>(() => GroundImpact.Resolve(Stony300(), t).Profile(1));
    }
}

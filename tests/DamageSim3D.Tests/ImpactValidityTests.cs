using DamageSim3D.Core.Planet;
using Xunit.Abstractions;

namespace DamageSim3D.Tests;

/// <summary>ImpactEffects.Validity: the floor below which the closed-form crater and effects should not be used (fast).</summary>
public class ImpactValidityTests(ITestOutputHelper output)
{
    /// <summary>A ground-attack missile body: 25 kg at 85 m/s, as a sphere of density <paramref name="density"/>.</summary>
    private static ImpactorSpec Missile(double density = 2865, double angle = 60)
        => new(25, Math.Cbrt(25 / (4.0 / 3 * Math.PI * density)), 85, angle);

    [Fact]
    public void SlowLightMissile_IsFlaggedInvalid_NumbersUnchanged()
    {
        foreach (double rho in new[] { 2865.0, 1500 })
        foreach (double angle in new[] { 90.0, 60, 30 })
        {
            var imp = Missile(rho, angle);
            var ctx = ColonyImpactContext.ClosedForm(imp, 0, 0);
            var fx = ctx.Effects;
            Assert.False(fx.Validity.IsValid);
            Assert.False(ctx.Validity.CraterScalingValid);
            Assert.False(fx.Validity.FireballValid);
            Assert.False(fx.Validity.EnergyValid);
            Assert.Contains("85 m/s", fx.Validity.Reason);
            output.WriteLine($"25 kg at 85 m/s, {angle}°, density {rho}: E {fx.EnergyJ / 1000:F1} kJ ({fx.EnergyJ / 4.184e6 * 1000:F0} g TNT), " +
                             $"D_tc {fx.TransientCraterDiameterM:F2} m, final {ImpactEffects.CollinsFinalCraterDiameterM(fx.TransientCraterDiameterM):F2} m, " +
                             $"crater radius used {ctx.CraterRadiusM:F2} m; valid {fx.Validity.IsValid}: {fx.Validity.Reason}");
            foreach (double m in new[] { 0.0, 5, 20 })
            {
                var r = ColonyDamageModel.Evaluate(ctx, ColonyPresets.Make("outpost", "o").PlaceAt(m, 0));
                Assert.False(r.ModelValid);
                output.WriteLine($"  outpost at {m} m: destroyed {r.StructuresDestroyedFraction:P2}, killed {r.CasualtyFraction:P3}, cause {r.MainCause}, " +
                                 $"{r.Exposure.OverpressurePa / 1000:G3} kPa, crater share {r.Exposure.CraterShare:P1}");
            }
        }
    }

    [Fact]
    public void BigImpacts_AreValid_AndTheFloorsAreTheCallers()
    {
        Assert.True(new ImpactEffects(ImpactorSpec.Reference(45)).Validity.IsValid);
        Assert.True(new ImpactEffects(ImpactorRodTests.ReferenceRod()).Validity.IsValid);
        Assert.Equal("", new ImpactEffects(ImpactorSpec.Reference(45)).Validity.Reason);
        Assert.True(ColonyDamageModel.Evaluate(ColonyImpactContext.ClosedForm(ImpactorSpec.Reference(45)), ColonyPresets.MidColony().PlaceAt(100_000, 0)).ModelValid);
        // A slow but heavy body: energy fine, speed not.
        var slowHeavy = new ImpactEffects(new ImpactorSpec(1e9, 50, 500, 45));
        Assert.True(slowHeavy.Validity.EnergyValid);
        Assert.False(slowHeavy.Validity.CraterScalingValid);
        // The caller can move the floors.
        var lax = ImpactEffectOptions.Default with { MinCraterScalingSpeedMs = 50, MinFireballSpeedMs = 50, MinValidEnergyJ = 1 };
        Assert.True(new ImpactEffects(Missile(), options: lax).Validity.IsValid);
        // The flag never changes a number.
        Assert.Equal(new ImpactEffects(Missile()).TransientCraterDiameterM, new ImpactEffects(Missile(), options: lax).TransientCraterDiameterM);
        Assert.Equal(ImpactorHeadingAirBurstTests.ClosedFormGolden, ImpactorHeadingAirBurstTests.Hash(ImpactorHeadingAirBurstTests.ClosedFormFingerprint()));
    }
}

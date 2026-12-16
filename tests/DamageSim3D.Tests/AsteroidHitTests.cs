using System.Diagnostics;
using DamageSim3D.Core.Bodies;
using Xunit.Abstractions;

namespace DamageSim3D.Tests;

/// <summary>Body scene 1: weapon hits on a small body (AsteroidHit). Closed form, fast.</summary>
public class AsteroidHitTests(ITestOutputHelper output)
{
    /// <summary>A 300 m rubble pile: 2,000 kg/m³ bulk, 40 % porosity, 100 Pa cohesion (test inputs, not built-in data).</summary>
    internal static BodySpec RubblePile300() => new(150, 2000, 0.4, 100, BodyStructure.RubblePile);

    /// <summary>Dimorphos as seen by DART: 151 m across (equivalent), 2,400 kg/m³, granular.</summary>
    internal static BodySpec Dimorphos(double strengthPa = 10) => new(75.5, 2400, 0.3, strengthPa, BodyStructure.RubblePile);

    /// <summary>DART: 579.4 kg at 6.1445 km/s, about 17° off the surface normal.</summary>
    internal static BodyHitSpec Dart(double density = 1000)
        => BodyHitSpec.Kinetic(579.4, 6144.5, density) with { TravelDirection = new BodyVector(-Math.Cos(17 * Math.PI / 180), Math.Sin(17 * Math.PI / 180), 0) };

    private void Print(string name, AsteroidHitResult r)
        => output.WriteLine(string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"{name}: {r.Outcome}, Q {r.SpecificEnergyJPerKg:G3} J/kg / Q*_D {r.QStarDJPerKg:G3} = {r.DisruptionRatio:G3}, LR {r.LargestRemnantFraction:P1}, integrity {r.Integrity:P2}; " +
            $"crater R {r.CraterRadiusM:G4} m ({r.CraterRegime}{(r.CraterLimitedByBody ? ", capped" : "")}), depth {r.CraterDepthM:G3} m; ejecta {r.EjectaMassKg:G3} kg, escaping {r.EscapingEjectaMassKg:G3}, " +
            $"blow-off {r.BlowOffMassKg:G3}, re-accreted {r.ReaccretedMassKg:G3}, lost {r.MassLostKg:G3} kg ({r.MassLostKg / r.BodyMassKg:P3}); " +
            $"β {r.Beta:F2}, Δv {r.DeltaVMagnitudeMs * 1000:G4} mm/s, |Δω| {r.SpinChangeRadS.Length:G3} rad/s; v_esc {r.EscapeSpeedMs * 100:F2} cm/s{(r.Warnings.Count > 0 ? "; " + string.Join("; ", r.Warnings) : "")}"));

    [Fact]
    public void Examples_ForTheReport()
    {
        var body = RubblePile300();
        output.WriteLine(FormattableString.Invariant($"300 m rubble pile: mass {body.MassKg:G4} kg"));
        foreach (double kt in new[] { 1.0, 100, 1000 })
        {
            Print($"{kt} kt nuclear, stand-off 50 m", AsteroidHit.Resolve(body, BodyHitSpec.Nuclear(kt, 50)));
            Print($"{kt} kt nuclear, stand-off 150 m", AsteroidHit.Resolve(body, BodyHitSpec.Nuclear(kt, 150)));
            Print($"{kt} kt nuclear, contact", AsteroidHit.Resolve(body, BodyHitSpec.Nuclear(kt, 0)));
            Print($"{kt} kt nuclear, buried 5 m", AsteroidHit.Resolve(body, BodyHitSpec.Nuclear(kt, -5)));
        }
        Print("kinetic 500 kg at 6 km/s", AsteroidHit.Resolve(body, BodyHitSpec.Kinetic(500, 6000, 2700)));
        Print("kinetic 10 t at 10 km/s", AsteroidHit.Resolve(body, BodyHitSpec.Kinetic(10_000, 10_000, 2700)));
        Print("missile 300 kg at 3 km/s, 100 kg warhead at contact", AsteroidHit.Resolve(body, BodyHitSpec.Missile(300, 3000, 1500, 100)));
        foreach (double y in new[] { 0.0, 1, 10, 100, 1000 })
            foreach (double d in new[] { 300.0, 1000, 2700 })
                Print($"DART on Dimorphos (Y {y} Pa, δ {d})", AsteroidHit.Resolve(Dimorphos(y), Dart(d)));
    }

    [Fact]
    public void Dart_OnDimorphos_GivesBetaInThePublishedBand()
    {
        // Measured: β ≈ 3.6 (2.2–4.9 over the density range), along-track Δv ≈ 2.7 mm/s (Cheng et al. 2023).
        foreach (double y in new[] { 0.0, 1, 10, 100 })
        {
            var r = AsteroidHit.Resolve(Dimorphos(y), Dart(1000));
            Print($"DART, Y {y} Pa", r);
            Assert.InRange(r.Beta, 1.5, 5);
            Assert.InRange(r.DeltaVMagnitudeMs, 0.5 * 2.7e-3, 2 * 2.7e-3);
            Assert.Equal(AsteroidHitOutcome.Cratered, r.Outcome);
            Assert.InRange(r.IncidenceDeg, 16.99, 17.01);
            // Escaping ejecta of the order of the estimated 0.3–0.5 % of the body (within a factor of 5).
            Assert.InRange(r.MassLostKg / r.BodyMassKg, 0.0005, 0.025);
        }
        // Weak targets give more momentum than strong ones.
        Assert.True(AsteroidHit.Resolve(Dimorphos(1), Dart()).Beta > AsteroidHit.Resolve(Dimorphos(1000), Dart()).Beta);
    }

    [Fact]
    public void Nuclear_UpTo1Mt_IsFast_AndOrdered()
    {
        var body = RubblePile300();
        var sw = Stopwatch.StartNew();
        var standoff = new[] { 1.0, 100, 1000 }.Select(kt => AsteroidHit.Resolve(body, BodyHitSpec.Nuclear(kt, 50))).ToArray();
        var contact = new[] { 1.0, 100, 1000 }.Select(kt => AsteroidHit.Resolve(body, BodyHitSpec.Nuclear(kt, 0))).ToArray();
        sw.Stop();
        output.WriteLine($"6 nuclear hits: {sw.Elapsed.TotalMilliseconds:F2} ms (first call includes JIT)");
        Assert.True(sw.Elapsed.TotalSeconds < 1);
        for (int i = 1; i < 3; i++)
        {
            Assert.True(standoff[i].DeltaVMagnitudeMs > standoff[i - 1].DeltaVMagnitudeMs);
            Assert.True(standoff[i].BlowOffMassKg > standoff[i - 1].BlowOffMassKg);
            Assert.True(contact[i].DisruptionRatio > contact[i - 1].DisruptionRatio);
        }
        // A stand-off burst leaves no crater; the push is straight into the body, along −normal.
        foreach (var r in standoff)
        {
            Assert.Equal(0, r.CraterRadiusM);
            Assert.True(r.MomentumKgMs.X < 0);
            Assert.True(Math.Abs(r.MomentumKgMs.Y) < 1e-6 * r.MomentumKgMs.Length && Math.Abs(r.MomentumKgMs.Z) < 1e-6 * r.MomentumKgMs.Length);
            Assert.True(r.SpinChangeRadS.Length < 1e-12);
        }
        Assert.Equal(AsteroidHitOutcome.Intact, standoff[0].Outcome);
        // 1 Mt at 150 m: no crater, but above the erosion onset: part of the body goes, and the damage says so.
        var far = AsteroidHit.Resolve(body, BodyHitSpec.Nuclear(1000, 150));
        Assert.Equal(AsteroidHitOutcome.Eroded, far.Outcome);
        Assert.True(far.MassLostKg > far.BlowOffMassKg);
        Assert.Equal(Math.Min(1, 2 * far.MassLostKg / far.BodyMassKg), far.DamagedVolumeFraction, 9);
        // 1 Mt at contact on a 300 m rubble pile is far above Q*_D.
        Assert.Equal(AsteroidHitOutcome.SuperCatastrophic, contact[2].Outcome);
        Assert.True(contact[2].LargestRemnantFraction < 0.01);
        Assert.True(contact[2].Warnings.Count > 0);
        // A 1 kt contact burst craters without disrupting.
        Assert.True(contact[0].DisruptionRatio < 1);
        Assert.True(contact[0].CraterRadiusM > 0);
    }

    [Fact]
    public void PerCall_IsMicrosecondsForImpacts_AndAFractionOfAMillisecondForStandoff()
    {
        var body = RubblePile300();
        var kin = BodyHitSpec.Kinetic(500, 6000, 2700);
        var nuc = BodyHitSpec.Nuclear(1000, 50);
        for (int i = 0; i < 50; i++) { AsteroidHit.Resolve(body, kin); AsteroidHit.Resolve(body, nuc); }
        const int n = 2000;
        var sw = Stopwatch.StartNew();
        for (int i = 0; i < n; i++) AsteroidHit.Resolve(body, kin);
        double kinUs = sw.Elapsed.TotalMilliseconds * 1000 / n;
        sw.Restart();
        for (int i = 0; i < n / 10; i++) AsteroidHit.Resolve(body, nuc);
        double nucUs = sw.Elapsed.TotalMilliseconds * 1000 / (n / 10);
        output.WriteLine($"kinetic hit {kinUs:F1} µs per call, 1 Mt stand-off {nucUs:F1} µs per call");
        Assert.True(kinUs < 1000);
        Assert.True(nucUs < 5_000);   // about 0.2 ms measured; loose for busy machines
    }

    [Fact]
    public void SameInputs_SameOutputs_BitForBit()
    {
        var body = new BodySpec(200, 120, 90, 2600, 0.1, 1e6, BodyStructure.Monolith);
        var hit = BodyHitSpec.Missile(250, 4000, 2000, 50, 1) with { SurfaceDirection = new BodyVector(1, 1, 0.3), TravelDirection = new BodyVector(-1, -0.2, 0) };
        var a = AsteroidHit.Resolve(body, hit);
        var b = AsteroidHit.Resolve(body, hit);
        Assert.Equal(a with { Warnings = [] }, b with { Warnings = [] });
        Assert.Equal(a.Warnings, b.Warnings);
    }

    [Fact]
    public void Kinetic_ConservesMomentum_AndBetaAtLeastOne()
    {
        var body = RubblePile300();
        var hit = BodyHitSpec.Kinetic(1000, 8000, 3000) with { TravelDirection = new BodyVector(-1, 0.5, 0) };
        var r = AsteroidHit.Resolve(body, hit);
        Assert.True(r.Beta >= 1);
        Assert.True(r.EffectiveBeta >= 1);
        var dir = new BodyVector(-1, 0.5, 0).Normalized();
        // Along the surface the push is exactly the impactor's own momentum (ejecta push only along the normal).
        Assert.Equal(1000 * 8000 * dir.Y, r.MomentumKgMs.Y, 6);
        Assert.Equal(1000 * 8000 * dir.X - (r.Beta - 1) * 1000 * 8000 * Math.Abs(dir.X), r.MomentumKgMs.X, 3);
        Assert.True(r.EscapingEjectaMassKg <= r.EjectaMassKg);
        Assert.Equal(r.EjectaMassKg - r.EscapingEjectaMassKg, r.ReaccretedMassKg, 6);
        Assert.True(r.MassLostKg >= r.EscapingEjectaMassKg);
        Assert.True(r.SpinChangeRadS.Z != 0);
        // Head on at the centre: no spin.
        Assert.Equal(0, AsteroidHit.Resolve(body, BodyHitSpec.Kinetic(1000, 8000, 3000)).SpinChangeRadS.Length);
    }

    [Fact]
    public void Missile_IsTheSumOfItsParts()
    {
        var body = RubblePile300();
        var kin = AsteroidHit.Resolve(body, BodyHitSpec.Kinetic(300, 3000, 1500));
        var exp = AsteroidHit.Resolve(body, BodyHitSpec.Chemical(100, 0));
        var both = AsteroidHit.Resolve(body, BodyHitSpec.Missile(300, 3000, 1500, 100));
        Assert.Equal(kin.MomentumKgMs.X + exp.MomentumKgMs.X, both.MomentumKgMs.X, 6);
        Assert.Equal(kin.EjectaMassKg + exp.EjectaMassKg, both.EjectaMassKg, 6);
        Assert.Equal(kin.CoupledEnergyJ + exp.CoupledEnergyJ, both.CoupledEnergyJ, 3);
        Assert.Equal(Math.Cbrt(Math.Pow(kin.CraterRadiusM, 3) + Math.Pow(exp.CraterRadiusM, 3)), both.CraterRadiusM, 9);
        Assert.Equal(kin.Beta, both.Beta, 12);
    }

    [Fact]
    public void BuriedBursts_FollowTheDepthOfBurstCurve()
    {
        var body = RubblePile300();
        var contact = AsteroidHit.Resolve(body, BodyHitSpec.Chemical(1000, 0));
        var optimum = AsteroidHit.Resolve(body, BodyHitSpec.Chemical(1000, -0.8 * 10));        // λ = 0.8 for 1 t
        var contained = AsteroidHit.Resolve(body, BodyHitSpec.Chemical(1000, -30));            // λ = 3
        Assert.Equal(0, contact.ScaledBurstDepth);
        Assert.Equal(0.8, optimum.ScaledBurstDepth, 9);
        Assert.True(optimum.CraterRadiusM > contact.CraterRadiusM);
        Assert.True(optimum.CoupledEnergyJ > contact.CoupledEnergyJ);
        Assert.Equal(0, contained.CraterRadiusM);
        Assert.Equal(0, contained.EjectaMassKg);
        Assert.Equal(1000 * 4.184e6, contained.CoupledEnergyJ, 0);
        Assert.Equal(AsteroidHitOutcome.Intact, contained.Outcome);
        Assert.True(contained.DamagedVolumeFraction > 0);
    }

    [Fact]
    public void ChemicalStandoff_PushesWithItsProducts_NoCrater()
    {
        var r = AsteroidHit.Resolve(RubblePile300(), BodyHitSpec.Chemical(100, 5));
        Assert.Equal(0, r.CraterRadiusM);
        Assert.True(r.MomentumKgMs.X < 0);
        Assert.True(double.IsNaN(r.Beta));
        // At most the whole product momentum: m_c √(2 η E / m_c).
        Assert.True(r.MomentumKgMs.Length <= 100 * Math.Sqrt(2 * 0.5 * 100 * 4.184e6 / 100));
    }

    [Fact]
    public void Monolith_Shatters_BeforeItDisrupts()
    {
        var mono = new BodySpec(50, 2700, 0.05, 1e7, BodyStructure.Monolith);
        var law = AsteroidHitOptions.Default.Disruption;
        double qs = law.StrengthTerm(50), qd = law.QStarD(50, 2700);
        Assert.True(qs < qd);
        double mass = mono.MassKg, v = 10_000;
        // Specific energy halfway between Q*_S and Q*_D.
        double m = 2 * (0.5 * (qs + qd)) * mass / (v * v);
        var r = AsteroidHit.Resolve(mono, BodyHitSpec.Kinetic(m, v, 3000));
        Assert.Equal(AsteroidHitOutcome.Shattered, r.Outcome);
        Assert.Equal(1, r.DamagedVolumeFraction);
        // The same hit on a rubble pile of the same size (already shattered) only erodes it.
        var rp = AsteroidHit.Resolve(mono with { Structure = BodyStructure.RubblePile }, BodyHitSpec.Kinetic(m, v, 3000));
        Assert.Equal(AsteroidHitOutcome.Eroded, rp.Outcome);
        Assert.True(rp.DamagedVolumeFraction < 1);
    }

    [Fact]
    public void Ellipsoid_GeometryAndOverrides()
    {
        var body = new BodySpec(300, 150, 100, 2000, 0.3, 50, BodyStructure.RubblePile);
        Assert.Equal(4.0 / 3 * Math.PI * 300 * 150 * 100, body.VolumeM3, 3);
        var p = body.SurfacePoint(new BodyVector(0, 0, 5));
        Assert.Equal(100, p.Z, 9);
        Assert.Equal(1, body.NormalAt(p).Z, 9);
        var tip = AsteroidHit.Resolve(body, BodyHitSpec.Kinetic(500, 6000, 2700));
        var side = AsteroidHit.Resolve(body, BodyHitSpec.Kinetic(500, 6000, 2700) with { SurfaceDirection = new BodyVector(0, 0, 1) });
        Assert.True(tip.EscapeSpeedMs < side.EscapeSpeedMs);   // the long end is further from the centre
        // A fixed Q*_D and a caller scaling are used as given.
        var fixedQ = AsteroidHit.Resolve(body with { CatastrophicDisruptionJPerKg = 10 }, BodyHitSpec.Kinetic(500, 6000, 2700));
        Assert.Equal(10, fixedQ.QStarDJPerKg);
        var custom = AsteroidHit.Resolve(body with { Scaling = EjectaScaling.NonPorous }, BodyHitSpec.Kinetic(500, 6000, 2700));
        Assert.NotEqual(tip.CraterRadiusM, custom.CraterRadiusM);
        // Options change numbers.
        var steep = AsteroidHit.Resolve(body, BodyHitSpec.Kinetic(500, 6000, 2700), AsteroidHitOptions.Default with { EjectaLaunchAngleDeg = 90 });
        Assert.True(steep.Beta > tip.Beta);
        Assert.Same(EjectaScaling.Granular, body.EffectiveScaling);
        Assert.Same(EjectaScaling.NonPorous, EjectaScaling.FromPorosity(0.05));
        Assert.Same(EjectaScaling.HighlyPorous, EjectaScaling.FromPorosity(0.6));
    }

    [Fact]
    public void SlowImpactor_IsFlagged_NumbersStillGiven()
    {
        var r = AsteroidHit.Resolve(RubblePile300(), BodyHitSpec.Kinetic(25, 85, 1500));
        Assert.Contains(r.Warnings, w => w.Contains("crater-scaling floor"));
        Assert.True(r.CraterRadiusM >= 0);
    }

    [Fact]
    public void BadInputs_Throw()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new BodySpec(0, 2000, 0.3, 10, BodyStructure.RubblePile));
        Assert.Throws<ArgumentOutOfRangeException>(() => new BodySpec(100, -1, 0.3, 10, BodyStructure.RubblePile));
        Assert.Throws<ArgumentOutOfRangeException>(() => new BodySpec(100, 2000, 1, 10, BodyStructure.RubblePile));
        Assert.Throws<ArgumentOutOfRangeException>(() => new BodySpec(100, 2000, 0.3, double.NaN, BodyStructure.RubblePile));
        Assert.Throws<ArgumentOutOfRangeException>(() => new BodySpec(100, 2000, 0.3, -1, BodyStructure.RubblePile));
        Assert.Throws<ArgumentOutOfRangeException>(() => RubblePile300() with { CatastrophicDisruptionJPerKg = 0 });
        Assert.Throws<ArgumentOutOfRangeException>(() => BodyHitSpec.Kinetic(-1, 1000, 1000));
        Assert.Throws<ArgumentOutOfRangeException>(() => BodyHitSpec.Kinetic(1, double.PositiveInfinity, 1000));
        Assert.Throws<ArgumentOutOfRangeException>(() => BodyHitSpec.Nuclear(0, 10));
        Assert.Throws<ArgumentOutOfRangeException>(() => BodyHitSpec.Nuclear(1, double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => BodyHitSpec.Chemical(-5, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => BodyHitSpec.Kinetic(1, 1000, 1000) with { SurfaceDirection = BodyVector.Zero });
        Assert.Throws<ArgumentOutOfRangeException>(() => BodyHitSpec.Kinetic(1, 1000, 1000) with { BurstDepthM = -1 });
        var body = RubblePile300();
        Assert.Throws<ArgumentException>(() => AsteroidHit.Resolve(body, new BodyHitSpec()));
        Assert.Throws<ArgumentException>(() => AsteroidHit.Resolve(body, BodyHitSpec.Kinetic(1, 1000, 0)));
        Assert.Throws<ArgumentException>(() => AsteroidHit.Resolve(body, BodyHitSpec.Kinetic(1, 1000, 1000) with { TravelDirection = new BodyVector(1, 0, 0) }));
        Assert.Throws<ArgumentException>(() => AsteroidHit.Resolve(body, BodyHitSpec.Missile(1, 1000, 1000, 1) with { BurstHeightM = 5 }));
        Assert.Throws<ArgumentNullException>(() => AsteroidHit.Resolve(null!, BodyHitSpec.Nuclear(1, 0)));
        Assert.Throws<ArgumentOutOfRangeException>(() => AsteroidHit.Resolve(body, BodyHitSpec.Nuclear(1, 0), AsteroidHitOptions.Default with { XRayFraction = 0.95, NeutronFraction = 0.1 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => AsteroidHit.Resolve(body, BodyHitSpec.Nuclear(1, 0), AsteroidHitOptions.Default with { CamoufletScaledDepth = 0.5 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => AsteroidHit.Resolve(body with { Scaling = new EjectaScaling(1.2, 0.4, 0.3, 1, 1, 1, 1.2, 1.3, 0.3) }, BodyHitSpec.Nuclear(1, 0)));
    }
}

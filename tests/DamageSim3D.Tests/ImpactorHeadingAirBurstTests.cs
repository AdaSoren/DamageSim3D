using System.Security.Cryptography;
using System.Text;
using DamageSim3D.Core.Planet;
using Xunit.Abstractions;

namespace DamageSim3D.Tests;

/// <summary>ImpactorSpec.ComesFromDeg (heading) and ImpactorSpec.AirBurst: closed-form tests (fast).</summary>
public class ImpactorHeadingAirBurstTests(ITestOutputHelper output)
{
    private const double R = 6_371_000;

    /// <summary>SHA-256 (first 32 hex digits) of every number of the closed-form golden set, taken from main @ c993db1 before the change.</summary>
    internal const string ClosedFormGolden = "784BE2F95B39E17B7A30C9E61DD3B575";

    internal static string Hash(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)))[..32];

    /// <summary>Reference asteroid at 90°, 45° and 24°, 200 spread colonies and the sample set around (10°, 20°), plus the radii.</summary>
    internal static string ClosedFormFingerprint(Func<ImpactorSpec, ImpactorSpec>? edit = null)
    {
        var sb = new StringBuilder();
        foreach (double a in new[] { 90.0, 45, 24 })
        {
            var imp = ImpactorSpec.Reference(a);
            if (edit != null) imp = edit(imp);
            var ctx = ColonyImpactContext.ClosedForm(imp, 10, 20);
            sb.Append(ColonyDamageTests.Fingerprint(ColonyDamageModel.Evaluate(ctx, ColonyPresets.Spread(200, 0.5, 3_000, 10, 20))));
            sb.Append(ColonyDamageTests.Fingerprint(ColonyDamageModel.Evaluate(ctx, ColonyPresets.Sample(10, 20))));
            sb.Append(ctx.Effects.Radii().ToString());
        }
        return sb.ToString();
    }

    [Fact]
    public void Defaults_LeaveClosedFormResultsUnchanged_BitForBit()
    {
        Assert.Equal(ClosedFormGolden, Hash(ClosedFormFingerprint()));
        // Explicit nulls are the default.
        Assert.Equal(ClosedFormGolden, Hash(ClosedFormFingerprint(i => i with { ComesFromDeg = null, AirBurst = null })));
        var fx = new ImpactEffects(ImpactorSpec.Reference(45));
        Assert.False(fx.IsOriented);
        Assert.False(fx.HasAirBurst);
        Assert.Equal(fx.TotalEnergyJ, fx.EnergyJ);
        Assert.Equal(1, fx.ReachFactor(DamageMechanism.Ejecta, 123));
        Assert.Equal("closed form (Collins crater scaling and ejecta law)", ColonyImpactContext.ClosedForm(ImpactorSpec.Reference(45)).Source);
        var r = ColonyDamageModel.Evaluate(ColonyImpactContext.ClosedForm(ImpactorSpec.Reference(45)), ColonyPresets.MidColony().PlaceAt(100_000, 30));
        Assert.True(double.IsNaN(r.Exposure.DownrangeAngleDeg));
        Assert.True(double.IsNaN(r.Exposure.AirBurstDistanceM));
        Assert.False(r.AirBurstApplied);
        Assert.All(r.Mechanisms, m => Assert.Equal(0, m.AirBurstShare));
    }

    private static ColonyDamageReport At(ImpactorSpec imp, double km, double bearing, string preset = "colony")
    {
        var ctx = ColonyImpactContext.ClosedForm(imp, 10, 20);
        var c = ColonyPresets.Make(preset, $"{preset} {km} km @ {bearing}°").PlaceAt(km * 1000, bearing, 10, 20);
        return ColonyDamageModel.Evaluate(ctx, c);
    }

    private void Print(string what, ColonyDamageReport r) => output.WriteLine(
        $"{what}: bearing {r.Exposure.BearingDeg:F1}°, {r.Exposure.DownrangeAngleDeg:F0}° off downrange; destroyed {r.StructuresDestroyedFraction:P1}, " +
        $"damaged {r.StructuresDamagedFraction:P1}, killed {r.CasualtyFraction:P2}, cause {r.MainCause}; {r.Exposure.OverpressurePa / 1000:G4} kPa, " +
        $"{r.Exposure.ThermalJPerM2 / 1e6:G3} MJ/m², ejecta {r.Exposure.EjectaThicknessM:G3} m, Mercalli {r.Exposure.Mercalli:F2}");

    [Fact]
    public void Heading_RotatesThePattern_DownrangeIsHitHarderThanUprange()
    {
        // Reference asteroid at 45° coming from the west (travelling east).
        var imp = ImpactorSpec.Reference(45) with { ComesFromDeg = 270 };
        Assert.Equal(90, imp.DownrangeBearingDeg);
        foreach (double km in new[] { 40.0, 120, 160 })
        {
            var down = At(imp, km, 90);
            var side = At(imp, km, 0);
            var up = At(imp, km, 270);
            Print($"{km} km downrange", down); Print($"{km} km side", side); Print($"{km} km up-range", up);
            Assert.Equal(0, down.Exposure.DownrangeAngleDeg, 6);
            Assert.Equal(180, up.Exposure.DownrangeAngleDeg, 6);
            Assert.True(down.CasualtyFraction > side.CasualtyFraction && side.CasualtyFraction > up.CasualtyFraction);
            Assert.True(down.StructuresDestroyedFraction >= side.StructuresDestroyedFraction && side.StructuresDestroyedFraction >= up.StructuresDestroyedFraction);
            Assert.True(down.Exposure.OverpressurePa > up.Exposure.OverpressurePa);
            Assert.True(down.Exposure.EjectaThicknessM > up.Exposure.EjectaThicknessM);
            Assert.True(down.Exposure.ThermalJPerM2 >= up.Exposure.ThermalJPerM2);
            // Shaking stays circular by default.
            Assert.Equal(down.Exposure.Mercalli, up.Exposure.Mercalli, 6);
        }
        // Rotating the heading rotates the pattern: from the north, the colony to the south is the one hit hardest.
        var fromNorth = ImpactorSpec.Reference(45) with { ComesFromDeg = 0 };
        Assert.True(At(fromNorth, 120, 180).CasualtyFraction > At(fromNorth, 120, 0).CasualtyFraction);
        // The heading is taken modulo 360.
        Assert.Equal(At(imp, 120, 90).CasualtyFraction, At(ImpactorSpec.Reference(45) with { ComesFromDeg = -90 }, 120, 90).CasualtyFraction);
    }

    [Fact]
    public void Heading_VerticalImpact_StaysCircular()
    {
        var imp = ImpactorSpec.Reference(90) with { ComesFromDeg = 315 };
        var fx = new ImpactEffects(imp);
        Assert.Equal(0, fx.EjectaAsymmetry); Assert.Equal(0, fx.AirblastAsymmetry); Assert.Equal(0, fx.ThermalAsymmetry);
        var a = At(imp, 120, 135);
        var b = At(imp, 120, 315);
        Assert.Equal(a.CasualtyFraction, b.CasualtyFraction, 9);
        Assert.Equal(a.StructuresDestroyedFraction, b.StructuresDestroyedFraction, 9);
        // And equal to the same impact without a heading.
        var plain = At(ImpactorSpec.Reference(90), 120, 135);
        Assert.Equal(plain.CasualtyFraction, a.CasualtyFraction, 9);
        // Near-vertical: nearly circular.
        var steep = new ImpactEffects(ImpactorSpec.Reference(85) with { ComesFromDeg = 0 });
        Assert.True(steep.EjectaAsymmetry < 0.06 && steep.AirblastAsymmetry < 0.025);
    }

    [Fact]
    public void Heading_ContoursKeepTheirArea()
    {
        // The stretch moves damage downrange without adding any: the mean reach² over all directions is 1.
        foreach (double a in new[] { 0.1, 0.4, 0.9 })
        {
            double sum = 0;
            for (int i = 0; i < 3600; i++) { double f = ImpactEffectOptions.Reach(a, i * 0.1); sum += f * f; }
            Assert.Equal(1, sum / 3600, 9);
        }
    }

    /// <summary>
    /// The Pulsar examples. "Arriving 45.6° above horizontal from the NW": AngleDeg = 45.6, ComesFromDeg = 315 (it travels
    /// towards the south-east, 135). "A rod at 24° above horizontal from the W": AngleDeg = 24, ComesFromDeg = 270 (it
    /// travels east, 90).
    /// </summary>
    [Fact]
    public void PulsarExamples_HeadingConvention()
    {
        var body = new ImpactorSpec(1.5e12, 500, 17_010, 45.6) { ComesFromDeg = 315 };
        Assert.Equal(135, body.DownrangeBearingDeg, 9);
        // A dense rod: 1.4e8 kg, 12 m radius (about 19,300 kg/m³), 12 km/s: 1.0e16 J (2.4 Mt).
        var rod = new ImpactorSpec(1.4e8, 12, 12_000, 24) { ComesFromDeg = 270 };
        Assert.Equal(90, rod.DownrangeBearingDeg, 9);
        output.WriteLine($"rod: {rod.EnergyJ:E3} J, {rod.DensityKgM3:F0} kg/m³");

        var bDown = At(body, 150, 135); var bUp = At(body, 150, 315);
        Print("45.6° from NW, 150 km SE (downrange)", bDown); Print("45.6° from NW, 150 km NW (up-range)", bUp);
        Assert.True(bDown.CasualtyFraction > bUp.CasualtyFraction);
        Assert.True(bDown.Exposure.OverpressurePa > bUp.Exposure.OverpressurePa);

        var rDown = At(rod, 8, 90, "outpost"); var rUp = At(rod, 8, 270, "outpost");
        Print("rod 24° from W, 8 km E (downrange)", rDown); Print("rod 24° from W, 8 km W (up-range)", rUp);
        Assert.True(rDown.CasualtyFraction > rUp.CasualtyFraction);
        Assert.True(rDown.Exposure.OverpressurePa > rUp.Exposure.OverpressurePa);

        // The shallower rod is more lopsided than the 45.6° body.
        var fb = new ImpactEffects(body); var fr = new ImpactEffects(rod);
        output.WriteLine($"asymmetry ejecta/blast/heat: 45.6° {fb.EjectaAsymmetry:F3}/{fb.AirblastAsymmetry:F3}/{fb.ThermalAsymmetry:F3}; 24° {fr.EjectaAsymmetry:F3}/{fr.AirblastAsymmetry:F3}/{fr.ThermalAsymmetry:F3}");
        Assert.True(fr.AirblastAsymmetry > fb.AirblastAsymmetry);
        double blastRatio45 = fb.ReachFactor(DamageMechanism.Airblast, 135) / fb.ReachFactor(DamageMechanism.Airblast, 315);
        double blastRatio24 = fr.ReachFactor(DamageMechanism.Airblast, 90) / fr.ReachFactor(DamageMechanism.Airblast, 270);
        output.WriteLine($"airblast downrange / up-range reach: 45.6° {blastRatio45:F3}, 24° {blastRatio24:F3}");
        Assert.True(blastRatio24 > blastRatio45 && blastRatio45 > 1);
    }

    [Fact]
    public void FullAirBurst_DamagesColonies_WithNoCrater()
    {
        // A 75 m stony body (2,000 kg/m³) at 17 km/s releasing everything 5 km up (Collins' Tunguska-like example).
        double rad = 37.5, mass = 2_000 * 4.0 / 3 * Math.PI * rad * rad * rad;
        var imp = new ImpactorSpec(mass, rad, 17_000, 45) { AirBurst = AirBurstSpec.WithFraction(5_000, 1) };
        var fx = new ImpactEffects(imp);
        output.WriteLine($"E = {fx.AirBurstEnergyJ / ImpactEffectConstants.JoulesPerMt:F1} Mt in the air; ground energy {fx.EnergyJ}; crater {fx.TransientCraterDiameterM} m");
        Assert.Null(fx.GroundImpactor);
        Assert.Equal(0, fx.EnergyJ);
        Assert.Equal(0, fx.TransientCraterDiameterM);
        Assert.Equal(0, fx.EjectaThicknessM(1_000));
        Assert.Equal(fx.TotalEnergyJ, fx.AirBurstEnergyJ);
        var ctx = ColonyImpactContext.ClosedForm(imp);
        Assert.Equal(0, ctx.CraterRadiusM);
        Assert.Contains("no crater", ctx.Source);
        foreach (double km in new[] { 0.0, 5, 10, 15, 25, 40 })
            output.WriteLine($"{km,4} km from ground zero: {fx.AirBurstOverpressurePa(km * 1000) / 1000:F1} kPa, heat {fx.AirBurstThermalExposure(km * 1000) / 1e3:F1} kJ/m²");
        // Collins: "substantial damage to wooden buildings ... to a radius of ~15 km" (light structures: Table 4 wood frame 22.9–26.8 kPa
        // somewhere around 10–20 km).
        double light = fx.RadiusWhere(fx.AirBurstOverpressurePa, ImpactEffectConstants.BlastStrengthPa(StructureHardness.Light));
        output.WriteLine($"light structures half destroyed to {light / 1000:F1} km");
        Assert.InRange(light, 5_000, 25_000);

        var near = ColonyDamageModel.Evaluate(ctx, ColonyPresets.Outpost("under the burst").PlaceAt(2_000, 10));
        Print("2 km", near);
        Assert.True(near.AirBurstApplied);
        Assert.Equal(0, near.Exposure.CraterShare);
        Assert.Equal(0, near.Exposure.EjectaThicknessM);
        Assert.True(near.StructuresDestroyedFraction > 0.5);
        Assert.Equal(DamageMechanism.Airblast, near.MainCause);
        Assert.Equal(1, near.Mechanisms.Single(m => m.Mechanism == DamageMechanism.Airblast).AirBurstShare);
        Assert.Equal(1, near.Mechanisms.Single(m => m.Mechanism == DamageMechanism.Thermal).AirBurstShare);
        Assert.Equal(0, near.Mechanisms.Single(m => m.Mechanism == DamageMechanism.Crater).StructuresDestroyedAlone);
        Assert.Equal(0, near.Mechanisms.Single(m => m.Mechanism == DamageMechanism.Ejecta).StructuresDestroyedAlone);
        var far = ColonyDamageModel.Evaluate(ctx, ColonyPresets.Outpost("far").PlaceAt(200_000, 10));
        Assert.True(far.StructuresDestroyedFraction < 1e-3);

        // A higher burst spreads less pressure at ground zero.
        var high = new ImpactEffects(imp with { AirBurst = AirBurstSpec.WithFraction(15_000, 1) });
        Assert.True(high.AirBurstOverpressurePa(0) < fx.AirBurstOverpressurePa(0));
    }

    [Fact]
    public void PartialAirBurst_LeavesASmallerCrater()
    {
        var whole = ImpactorSpec.Reference(45);
        var half = whole with { AirBurst = AirBurstSpec.WithFraction(20_000, 0.5) };
        var byEnergy = whole with { AirBurst = AirBurstSpec.WithEnergy(20_000, 0.5 * whole.EnergyJ) };
        var fw = new ImpactEffects(whole); var fh = new ImpactEffects(half); var fe = new ImpactEffects(byEnergy);
        output.WriteLine($"crater D_tc: whole {fw.TransientCraterDiameterM:F0} m, half in the air {fh.TransientCraterDiameterM:F0} m; seismic M {fw.SeismicMagnitude:F2} → {fh.SeismicMagnitude:F2}");
        Assert.NotNull(fh.GroundImpactor);
        Assert.Equal(0.5 * whole.MassKg, fh.GroundImpactor!.MassKg, 3);
        Assert.Equal(whole.SpeedMs, fh.GroundImpactor.SpeedMs);
        Assert.Equal(0.5 * whole.EnergyJ, fh.EnergyJ, 1e-6 * whole.EnergyJ);
        Assert.Equal(0.5 * whole.EnergyJ, fh.AirBurstEnergyJ, 1e-6 * whole.EnergyJ);
        Assert.True(fh.TransientCraterDiameterM < fw.TransientCraterDiameterM && fh.TransientCraterDiameterM > 0);
        Assert.True(fh.SeismicMagnitude < fw.SeismicMagnitude);
        Assert.True(fh.EjectaThicknessM(60_000) < fw.EjectaThicknessM(60_000));
        Assert.Equal(fh.TransientCraterDiameterM, fe.TransientCraterDiameterM, 6);
        Assert.Equal(fh.AirBurstEnergyJ, fe.AirBurstEnergyJ, 1e-9 * whole.EnergyJ);

        var ctxW = ColonyImpactContext.ClosedForm(whole); var ctxH = ColonyImpactContext.ClosedForm(half);
        Assert.True(ctxH.CraterRadiusM < ctxW.CraterRadiusM && ctxH.CraterRadiusM > 0);
        foreach (double km in new[] { 6.0, 30, 100 })
        {
            var rw = ColonyDamageModel.Evaluate(ctxW, ColonyPresets.MidColony("w").PlaceAt(km * 1000, 0));
            var rh = ColonyDamageModel.Evaluate(ctxH, ColonyPresets.MidColony("h").PlaceAt(km * 1000, 0));
            Print($"{km} km, whole", rw); Print($"{km} km, half in the air", rh);
            Assert.True(rh.AirBurstApplied);
            Assert.True(rh.Exposure.AirBurstOverpressurePa > 0);
            Assert.True(rh.Exposure.EjectaThicknessM < rw.Exposure.EjectaThicknessM);
        }
        // Inside the full crater but outside the half one: the crater no longer reaches it.
        double between = 0.5 * (ctxH.CraterRadiusM * ImpactEffectConstants.RimZoneFactor + ctxW.CraterRadiusM);
        if (between > ctxH.CraterRadiusM * ImpactEffectConstants.RimZoneFactor && between < ctxW.CraterRadiusM)
        {
            var c = ColonyPresets.Outpost("between"); c.FootprintRadiusM = 50; c.PlaceAt(between, 0);
            Assert.Equal(1, ColonyDamageModel.Evaluate(ctxW, c).Exposure.CraterShare, 6);
            Assert.Equal(0, ColonyDamageModel.Evaluate(ctxH, c).Exposure.CraterShare, 6);
        }
    }

    [Fact]
    public void AirBurst_WithHeading_GroundZeroIsUprange()
    {
        var imp = ImpactorSpec.Reference(30) with { ComesFromDeg = 270, AirBurst = AirBurstSpec.WithFraction(10_000, 1) };
        var ctx = ColonyImpactContext.ClosedForm(imp, 0, 0);
        double expected = 10_000 / Math.Tan(30 * Math.PI / 180);
        Assert.Equal(expected, ctx.Effects.AirBurstGroundZeroOffsetM, 6);
        var (lat, lon) = ctx.AirBurstGroundZero();
        var (d, b) = ColonyGeometry.DistanceAndBearing(0, 0, lat, lon, R);
        Assert.Equal(expected, d, 3);
        Assert.Equal(270, b, 6);
        var under = ColonyDamageModel.Evaluate(ctx, ColonyPresets.Outpost("under").PlaceAt(expected, 270));
        Assert.Equal(0, under.Exposure.AirBurstDistanceM, 0);
        // Turned off: ground zero at the impact point.
        var off = ColonyImpactContext.ClosedForm(imp, 0, 0, options: new ImpactEffectOptions { AirBurstUprangeOfImpactPoint = false });
        Assert.Equal(0, off.Effects.AirBurstGroundZeroOffsetM);
    }

    [Fact]
    public void AirBurstBlast_FollowsCollinsEquations55To58()
    {
        // 1 kt in the air at 200 m: z_b1 = 200, r_m1 = 550·200 / (1.2·350) = 261.9 m.
        var imp = new ImpactorSpec(2 * ImpactEffectConstants.JoulesPerKt / (10_000.0 * 10_000), 1, 10_000, 90) { AirBurst = AirBurstSpec.WithFraction(200, 1) };
        var fx = new ImpactEffects(imp);
        Assert.Equal(ImpactEffectConstants.JoulesPerKt, fx.AirBurstEnergyJ, 1e-6 * ImpactEffectConstants.JoulesPerKt);
        double p0 = 3.14e11 * Math.Pow(200, -2.6), beta = 34.87 * Math.Pow(200, -1.73);
        Assert.Equal(p0 * Math.Exp(-beta * 100), fx.AirBurstOverpressurePa(100), 6);
        double rx = 289 + 0.65 * 200;
        Assert.Equal(75_000 * rx / (4 * 1000.0) * (1 + 3 * Math.Pow(rx / 1000, 1.3)), fx.AirBurstOverpressurePa(1000), 6);
        // Above 550 m (scaled) there is no Mach region.
        var high = new ImpactEffects(imp with { AirBurst = AirBurstSpec.WithFraction(600, 1) });
        Assert.Equal(3.14e11 * Math.Pow(600, -2.6) * Math.Exp(-34.87 * Math.Pow(600, -1.73) * 5_000), high.AirBurstOverpressurePa(5_000), 9);
    }

    [Fact]
    public void BadInputs_AreRejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => AirBurstSpec.WithFraction(-1, 0.5));
        Assert.Throws<ArgumentOutOfRangeException>(() => AirBurstSpec.WithFraction(double.NaN, 0.5));
        Assert.Throws<ArgumentOutOfRangeException>(() => AirBurstSpec.WithFraction(double.PositiveInfinity, 0.5));
        Assert.Throws<ArgumentOutOfRangeException>(() => AirBurstSpec.WithFraction(1000, 1.01));
        Assert.Throws<ArgumentOutOfRangeException>(() => AirBurstSpec.WithFraction(1000, -0.01));
        Assert.Throws<ArgumentOutOfRangeException>(() => AirBurstSpec.WithFraction(1000, double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => AirBurstSpec.WithEnergy(1000, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => AirBurstSpec.WithEnergy(1000, double.NaN));
        var imp = ImpactorSpec.Reference(45);
        Assert.Throws<ArgumentOutOfRangeException>(() => new ImpactEffects(imp with { AirBurst = AirBurstSpec.WithEnergy(1000, imp.EnergyJ * 1.01) }));
        Assert.Throws<ArgumentException>(() => new ImpactEffects(imp with { AirBurst = new AirBurstSpec { HeightM = 1000 } }));
        Assert.Throws<ArgumentException>(() => new ImpactEffects(imp with { AirBurst = new AirBurstSpec { HeightM = 1000, EnergyJ = 1, KineticFraction = 0.1 } }));
        Assert.Throws<ArgumentOutOfRangeException>(() => imp with { ComesFromDeg = double.NaN });
        Assert.Throws<ArgumentOutOfRangeException>(() => imp with { ComesFromDeg = double.NegativeInfinity });
        // Edge values are fine: 0 m, 0 and 1, exactly the kinetic energy.
        Assert.Equal(0, new ImpactEffects(imp with { AirBurst = AirBurstSpec.WithFraction(0, 0) }).AirBurstEnergyJ);
        Assert.Null(new ImpactEffects(imp with { AirBurst = AirBurstSpec.WithEnergy(0, imp.EnergyJ) }).GroundImpactor);
    }

    /// <summary>Collins' worked example: a 75 m stony body (2,000 kg/m³) at 17 km/s breaks up at ~66 km and bursts at ~5 km.</summary>
    [Fact]
    public void PancakeHelper_MatchesCollinsExample()
    {
        double rad = 37.5, mass = 2_000 * 4.0 / 3 * Math.PI * rad * rad * rad;
        var b = AtmosphericEntry.Collins(new ImpactorSpec(mass, rad, 17_000, 45));
        output.WriteLine($"Y {b.YieldStrengthPa:E3} Pa, I_f {b.IntactFactor:F4}, z* {b.BreakupAltitudeM / 1000:F1} km, z_b {b.AirBurstAltitudeM / 1000:F2} km, v(z*) {b.SpeedAtBreakupMs:F0}, v(z_b) {b.SpeedAtAirBurstMs:F0} m/s");
        Assert.False(b.ReachesGroundIntact);
        Assert.InRange(b.BreakupAltitudeM, 60_000, 72_000);
        Assert.InRange(b.AirBurstAltitudeM, 3_000, 8_000);
        Assert.True(b.BurstsInTheAir);
        var spec = b.ToAirBurst()!;
        Assert.Equal(1, spec.KineticFraction);
        Assert.Equal(b.AirBurstAltitudeM, spec.HeightM);
        Assert.True(b.SpeedAtAirBurstMs < b.SpeedAtBreakupMs && b.SpeedAtBreakupMs <= 17_000);
        // A 2 m iron body reaches the ground in one piece (strength 10^(2.107 + 0.0624 √7800) Pa); the reference asteroid
        // breaks up but its swarm hits the ground before it has spread 7×.
        var iron = AtmosphericEntry.Collins(new ImpactorSpec(7_800 * 4.0 / 3 * Math.PI, 1, 15_000, 45));
        output.WriteLine($"2 m iron: I_f {iron.IntactFactor:F2}, ground speed {iron.SpeedAtBreakupMs:F0} m/s");
        Assert.True(iron.ReachesGroundIntact);
        Assert.Null(iron.ToAirBurst());
        var reference = AtmosphericEntry.Collins(ImpactorSpec.Reference(45));
        output.WriteLine($"reference asteroid: z* {reference.BreakupAltitudeM / 1000:F1} km, z_b {reference.AirBurstAltitudeM / 1000:F1} km");
        Assert.False(reference.BurstsInTheAir);
        // The caller's own strength is used when given.
        Assert.Equal(1e7, AtmosphericEntry.Collins(ImpactorSpec.Reference(45), 1e7).YieldStrengthPa);
    }

    /// <summary>Numbers for the report: the two Pulsar examples up-range against downrange, and air bursts at a few heights.</summary>
    [Fact]
    public void Examples_ForTheReport()
    {
        var body = new ImpactorSpec(1.5e12, 500, 17_010, 45.6) { ComesFromDeg = 315 };
        var rod = new ImpactorSpec(1.4e8, 12, 12_000, 24) { ComesFromDeg = 270 };
        foreach (var (name, imp, preset, kms, down) in new[] { ("45.6° from NW (reference asteroid)", body, "colony", new[] { 40.0, 120, 200 }, 135.0),
                                                               ("rod 24° from W (2.4 Mt)", rod, "outpost", new[] { 3.0, 6, 10 }, 90.0) })
            foreach (double km in kms)
            {
                var d = At(imp, km, down, preset); var u = At(imp, km, down + 180, preset);
                output.WriteLine($"| {name} | {km} | downrange {d.StructuresDestroyedFraction:P1} destroyed, {d.CasualtyFraction:P2} killed, {d.Exposure.OverpressurePa / 1000:G3} kPa, {d.MainCause} " +
                                 $"| up-range {u.StructuresDestroyedFraction:P1} destroyed, {u.CasualtyFraction:P2} killed, {u.Exposure.OverpressurePa / 1000:G3} kPa, {u.MainCause} |");
            }
        double rad = 37.5, mass = 2_000 * 4.0 / 3 * Math.PI * rad * rad * rad;
        var small = new ImpactorSpec(mass, rad, 17_000, 45);
        foreach (var (h, f) in new[] { (5_000.0, 1.0), (10_000, 1.0), (20_000, 1.0), (5_000, 0.5) })
            foreach (double km in new[] { 0.0, 5, 10, 20 })
            {
                var imp = small with { AirBurst = AirBurstSpec.WithFraction(h, f) };
                var r = At(imp, km, 0, "outpost");
                output.WriteLine($"| 75 m stony, {f:P0} at {h / 1000} km | {km} km | {r.StructuresDestroyedFraction:P1} destroyed, {r.CasualtyFraction:P2} killed, {r.Exposure.OverpressurePa / 1000:G3} kPa, heat {r.Exposure.ThermalJPerM2 / 1e3:G3} kJ/m², crater share {r.Exposure.CraterShare:P0}, {r.MainCause} |");
            }
        // Cost: 1,000 colonies, plain against heading plus air burst (best of three each).
        var spread = ColonyPresets.Spread(1_000);
        var both = ImpactorSpec.Reference(45) with { ComesFromDeg = 315, AirBurst = AirBurstSpec.WithFraction(20_000, 0.5) };
        double Best(ImpactorSpec i)
        {
            var ctx = ColonyImpactContext.ClosedForm(i);
            ColonyDamageModel.Evaluate(ctx, spread.Take(20));
            double best = double.MaxValue;
            for (int k = 0; k < 3; k++) { var sw = System.Diagnostics.Stopwatch.StartNew(); ColonyDamageModel.Evaluate(ctx, spread); best = Math.Min(best, sw.Elapsed.TotalMilliseconds); }
            return best;
        }
        output.WriteLine($"1,000 colonies: plain {Best(ImpactorSpec.Reference(45)):F1} ms, heading + air burst {Best(both):F1} ms");
        var refHalf = ImpactorSpec.Reference(45) with { AirBurst = AirBurstSpec.WithFraction(20_000, 0.5) };
        foreach (double km in new[] { 10.0, 40, 120 })
        {
            var r = At(refHalf, km, 0); var w = At(ImpactorSpec.Reference(45), km, 0);
            output.WriteLine($"| reference, 50 % at 20 km | {km} km | {r.StructuresDestroyedFraction:P1} destroyed, {r.CasualtyFraction:P2} killed, {r.MainCause} (whole: {w.StructuresDestroyedFraction:P1}, {w.CasualtyFraction:P2}) |");
        }
    }
}

/// <summary>Planet runs with the default, a heading and an air burst (short quick runs).</summary>
[Collection(HeavySimCollection.Name)]
public class ImpactorHeadingPlanetTests(ITestOutputHelper output)
{
    /// <summary>State hash and colony fingerprint hash of <see cref="QuickRun"/> at 45° on main @ c993db1, before the change.</summary>
    private const string StateGolden = "DAE90E1A58BD7055", ColoniesGolden = "95B972791D9918C029A5894F19643B48";

    private static PlanetImpactSim QuickRun(Action<PlanetConfig>? edit = null)
    {
        var c = PlanetConfig.Quick();
        c.MaxSimSeconds = 1.5;
        c.MinCraterSeconds = double.MaxValue;
        c.Threads = 2;
        c.ImpactAngleDeg = 45;
        c.Colonies = ColonyPresets.Sample();
        edit?.Invoke(c);
        var sim = new PlanetImpactSim(c);
        while (sim.Step()) { }
        sim.Finish();
        return sim;
    }

    [Fact]
    public void Defaults_LeaveThePlanetRunUnchanged_AndFromTheWestIsTheOldTrajectory()
    {
        var plain = QuickRun();
        output.WriteLine($"default: state {plain.StateHash()}");
        Assert.Equal(StateGolden, plain.StateHash());
        Assert.Equal(ColoniesGolden, ImpactorHeadingAirBurstTests.Hash(ColonyDamageTests.Fingerprint(plain.ColonyReports)));
        // The default trajectory travels east, so "comes from 270" reproduces the simulation exactly; the colonies then see the heading.
        var west = QuickRun(c => c.ImpactComesFromDeg = 270);
        Assert.Equal(StateGolden, west.StateHash());
        Assert.Contains("comes from 270.0°", west.ColonyContext().Source);
        Assert.Equal(90, west.ColonyContext().Effects.DownrangeBearingDeg);
    }

    [Fact]
    public void Heading_TurnsTheSimulatedTrajectory_AndAirBurstShrinksTheImpactor()
    {
        PlanetImpactSim Build(Action<PlanetConfig> edit)
        {
            var c = PlanetConfig.Quick();
            c.ImpactAngleDeg = 45;
            edit(c);
            return new PlanetImpactSim(c);
        }
        static (double Px, double Py, double Pz) Momentum(PlanetImpactSim s) => s.TotalMomentumForTests();
        var east = Momentum(Build(_ => { }));
        var south = Momentum(Build(c => c.ImpactComesFromDeg = 0));      // from the north: travels south (−y)
        output.WriteLine($"default p = ({east.Px:E3}, {east.Py:E3}, {east.Pz:E3}); from the north p = ({south.Px:E3}, {south.Py:E3}, {south.Pz:E3})");
        Assert.True(east.Px > 0 && Math.Abs(east.Py) < 1e-9 * east.Px);
        Assert.True(south.Py < 0 && Math.Abs(south.Px) < 1e-9 * -south.Py);
        Assert.Equal(east.Pz, south.Pz, Math.Abs(east.Pz) * 0.02);

        var whole = Build(_ => { });
        var half = Build(c => c.AirBurst = AirBurstSpec.WithFraction(20_000, 0.5));
        var none = Build(c => c.AirBurst = AirBurstSpec.WithFraction(20_000, 1));
        output.WriteLine($"placed impactor energy: whole {whole.ImpactEnergyJ:E3} J, half in the air {half.ImpactEnergyJ:E3} J, all in the air {none.ImpactEnergyJ:E3} J");
        Assert.InRange(half.ImpactEnergyJ / whole.ImpactEnergyJ, 0.45, 0.55);
        Assert.Equal(0, none.ImpactEnergyJ);
    }
}

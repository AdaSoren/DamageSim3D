using System.Diagnostics;
using DamageSim3D.Core.Planet;
using Xunit.Abstractions;

namespace DamageSim3D.Tests;

/// <summary>Closed-form impact effects and the colony damage model (no simulation run; fast).</summary>
public class ColonyDamageTests(ITestOutputHelper output)
{
    private const double R = 6_371_000;

    /// <summary>The repository's reference asteroid at the Collins default angle (45°).</summary>
    private static readonly ImpactorSpec Reference = ImpactorSpec.Reference(45);

    private static ColonyImpactContext ClosedForm() => ColonyImpactContext.ClosedForm(Reference);

    /// <summary>
    /// Expected values worked out by hand (independently of the C# code, in a separate script) from the Collins et al. (2005)
    /// equations for 1.5e12 kg, 500 m radius (2,865 kg/m³), 17.01 km/s, 45°, on a 6,371 km Earth with g = 9.81:
    /// E = ½mv² = 2.170e20 J = 51,865 Mt; fireball R_f = 0.002 E^⅓ = 12.02 km; fireball below the horizon beyond
    /// R·acos(1 − R_f/R) = 391 km; seismic M = 0.67 log10 E − 5.87 = 7.755; thermal thresholds × E_Mt^⅙ = 6.107.
    /// Radii by bisection of the published curves. Tolerance 1 % (the bisection itself is good to 0.5 m).
    /// </summary>
    [Fact]
    public void ImpactEffects_ReferenceAsteroid_MatchCollinsEquations()
    {
        var fx = new ImpactEffects(Reference, R, 9.81);
        void Near(double expected, double actual, string what, double tol = 0.01)
        {
            output.WriteLine($"{what}: expected {expected:G5}, got {actual:G5}");
            Assert.True(Math.Abs(actual - expected) <= tol * Math.Abs(expected), $"{what}: expected {expected}, got {actual}");
        }
        Near(2.170e20, fx.EnergyJ, "energy J", 0.001);
        Near(51_865, fx.EnergyMt, "energy Mt", 0.001);
        Near(2_865, Reference.DensityKgM3, "density", 0.001);
        Near(12_019, fx.FireballRadiusM, "fireball radius m");
        Near(0.7066, fx.MaxRadiationTimeS, "time of max radiation s");
        Near(391_394, fx.FireballHorizonM, "fireball horizon m");
        Near(7.755, fx.SeismicMagnitude, "seismic magnitude", 0.001);
        // Point values: overpressure at 100 km 87.6 kPa, at 300 km 12.1 kPa; heat at 100 km 9.50 MJ/m².
        Near(87_634, fx.OverpressurePa(100_000), "overpressure at 100 km Pa");
        Near(12_142, fx.OverpressurePa(300_000), "overpressure at 300 km Pa");
        Near(9.500e6, fx.ThermalExposure(100_000), "heat at 100 km J/m²");
        Near(6.111, fx.EffectiveMagnitude(100_000), "effective magnitude at 100 km", 0.001);
        var r = fx.Radii();
        Near(437_281, r.WindowsShatterM, "windows shatter (6.9 kPa)");
        Near(199_124, r.LightStructuresDestroyedM, "light structures half destroyed (24 kPa)");
        Near(148_077, r.MediumStructuresDestroyedM, "medium structures half destroyed (41 kPa)");
        Near(79_410, r.HeavyStructuresDestroyedM, "heavy structures half destroyed (140 kPa)");
        Near(174_042, r.ThirdDegreeBurnsM, "third-degree burns");
        Near(208_812, r.SecondDegreeBurnsM, "second-degree burns");
        Near(121_951, r.ClothingIgnitesM, "clothing ignites");
        Near(144_674, r.PlywoodIgnitesM, "plywood ignites");
        // Mercalli through Table 2 (row midpoints): VII at effective magnitude 6.0 → r = (7.755 − 1.1644 − 6.0)/0.0048 = 123.1 km;
        // IX at magnitude 7.25 → r = (7.755 − 7.25)/0.0238 = 21.2 km.
        Near(123_132, r.Mercalli7M, "Mercalli VII");
        Near(21_237, r.Mercalli9M, "Mercalli IX");
        // Crater scaling on rock at 45°: D_tc = 10.42 km, final (complex) 14.21 km; ejecta D_tc⁴/(112 r³) is 1 m at 47.2 km.
        Near(10_416, fx.TransientCraterDiameterM, "transient crater diameter m");
        Near(14_208, ImpactEffects.CollinsFinalCraterDiameterM(fx.TransientCraterDiameterM), "final crater diameter m");
        Near(47_194, r.EjectaOneMetreM, "ejecta 1 m thick");
        // Airblast, heat and shaking depend on the energy only, not on the angle.
        var vertical = new ImpactEffects(ImpactorSpec.Reference(90), R, 9.81);
        Assert.Equal(fx.OverpressurePa(50_000), vertical.OverpressurePa(50_000));
        Assert.Equal(fx.ThermalExposure(50_000), vertical.ThermalExposure(50_000));
    }

    [Fact]
    public void ImpactEffects_FallWithDistance_AndFireballSetsBelowTheHorizon()
    {
        var fx = new ImpactEffects(Reference, R);
        double last = double.MaxValue, lastT = double.MaxValue, lastM = double.MaxValue, lastE = double.MaxValue;
        for (double d = 100; d < 15_000_000; d *= 1.07)
        {
            Assert.True(fx.OverpressurePa(d) <= last); last = fx.OverpressurePa(d);
            Assert.True(fx.ThermalExposure(d) <= lastT); lastT = fx.ThermalExposure(d);
            Assert.True(fx.Mercalli(d) <= lastM + 1e-12); lastM = fx.Mercalli(d);
            Assert.True(fx.EjectaThicknessM(d) <= lastE); lastE = fx.EjectaThicknessM(d);
        }
        Assert.Equal(1, fx.FireballVisibleFraction(0), 9);
        Assert.Equal(0, fx.ThermalExposure(fx.FireballHorizonM + 1_000));
        Assert.True(fx.ThermalExposure(fx.FireballHorizonM - 50_000) > 0);
        // The published fits nearly join at 60 km (0.0238·60 = 1.428 vs 0.0048·60 + 1.1644 = 1.452: a 0.0244 drop) and drop by
        // 0.283 at 700 km (eq. 41b: 0.0048·700 + 1.1644 = 4.5244; eq. 41c: 1.66·log10(700/6371) + 6.399 = 4.8069).
        Assert.Equal(0.0244, fx.EffectiveMagnitude(59_999.999) - fx.EffectiveMagnitude(60_000), 4);
        Assert.Equal(0.2825, fx.EffectiveMagnitude(699_999.999) - fx.EffectiveMagnitude(700_000), 4);
    }

    /// <summary>Collins Table 2 rows: the curve passes through each row's middle at the mean of its intensities.</summary>
    [Fact]
    public void Mercalli_FollowsCollinsTable2()
    {
        (double M, double I)[] rows = [(0, 1), (0.5, 1), (1.5, 1), (2.5, 1.5), (3.5, 3.5), (4.5, 4.5), (5.5, 6.5), (6.5, 7.5), (7.5, 9.5), (8.5, 10.5), (9.5, 12), (11, 12)];
        foreach (var (m, i) in rows) Assert.Equal(i, ImpactEffects.MercalliOf(m), 12);
        // Linear between rows: magnitude 3 → (1.5 + 3.5)/2 = 2.5; 6 → 7; 7 → 8.5; 9 → 11.25.
        Assert.Equal(2.5, ImpactEffects.MercalliOf(3), 12);
        Assert.Equal(7, ImpactEffects.MercalliOf(6), 12);
        Assert.Equal(8.5, ImpactEffects.MercalliOf(7), 12);
        Assert.Equal(11.25, ImpactEffects.MercalliOf(9), 12);
        double last = 0;
        for (double m = -2; m < 12; m += 0.01) { double i = ImpactEffects.MercalliOf(m); Assert.True(i >= last); last = i; }
    }

    /// <summary>
    /// Eq. 41c by hand for the reference impact (M = 7.7554) on a 6,371 km Earth, Δ = r / R_E in radians:
    /// 1,000 km: log10(0.15696) = −0.80421 → 7.7554 + 1.33499 − 6.399 = 2.6914 (Mercalli 1.88);
    /// 2,000 km: log10(0.31392) = −0.50318 → 2.1917 (1.35); 5,000 km: log10(0.78481) = −0.10524 → 1.5311 (1.02).
    /// The near and middle ranges: 30 km 7.0414 (8.58), 100 km 6.1110 (7.11), 300 km 5.1510 (5.80).
    /// </summary>
    [Fact]
    public void EffectiveMagnitude_MatchesEquation41_InAllThreeRanges()
    {
        var fx = new ImpactEffects(Reference, R, 9.81);
        foreach (var (km, m, i) in new[] { (30.0, 7.0414, 8.583), (100, 6.1110, 7.111), (300, 5.1510, 5.802),
                                           (1000, 2.6914, 1.883), (2000, 2.1917, 1.346), (5000, 1.5311, 1.016) })
        {
            output.WriteLine($"{km} km: effective magnitude {fx.EffectiveMagnitude(km * 1000):F4} (expected {m}), Mercalli {fx.Mercalli(km * 1000):F3} (expected {i})");
            Assert.Equal(m, fx.EffectiveMagnitude(km * 1000), 3);
            Assert.Equal(i, fx.Mercalli(km * 1000), 2);
        }
        // Within each range Mercalli never increases with distance; across the boundaries it only drops.
        foreach (var (a, b) in new[] { (0.0, 59_999.0), (60_000.0, 699_999.0), (700_000.0, Math.PI * R) })
        {
            double last = double.MaxValue;
            for (double d = a; d <= b; d += (b - a) / 2000) { double i = fx.Mercalli(d); Assert.True(i <= last + 1e-12, $"Mercalli rises at {d / 1000:F1} km"); last = i; }
        }
        Assert.True(fx.Mercalli(700_000) < fx.Mercalli(699_999.999));
    }

    [Fact]
    public void Colony_InsideTheCrater_IsDestroyed()
    {
        var ctx = ClosedForm();
        output.WriteLine($"crater radius {ctx.CraterRadiusM:F0} m");
        var c = ColonyPresets.Outpost("ground zero").PlaceAt(500, 0);
        var r = ColonyDamageModel.Evaluate(ctx, c);
        output.WriteLine($"{r.Name}: destroyed {r.StructuresDestroyedFraction:P2}, killed {r.CasualtyFraction:P2}, cause {r.MainCause}; {ColonyDamageModel.ByKind(r)}");
        Assert.True(r.StructuresDestroyedFraction >= 0.99);
        Assert.True(r.CasualtyFraction >= 0.99);
        Assert.Equal(DamageMechanism.Crater, r.MainCause);
        Assert.Equal(ColonyDamageLevel.Destroyed, r.Level);
        // The deep mine goes with the crater too: burial does not save it.
        Assert.True(r.Structures.Single(s => s.Kind == "mine").DestroyedFraction >= 0.99);
    }

    [Fact]
    public void Damage_FallsMonotonicallyWithDistance_ForEveryMechanism()
    {
        var ctx = ClosedForm();
        ColonyDamageReport? prev = null;
        int n = 0;
        for (double km = 1; km < 12_000; km *= 1.05)
        {
            var c = ColonyPresets.MidColony().PlaceAt(km * 1000, 37);
            c.FootprintRadiusM = 300;
            var r = ColonyDamageModel.Evaluate(ctx, c);
            if (prev != null)
            {
                const double eps = 1e-12;
                Assert.True(r.StructuresDestroyedFraction <= prev.StructuresDestroyedFraction + eps, $"destroyed rises at {km:F1} km");
                Assert.True(r.StructuresDamagedFraction <= prev.StructuresDamagedFraction + eps, $"damaged rises at {km:F1} km");
                Assert.True(r.CasualtyFraction <= prev.CasualtyFraction + eps, $"casualties rise at {km:F1} km");
                Assert.True(r.Level <= prev.Level, $"level rises at {km:F1} km");
                for (int m = 0; m < r.Mechanisms.Count; m++)
                {
                    Assert.True(r.Mechanisms[m].StructuresDestroyedAlone <= prev.Mechanisms[m].StructuresDestroyedAlone + eps, $"{r.Mechanisms[m].Mechanism} destruction rises at {km:F1} km");
                    Assert.True(r.Mechanisms[m].CasualtiesAlone <= prev.Mechanisms[m].CasualtiesAlone + eps, $"{r.Mechanisms[m].Mechanism} casualties rise at {km:F1} km");
                }
            }
            prev = r;
            n++;
        }
        output.WriteLine($"{n} distances checked; at 12,000 km: destroyed {prev!.StructuresDestroyedFraction:E2}, killed {prev.CasualtyFraction:E2}");
        Assert.Equal(DamageMechanism.None, prev.MainCause);
        Assert.Equal(ColonyDamageLevel.Intact, prev.Level);
    }

    [Fact]
    public void Underground_Structures_SurviveAirblastAndHeat_BetterThanSurfaceOnes()
    {
        var ctx = ClosedForm();
        foreach (double km in new[] { 60.0, 100, 150, 200 })
        {
            var c = new ColonySite
            {
                Name = "pair", FootprintRadiusM = 200, Population = 10_000,
                Structures =
                [
                    new() { Kind = "surface", Count = 10, Hardness = StructureHardness.Medium, Occupancy = 1 },
                    new() { Kind = "buried", Count = 10, Hardness = StructureHardness.Medium, BurialDepthM = 20, Occupancy = 1 },
                ],
            }.PlaceAt(km * 1000, 0);
            var r = ColonyDamageModel.Evaluate(ctx, c);
            var s = r.Structures[0]; var b = r.Structures[1];
            double Alone(StructureDamage x, DamageMechanism m) => x.DestroyedAloneByMechanism[(int)m];
            output.WriteLine($"{km} km: surface {s.DestroyedFraction:P1} (blast {Alone(s, DamageMechanism.Airblast):P1}, heat {Alone(s, DamageMechanism.Thermal):P1}, quake {Alone(s, DamageMechanism.Seismic):P1}); " +
                             $"buried {b.DestroyedFraction:P1} (blast {Alone(b, DamageMechanism.Airblast):P1}, heat {Alone(b, DamageMechanism.Thermal):P1}, quake {Alone(b, DamageMechanism.Seismic):P1})");
            Assert.True(Alone(b, DamageMechanism.Airblast) < Alone(s, DamageMechanism.Airblast));
            Assert.Equal(0, Alone(b, DamageMechanism.Thermal));
            Assert.True(Alone(s, DamageMechanism.Thermal) > 0);
            // Shaking and the crater spare nobody.
            Assert.Equal(Alone(s, DamageMechanism.Seismic), Alone(b, DamageMechanism.Seismic));
            Assert.Equal(Alone(s, DamageMechanism.Crater), Alone(b, DamageMechanism.Crater));
            Assert.True(b.DestroyedFraction < s.DestroyedFraction);
        }
    }

    [Fact]
    public void Evaluation_IsDeterministic_AndCheap_ForAThousandColonies()
    {
        var ctx = ClosedForm();
        var colonies = ColonyPresets.Spread(1_000);
        ColonyDamageModel.Evaluate(ctx, colonies.Take(20)); // warm up the JIT
        var times = new List<double>();
        List<ColonyDamageReport> a = [], b = [];
        for (int i = 0; i < 5; i++)
        {
            var sw = Stopwatch.StartNew();
            var r = ColonyDamageModel.Evaluate(ctx, colonies);
            times.Add(sw.Elapsed.TotalMilliseconds);
            if (i == 0) a = r; else b = r;
        }
        times.Sort();
        output.WriteLine($"1000 colonies: best {times[0]:F2} ms, median {times[2]:F2} ms, worst {times[^1]:F2} ms");
        Assert.Equal(Fingerprint(a), Fingerprint(b));
        // Budget 50 ms; the best of five is compared so a busy machine does not fail the test.
        Assert.True(times[0] < 50, $"1000 colonies took {times[0]:F1} ms");
    }

    [Fact]
    public void ColonyFile_RoundTrips_AndPlacesPresetsByDistance()
    {
        var sample = ColonyPresets.Sample();
        string json = ColonyFile.Serialize(sample);
        var (back, lat, lon) = ColonyFile.Parse(json);
        Assert.Equal(0, lat); Assert.Equal(0, lon);
        Assert.Equal(sample.Count, back.Count);
        var ctx = ClosedForm();
        Assert.Equal(Fingerprint(ColonyDamageModel.Evaluate(ctx, sample)), Fingerprint(ColonyDamageModel.Evaluate(ctx, back)));

        const string text = """
            { "impactLatitudeDeg": 10, "impactLongitudeDeg": 20,
              "colonies": [
                { "name": "Harbour", "preset": "colony", "distanceKm": 40, "bearingDeg": 90 },
                { "name": "Camp", "latitudeDeg": 10.5, "longitudeDeg": 20, "footprintRadiusM": 300, "population": 900,
                  "structures": [ { "kind": "habitat", "count": 8, "hardness": "Light", "occupancy": 1 },
                                  { "kind": "mine", "count": 1, "hardness": "Heavy", "burialDepthM": 200 } ] } ] }
            """;
        var (list, ilat, ilon) = ColonyFile.Parse(text);
        Assert.Equal(10, ilat); Assert.Equal(20, ilon);
        var (d, brg) = ColonyGeometry.DistanceAndBearing(ilat, ilon, list[0].LatitudeDeg, list[0].LongitudeDeg, R);
        Assert.Equal(40_000, d, 3);
        Assert.Equal(90, brg, 6);
        Assert.Equal(StructureHardness.Light, list[1].Structures[0].Hardness);
        Assert.Equal(200, list[1].Structures[1].BurialDepthM);
        Assert.Equal(900, list[1].Population);
    }

    [Fact]
    public void SampleColonies_PrintTable()
    {
        var reports = ColonyDamageModel.Evaluate(ClosedForm(), ColonyPresets.Sample());
        foreach (var line in ColonyDamageModel.Table(reports)) output.WriteLine(line);
        foreach (var r in reports) output.WriteLine($"{r.Name}: {ColonyDamageModel.ByKind(r)}");
        Assert.Equal(ColonyDamageLevel.Destroyed, reports[0].Level);
        Assert.Equal(ColonyDamageLevel.Intact, reports[^1].Level);
    }

    /// <summary>Every number of every report, bit for bit.</summary>
    internal static string Fingerprint(IEnumerable<ColonyDamageReport> reports)
    {
        var sb = new System.Text.StringBuilder();
        void D(double x) => sb.Append(BitConverter.DoubleToInt64Bits(x)).Append(',');
        foreach (var r in reports)
        {
            sb.Append(r.Name).Append('|').Append(r.Casualties).Append('|').Append(r.MainCause).Append('|').Append(r.Level).Append('|');
            D(r.CasualtyFraction); D(r.StructuresDestroyedFraction); D(r.StructuresDamagedFraction);
            var e = r.Exposure;
            D(e.DistanceM); D(e.BearingDeg); D(e.CraterShare); D(e.EjectaThicknessM); D(e.OverpressurePa); D(e.ThermalJPerM2); D(e.Mercalli);
            foreach (var s in r.Structures) { D(s.DestroyedFraction); D(s.DamagedFraction); foreach (var x in s.DestroyedAloneByMechanism) D(x); }
            foreach (var m in r.Mechanisms) { D(m.CasualtiesAlone); D(m.StructuresDestroyedAlone); D(m.CasualtyShare); D(m.DestroyedShare); }
            sb.Append('\n');
        }
        return sb.ToString();
    }
}

[Trait("Category", "Benchmark")]
public class ColonyBenchmarkTests(ITestOutputHelper output)
{
    /// <summary>
    /// The medium preset with no colonies and with 20 colonies, three runs each, alternating (slow: about a minute and a half).
    /// DAMAGESIM_BENCH=1 to run. Also times 1,000 colonies against the finished run.
    /// </summary>
    [BenchmarkFact]
    public void Planet_MediumPreset_ColoniesCostNothing()
    {
        var twenty = ColonyPresets.Spread(20);
        var rows = new List<string>();
        string? hash0 = null, hash20 = null;
        PlanetImpactSim? last = null;
        for (int run = 0; run < 3; run++)
            foreach (bool withColonies in new[] { false, true })
            {
                var cfg = PlanetConfig.Preset("medium");
                if (withColonies) cfg.Colonies = twenty;
                var r = PlanetBenchmark.Run(cfg);
                Assert.Equal("", r.Ledger);
                string h = r.Sim.StateHash();
                if (withColonies) { hash20 ??= h; Assert.Equal(hash20, h); last = r.Sim; } else { hash0 ??= h; Assert.Equal(hash0, h); }
                rows.Add($"run {run + 1}, {(withColonies ? 20 : 0),2} colonies: total {r.TotalS:F2} s (dynamic {r.DynamicS:F2}, finish {r.FinishS:F2}); colony assessment {r.Sim.ColonyEvaluationMs:F2} ms; state {h}");
            }
        Assert.Equal(hash0, hash20);
        var thousand = ColonyPresets.Spread(1_000);
        last!.EvaluateColonies(thousand.Take(10));
        var sw = Stopwatch.StartNew();
        last.EvaluateColonies(thousand);
        rows.Add($"1,000 colonies against the finished medium run (crater and ejecta fit included): {sw.Elapsed.TotalMilliseconds:F2} ms");
        foreach (var row in rows) output.WriteLine(row);
    }
}

/// <summary>Colonies in a (quick) simulated impact: three short runs shared by the tests below.</summary>
public sealed class ColonySimFixture
{
    public readonly PlanetImpactSim WithColonies, WithColoniesOneThread, Without;
    public readonly List<ColonySite> Colonies;

    public ColonySimFixture()
    {
        Colonies = ColonyPresets.Sample();
        Colonies.Insert(0, ColonyPresets.Outpost("dead centre").PlaceAt(0, 0));
        PlanetImpactSim Run(int threads, bool colonies)
        {
            var c = PlanetConfig.Quick();
            c.MaxSimSeconds = 4;
            c.MinCraterSeconds = double.MaxValue;
            c.Threads = threads;
            if (colonies) c.Colonies = Colonies;
            var sim = new PlanetImpactSim(c);
            while (sim.Step()) { }
            sim.Finish();
            return sim;
        }
        WithColonies = Run(2, true);
        WithColoniesOneThread = Run(1, true);
        Without = Run(2, false);
    }
}

[Collection(HeavySimCollection.Name)]
public class ColonySimTests(ColonySimFixture f, ITestOutputHelper output) : IClassFixture<ColonySimFixture>
{
    [Fact]
    public void NoColonies_LeaveTheRunUnchanged()
    {
        Assert.Empty(f.Without.ColonyReports);
        Assert.Equal(f.Without.StateHash(), f.WithColonies.StateHash());
        Assert.Equal(f.Without.TransientCrater, f.WithColonies.TransientCrater);
        Assert.Equal(f.Without.FinalCrater, f.WithColonies.FinalCrater);
        Assert.Equal(f.Without.Landings, f.WithColonies.Landings);
        Assert.Equal(f.Colonies.Count, f.WithColonies.ColonyReports.Count);
    }

    [Fact]
    public void Reports_AreIdentical_AtOneAndTwoThreads()
    {
        Assert.Equal(f.WithColonies.StateHash(), f.WithColoniesOneThread.StateHash());
        Assert.Equal(ColonyDamageTests.Fingerprint(f.WithColonies.ColonyReports), ColonyDamageTests.Fingerprint(f.WithColoniesOneThread.ColonyReports));
        // And evaluating again gives the same bits.
        Assert.Equal(ColonyDamageTests.Fingerprint(f.WithColonies.ColonyReports), ColonyDamageTests.Fingerprint(f.WithColonies.EvaluateColonies(f.Colonies)));
    }

    [Fact]
    public void ColonyAtTheImpactPoint_IsDestroyed_AndDamageFallsWithDistance()
    {
        var sim = f.WithColonies;
        var fit = sim.EjectaFit();
        output.WriteLine($"crater: transient r {sim.TransientCrater.RadiusM:F0} m, final r {sim.FinalCrater.RadiusM:F0} m; solid ejecta beyond rim {fit.SimSolidVolumeBeyondRimM3 / 1e9:F2} km³; " +
                         $"A sim {fit.SimAmplitudeM4:E3} vs Collins {fit.CollinsAmplitudeM4:E3} m⁴; {sim.ColonyContext().Source}; evaluation {sim.ColonyEvaluationMs:F2} ms");
        foreach (var line in ColonyDamageModel.Table(sim.ColonyReports)) output.WriteLine(line);
        var centre = sim.ColonyReports[0];
        Assert.True(centre.StructuresDestroyedFraction >= 0.99 && centre.CasualtyFraction >= 0.99);
        Assert.Equal(DamageMechanism.Crater, centre.MainCause);
        var byDistance = sim.ColonyReports.OrderBy(r => r.DistanceM).ToList();
        // Same preset at growing distance: outposts at 0, 2.5, 8, 12.5 km.
        var outposts = byDistance.Where(r => r.Population == 2_000).ToList();
        for (int i = 1; i < outposts.Count; i++)
            Assert.True(outposts[i].CasualtyFraction <= outposts[i - 1].CasualtyFraction);
        Assert.True(sim.ColonyEvaluationMs < 50);
    }

    [Fact]
    public void Renders_WithoutColonies_AreUnchanged_AndWithColonies_ShowMarkers()
    {
        var sim = f.WithColonies;
        PlanetRender3D.Options O() => new() { Width = 240, Height = 160, Threads = 2, Title = "TEST" };
        var plain = PlanetRender3D.Cutaway(sim, O());
        var empty = O(); empty.Colonies = [];
        Assert.Equal(plain.Rgb, PlanetRender3D.Cutaway(sim, empty).Rgb);
        var marked = O(); marked.Colonies = sim.ColonyReports;
        Assert.NotEqual(plain.Rgb, PlanetRender3D.Cutaway(sim, marked).Rgb);
        var earth = PlanetRender3D.Earth(sim, 240, 180, 2);
        Assert.Equal(earth.Rgb, PlanetRender3D.Earth(sim, 240, 180, 2, null).Rgb);
        var earthMarked = PlanetRender3D.Earth(sim, 240, 180, 2, sim.ColonyReports);
        Assert.NotEqual(earth.Rgb, earthMarked.Rgb);
        // The destroyed colonies' red shows up.
        var red = ColonyDamageModel.LevelColour(ColonyDamageLevel.Destroyed);
        Assert.Contains(earthMarked.Rgb.Chunk(3), c => c[0] == red.R && c[1] == red.G && c[2] == red.B);
    }
}

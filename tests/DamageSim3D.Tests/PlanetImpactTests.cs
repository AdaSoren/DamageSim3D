using DamageSim3D.Core.Planet;
using Xunit.Abstractions;

namespace DamageSim3D.Tests;

public class PlanetImpactTests(ITestOutputHelper output)
{
    private static PlanetConfig Quick(double simSeconds = 4)
    {
        var c = PlanetConfig.Quick();
        c.MaxSimSeconds = simSeconds;
        c.MinCraterSeconds = double.MaxValue; // run to the time cap
        return c;
    }

    // ------------------------------------------------------------------ planet and presets

    [Fact]
    public void PlanetModel_HasEarthMass_LayersAndHydrostaticRest()
    {
        var p = new PlanetModel();
        Assert.InRange(p.TotalMassKg, 5.97e24, 5.975e24);
        Assert.Equal(4_000, p.R - p.SeaFloorR, 6);
        Assert.InRange(p.Gravity(p.R), 9.7, 9.9);
        Assert.Equal(0, p.RestPressure(p.R + 10));
        // Pressure grows with depth; about 40 MPa under 4 km of sea water.
        Assert.InRange(p.RestPressure(p.SeaFloorR), 3.9e7, 4.2e7);
        double last = -1;
        for (double d = 0; d < 6_000_000; d += 50_000)
        {
            double pr = p.RestPressure(p.R - d);
            Assert.True(pr >= last);
            last = pr;
        }
        Assert.True(p.PhiRel(p.R - 1000) < 0 && p.PhiRel(p.R + 1000) > 0);
    }

    [Fact]
    public void Presets_HaveTheAdvertisedFinestBlocks()
    {
        Assert.Equal(1000, PlanetConfig.Preset("coarse").BlockSize(PlanetConfig.Preset("coarse").MaxLevel));
        Assert.Equal(500, PlanetConfig.Preset("medium").BlockSize(PlanetConfig.Preset("medium").MaxLevel));
        Assert.Equal(250, PlanetConfig.Preset("fine").BlockSize(PlanetConfig.Preset("fine").MaxLevel));
        Assert.Equal(512_000, new PlanetConfig().BaseBlockM);
        Assert.Throws<ArgumentException>(() => PlanetConfig.Preset("huge"));
        Assert.Equal(PlanetConfig.ThreadCap, new PlanetConfig { Threads = 16 }.EffectiveThreads);
    }

    [Fact]
    public void LargestRemainder_SplitsExactly()
    {
        long[] a = PlanetImpactSim.LargestRemainder(1_000_003, [1, 2, 3, 0.5]);
        Assert.Equal(1_000_003, a.Sum());
        long[] b = PlanetImpactSim.LargestRemainder(-17, [1, 1, 1]);
        Assert.Equal(-17, b.Sum());
        long[] c = PlanetImpactSim.LargestRemainder(5, [0, 0]);
        Assert.Equal(5, c.Sum());
    }

    // ------------------------------------------------------------------ rest state

    [Fact]
    public void RestingPlanet_StaysAtRest_WhenWoken()
    {
        var c = Quick();
        c.NoImpactor = true;
        var sim = new PlanetImpactSim(c);
        sim.WakeAround(sim.ImpX, sim.ImpY, sim.ImpZ - 2_000, 12_000);
        for (int i = 0; i < 40 && sim.Step(); i++) { }
        double v = sim.MaxLeafSpeed();
        output.WriteLine($"max speed after 40 steps at rest: {v:E2} m/s, t = {sim.Time:F2} s");
        Assert.True(v < 0.05, $"resting planet should not move (max {v} m/s)");
        Assert.Equal("", sim.CheckLedgers());
        Assert.Equal(0, sim.Stats.Launched);
    }

    // ------------------------------------------------------------------ impact

    [Fact]
    public void Impact_KeepsBothLedgersExact_ThroughLandingAndSettle()
    {
        var sim = new PlanetImpactSim(Quick(6));
        Assert.InRange(sim.ImpactEnergyJ, 2.15e20, 2.19e20);
        int steps = 0;
        while (sim.Step())
            if (++steps % 25 == 0) Assert.Equal("", sim.CheckLedgers());
        Assert.Equal(PlanetStopReason.SimTimeCap, sim.StopReason);
        Assert.Equal("", sim.CheckLedgers());
        Assert.True(sim.Stats.Launched > 0, "ejecta should launch");
        sim.Finish();
        Assert.Equal("", sim.CheckLedgers());
        Assert.Equal(0, sim.FlyingCount);
        Assert.True(sim.TransientCrater.VolumeKm3 > 1, $"a crater should form (volume {sim.TransientCrater.VolumeKm3} km³)");
        Assert.True(sim.Settled.Converged);
        Assert.True(sim.Settled.HeatJ >= 0, "sliding down releases heat");
        Assert.True(sim.FinalCrater.DepthM <= sim.TransientCrater.DepthM + 1);
        Assert.True(sim.Stats.MaxBudgetRatio < 1.05, $"energy budget ratio {sim.Stats.MaxBudgetRatio}");
        output.WriteLine($"transient {sim.TransientCrater}, final {sim.FinalCrater}, steps {sim.Steps}, launched {sim.Stats.Launched}");
    }

    [Fact]
    public void Impactor_IsNeverCountedAsEscaping()
    {
        // 17 km/s is above escape speed, but it moves inward: it must not be launched or escape.
        var sim = new PlanetImpactSim(Quick(1));
        sim.Step();
        Assert.Equal(0, sim.Stats.Escaped);
        Assert.Equal(0, sim.EscapedMass[(int)PlanetMaterial.Impactor]);
        while (sim.Step()) { }
        // Whatever escapes later is outward-moving ejecta, far less than the impactor.
        Assert.True(sim.EscapedMass.Sum() * PlanetUnits.KgPerMassUnit < 0.5 * sim.Config.ImpactorMassKg);
    }

    [Fact]
    public void CraterStable_StopsTheRun_WithAClearReason()
    {
        var c = PlanetConfig.Quick();
        c.MaxSimSeconds = 120;
        var sim = new PlanetImpactSim(c);
        while (sim.Step()) { }
        output.WriteLine($"{sim.StopReason}: {sim.StopMessage}");
        Assert.Equal(PlanetStopReason.CraterStable, sim.StopReason);
        Assert.Contains("stopped growing", sim.StopMessage);
        Assert.False(double.IsNaN(sim.StableTime));
        Assert.True(sim.History.Count >= 5);
    }

    [Fact]
    public void Determinism_OneThreadEqualsSixThreads()
    {
        var (h1, h6, same) = PlanetBenchmark.Determinism(Quick(), 40);
        output.WriteLine($"1 thread {h1}, 6 threads {h6}");
        Assert.True(same);
    }

    // ------------------------------------------------------------------ ejecta arcs

    [Theory]
    [InlineData(800, 45)]
    [InlineData(2_500, 60)]
    [InlineData(6_000, 30)]
    [InlineData(400, 89.99)]
    public void ClosedFormArc_MatchesNumericalOrbit(double speed, double elevationDeg)
    {
        var planet = new PlanetModel();
        double gm = planet.GM, r0 = planet.R;
        double el = elevationDeg * Math.PI / 180;
        var p = new EjectaParcel { X = 0, Y = 0, Z = r0, Vx = speed * Math.Cos(el), Vy = 0, Vz = speed * Math.Sin(el) };
        Assert.True(PlanetImpactSim.PlanArc(p, gm, r0));
        // RK4 under point-mass gravity until the radius falls back to r0.
        double x = p.X, y = p.Y, z = p.Z, vx = p.Vx, vy = p.Vy, vz = p.Vz, t = 0, h = 0.01;
        void Acc(double ax, double ay, double az, out double gx, out double gy, out double gz)
        {
            double r = Math.Sqrt(ax * ax + ay * ay + az * az), k = -gm / (r * r * r);
            gx = k * ax; gy = k * ay; gz = k * az;
        }
        double prevR = r0;
        while (true)
        {
            Acc(x, y, z, out var a1x, out var a1y, out var a1z);
            double x2 = x + 0.5 * h * vx, y2 = y + 0.5 * h * vy, z2 = z + 0.5 * h * vz, v2x = vx + 0.5 * h * a1x, v2y = vy + 0.5 * h * a1y, v2z = vz + 0.5 * h * a1z;
            Acc(x2, y2, z2, out var a2x, out var a2y, out var a2z);
            double x3 = x + 0.5 * h * v2x, y3 = y + 0.5 * h * v2y, z3 = z + 0.5 * h * v2z, v3x = vx + 0.5 * h * a2x, v3y = vy + 0.5 * h * a2y, v3z = vz + 0.5 * h * a2z;
            Acc(x3, y3, z3, out var a3x, out var a3y, out var a3z);
            double x4 = x + h * v3x, y4 = y + h * v3y, z4 = z + h * v3z, v4x = vx + h * a3x, v4y = vy + h * a3y, v4z = vz + h * a3z;
            Acc(x4, y4, z4, out var a4x, out var a4y, out var a4z);
            x += h / 6 * (vx + 2 * v2x + 2 * v3x + v4x); y += h / 6 * (vy + 2 * v2y + 2 * v3y + v4y); z += h / 6 * (vz + 2 * v2z + 2 * v3z + v4z);
            vx += h / 6 * (a1x + 2 * a2x + 2 * a3x + a4x); vy += h / 6 * (a1y + 2 * a2y + 2 * a3y + a4y); vz += h / 6 * (a1z + 2 * a2z + 2 * a3z + a4z);
            t += h;
            double r = Math.Sqrt(x * x + y * y + z * z);
            if (t > 1 && r < r0) { double f = (prevR - r0) / (prevR - r), back = h * (1 - f); t -= back; x -= back * vx; y -= back * vy; z -= back * vz; break; }
            prevR = r;
        }
        double dist = Math.Sqrt((x - p.LX) * (x - p.LX) + (y - p.LY) * (y - p.LY) + (z - p.LZ) * (z - p.LZ));
        output.WriteLine($"v={speed} el={elevationDeg}: closed form {p.LandTime:F2} s, numeric {t:F2} s, landing points {dist:F1} m apart");
        Assert.Equal(t, p.LandTime, 0.05);
        Assert.True(dist < 5, $"landing points {dist} m apart");
        // Same speed on landing, radial part reversed.
        double ls = Math.Sqrt(p.LVx * p.LVx + p.LVy * p.LVy + p.LVz * p.LVz);
        Assert.Equal(speed, ls, 6);
        Assert.True(p.LVx * p.LX + p.LVy * p.LY + p.LVz * p.LZ < 0);
    }

    [Fact]
    public void Unbound_OutwardParcel_IsPlannedAsEscaping()
    {
        var planet = new PlanetModel();
        var p = new EjectaParcel { X = 0, Y = 0, Z = planet.R, Vz = 12_000 };
        Assert.False(PlanetImpactSim.PlanArc(p, planet.GM, planet.R));
    }

    // ------------------------------------------------------------------ pictures

    [Fact]
    public void Render3D_CutawayAndEarth_WritePngs()
    {
        var sim = new PlanetImpactSim(Quick(1));
        while (sim.Step()) { }
        var o = new PlanetRender3D.Options { Width = 160, Height = 100, Threads = 2, Title = "TEST" };
        var cut = PlanetRender3D.Cutaway(sim, o);
        var earth = PlanetRender3D.Earth(sim, 160, 120, 2);
        Assert.Equal(160 * 100 * 3, cut.Rgb.Length);
        // Something besides background was drawn: more than a handful of distinct colours.
        Assert.True(cut.Rgb.Chunk(3).Select(c => (c[0], c[1], c[2])).Distinct().Count() > 20);
        Assert.True(earth.Rgb.Chunk(3).Select(c => (c[0], c[1], c[2])).Distinct().Count() > 20);
        string path = Path.Combine(Path.GetTempPath(), $"planet3d-{Guid.NewGuid():N}.png");
        try
        {
            PlanetImage.SavePng(path, cut);
            Assert.True(new FileInfo(path).Length > 100);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void CrossSection_WritesAPng()
    {
        var sim = new PlanetImpactSim(Quick(1));
        while (sim.Step()) { }
        var panel = PlanetImage.CrossSection(sim, 200);
        string path = Path.Combine(Path.GetTempPath(), $"planet-test-{Guid.NewGuid():N}.png");
        try
        {
            PlanetImage.SavePng(path, panel, panel);
            byte[] head = File.ReadAllBytes(path)[..8];
            Assert.Equal(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }, head);
        }
        finally { File.Delete(path); }
    }
}

[Trait("Category", "Benchmark")]
public class PlanetImpactBenchmarkTests(ITestOutputHelper output)
{
    /// <summary>The medium preset end to end (slow: about 10–15 s on the reference laptop). DAMAGESIM_BENCH=1 to run.</summary>
    [BenchmarkFact]
    public void Planet_MediumPreset_ResolvesWithinAMinute_WithExactLedgers()
    {
        var r = PlanetBenchmark.Run(PlanetConfig.Preset("medium"), output.WriteLine, 5);
        output.WriteLine(PlanetBenchmark.TableHeader);
        output.WriteLine(PlanetBenchmark.TableRow(r));
        Assert.Equal("", r.Ledger);
        Assert.Equal(PlanetStopReason.CraterStable, r.Sim.StopReason);
        Assert.True(r.TotalS < 60, $"medium preset should resolve in under a minute (took {r.TotalS:F1} s)");
        Assert.InRange(r.Sim.TransientCrater.DepthM, 1_000, 4_000);
        Assert.InRange(r.Sim.TransientCrater.VolumeKm3, 10, 120);
        Assert.True(r.Sim.Stats.MaxBudgetRatio < 2.0);
    }
}

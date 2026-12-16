using System.Diagnostics;
using System.Numerics;
using DamageSim3D.Core.Ballistics;
using DamageSim3D.Core.GasFire;
using DamageSim3D.Core.Geometry;
using DamageSim3D.Core.Model;
using Xunit.Abstractions;

namespace DamageSim3D.Tests;

/// <summary>
/// Integration feedback on the placed-ship API: contents fill, exact solids for blast and fragments, metal fires over time,
/// and point ends within a tolerance (docs/placed-ship.md, docs/fire.md).
/// </summary>
[Collection(HeavySimCollection.Name)]
public class PulsarFeedbackTests(ITestOutputHelper output)
{
    private static readonly ArmourSpec Armour = ArmourSpec.FromBelt(ArmourMaterial.Aluminium, 20f);
    private static readonly MaterialSpec Tungsten = new("tungsten", 19_300, 134, 173, 3695, 750e6, 980e6, 294);
    private static readonly MaterialSpec Kerosene = new("kero", 800, 2000, 0.15, 230, 0, 0, 0) { HeatOfCombustionJKg = 43e6, IgnitionTemperatureK = 483, StoichO2PerKg = 3.4 };
    private static readonly MaterialSpec Magnesium = new("magnesium", 1740, 1020, 156, 923, 90e6, 200e6, 35) { HeatOfCombustionJKg = 24.7e6 };

    private static ComponentSpec Comp(string id, ComponentCategory cat, float vol = 10f, float hp = 100f) => new(id, id, cat, vol * 500f, vol, hp);

    private static ShipSpec Hull(params ComponentSpec[] comps) => new("hull", "Hull", "test", 0f, 0f, 0f, Armour, comps)
    {
        Stations = new[] { new HullStationSpec(-12f, -8f, 8f, 8f), new HullStationSpec(12f, -8f, 8f, 8f) },
        BulkheadX = new[] { -6f, 6f },
        Materials = new Dictionary<string, MaterialSpec> { ["tungsten"] = Tungsten, ["kero"] = Kerosene, ["magnesium"] = Magnesium },
    };

    /// <summary>A 1000 m³ hold (10 m cube) of tungsten, plus a split kerosene tank; the hold's block may carry a fill.</summary>
    private static ShipSpec Hold(SolidSpec? hold = null, float? fuelFill = null)
    {
        var cube = hold ?? new SolidSpec(SolidShape.Box, new Vector3(0f, 0f, 0f), Vector2.UnitX, 10f, 10f, 10f) { IsContents = true, MaterialKey = "tungsten" };
        var tankSolid = new SolidSpec(SolidShape.Cylinder, new Vector3(8f, 0f, 0f), Vector2.UnitX, 3f, 2f, 2f) { IsContents = true, MaterialKey = "kero", ContentsFill = fuelFill };
        return Hull(
            Comp("hold", ComponentCategory.Cargo, 1000f, 400f) with { Solids = new[] { cube } },
            Comp("tank", ComponentCategory.FuelTank, 9f, 200f) with { Solids = new[] { tankSolid } });
    }

    // ------------------------------------------------------------------ 1. contents fill

    [Fact]
    public void ContentsFill_Default_IsFullAtDensity()
    {
        var model = TestTargets.Build(Hold());
        var hold = model.ContentsBlocks[0];
        Assert.Equal(1000f, hold.VolumeM3, 2);
        Assert.Equal(19_300f * 1000f, hold.MassKg, 0);
        Assert.Equal(hold.MassKg, new ShipDamageState(model).ContentsKg![0]);
    }

    [Fact]
    public void ContentsMass_SetsTheBlockMass_AndAllLossesUseIt()
    {
        var cube = new SolidSpec(SolidShape.Box, Vector3.Zero, Vector2.UnitX, 10f, 10f, 10f) { IsContents = true, MaterialKey = "tungsten", ContentsMassKg = 2000f };
        var model = TestTargets.Build(Hold(cube, fuelFill: 0.25f));
        var hold = model.ContentsBlocks[0];
        var fuel = model.ContentsBlocks[1];
        Assert.Equal(2000f, hold.MassKg);
        Assert.Equal(0.25f * 800f * fuel.VolumeM3, fuel.MassKg, 1);
        var state = new ShipDamageState(model);
        Assert.Equal(2000f, state.ContentsKg![hold.Index]);
        Assert.Equal(fuel.MassKg, state.ContentsKg[fuel.Index]);

        // Destroy the hold: it loses exactly its 2 t, not 19,300 t.
        var solver = new BallisticSolver3D();
        float lost = 0f;
        for (ulong seed = 1; seed < 80 && state.Hp[hold.ModuleIndex] > 0f; seed++)
        {
            var r = solver.Fire(model, state, new ShotRequest(WeaponPresets.RailgunAp, 90f, 0f, new Vector3(0f, 0f, 0f), seed));
            lost += r.ContentsLost.Where(c => c.BlockIndex == hold.Index).Sum(c => c.TotalKg);
        }
        output.WriteLine($"hold lost {lost:F1} kg, left {state.ContentsKg[hold.Index]:F1} kg, HP {state.Hp[hold.ModuleIndex]}");
        Assert.True(lost > 0f);
        Assert.True(lost <= 2000f * 1.0001f);
        Assert.Equal(2000f, lost + state.ContentsKg[hold.Index], 1);

        // The fingerprint changes with the fill; the snapshot keeps the caller's mass.
        Assert.NotEqual(DamageSnapshot.ModelFingerprint(TestTargets.Build(Hold())), DamageSnapshot.ModelFingerprint(model));
        var s = new DamageSession(model, adaptive: false);
        s.Fire(new ShotRequest(WeaponPresets.RailgunAp, 90f, 0f, Vector3.Zero, 3));
        var bytes = s.SaveSnapshot();
        Assert.True(DamageSession.TryLoadSnapshot(model, bytes, null, out var b, out string err), err);
        Assert.Equal(s.State.ContentsKg, b!.State.ContentsKg);
        Assert.False(DamageSession.TryLoadSnapshot(TestTargets.Build(Hold()), bytes, null, out _, out _));
    }

    [Fact]
    public void ContentsMass_OverFull_IsClamped_WithAWarning_AndBadValuesThrow()
    {
        var cube = new SolidSpec(SolidShape.Box, Vector3.Zero, Vector2.UnitX, 10f, 10f, 10f) { IsContents = true, MaterialKey = "tungsten" };
        var log = new List<MaterialLogMessage>();
        var model = ShipLayout3DBuilder.Build(Hold(cube with { ContentsMassKg = 3e7f }), SampleMaterials.Db.WithLog(log.Add));
        Assert.Equal(19_300f * 1000f, model.ContentsBlocks[0].MassKg, 0);
        Assert.Contains(log, m => m.Level == MaterialLogLevel.Warning && m.Message.Contains("clamped"));

        Assert.Equal(0f, TestTargets.Build(Hold(cube with { ContentsMassKg = 0f })).ContentsBlocks[0].MassKg);
        Assert.Equal(0f, TestTargets.Build(Hold(cube with { ContentsFill = 0f })).ContentsBlocks[0].MassKg);
        Assert.Equal(19_300f * 1000f, TestTargets.Build(Hold(cube with { ContentsFill = 1f })).ContentsBlocks[0].MassKg, 0);

        void Bad(SolidSpec s, string text)
        {
            var ex = Assert.Throws<ArgumentException>(() => TestTargets.Build(Hold(s)));
            Assert.Contains(text, ex.Message);
        }
        Bad(cube with { ContentsMassKg = -1f }, "ContentsMassKg must be finite and >= 0");
        Bad(cube with { ContentsMassKg = float.NaN }, "ContentsMassKg must be finite and >= 0");
        Bad(cube with { ContentsFill = 1.01f }, "ContentsFill must be 0..1");
        Bad(cube with { ContentsFill = -0.1f }, "ContentsFill must be 0..1");
        Bad(cube with { ContentsFill = 0.5f, ContentsMassKg = 10f }, "not both");
        Bad(cube with { IsContents = false, ContentsFill = 0.5f }, "contents block (IsContents) only");
    }

    // ------------------------------------------------------------------ 2. exact solids for blast and fragments

    public static IEnumerable<object[]> Solids()
    {
        var c = new Vector3(1f, -2f, 0.5f);
        var ax = Vector2.Normalize(new Vector2(1f, 0.4f));
        yield return new object[] { "box", new SolidSpec(SolidShape.Box, c, ax, 4f, 2f, 1.5f) };
        yield return new object[] { "hollow box", new SolidSpec(SolidShape.Box, c, ax, 4f, 2f, 1.5f) { HollowLength = 3f, HollowWidth = 1.2f } };
        yield return new object[] { "elliptic box", new SolidSpec(SolidShape.Box, c, ax, 4f, 2f, 1.5f) { Elliptic = true } };
        yield return new object[] { "hollow elliptic box", new SolidSpec(SolidShape.Box, c, ax, 4f, 2f, 1.5f) { Elliptic = true, HollowLength = 2.4f, HollowWidth = 1f } };
        yield return new object[] { "cylinder", new SolidSpec(SolidShape.Cylinder, c, ax, 4f, 2f, 1.2f) };
        yield return new object[] { "hollow cylinder", new SolidSpec(SolidShape.Cylinder, c, ax, 4f, 2f, 1.2f) { HollowLength = 3f, HollowWidth = 1.4f } };
        yield return new object[] { "cylinder span", new SolidSpec(SolidShape.Cylinder, c, ax, 4f, 2f, 1.2f) { SpanFrom = 0.3f, SpanTo = 0.8f } };
        yield return new object[] { "sphere", new SolidSpec(SolidShape.Sphere, c, ax, 3f, 2f, 1.6f) };
        yield return new object[] { "sphere span", new SolidSpec(SolidShape.Sphere, c, ax, 3f, 2f, 1.6f) { SpanFrom = 0.5f } };
        yield return new object[] { "hollow sphere", new SolidSpec(SolidShape.Sphere, c, ax, 3f, 2f, 1.6f) { HollowLength = 2f, HollowWidth = 1.2f } };
        yield return new object[] { "cone", new SolidSpec(SolidShape.Bell, c, ax, 4f, 2f, 2f) };
        yield return new object[] { "bell", new SolidSpec(SolidShape.Bell, c, ax, 4f, 2.4f, 2.4f)
            { Profile = new[] { new Vector2(0f, 1f), new Vector2(0.5f, 0.45f), new Vector2(0.8f, 0.3f), new Vector2(1f, 0.35f) } } };
    }

    /// <summary>The exact distance against a brute-force one (the nearest of a dense grid of inside points).</summary>
    [Theory]
    [MemberData(nameof(Solids))]
    public void SolidDistance_MatchesBruteForce(string name, SolidSpec s)
    {
        var box = s.Bounds;
        const int N = 56;
        var ext = box.Max - box.Min;
        var inside = new List<Vector3>();
        for (int i = 0; i <= N; i++)
        for (int j = 0; j <= N; j++)
        for (int k = 0; k <= N; k++)
        {
            var q = box.Min + ext * new Vector3(i / (float)N, j / (float)N, k / (float)N);
            if (s.Contains(q)) inside.Add(q);
        }
        float h = ext.Length() / N;
        var rng = new DetRng(7);
        int insideHits = 0;
        for (int n = 0; n < 60; n++)
        {
            var p = box.Center + new Vector3(rng.Range(-1f, 1f) * ext.X, rng.Range(-1f, 1f) * ext.Y, rng.Range(-1f, 1f) * ext.Z) * 0.9f;
            double d = SolidGeometry.Distance(s, p, out var q);
            double brute = inside.Min(x => Vector3.Distance(x, p));
            if (s.Contains(p)) { Assert.Equal(0, d); insideHits++; continue; }
            Assert.Equal(d, Vector3.Distance(p, q), 3);
            Assert.True(d <= brute + 1e-3, $"{name}: exact {d:F4} > brute {brute:F4} at {p}");
            Assert.True(d >= brute - 2 * h, $"{name}: exact {d:F4} < brute {brute:F4} − grid {h:F4} at {p}");
            Assert.True(d >= box.DistanceTo(p) - 1e-4, $"{name}: exact distance below the bounding-box distance");
        }
        output.WriteLine($"{name}: {inside.Count} inside grid points, {insideHits} inside samples");
    }

    [Fact]
    public void SolidDistance_SimpleCases()
    {
        var sphere = new SolidSpec(SolidShape.Sphere, Vector3.Zero, Vector2.UnitX, 4f, 4f, 4f);
        Assert.Equal(1.0, SolidGeometry.Distance(sphere, new Vector3(3f, 0f, 0f)), 4);
        // A bounding-box corner is outside a sphere: √3·2 − 2 away.
        Assert.Equal(2 * Math.Sqrt(3) - 2, SolidGeometry.Distance(sphere, new Vector3(2f, 2f, 2f)), 3);
        var pipe = new SolidSpec(SolidShape.Cylinder, Vector3.Zero, Vector2.UnitX, 10f, 4f, 4f) { HollowLength = 8f, HollowWidth = 3f };
        Assert.Equal(0.0, SolidGeometry.Distance(pipe, new Vector3(0f, 1.8f, 0f)), 6);
        // In the hollow (full height, so the hollow section is the 3 × 4 ellipse): to its wall at Y 1.5.
        Assert.Equal(1.5, SolidGeometry.Distance(pipe, new Vector3(0f, 0f, 0f)), 4);
        var box = new SolidSpec(SolidShape.Box, Vector3.Zero, Vector2.UnitY, 4f, 2f, 2f);
        Assert.Equal(1.0, SolidGeometry.Distance(box, new Vector3(2f, 0f, 0f)), 5);   // axis along Y: width 2 along X
    }

    [Fact]
    public void Blast_UsesTheExactSolid_NotItsBoundingBox()
    {
        // A sphere module: a burst at its bounding-box corner is 0 m from the box but well outside the sphere.
        var ball = new SolidSpec(SolidShape.Sphere, new Vector3(0f, 0f, 0f), Vector2.UnitX, 6f, 6f, 6f);
        var spec = Hull(Comp("ball", ComponentCategory.Cargo, 100f, 400f) with { Solids = new[] { ball } });
        var model = TestTargets.Build(spec);
        var m = model.Modules.Single(x => x.Id == "ball");
        var corner = new Vector3(2.95f, 2.95f, 2.95f);
        Assert.Equal(0f, m.Box.DistanceTo(corner));
        float d = m.DistanceTo(corner, out var near);
        Assert.Equal(MathF.Sqrt(3f) * 2.95f - 3f, d, 3);
        Assert.Equal(3f, near.Length(), 3);
        // Packed modules keep the box.
        var packed = TestTargets.Build(Hull(Comp("c", ComponentCategory.Cargo, 4f))).Modules[0];
        Assert.Equal(packed.Box.DistanceTo(new Vector3(20f, 0f, 0f)), packed.DistanceTo(new Vector3(20f, 0f, 0f), out _));
    }

    /// <summary>Before / after for the exact blast reach, on the Tanker: the same 500 mixed shots with box reach and exact reach.</summary>
    [Fact]
    public void Tanker_ExactReach_Timing()
    {
        var model = TankerFixture.Model;
        double Run(bool boxReach)
        {
            BallisticSolver3D.BoxReachForTiming = boxReach;
            try
            {
                var solver = new BallisticSolver3D();
                double best = double.MaxValue;
                for (int rep = 0; rep < 3; rep++)
                {
                    var rng = new DetRng(99);
                    var state = new ShipDamageState(model);
                    var sw = Stopwatch.StartNew();
                    for (int i = 0; i < 500; i++)
                    {
                        if (i % 50 == 0) state = new ShipDamageState(model);
                        solver.Fire(model, state, new ShotRequest(WeaponPresets.All[i % 6], rng.Range(0, 360), rng.Range(-30, 30), new Vector3(rng.Range(-20, 25), rng.Range(-3, 8), 0), (ulong)i));
                    }
                    best = Math.Min(best, sw.Elapsed.TotalMilliseconds * 1000 / 500);
                }
                return best;
            }
            finally { BallisticSolver3D.BoxReachForTiming = false; }
        }
        Run(false); Run(true);   // warm up
        double box = Run(true), exact = Run(false);
        output.WriteLine($"Tanker, 500 mixed shots, best of 3: box reach {box:F1} µs/shot, exact reach {exact:F1} µs/shot ({(exact / box - 1) * 100:+0;-0}%)");
        Assert.True(exact < 20000, $"{exact:F0} µs/shot");
    }

    // ------------------------------------------------------------------ 3. metal fires burn over time

    private const float MagazineMetalKg = 18_300f;

    /// <summary>A magazine-like module with 18.3 t of burnable magnesium structure and little HP, so a hit destroys it.</summary>
    private static ShipModel Magazine()
    {
        var shell = new SolidSpec(SolidShape.Box, new Vector3(0f, 0f, 0f), Vector2.UnitX, 6f, 4f, 4f) { MaterialKey = "magnesium" };
        return TestTargets.Build(Hull(Comp("mag", ComponentCategory.Magazine, 90f, 5f) with
        {
            Solids = new[] { shell }, BurnableMassKg = MagazineMetalKg, MaterialKey = "magnesium",
        }));
    }

    private static (HitReplay3D Replay, int Mag) DestroyMagazine(DamageSession s)
    {
        int mag = s.Ship.Modules.Single(m => m.Id == "mag").Index;
        for (ulong seed = 1; seed < 60; seed++)
        {
            var r = s.Fire(new ShotRequest(WeaponPresets.Heat, 90f, 0f, Vector3.Zero, seed), s.LastUpdatedS);
            if (s.State.Hp[mag] <= 0f) return (r, mag);
        }
        throw new Xunit.Sdk.XunitException("no shot destroyed the magazine");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DestroyedMagazine_StructureBurnsOverTime_NotAtTheHit(bool adaptive)
    {
        var model = Magazine();
        var s = new DamageSession(model, adaptive, null, 0);
        var (r, mag) = DestroyMagazine(s);
        // At the hit: lit, nothing burned.
        Assert.True(s.State.MetalFire![mag]);
        Assert.Equal(MagazineMetalKg, s.State.BurnableKg![mag]);
        var rec = Assert.Single(r.ContentsLost, c => c.ModuleIndex == mag && c.BlockIndex == -1);
        Assert.Equal(0f, rec.TotalKg);
        if (adaptive) Assert.Equal(MagazineMetalKg, s.Gas!.MetalKg(mag), 1);

        // Over 100 s it burns about MetalBurnRate × 100 s (exactly that in normal air with the gas sim off).
        s.AdvanceTo(100);
        float left = s.State.BurnableKg[mag];
        double burned = MagazineMetalKg - left;
        output.WriteLine($"adaptive {adaptive}: after 100 s burned {burned:F2} kg, left {left:F1} kg");
        Assert.True(burned > 0, "the structure burns over time");
        Assert.True(burned < 0.01 * MagazineMetalKg, "most of the structure is still there after 100 s");
        double rate = new GasFireConfig().MetalBurnRate *
            (model.Modules[mag].BurnableMaterial?.Resolution is { } res && double.IsFinite(res.BurnRateScale) && res.BurnRateScale > 0 ? res.BurnRateScale : 1);
        if (!adaptive)
        {
            Assert.Equal(rate * 100, burned, 1);
            Assert.True(s.State.MetalFire[mag]);
            // The rest of the elapsed-time paths: Advance(seconds) and a snapshot round trip.
            s.Advance(10);
            Assert.Equal(rate * 110, MagazineMetalKg - s.State.BurnableKg[mag], 1);
            var bytes = s.SaveSnapshot();
            Assert.True(DamageSession.TryLoadSnapshot(model, bytes, null, out var b, out string err), err);
            s.CatchUp(50); b!.CatchUp(50);
            Assert.Equal(s.State.BurnableKg, b.State.BurnableKg);
            // Burns out in the end, and the flag goes off.
            s.CatchUp(1e6);
            Assert.Equal(0f, s.State.BurnableKg[mag]);
            Assert.False(s.State.MetalFire[mag]);
        }
        else Assert.Equal((float)s.Gas!.MetalKg(mag), left);
    }

    [Fact]
    public void GasSimWithoutState_LightsFromTheIgnitionRecord()
    {
        var model = Magazine();
        int mag = model.Modules.Single(m => m.Id == "mag").Index;
        var g = new GasFireSim(model);
        var replay = new HitReplay3D();
        replay.ContentsLost.Add(new ContentsLossRecord(mag, "mag", -1, "magnesium", 0f, 0f, 0f, 0f));
        g.ApplyShot(replay);
        Assert.True(g.MetalBurning(mag));
        Assert.Equal(MagazineMetalKg, g.MetalKg(mag), 1);
    }

    // ------------------------------------------------------------------ 4. point ends within a tolerance

    [Fact]
    public void Stations_EndNarrowerThanTolerance_IsAPoint()
    {
        Assert.Equal(0.01f, HullStationSpec.PointTolerance);
        ShipSpec With(params HullStationSpec[] st) => new("p", "P", "test", 0f, 0f, 0f, Armour, new[] { Comp("c", ComponentCategory.Cargo, 1f) }) { Stations = st };
        var exact = With(new(0f, 0f, 0f, 0f), new(10f, -2f, 2f, 2f), new(12f, 0f, 0f, 0f));
        var nearly = With(new(0f, -0.004f, 0.0049f, 0.0045f), new(10f, -2f, 2f, 2f), new(12f, 0f, 0f, 0f));
        ShipLayout3DBuilder.ValidatePlaced(exact);
        ShipLayout3DBuilder.ValidatePlaced(nearly);
        var a = TestTargets.Build(nearly);
        // The near-point end is one hull vertex, like an exact point: the same mesh size and nearly the same volume.
        var b = TestTargets.Build(exact);
        Assert.Equal(b.HullVertices.Count, a.HullVertices.Count);
        Assert.Equal(ShipLayout3DBuilder.HullVolumeBetween(exact, 0f, 12f), ShipLayout3DBuilder.HullVolumeBetween(nearly, 0f, 12f), 2);

        // At or over the tolerance (or negative), or in the middle, it is still an error.
        Assert.Throws<ArgumentException>(() => ShipLayout3DBuilder.ValidatePlaced(With(new(0f, -0.006f, 0.006f, 0f), new(10f, -2f, 2f, 2f))));
        Assert.Throws<ArgumentException>(() => ShipLayout3DBuilder.ValidatePlaced(With(new(0f, 0f, 0f, 0.006f), new(10f, -2f, 2f, 2f))));
        Assert.Throws<ArgumentException>(() => ShipLayout3DBuilder.ValidatePlaced(With(new(0f, 0.001f, 0f, 0f), new(10f, -2f, 2f, 2f))));
        Assert.Throws<ArgumentException>(() => ShipLayout3DBuilder.ValidatePlaced(With(new(0f, -1f, 1f, 1f), new(5f, 0f, 0.001f, 0f), new(10f, -2f, 2f, 2f))));
    }
}

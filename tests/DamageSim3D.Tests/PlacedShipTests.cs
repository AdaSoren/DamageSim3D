using System.Diagnostics;
using System.Numerics;
using DamageSim3D.Core.Ballistics;
using DamageSim3D.Core.GasFire;
using DamageSim3D.Core.Geometry;
using DamageSim3D.Core.Model;
using Xunit.Abstractions;

namespace DamageSim3D.Tests;

/// <summary>Placed ship (docs/placed-ship.md): stations, bulkhead X, module solids, phase 7 contents; old ships unchanged.</summary>
public class PlacedShipTests(ITestOutputHelper output)
{
    private static readonly ArmourSpec Armour = ArmourSpec.FromBelt(ArmourMaterial.Aluminium, 20f);

    private static ComponentSpec Comp(string id, ComponentCategory cat, float vol = 10f, float hp = 100f) => new(id, id, cat, vol * 500f, vol, hp);

    private static ShipSpec Frustum(params ComponentSpec[] comps) => new("frustum", "Frustum", "test", 0f, 0f, 0f, Armour, comps)
    {
        Stations = new[] { new HullStationSpec(0f, -1f, 1f, 1f), new HullStationSpec(10f, -2f, 2f, 2f) },
    };

    // ------------------------------------------------------------------ stations

    [Fact]
    public void Stations_Frustum_VolumeSectionAndDimensions()
    {
        var spec = Frustum(Comp("c", ComponentCategory.Cargo, 2f));
        // Section 3.52·s², s linear 1 → 2 over 10 m: V = 3.52 · 10 · (1 + 2 + 4) / 3.
        Assert.Equal(3.52 * 70 / 3, ShipLayout3DBuilder.HullVolumeBetween(spec, 0f, 10f), 3);
        Assert.Equal(3.52 * 1.5f * 1.5f, ShipLayout3DBuilder.SectionArea(spec, 5f), 4);
        var (hy, hz, zc) = ShipLayout3DBuilder.SectionAt(spec, 5f);
        Assert.Equal(1.5f, hy, 5); Assert.Equal(1.5f, hz, 5); Assert.Equal(0f, zc);
        Assert.True(ShipLayout3DBuilder.InsideHull(spec, new Vector3(5f, 1.4f, 0f)));
        Assert.False(ShipLayout3DBuilder.InsideHull(spec, new Vector3(5f, 1.6f, 0f)));
        Assert.False(ShipLayout3DBuilder.InsideHull(spec, new Vector3(-0.1f, 0f, 0f)));

        var model = TestTargets.Build(spec);
        Assert.Equal(10f, model.Spec.LengthM);
        Assert.Equal(4f, model.Spec.BeamM);
        Assert.Equal(4f, model.Spec.HeightM); // not given: 2 × the largest ZHalf
        Assert.Equal(0f, model.Bounds.Min.X, 5);
        Assert.Equal(10f, model.Bounds.Max.X, 5);
        AssertWatertight(model);
    }

    [Fact]
    public void Stations_Lopsided_SectionCentreAndVolume()
    {
        var spec = new ShipSpec("lop", "Lopsided", "test", 0f, 0f, 2f, Armour, new[] { Comp("c", ComponentCategory.Cargo, 1f) })
        {
            Stations = new[] { new HullStationSpec(-2f, -1f, 3f, 1f), new HullStationSpec(2f, -1f, 3f, 1f) },
        };
        var sec = ShipLayout3DBuilder.SectionOf(spec, 0f);
        Assert.Equal(1f, sec.YCentre); Assert.Equal(2f, sec.HalfY); Assert.Equal(-1f, sec.YStarboard); Assert.Equal(3f, sec.YPort);
        Assert.Equal(3.52f * 2f * 1f * 4f, ShipLayout3DBuilder.HullVolumeBetween(spec, -2f, 2f), 3);
        Assert.True(ShipLayout3DBuilder.InsideHull(spec, new Vector3(0f, 2.5f, 0f)));
        Assert.False(ShipLayout3DBuilder.InsideHull(spec, new Vector3(0f, -1.5f, 0f)));
        var model = TestTargets.Build(spec);
        Assert.Equal(4f, model.Spec.BeamM);
        Assert.Equal(-1f, model.Bounds.Min.Y, 5);
        Assert.Equal(3f, model.Bounds.Max.Y, 5);
        AssertWatertight(model);
    }

    [Fact]
    public void Stations_GasSpaces_ComeFromTheStations()
    {
        var spec = Frustum(Comp("c", ComponentCategory.Cargo, 2f)) with { BulkheadX = new[] { 3f, 7f } };
        var model = TestTargets.Build(spec);
        var session = new DamageSession(model, adaptive: true);
        var cfg = session.Gas!.Config;
        for (int s = 0; s < model.SpaceCount; s++)
        {
            double hull = ShipLayout3DBuilder.HullVolumeBetween(spec, model.SpaceBoundsX[s], model.SpaceBoundsX[s + 1]);
            double mods = model.Modules.Where(m => m.Space == s).Sum(m => (double)m.VolumeM3);
            Assert.Equal(Math.Max(1.0, hull - mods) * cfg.SpacePorosity, session.Gas.Blocks[s].InternalVolume, 3);
        }
    }

    [Theory]
    [InlineData("one")]
    [InlineData("descending")]
    [InlineData("inverted")]
    [InlineData("interior point")]
    [InlineData("nan")]
    public void Stations_Invalid_ThrowClearly(string which)
    {
        HullStationSpec[] st = which switch
        {
            "one" => new[] { new HullStationSpec(0, -1, 1, 1) },
            "descending" => new[] { new HullStationSpec(0, -1, 1, 1), new HullStationSpec(-1, -1, 1, 1) },
            "inverted" => new[] { new HullStationSpec(0, 1, -1, 1), new HullStationSpec(1, -1, 1, 1) },
            "interior point" => new[] { new HullStationSpec(0, -1, 1, 1), new HullStationSpec(1, 0, 0, 0), new HullStationSpec(2, -1, 1, 1) },
            _ => new[] { new HullStationSpec(0, -1, float.NaN, 1), new HullStationSpec(1, -1, 1, 1) },
        };
        var spec = Frustum(Comp("c", ComponentCategory.Cargo)) with { Stations = st };
        var e = Assert.ThrowsAny<ArgumentException>(() => TestTargets.Build(spec));
        output.WriteLine(e.Message);
        Assert.Contains("station", e.Message, StringComparison.OrdinalIgnoreCase);
    }

    // ------------------------------------------------------------------ bulkheads

    [Fact]
    public void BulkheadX_GivesTheCompartments_AndAHitCrossesThem()
    {
        var spec = Frustum(Comp("a", ComponentCategory.Cargo, 2f), Comp("b", ComponentCategory.Engine, 2f)) with { BulkheadX = new[] { 2f, 5f, 8f } };
        var model = TestTargets.Build(spec);
        Assert.Equal(new[] { 0f, 2f, 5f, 8f, 10f }, model.SpaceBoundsX);
        Assert.Equal(new[] { "Aft peak", "Compartment 1", "Compartment 2", "Fore peak" }, model.SpaceNames);
        Assert.Equal(new[] { 2f, 5f, 8f }, model.BulkheadStations);
        foreach (float x in spec.BulkheadX!)
            Assert.Contains(model.Plates, p => p.Kind == PlateKind.Bulkhead && MathF.Abs(p.A.X - x) < 1e-5f);
        // Packed modules: engines in the aftmost compartment (between the first two bulkheads), cargo in the middle one.
        Assert.Equal(1, model.Modules.Single(m => m.Id == "b").Space);
        Assert.InRange(model.Modules.Single(m => m.Id == "b").Box.Min.X, 2f, 5f);

        // A ray along the ship crosses every bulkhead at its X.
        var hits = new List<RayHit>();
        model.Bvh.RaycastAll(new Vector3(20f, 0f, 0.1f), -Vector3.UnitX, 0f, 40f, hits);
        var crossed = hits.Where(h => h.Kind == HitKind.Plate && model.Plates[h.Index].Kind == PlateKind.Bulkhead)
            .Select(h => MathF.Round(20f - h.T, 3)).Distinct().OrderBy(x => x).ToArray();
        Assert.Equal(new[] { 2f, 5f, 8f }, crossed);

        // A railgun shot down the length perforates a bulkhead.
        var r = TestUtil.Fire(model, WeaponPresets.RailgunAp, 0f, 0f, new Vector3(5f, 0f, 0.1f), 3);
        Assert.Contains(r.Events, e => e.PlateIndex >= 0 && model.Plates[e.PlateIndex].Kind == PlateKind.Bulkhead);
    }

    [Fact]
    public void BulkheadX_Invalid_ThrowsClearly()
    {
        Assert.Contains("strictly inside", Assert.ThrowsAny<ArgumentException>(() => TestTargets.Build(Frustum(Comp("c", ComponentCategory.Cargo)) with { BulkheadX = new[] { 11f } })).Message);
        Assert.Contains("ascending", Assert.ThrowsAny<ArgumentException>(() => TestTargets.Build(Frustum(Comp("c", ComponentCategory.Cargo)) with { BulkheadX = new[] { 5f, 4f } })).Message);
    }

    // ------------------------------------------------------------------ solids

    [Fact]
    public void Solids_VolumesOfEveryShape_WithHollows()
    {
        var c = Vector3.Zero;
        Assert.Equal(2 * 3 * 4, new SolidSpec(SolidShape.Box, c, Vector2.UnitX, 2, 3, 4).VolumeM3, 4);
        Assert.Equal(MathF.PI / 4 * 2 * 3 * 4, new SolidSpec(SolidShape.Box, c, Vector2.UnitX, 2, 3, 4) { Elliptic = true }.VolumeM3, 4);
        Assert.Equal(MathF.PI / 4 * 3 * 4 * 2, new SolidSpec(SolidShape.Cylinder, c, Vector2.UnitX, 2, 3, 4).VolumeM3, 4);
        Assert.Equal(MathF.PI / 6 * 2 * 3 * 4, new SolidSpec(SolidShape.Sphere, c, Vector2.UnitX, 2, 3, 4).VolumeM3, 4);
        // Default bell: a cone, ∫w² = 1/3.
        Assert.Equal(MathF.PI / 4 * 3 * 4 * 2 / 3, new SolidSpec(SolidShape.Bell, c, Vector2.UnitX, 2, 3, 4).VolumeM3, 4);
        // Hollows: same form and height.
        Assert.Equal(2 * 3 * 4 - 1 * 2 * 4, new SolidSpec(SolidShape.Box, c, Vector2.UnitX, 2, 3, 4) { HollowLength = 1, HollowWidth = 2 }.VolumeM3, 4);
        Assert.Equal(MathF.PI / 4 * 4 * (3 * 2 - 2 * 1), new SolidSpec(SolidShape.Cylinder, c, Vector2.UnitX, 2, 3, 4) { HollowLength = 1, HollowWidth = 2 }.VolumeM3, 4);
        // Spans: a cylinder's halves, a sphere's cap 3s² − 2s³.
        Assert.Equal(MathF.PI / 4 * 3 * 4 * 2 * 0.45f, new SolidSpec(SolidShape.Cylinder, c, Vector2.UnitX, 2, 3, 4) { SpanTo = 0.45f }.VolumeM3, 4);
        Assert.Equal(MathF.PI / 6 * 2 * 3 * 4 * (3 * 0.25f - 2 * 0.125f), new SolidSpec(SolidShape.Sphere, c, Vector2.UnitX, 2, 3, 4) { SpanTo = 0.5f }.VolumeM3, 4);

        // The plan's Tanker numbers (its sizes are printed to 2 decimals, so its volumes match to about that).
        Assert.InRange(TankerFixture.TankWall.VolumeM3, 386f, 388f);
        Assert.InRange((TankerFixture.TankFuel with { SpanFrom = 0, SpanTo = 1 }).VolumeM3, 2537f, 2541f);
        Assert.InRange(TankerFixture.CrewHull.VolumeM3, 33f, 35f);
        Assert.InRange(TankerFixture.RaptorNozzle.VolumeM3, 1.85f, 1.95f);
        Assert.InRange(TankerFixture.AlcubierreProjector.VolumeM3, 0.82f, 0.88f);
    }

    [Fact]
    public void Solids_RayIntervals_AreExact()
    {
        var cyl = new SolidSpec(SolidShape.Cylinder, new Vector3(1, 2, 0), new Vector2(0, 1), 4, 2, 3) { HollowLength = 3, HollowWidth = 1 };
        var iv = new List<(float, float)>();
        // Across the axis (along X) at the centre: wall, hollow, wall (width 2, hollow 1).
        SolidGeometry.Intervals(cyl, new Vector3(-10, 2, 0), Vector3.UnitX, 0, 100, iv);
        Assert.Equal(2, iv.Count);
        Assert.Equal(10f, iv[0].Item1, 4); Assert.Equal(10.5f, iv[0].Item2, 4);
        Assert.Equal(11.5f, iv[1].Item1, 4); Assert.Equal(12f, iv[1].Item2, 4);
        // Through a corner of the bounding box: misses the round section.
        iv.Clear();
        SolidGeometry.Intervals(cyl, new Vector3(-10, 2, 1.45f), Vector3.UnitX, 0, 100, iv);
        Assert.True(iv.Count == 0 || iv.Sum(x => x.Item2 - x.Item1) < 0.5f);
        iv.Clear();
        SolidGeometry.Intervals(new SolidSpec(SolidShape.Sphere, Vector3.Zero, Vector2.UnitX, 4, 2, 2), new Vector3(-10, 0, 0), Vector3.UnitX, 0, 100, iv);
        Assert.Single(iv);
        Assert.Equal(8f, iv[0].Item1, 4); Assert.Equal(12f, iv[0].Item2, 4);
        // Bell: along its axis the whole length; across at t = 0.5 of a cone, half the width.
        var bell = new SolidSpec(SolidShape.Bell, Vector3.Zero, Vector2.UnitX, 2, 2, 2);
        iv.Clear();
        SolidGeometry.Intervals(bell, new Vector3(-10, 0, 0), Vector3.UnitX, 0, 100, iv);
        Assert.Equal(2f, iv.Sum(x => x.Item2 - x.Item1), 3);
        iv.Clear();
        SolidGeometry.Intervals(bell, new Vector3(0, -10, 0), Vector3.UnitY, 0, 100, iv);
        Assert.Equal(1f, iv.Sum(x => x.Item2 - x.Item1), 3);
    }

    [Theory]
    [InlineData("size")]
    [InlineData("hollow")]
    [InlineData("span")]
    [InlineData("profile")]
    [InlineData("axis")]
    public void Solids_Invalid_ThrowClearly(string which)
    {
        var ok = new SolidSpec(SolidShape.Box, new Vector3(5, 0, 0), Vector2.UnitX, 1, 1, 1);
        var bad = which switch
        {
            "size" => ok with { Width = 0 },
            "hollow" => ok with { HollowLength = 2, HollowWidth = 0.5f },
            "span" => ok with { SpanFrom = 0.6f, SpanTo = 0.4f },
            "profile" => ok with { Shape = SolidShape.Bell, Profile = new[] { new Vector2(0, 1), new Vector2(0.5f, 1) } },
            _ => ok with { Axis = Vector2.Zero },
        };
        var spec = Frustum(Comp("c", ComponentCategory.Cargo) with { Solids = new[] { bad } });
        var e = Assert.ThrowsAny<ArgumentException>(() => TestTargets.Build(spec));
        output.WriteLine(e.Message);
        Assert.Contains("component 'c' solid 0", e.Message);
    }

    [Fact]
    public void Solids_PlacedModule_CompartmentHitboxAndVolume()
    {
        var tank = new SolidSpec(SolidShape.Cylinder, new Vector3(6f, 0f, 0f), Vector2.UnitX, 2.5f, 1.6f, 1.6f);
        var spec = Frustum(Comp("t", ComponentCategory.FuelTank, 5f) with { Solids = new[] { tank } }, Comp("e", ComponentCategory.Engine, 2f))
            with { BulkheadX = new[] { 2f, 5f, 8f } };
        var model = TestTargets.Build(spec);
        var m = model.Modules.Single(x => x.Id == "t");
        Assert.Equal(2, m.Space); // bounding-box centre X 6 is between 5 and 8
        Assert.Equal(tank.VolumeM3, m.VolumeM3, 5);
        Assert.Equal(4.75f, m.Box.Min.X, 4); Assert.Equal(7.25f, m.Box.Max.X, 4);

        // Rays: every module hit on the placed module lies inside its solid; rays through the box corners miss it.
        var rng = new DetRng(7);
        var hits = new List<RayHit>();
        int inside = 0;
        for (int i = 0; i < 400; i++)
        {
            var o = new Vector3(rng.Range(4.5f, 7.5f), -10f, rng.Range(-0.85f, 0.85f));
            var d = Vector3.Normalize(new Vector3(rng.Range(-0.2f, 0.2f), 1f, rng.Range(-0.05f, 0.05f)));
            model.Bvh.RaycastAll(o, d, 0f, 30f, hits);
            foreach (var h in hits.Where(h => h.Kind == HitKind.Module && h.Index == m.Index))
            {
                Assert.True(tank.Contains(o + d * (0.5f * (h.T + h.TExit))), "midpoint of a module hit must lie inside the solid");
                inside++;
            }
        }
        Assert.True(inside > 50);
        model.Bvh.RaycastAll(new Vector3(6f, -10f, 0.78f), Vector3.UnitY, 0f, 30f, hits);
        Assert.DoesNotContain(hits, h => h.Kind == HitKind.Module && h.Index == m.Index && h.TExit - h.T > 0.5f);
    }

    [Fact]
    public void Solids_UnplacedComponents_PackAroundThePlacedOnes()
    {
        // Built-in hull and bulkheads; one big placed box across the midship centre and outboard lanes' fore half.
        var L = 60f;
        var placed = new SolidSpec(SolidShape.Box, new Vector3(2f, 0f, 0f), Vector2.UnitX, 6f, 6f, 4f);
        var comps = new List<ComponentSpec> { Comp("placed", ComponentCategory.Cargo, 100f) with { Solids = new[] { placed } } };
        for (int i = 0; i < 6; i++) comps.Add(Comp($"cargo{i}", ComponentCategory.Cargo, 20f));
        comps.Add(Comp("mag", ComponentCategory.Magazine, 15f));
        comps.Add(Comp("eng", ComponentCategory.Engine, 30f));
        var spec = new ShipSpec("mix", "Mix", "test", L, 10f, 8f, Armour, comps);
        var model = TestTargets.Build(spec);
        Assert.Equal(comps.Count, model.Modules.Count);
        var p = model.Modules.Single(m => m.Id == "placed");
        Assert.Equal(new[] { -30f, -27f, -10.8f, 8.4f, 20.4f, 30f }, model.SpaceBoundsX.Select(x => MathF.Round(x, 3)).ToArray());
        foreach (var m in model.Modules.Where(m => m.Solids == null))
        {
            Assert.False(m.Box.Overlaps(p.Box), $"{m.Id} overlaps the placed module");
            Assert.InRange(m.Box.Min.X, model.SpaceBoundsX[m.Space] - 1e-3f, model.SpaceBoundsX[m.Space + 1]);
        }
        for (int i = 0; i < model.Modules.Count; i++) Assert.Equal(i, model.Modules[i].Index);
    }

    // ------------------------------------------------------------------ phase 7

    private static readonly MaterialSpec Kerosene = new("kero", 800, 2000, 0.15, 230, 0, 0, 0) { HeatOfCombustionJKg = 43e6, IgnitionTemperatureK = 483, StoichO2PerKg = 3.4 };
    private static readonly MaterialSpec Peroxide = new("htp", 1450, 2600, 0.5, 270, 0, 0, 0);
    private static readonly MaterialSpec Magnesium = new("magnesium", 1740, 1020, 156, 923, 90e6, 200e6, 35) { HeatOfCombustionJKg = 24.7e6 };

    private static ShipSpec SplitTankShip(float? sof = null, float? burnable = null)
    {
        var whole = new SolidSpec(SolidShape.Cylinder, new Vector3(5f, 0f, 0f), Vector2.UnitX, 4f, 1.8f, 1.8f) { IsContents = true };
        var tank = Comp("tank", ComponentCategory.FuelTank, 10f, 200f) with
        {
            Solids = new[] { whole with { MaterialKey = "kero", SpanTo = 0.5f }, whole with { MaterialKey = "htp", SpanFrom = 0.5f } },
            SelfOxidisedFraction = sof,
        };
        var box = Comp("frame", ComponentCategory.Structure, 2f, 100f) with { BurnableMassKg = burnable, MaterialKey = "magnesium" };
        return Frustum(tank, box) with
        {
            BulkheadX = new[] { 1f, 9f },
            Materials = new Dictionary<string, MaterialSpec> { ["kero"] = Kerosene, ["htp"] = Peroxide, ["magnesium"] = Magnesium },
        };
    }

    [Fact]
    public void Phase7_OneHalfOfASplitTankBreachesAlone_WithTheGasSimOff()
    {
        var model = TestTargets.Build(SplitTankShip());
        Assert.Equal(2, model.ContentsBlocks.Count);
        var fuel = model.ContentsBlocks[0]; var ox = model.ContentsBlocks[1];
        Assert.Equal(800f * fuel.VolumeM3, fuel.MassKg, 1);
        Assert.Equal(1450f * ox.VolumeM3, ox.MassKg, 1);

        var session = new DamageSession(model, adaptive: false);
        // From port, into the aft (fuel) half only.
        var r = session.Fire(new ShotRequest(WeaponPresets.AutocannonAp, 90f, 0f, new Vector3(4f, 0f, 0f), 5));
        Assert.True(r.HasContentsLost);
        Assert.All(r.ContentsLost, c => Assert.Equal(fuel.Index, c.BlockIndex));
        Assert.Equal("kero", r.ContentsLost[0].MaterialKey);
        Assert.True(r.ContentsLost.Sum(c => c.TotalKg) > 0f);
        Assert.True(session.State.BlockBreached![fuel.Index]);
        Assert.False(session.State.BlockBreached[ox.Index]);
        Assert.Equal(ox.MassKg, session.State.ContentsKg![ox.Index]);
        Assert.Equal(fuel.MassKg - r.ContentsLost.Sum(c => c.TotalKg), session.State.ContentsKg[fuel.Index], 0);

        // Then the fore (oxidiser) half.
        var r2 = session.Fire(new ShotRequest(WeaponPresets.AutocannonAp, 90f, 0f, new Vector3(6.2f, 0f, 0f), 6));
        Assert.Contains(r2.ContentsLost, c => c.BlockIndex == ox.Index && c.MaterialKey == "htp" && c.SpilledKg > 0f);
    }

    [Fact]
    public void Phase7_SelfOxidisedFraction_LowersO2Demand_AndBurnsAtTheHit()
    {
        var cfg = new GasFireConfig();
        var plain = TestTargets.Build(SplitTankShip());
        var sof = TestTargets.Build(SplitTankShip(sof: 0.75f));
        Assert.Equal(ShipFuel.Apply(plain, cfg).StoichO2PerFuel * 0.25, ShipFuel.Apply(sof, cfg).StoichO2PerFuel, 6);

        // Find a hit that sets the tank on fire; then 75% of what the fuel block lost burned.
        bool seen = false;
        for (ulong seed = 1; seed < 60 && !seen; seed++)
        {
            var state = new ShipDamageState(sof);
            var r = new BallisticSolver3D().Fire(sof, state, new ShotRequest(WeaponPresets.Aphe, 90f, 0f, new Vector3(4f, 0f, 0f), seed));
            int tank = sof.Modules.Single(m => m.Id == "tank").Index;
            if (!state.OnFire[tank]) continue;
            // One record per block and shot: hits after the fire started burn 75% of their loss, hits before it none.
            foreach (var c in r.ContentsLost.Where(c => c.BlockIndex == 0 && c.BurnedKg > 0f))
            {
                Assert.True(c.BurnedKg <= 0.75f * c.TotalKg * 1.0001f, $"burned {c.BurnedKg} of {c.TotalKg}");
                Assert.Equal(0f, c.SpilledKg + c.VentedKg - c.TotalKg + c.BurnedKg, 1);
                seen = true;
            }
        }
        Assert.True(seen, "no hit set the tank on fire");
    }

    [Fact]
    public void Phase7_MetalFire_BurnsTheStructure_ApartFromTheFuel()
    {
        var model = TestTargets.Build(SplitTankShip(burnable: 400f));
        var frame = model.Modules.Single(m => m.Id == "frame");
        Assert.Equal(400f, frame.BurnableMassKg);
        Assert.Equal("magnesium", frame.BurnableMaterialKey);
        var state = new ShipDamageState(model);
        var solver = new BallisticSolver3D();
        HitReplay3D? lit = null;
        for (ulong seed = 1; seed < 20 && lit == null; seed++)
        {
            var r = solver.Fire(model, state, new ShotRequest(WeaponPresets.Heat, 270f, 0f, frame.Box.Center, seed));
            if (state.MetalFire![frame.Index]) lit = r;
        }
        Assert.NotNull(lit);
        Assert.Contains(lit!.Events, e => e.Kind == EventKind.MetalFire);
        // Lit, not burned: one ignition record (block -1, 0 kg); the structure burns over elapsed time.
        var burned = lit.ContentsLost.Where(c => c.ModuleIndex == frame.Index && c.BlockIndex == -1).ToList();
        Assert.Single(burned);
        Assert.All(burned, c => { Assert.Equal("magnesium", c.MaterialKey); Assert.Equal(0f, c.TotalKg); });
        Assert.Equal(400f, state.BurnableKg![frame.Index]);
        // Structure without a heat of combustion does not burn.
        var inert = TestTargets.Build(SplitTankShip(burnable: 400f) with
        {
            Materials = new Dictionary<string, MaterialSpec> { ["kero"] = Kerosene, ["htp"] = Peroxide, ["magnesium"] = Magnesium with { HeatOfCombustionJKg = double.NaN } },
        });
        Assert.Equal(0f, inert.Modules.Single(m => m.Id == "frame").BurnableMassKg);
    }

    // ------------------------------------------------------------------ backwards compatibility

    [Theory]
    [MemberData(nameof(TestUtil.PresetIds), MemberType = typeof(TestUtil))]
    public void OldShips_HaveNoPlacedOrPhase7State(string id)
    {
        var ship = TestUtil.Ship(id);
        Assert.False(ship.Spec.IsPlaced);
        Assert.Equal(GasFireSim.DefaultSpaceCount, ship.SpaceCount);
        Assert.Equal(ShipLayout3DBuilder.SpaceNames, ship.SpaceNames);
        Assert.Empty(ship.ContentsBlocks);
        Assert.All(ship.Modules, m => { Assert.Null(m.Solids); Assert.Equal(-1, m.SpaceIndex); Assert.Equal(m.Box.Volume, m.VolumeM3); });
        var state = new ShipDamageState(ship);
        Assert.Null(state.ContentsKg);
        var r = TestUtil.Fire(ship, WeaponPresets.Aphe, 90f, 0f, Vector3.Zero, 1, state);
        Assert.False(r.HasContentsLost);
        // The spaces are the built-in ones, at the same floats as before.
        float L = ship.Spec.LengthM;
        for (int s = 0; s <= 5; s++) Assert.Equal(-L * 0.5f + ShipLayout3DBuilder.SpaceBounds[s] * L, ship.SpaceBoundsX[s]);
    }

    internal static void AssertWatertight(ShipModel model)
    {
        var edges = new Dictionary<(int, int), int>();
        foreach (var (a, b, c) in model.HullIndices)
            foreach (var (u, v) in new[] { (a, b), (b, c), (c, a) })
            {
                var k = u < v ? (u, v) : (v, u);
                edges[k] = edges.GetValueOrDefault(k) + 1;
            }
        Assert.All(edges.Values, n => Assert.Equal(2, n));
        Assert.All(model.Plates.Where(p => p.Kind == PlateKind.Hull), p => Assert.False(float.IsNaN(p.Normal.X)));
    }
}

/// <summary>The plan's worked Tanker (§9.5) as a placed ship: build, hits, a fire and a snapshot round trip.</summary>
[Collection(HeavySimCollection.Name)]
public class TankerTests(ITestOutputHelper output)
{
    [Fact]
    public void Tanker_Builds_AsThePlanSays()
    {
        var spec = TankerFixture.Spec;
        Assert.Equal(25, spec.Stations!.Count);
        Assert.Equal(16, spec.Components.Count);
        Assert.Equal(59, spec.Components.Sum(c => c.Solids!.Count));
        var model = TankerFixture.Model;
        PlacedShipTests.AssertWatertight(model);
        Assert.Equal(31.26f + 24.94f, model.Spec.LengthM, 3);
        Assert.Equal(15.57f + 7.08f, model.Spec.BeamM, 3);
        Assert.Equal(-7.08f, model.Bounds.Min.Y, 3);
        Assert.Equal(15.57f, model.Bounds.Max.Y, 3);
        Assert.Equal(31.26f, model.Bounds.Max.X, 3);
        float minX = model.Modules.Min(m => m.Box.Min.X);
        output.WriteLine($"Hull X {model.Bounds.Min.X:F2} .. {model.Bounds.Max.X:F2}, modules from X {minX:F2}; Y {model.Bounds.Min.Y:F2} .. {model.Bounds.Max.Y:F2}; L {model.Spec.LengthM:F2} beam {model.Spec.BeamM:F2} D {model.Spec.HeightM:F2}");
        double hull = ShipLayout3DBuilder.HullVolumeBetween(model.Spec, model.SpaceBoundsX[0], model.SpaceBoundsX[^1]);
        output.WriteLine($"Hull volume {hull:F1} m³");
        for (int s = 0; s < model.SpaceCount; s++)
            output.WriteLine($"Space {s} {model.SpaceNames[s]}: X {model.SpaceBoundsX[s]:F2} .. {model.SpaceBoundsX[s + 1]:F2}, " +
                             $"hull {ShipLayout3DBuilder.HullVolumeBetween(model.Spec, model.SpaceBoundsX[s], model.SpaceBoundsX[s + 1]):F1} m³");
        foreach (var m in model.Modules)
            output.WriteLine($"  {m.Id,-15} space {m.Space} ({model.SpaceNames[m.Space]}), {m.Solids!.Count} solids, {m.VolumeM3:F2} m³, box X {m.Box.Min.X:F2} .. {m.Box.Max.X:F2}");
        Assert.Equal(2, model.Modules.Single(m => m.Id == "fuel-tank").Space);
        Assert.Equal(0, model.Modules.Single(m => m.Id == "raptor-vac").Space);
        Assert.Equal(2, model.ContentsBlocks.Count);
        Assert.True(model.Modules.Single(m => m.Id == "fuel-tank").ContentsBlocks![0].MassKg > 0);
    }

    [Fact]
    public void Tanker_Hits_FromSeveralDirections_ReportInTheCallersFrame()
    {
        var model = TankerFixture.Model;
        var session = new DamageSession(model, adaptive: false);
        var tank = model.Modules.Single(m => m.Id == "fuel-tank");
        var shots = new (string Name, ShotRequest Shot)[]
        {
            ("starboard, APHE into the fuel half", new ShotRequest(WeaponPresets.Aphe, 270f, 0f, new Vector3(-1.0f, 0f, 0f), 11)),
            ("port, railgun into the oxidiser half", new ShotRequest(WeaponPresets.RailgunAp, 90f, 5f, new Vector3(9.0f, 0f, 0f), 12)),
            ("bow, HEAT", new ShotRequest(WeaponPresets.Heat, 0f, 0f, new Vector3(20f, 2f, 0f), 13)),
            ("stern, autocannon", new ShotRequest(WeaponPresets.AutocannonAp, 180f, 0f, new Vector3(-20f, 0f, 0f), 14)),
            ("dorsal, HE", new ShotRequest(WeaponPresets.He, 30f, 80f, new Vector3(3f, 0f, 0f), 15)),
        };
        foreach (var (name, shot) in shots)
        {
            var r = session.Fire(shot);
            var entry = r.FirstImpact?.Position;
            output.WriteLine($"{name}: verdict {r.Verdict}, entry {(entry is { } p ? $"({p.X:F2}, {p.Y:F2}, {p.Z:F2})" : "none")}, " +
                             $"first plate {r.FirstImpact?.PlateName}");
            foreach (var h in r.ModuleHits.GroupBy(h => h.ModuleId))
                output.WriteLine($"   {h.Key}: {h.First().HpBefore:F0} -> {h.Last().HpAfter:F0} HP ({h.Count()} hits)");
            foreach (var c in r.ContentsLost)
                output.WriteLine($"   lost {c.MaterialKey} block {c.BlockIndex}: spilled {c.SpilledKg:F0} kg, vented {c.VentedKg:F0} kg, burned {c.BurnedKg:F0} kg");
            if (entry is { } e)
            {
                // Positions are in the caller's frame: the entry is on the Tanker's own hull (X -24.94 .. 31.26, Y -7.08 .. 15.57).
                Assert.InRange(e.X, -25.8f, 31.3f);
                Assert.InRange(e.Y, -7.2f, 15.7f);
            }
        }
        Assert.True(session.State.Hp[tank.Index] < tank.MaxHp);
        Assert.Contains(session.State.BlockBreached!, b => b);
    }

    [Fact]
    public void Tanker_Fire_AndSnapshot_RoundTrip_ContinuesIdentically()
    {
        var model = TankerFixture.Model;
        var sw = Stopwatch.StartNew();
        var a = new DamageSession(model, adaptive: true);
        var shot = new ShotRequest(WeaponPresets.Aphe, 270f, 0f, new Vector3(-1.0f, 0f, 0f), 21);
        a.Fire(shot, 0);
        a.AdvanceTo(5);
        var bytes = a.SaveSnapshot();
        Assert.True(DamageSession.TryLoadSnapshot(model, bytes, null, out var b, out string err), err);
        Assert.Equal(bytes, b!.SaveSnapshot());
        Assert.Equal(a.State.ContentsKg, b.State.ContentsKg);
        Assert.Equal(a.State.BlockBreached, b.State.BlockBreached);
        Assert.Equal(a.State.BurnableKg, b.State.BurnableKg);

        var second = new ShotRequest(WeaponPresets.RailgunAp, 90f, 0f, new Vector3(9.0f, 0f, 0f), 22);
        foreach (var s in new[] { a, b }) { s.AdvanceTo(60); s.Fire(second, 61); s.AdvanceTo(300); }
        Assert.Equal(a.State.Hp, b.State.Hp);
        Assert.Equal(a.State.ContentsKg, b.State.ContentsKg);
        Assert.Equal(a.Gas!.Totals(), b.Gas!.Totals());
        Assert.Equal(a.SaveSnapshot(), b.SaveSnapshot());
        sw.Stop();
        output.WriteLine($"Tanker fire + snapshot scenario: {sw.Elapsed.TotalSeconds:F2} s; burned {a.Gas.Ledger.BurnedFuel} fuel units, vented {a.Gas.Ledger.VentedTotal} units, snapshot {bytes.Length} B");
        // Generous bound (not a timing test): catches a runaway, not a slow machine.
        Assert.True(sw.Elapsed.TotalSeconds < 120, $"Tanker scenario took {sw.Elapsed.TotalSeconds:F1} s");
    }

    [Fact]
    public void Tanker_ManyShots_StayFast()
    {
        var model = TankerFixture.Model;
        var solver = new BallisticSolver3D();
        var rng = new DetRng(99);
        var state = new ShipDamageState(model);
        for (int i = 0; i < 50; i++) solver.Fire(model, state, new ShotRequest(WeaponPresets.All[i % 6], rng.Range(0, 360), rng.Range(-30, 30), new Vector3(rng.Range(-20, 25), rng.Range(-3, 8), 0), (ulong)i));
        state = new ShipDamageState(model);
        var sw = Stopwatch.StartNew();
        for (int i = 0; i < 500; i++)
        {
            if (i % 50 == 0) state = new ShipDamageState(model);
            solver.Fire(model, state, new ShotRequest(WeaponPresets.All[i % 6], rng.Range(0, 360), rng.Range(-30, 30), new Vector3(rng.Range(-20, 25), rng.Range(-3, 8), 0), (ulong)i));
        }
        sw.Stop();
        double us = sw.Elapsed.TotalMilliseconds * 1000 / 500;
        output.WriteLine($"Tanker: {us:F1} µs/shot over 500 shots");
        Assert.True(us < 20000, $"{us:F0} µs/shot");
    }
}

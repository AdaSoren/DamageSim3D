using System.Numerics;
using DamageSim3D.Core.Geometry;
using DamageSim3D.Core.Model;

namespace DamageSim3D.Tests;

public class LayoutBuilderTests
{
    [Theory]
    [MemberData(nameof(TestUtil.PresetIds), MemberType = typeof(TestUtil))]
    public void Hull_IsWatertight_WithConsistentWinding(string id)
    {
        var ship = TestUtil.Ship(id);
        var directed = new HashSet<(int, int)>();
        var undirected = new Dictionary<(int, int), int>();
        foreach (var (a, b, c) in ship.HullIndices)
        {
            foreach (var (u, v) in new[] { (a, b), (b, c), (c, a) })
            {
                Assert.True(directed.Add((u, v)), $"directed edge {u}->{v} used twice (inconsistent winding)");
                var key = u < v ? (u, v) : (v, u);
                undirected[key] = undirected.GetValueOrDefault(key) + 1;
            }
        }
        Assert.All(undirected, kv => Assert.Equal(2, kv.Value));
        // Euler characteristic of a closed genus-0 surface.
        Assert.Equal(2, ship.HullVertices.Count - undirected.Count + ship.HullIndices.Count);
    }

    [Theory]
    [MemberData(nameof(TestUtil.PresetIds), MemberType = typeof(TestUtil))]
    public void HullNormals_AreUnitLength_AndPointOutward(string id)
    {
        var ship = TestUtil.Ship(id);
        double signedVolume = 0;
        foreach (var plate in ship.Plates.Where(p => p.Kind == PlateKind.Hull))
        {
            Assert.InRange(plate.Normal.Length(), 0.999f, 1.001f);
            Assert.True(plate.Area > 1e-4f);
            var c = plate.Centroid;
            Assert.False(TestUtil.InsideHull(ship, c + plate.Normal * 0.05f), $"{plate.Name} normal points inward");
            Assert.True(TestUtil.InsideHull(ship, c - plate.Normal * 0.05f), $"{plate.Name} inner side not inside");
            signedVolume += Vector3.Dot(plate.A, Vector3.Cross(plate.B, plate.C)) / 6.0;
        }
        var s = ship.Spec;
        Assert.InRange(signedVolume, 0.3 * s.LengthM * s.BeamM * s.HeightM, 1.0 * s.LengthM * s.BeamM * s.HeightM);
    }

    [Theory]
    [MemberData(nameof(TestUtil.PresetIds), MemberType = typeof(TestUtil))]
    public void HullPlates_CarryZoneArmour_AndSlopedFaces(string id)
    {
        var ship = TestUtil.Ship(id);
        var hull = ship.Plates.Where(p => p.Kind == PlateKind.Hull).ToList();
        foreach (var zone in Enum.GetValues<ArmourZone>())
        {
            var zp = hull.Where(p => p.Zone == zone).ToList();
            Assert.NotEmpty(zp);
            Assert.All(zp, p => Assert.Equal(ship.Spec.Armour[zone].ThicknessMm, p.ThicknessMm));
        }
        // Sloped (glacis) plates exist: neither vertical nor horizontal.
        Assert.Contains(hull, p => MathF.Abs(p.Normal.Z) is > 0.3f and < 0.9f);
        // Bow plates face forward, stern plates face aft.
        Assert.True(hull.Where(p => p.Zone == ArmourZone.Bow).Average(p => p.Normal.X) > 0.15);
        Assert.True(hull.Where(p => p.Zone == ArmourZone.Stern).Average(p => p.Normal.X) < -0.15);
    }

    [Theory]
    [MemberData(nameof(TestUtil.PresetIds), MemberType = typeof(TestUtil))]
    public void Modules_DoNotOverlap_AndSitInsideTheHull(string id)
    {
        var ship = TestUtil.Ship(id);
        Assert.Equal(ship.Spec.Components.Count, ship.Modules.Count);
        var mods = ship.Modules;
        for (int i = 0; i < mods.Count; i++)
        {
            Assert.True(mods[i].Box.Volume > 0.05f, $"{mods[i].Name} has no volume");
            for (int j = i + 1; j < mods.Count; j++)
                Assert.False(mods[i].Box.Overlaps(mods[j].Box), $"{mods[i].Name} overlaps {mods[j].Name}");
            var b = mods[i].Box;
            for (int k = 0; k < 8; k++)
            {
                var corner = new Vector3((k & 1) == 0 ? b.Min.X : b.Max.X, (k & 2) == 0 ? b.Min.Y : b.Max.Y, (k & 4) == 0 ? b.Min.Z : b.Max.Z);
                Assert.True(TestUtil.InsideHull(ship, corner), $"{mods[i].Name} corner {corner} outside hull");
            }
            // No module straddles a bulkhead.
            foreach (var x in ship.BulkheadStations)
                Assert.False(b.Min.X < x && b.Max.X > x, $"{mods[i].Name} crosses bulkhead at x={x}");
        }
    }

    [Theory]
    [MemberData(nameof(TestUtil.PresetIds), MemberType = typeof(TestUtil))]
    public void Modules_AreArrangedForeToAft_WithCriticalComponentsInboard(string id)
    {
        var ship = TestUtil.Ship(id);
        float Avg(ComponentCategory c) => ship.Modules.Where(m => m.Category == c).Average(m => m.Box.Center.X);
        Assert.True(Avg(ComponentCategory.Sensor) > Avg(ComponentCategory.Magazine));
        Assert.True(Avg(ComponentCategory.Bridge) > Avg(ComponentCategory.FuelTank));
        Assert.True(Avg(ComponentCategory.Magazine) > Avg(ComponentCategory.Reactor));
        Assert.True(Avg(ComponentCategory.Engine) < Avg(ComponentCategory.Magazine));
        Assert.All(ship.Modules.Where(m => m.Category == ComponentCategory.Engine), m => Assert.Equal(Compartment.Engineering, m.Compartment));
        foreach (var m in ship.Modules.Where(m => m.Category is ComponentCategory.Reactor or ComponentCategory.Magazine))
            Assert.True(MathF.Abs(m.Box.Center.Y) < 0.5f, $"{m.Name} should be on the centreline");
        foreach (var m in ship.Modules.Where(m => m.Category is ComponentCategory.FuelTank or ComponentCategory.Cargo))
            Assert.True(MathF.Abs(m.Box.Center.Y) > 0.5f, $"{m.Name} should be outboard");
    }

    [Theory]
    [MemberData(nameof(TestUtil.PresetIds), MemberType = typeof(TestUtil))]
    public void Bulkheads_SeparateTheCompartments(string id)
    {
        var ship = TestUtil.Ship(id);
        var bulk = ship.Plates.Where(p => p.Kind == PlateKind.Bulkhead).ToList();
        Assert.True(bulk.Count >= 16);
        Assert.Equal(4, bulk.Select(p => p.Name).Distinct().Count());
        Assert.All(ship.Modules.Where(m => m.Category == ComponentCategory.Reactor), m => Assert.Equal(Compartment.Engineering, m.Compartment));
        Assert.All(ship.Modules.Where(m => m.Category == ComponentCategory.Bridge), m => Assert.Equal(Compartment.Bow, m.Compartment));
        Assert.All(ship.Modules.Where(m => m.Category == ComponentCategory.Magazine), m => Assert.Equal(Compartment.Midship, m.Compartment));
    }

    [Fact]
    public void Bvh_MatchesBruteForce()
    {
        var ship = TestUtil.Ship("xerxes");
        var rng = new DetRng(42);
        var hits = new List<RayHit>();
        for (int i = 0; i < 300; i++)
        {
            var o = new Vector3(rng.Range(-40, 40), rng.Range(-15, 15), rng.Range(-15, 15));
            var target = new Vector3(rng.Range(-20, 20), rng.Range(-3, 3), rng.Range(-3, 3));
            var d = Vector3.Normalize(target - o);
            ship.Bvh.RaycastAll(o, d, 1e-4f, 200f, hits);
            int brutePlates = 0;
            foreach (var p in ship.Plates)
                if (BruteTri(o, d, p)) brutePlates++;
            int bruteModules = ship.Modules.Count(m => m.Box.Intersect(o, new Vector3(1 / d.X, 1 / d.Y, 1 / d.Z), 200f, out _, out var tx) && tx > 1e-4f);
            Assert.Equal(brutePlates, hits.Count(h => h.Kind == HitKind.Plate));
            Assert.Equal(bruteModules, hits.Count(h => h.Kind == HitKind.Module));
            for (int k = 1; k < hits.Count; k++) Assert.True(hits[k].T >= hits[k - 1].T);
            var first = ship.Bvh.RaycastFirstPlate(o, d, 1e-4f, 200f);
            var firstAll = hits.FirstOrDefault(h => h.Kind == HitKind.Plate);
            if (first == null) Assert.Equal(0, brutePlates);
            else Assert.Equal(firstAll.T, first.Value.T, 4);
        }
    }

    private static bool BruteTri(Vector3 o, Vector3 d, Plate p)
    {
        var e1 = p.B - p.A; var e2 = p.C - p.A;
        var pv = Vector3.Cross(d, e2);
        float det = Vector3.Dot(e1, pv);
        if (MathF.Abs(det) < 1e-12f) return false;
        float inv = 1 / det;
        var s = o - p.A;
        float u = Vector3.Dot(s, pv) * inv;
        if (u < 0 || u > 1) return false;
        var q = Vector3.Cross(s, e1);
        float v = Vector3.Dot(d, q) * inv;
        if (v < 0 || u + v > 1) return false;
        float t = Vector3.Dot(e2, q) * inv;
        return t > 1e-4f && t <= 200f;
    }
}

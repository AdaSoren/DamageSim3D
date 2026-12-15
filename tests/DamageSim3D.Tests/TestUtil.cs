using System.Numerics;
using DamageSim3D.Core.Ballistics;
using DamageSim3D.Core.Model;

namespace DamageSim3D.Tests;

/// <summary>
/// The viewer's sample materials file (src/DamageSim3D.Viewer/Data/materials.json, copied beside the test binary), loaded
/// explicitly: DamageSim3D.Core ships no materials. Its entries are the numbers Core used to carry as built-in presets.
/// </summary>
internal static class SampleMaterials
{
    public static string Path => System.IO.Path.Combine(AppContext.BaseDirectory, "Data", "materials.json");

    private static readonly Lazy<MaterialDatabase> Lazy = new(() => MaterialDatabase.Load(Path));

    public static MaterialDatabase Db => Lazy.Value;

    /// <summary>The raw profile of a sample entry (no resolution: a copy derives, a ship built with <see cref="Db"/> uses the entry).</summary>
    public static MaterialSpec Profile(string id)
    {
        var e = Db.Find(id, out _) ?? throw new KeyNotFoundException(id);
        double N(string f) => e.Number("profile." + f) ?? 0;
        return new MaterialSpec(e.Id, N("densityKgM3"), N("heatCapacityJKgK"), N("thermalConductivityWmK"), N("meltingPointK"), N("yieldStrengthPa"),
            N("tensileStrengthPa"), N("hardnessBrinell"), N("reflectivity"), e.Number("profile.elasticity") ?? 0.5);
    }

    public static MaterialSpec Profile(ArmourMaterial m) => Profile(LegacyMaterialKeys.KeyOf(m));

    /// <summary>The sample entry's numbers for a legacy enum (what MaterialDerivation.OfPreset used to return).</summary>
    public static DerivedMaterial Table(ArmourMaterial m) => Db.Resolve(LegacyMaterialKeys.KeyOf(m)).Derived;

    public static MaterialSpec Rha => Profile("rha");
    public static MaterialSpec StainlessSteel => Profile("stainless-steel");
    public static MaterialSpec Aluminium => Profile("aluminium");
    public static MaterialSpec Titanium => Profile("titanium");
    public static MaterialSpec Composite => Profile("composite");
    public static MaterialSpec StructuralSteel => Profile("structural-steel");
    public static IReadOnlyList<MaterialSpec> Presets => new[] { Rha, StainlessSteel, Aluminium, Titanium, Composite, StructuralSteel };

    /// <summary><paramref name="p"/> with its material resolved through the sample file (enum, key, or the default projectile key).</summary>
    public static ProjectileSpec Resolve(ProjectileSpec p) => Db.Resolve(p);

    /// <summary>The pre-change built-in round rows (literal copies of main 23d2fcf's ProjectileMaterialData.Of), for comparisons.</summary>
    public static ProjectileMaterialData OldRow(ProjectileMaterial m) => m switch
    {
        ProjectileMaterial.Tungsten => new("Tungsten", 17500f, 1900f, 2200f, false, 78f, 86f,
            new HypervelocityMaterial("Tungsten heavy alloy", 17500f, 4.03f, 1.24f, 1000f, 350f, 4.0f, 400f, 550f)),
        ProjectileMaterial.Aluminium => new("Aluminium", 2700f, 3000f, 700f, false, 0f, 0f,
            new HypervelocityMaterial("Aluminium", 2700f, 5.35f, 1.34f, 276f, 95f, 5.06f, 65f, 90f)),
        _ => new("Steel", 7850f, 2400f, 950f, true, 0f, 0f, new HypervelocityMaterial("Steel", 7850f, 4.57f, 1.49f, 1200f, 400f, 5.05f, 200f, 280f)),
    };
}

internal static class TestUtil
{
    private static readonly Dictionary<string, ShipModel> Cache = new();

    public static ShipModel Ship(string id)
    {
        lock (Cache)
        {
            if (!Cache.TryGetValue(id, out var m))
            {
                var spec = ShipPresets.All.First(s => s.Id == id);
                Cache[id] = m = ShipLayout3DBuilder.Build(spec, SampleMaterials.Db);
            }
            return m;
        }
    }

    public static IEnumerable<object[]> PresetIds() => ShipPresets.All.Select(s => new object[] { s.Id });

    public static HitReplay3D Fire(ShipModel ship, ProjectileSpec p, float az, float el, Vector3 aim, ulong seed = 1, ShipDamageState? state = null)
    {
        state ??= new ShipDamageState(ship);
        return new BallisticSolver3D().Fire(ship, state, new ShotRequest(p, az, el, aim, seed));
    }

    /// <summary>Half-beam of the full-width hull section.</summary>
    public static float HalfBeam(ShipModel s) => s.Spec.BeamM * 0.5f;

    /// <summary>Ray-parity point-in-mesh test against the hull triangles.</summary>
    public static bool InsideHull(ShipModel ship, Vector3 p)
    {
        var dir = Vector3.Normalize(new Vector3(0.1234f, 0.4567f, 0.8811f));
        int crossings = 0;
        foreach (var (a, b, c) in ship.HullIndices)
        {
            if (RayTri(p, dir, ship.HullVertices[a], ship.HullVertices[b], ship.HullVertices[c])) crossings++;
        }
        return (crossings & 1) == 1;
    }

    private static bool RayTri(Vector3 o, Vector3 d, Vector3 a, Vector3 b, Vector3 c)
    {
        var e1 = b - a; var e2 = c - a;
        var p = Vector3.Cross(d, e2);
        float det = Vector3.Dot(e1, p);
        if (MathF.Abs(det) < 1e-12f) return false;
        float inv = 1f / det;
        var s = o - a;
        float u = Vector3.Dot(s, p) * inv;
        if (u < 0 || u > 1) return false;
        var q = Vector3.Cross(s, e1);
        float v = Vector3.Dot(d, q) * inv;
        if (v < 0 || u + v > 1) return false;
        return Vector3.Dot(e2, q) * inv > 1e-6f;
    }
}

/// <summary>Ships and plate stacks resolved through the sample materials file (what the parameterless forms did before Core dropped its built-in materials).</summary>
internal static class TestTargets
{
    public static ShipModel Build(ShipSpec spec) => ShipLayout3DBuilder.Build(spec, SampleMaterials.Db);
    public static ShipModel Build(ShipSpec spec, MaterialDatabase db) => ShipLayout3DBuilder.Build(spec, db);
    public static ShipModel Stack(IReadOnlyList<TargetPlate> plates, float halfSizeM = 1f) => PlateTargets.Stack(plates, SampleMaterials.Db, halfSizeM);
    public static ShipModel Whipple(float bumperMm, float gapM, float rearWallMm, ArmourMaterial material = ArmourMaterial.Aluminium, float halfSizeM = 1f) =>
        PlateTargets.Whipple(bumperMm, gapM, rearWallMm, SampleMaterials.Db, material, halfSizeM);
    public static ShipModel Whipple(MaterialSpec bumper, float bumperMm, float gapM, MaterialSpec rearWall, float rearWallMm, float halfSizeM = 1f) =>
        PlateTargets.Whipple(bumper, bumperMm, gapM, rearWall, rearWallMm, halfSizeM, SampleMaterials.Db);
    public static ShipModel Layered(IReadOnlyList<ArmourLayer> layers, float halfSizeM = 1f) => PlateTargets.Layered(layers, halfSizeM, SampleMaterials.Db);
}

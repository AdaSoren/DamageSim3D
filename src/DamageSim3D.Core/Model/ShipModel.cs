using System.Numerics;
using DamageSim3D.Core.Ballistics;
using DamageSim3D.Core.Geometry;

namespace DamageSim3D.Core.Model;

public enum PlateKind
{
    Hull,
    Bulkhead,
}

/// <summary>
/// One armour/structure triangle with its own material and thickness. The material is <see cref="CustomMaterial"/> (always set
/// on plates built by <see cref="ShipLayout3DBuilder"/> and <see cref="PlateTargets"/>); every solver number comes from
/// <see cref="Props"/>. <see cref="Material"/> is a label only: the legacy enum whose old built-in numbers the material has
/// exactly (then <see cref="LegacyFingerprint"/> is true), else <see cref="ArmourMaterial.Custom"/>.
/// </summary>
public readonly record struct Plate(
    int Index,
    Vector3 A,
    Vector3 B,
    Vector3 C,
    Vector3 Normal,
    PlateKind Kind,
    ArmourZone Zone,
    ArmourMaterial Material,
    float ThicknessMm,
    string Name)
{
    public Vector3 Centroid => (A + B + C) / 3f;
    public Aabb Bounds => Aabb.Empty.Union(A).Union(B).Union(C);
    public float Area => Vector3.Cross(B - A, C - A).Length() * 0.5f;
    public float RhaThicknessMm => ThicknessMm * Props.RhaFactor;

    /// <summary>The plate's material (resolved through the ship's table and database). Null only on a hand-made plate, which cannot be shot.</summary>
    public MaterialSpec? CustomMaterial { get; init; }

    /// <summary>
    /// True when the material's numbers are exactly an old built-in table's (<see cref="LegacyFingerprints"/>): the plate then
    /// hashes in <see cref="DamageSim3D.Core.GasFire.DamageSnapshot.ModelFingerprint"/> as before Core dropped its built-in
    /// materials (the enum only), so snapshots saved then still load. Never changes physics.
    /// </summary>
    public bool LegacyFingerprint { get; init; }

    /// <summary>
    /// Layered armour: 0 for an ordinary plate and the outermost layer of a zone, 1, 2... for the layers behind it. Only the
    /// innermost layer of a layered zone seals the hull for the gas simulation (<see cref="SealsHull"/>).
    /// </summary>
    public int LayerIndex { get; init; }

    /// <summary>True for an outer layer of a layered zone (a bumper): perforating it opens no hole into the ship.</summary>
    public bool SpacedOuterLayer { get; init; }

    /// <summary>False for <see cref="SpacedOuterLayer"/> plates.</summary>
    public bool SealsHull => !SpacedOuterLayer;

    /// <summary>The plate's material as a spec.</summary>
    public MaterialSpec MaterialSpec => CustomMaterial ?? throw NoMaterial();

    /// <summary>Every solver number of the plate's material.</summary>
    public DerivedMaterial Props => (CustomMaterial ?? throw NoMaterial()).Derived;

    private InvalidOperationException NoMaterial() =>
        new($"Plate {Index} ('{Name}') has no material: build plates with ShipLayout3DBuilder.MakePlate (or PlateTargets / ShipLayout3DBuilder.Build), which set CustomMaterial.");
}

public enum Compartment
{
    Bow,
    Midship,
    Engineering,
}

/// <summary>An internal module hitbox (axis-aligned box in ship coordinates).</summary>
public sealed record Module(
    int Index,
    ComponentSpec Spec,
    Aabb Box,
    Compartment Compartment)
{
    public string Id => Spec.Id;
    public string Name => Spec.Name;
    public ComponentCategory Category => Spec.Category;
    public float MaxHp => Spec.Hp;

    /// <summary>Density of the module's contents (kg/m³), from its own mass and its volume (<see cref="VolumeM3"/>).</summary>
    public float FillDensityKgM3 => VolumeM3 > 0 ? Spec.MassKg / VolumeM3 : Spec.DensityKgM3;

    /// <summary>
    /// Placed ship: the module's solids (its hitbox; <see cref="Box"/> is their bounds). Null for a packed module, whose hitbox
    /// is <see cref="Box"/>.
    /// </summary>
    public IReadOnlyList<SolidSpec>? Solids { get; init; }

    /// <summary>Volume of the solids less their hollows (placed modules), else null.</summary>
    public float? SolidsVolumeM3 { get; init; }

    /// <summary>The module's volume, m³: <see cref="SolidsVolumeM3"/> for a placed module, else the box's volume.</summary>
    public float VolumeM3 => SolidsVolumeM3 ?? Box.Volume;

    /// <summary>Index of the ship space (<see cref="ShipModel.SpaceNames"/>) the module is in; -1: from <see cref="Compartment"/> (built-in layout).</summary>
    public int SpaceIndex { get; init; } = -1;

    /// <summary>The ship space the module is in (<see cref="SpaceIndex"/>, else <see cref="ShipLayout3DBuilder.SpaceOf"/>).</summary>
    public int Space => SpaceIndex >= 0 ? SpaceIndex : ShipLayout3DBuilder.SpaceOf(Compartment);

    /// <summary>Phase 7: the module's contents blocks (solids with <see cref="SolidSpec.IsContents"/>), or null.</summary>
    public IReadOnlyList<ContentsBlock>? ContentsBlocks { get; init; }

    /// <summary>Phase 7: the burnable structure's material (<see cref="ComponentSpec.BurnableMaterialKey"/> or the structure), or null.</summary>
    public MaterialSpec? BurnableMaterial { get; init; }

    /// <summary>Phase 7: key of <see cref="BurnableMaterial"/>, or null.</summary>
    public string? BurnableMaterialKey { get; init; }

    /// <summary>Phase 7: the module's burnable material blocks (<see cref="ComponentSpec.Burnables"/>), or null.</summary>
    public IReadOnlyList<BurnableBlock>? BurnableBlocks { get; init; }

    /// <summary>Phase 7: kg of structure that can burn (needs <see cref="BurnableMaterial"/> with a heat of combustion), else 0.</summary>
    public float BurnableMassKg =>
        Spec.BurnableMassKg is > 0f and var kg && BurnableMaterial is { } m && double.IsFinite(m.HeatOfCombustionJKg) && m.HeatOfCombustionJKg > 0 ? kg : 0f;

    /// <summary>
    /// Ray intervals inside the module's hitbox (exact solids for a placed module, else the box), appended to
    /// <paramref name="result"/>; returns false when the ray misses.
    /// </summary>
    public bool RayIntervals(Vector3 origin, Vector3 dir, float tMin, float tMax, List<(float T0, float T1)> result)
    {
        result.Clear();
        if (Solids is not { Count: > 0 } solids)
        {
            var inv = new Vector3(1f / (MathF.Abs(dir.X) < 1e-12f ? 1e-12f : dir.X), 1f / (MathF.Abs(dir.Y) < 1e-12f ? 1e-12f : dir.Y),
                1f / (MathF.Abs(dir.Z) < 1e-12f ? 1e-12f : dir.Z));
            if (Box.Intersect(origin, inv, tMax, out float te, out float tx) && tx > tMin) result.Add((MathF.Max(te, tMin), tx));
            return result.Count > 0;
        }
        var parts = new List<(float, float)>();
        foreach (var s in solids) SolidGeometry.Intervals(s, origin, dir, tMin, tMax, parts);
        if (parts.Count == 0) return false;
        var merged = SolidGeometry.Merge(parts.Select(p => ((double)p.Item1, (double)p.Item2)).ToList());
        foreach (var (a, b) in merged) result.Add(((float)a, (float)b));
        return true;
    }

    /// <summary>
    /// Distance from <paramref name="p"/> to the hitbox, m (0 inside), and its nearest point: the exact solids for a placed module
    /// (<see cref="SolidGeometry.Distance(SolidSpec, Vector3, out Vector3)"/>), else the box. Used for blast and fragment reach.
    /// </summary>
    public float DistanceTo(Vector3 p, out Vector3 nearest)
    {
        if (Solids is not { Count: > 0 } solids) { nearest = Vector3.Clamp(p, Box.Min, Box.Max); return Vector3.Distance(nearest, p); }
        double best = double.MaxValue;
        nearest = p;
        foreach (var s in solids)
        {
            double d = SolidGeometry.Distance(s, p, out var q);
            if (d < best) { best = d; nearest = q; }
            if (d <= 0) break;
        }
        return (float)best;
    }

    /// <summary>True when <paramref name="p"/> is inside the hitbox (a solid for a placed module, else the box).</summary>
    public bool Contains(Vector3 p) => Solids is { Count: > 0 } solids ? solids.Any(s => s.Contains(p)) : Box.Contains(p);

    /// <summary>RHA-equivalent mm absorbed per metre of path through this module (dense reactors/engines absorb more than fuel/cargo).</summary>
    public float RhaMmPerMetre
    {
        get
        {
            float structure = Category switch
            {
                ComponentCategory.Reactor => 0.16f,
                ComponentCategory.Engine => 0.14f,
                ComponentCategory.Magazine => 0.10f,
                ComponentCategory.Weapon => 0.10f,
                ComponentCategory.Bridge => 0.06f,
                ComponentCategory.Sensor => 0.05f,
                ComponentCategory.Structure => 0.06f,
                ComponentCategory.FuelTank => 0.03f,
                ComponentCategory.Cargo => 0.04f,
                _ => 0.05f,
            };
            float mmPerM = MathF.Min(FillDensityKgM3, 9000f) / 7850f * 1000f * structure;
            // A caller-supplied structure material scales it by its protection per kg relative to RHA (steel-like by default).
            return Spec.Material is { } mat ? mmPerM * mat.Derived.MassEfficiency : mmPerM;
        }
    }
}

/// <summary>The built 3D ship: hull + bulkhead plates, module boxes and the acceleration structure.</summary>
/// <summary>
/// Phase 7: one burnable material block of a module (<see cref="ComponentSpec.Burnables"/>), a fuel species of its own.
/// <see cref="Index"/> is ship-wide (<see cref="ShipModel.BurnableBlocks"/>).
/// </summary>
public sealed record BurnableBlock(int Index, int ModuleIndex, string? MaterialKey, MaterialSpec? Material, float SpecMassKg)
{
    /// <summary>kg that can burn: <see cref="SpecMassKg"/> when the material has a heat of combustion, else 0.</summary>
    public float MassKg => SpecMassKg > 0f && Material is { } m && double.IsFinite(m.HeatOfCombustionJKg) && m.HeatOfCombustionJKg > 0 ? SpecMassKg : 0f;
}

public sealed class ShipModel
{
    public ShipSpec Spec { get; }
    public IReadOnlyList<Plate> Plates { get; }
    public IReadOnlyList<Module> Modules { get; }
    public IReadOnlyList<float> BulkheadStations { get; }
    public Bvh3D Bvh { get; }
    public Aabb Bounds { get; }
    public int HullPlateCount { get; }

    /// <summary>Hull mesh as an indexed vertex list (for watertightness checks and rendering).</summary>
    public IReadOnlyList<Vector3> HullVertices { get; }
    public IReadOnlyList<(int A, int B, int C)> HullIndices { get; }

    /// <summary>
    /// X bounds of the ship's spaces (the gas sim's coarse spaces), aft to fore: <see cref="SpaceCount"/> + 1 values, the hull's
    /// aft end, every bulkhead and the hull's fore end.
    /// </summary>
    public IReadOnlyList<float> SpaceBoundsX { get; }

    /// <summary>Names of the spaces, aft to fore.</summary>
    public IReadOnlyList<string> SpaceNames { get; }

    /// <summary>Number of spaces (5 for the built-in layout: aft peak, engineering, midship, bow, fore peak).</summary>
    public int SpaceCount => SpaceNames.Count;

    /// <summary>Phase 7: every module's contents blocks, ship-wide index order (empty when none).</summary>
    public IReadOnlyList<ContentsBlock> ContentsBlocks { get; }

    /// <summary>Phase 7: every module's burnable material blocks (<see cref="ComponentSpec.Burnables"/>), ship-wide index order (empty when none).</summary>
    public IReadOnlyList<BurnableBlock> BurnableBlocks { get; }

    /// <summary>True when the ship has phase 7 state (contents blocks, burnable structure or burnable material blocks).</summary>
    public bool HasContentsState => ContentsBlocks.Count > 0 || Modules.Any(m => m.BurnableMassKg > 0) || BurnableBlocks.Count > 0;

    /// <summary>
    /// A ship model. <paramref name="spaceBoundsX"/> / <paramref name="spaceNames"/> (null: the built-in five spaces of a hull
    /// centred on the origin, <see cref="ShipLayout3DBuilder.SpaceBounds"/> of <see cref="ShipSpec.LengthM"/>).
    /// </summary>
    public ShipModel(ShipSpec spec, IReadOnlyList<Plate> plates, IReadOnlyList<Module> modules, IReadOnlyList<float> bulkheadStations,
        IReadOnlyList<Vector3> hullVertices, IReadOnlyList<(int, int, int)> hullIndices,
        IReadOnlyList<float>? spaceBoundsX = null, IReadOnlyList<string>? spaceNames = null)
    {
        float L = spec.LengthM;
        SpaceBoundsX = spaceBoundsX ?? ShipLayout3DBuilder.SpaceBounds.Select(f => -L * 0.5f + f * L).ToArray();
        SpaceNames = spaceNames ?? ShipLayout3DBuilder.SpaceNames;
        if (SpaceBoundsX.Count != SpaceNames.Count + 1) throw new ArgumentException("spaceBoundsX needs one more value than spaceNames.");
        ContentsBlocks = modules.SelectMany(m => m.ContentsBlocks ?? Array.Empty<ContentsBlock>()).OrderBy(b => b.Index).ToArray();
        BurnableBlocks = modules.SelectMany(m => m.BurnableBlocks ?? Array.Empty<BurnableBlock>()).OrderBy(b => b.Index).ToArray();
        Spec = spec;
        Plates = plates;
        Modules = modules;
        BulkheadStations = bulkheadStations;
        HullVertices = hullVertices;
        HullIndices = hullIndices;
        HullPlateCount = plates.Count(p => p.Kind == PlateKind.Hull);
        var b = Aabb.Empty;
        foreach (var v in hullVertices) b = b.Union(v);
        Bounds = b;
        Bvh = Bvh3D.Build(plates, modules);
    }

    public float BoundingRadius => Bounds.Size.Length() * 0.5f;

    internal MaterialResolver? Resolver { get; set; }

    /// <summary>The materials database the ship was built with (null for a model not built by <see cref="ShipLayout3DBuilder"/>).</summary>
    public MaterialDatabase? MaterialDatabase => Resolver?.Database;

    /// <summary>
    /// Which entry every material used and which fell back to the derivation (also sent to the database's log sink). Grows
    /// when projectiles with caller materials are fired at the ship.
    /// </summary>
    public MaterialReport MaterialReport => Resolver?.Report ?? MaterialReport.Empty;

    /// <summary>
    /// <paramref name="p"/> with its material resolved for this ship: <see cref="ProjectileSpec.MaterialKey"/> through the ship's
    /// material table and database, a <see cref="ProjectileSpec.CustomMaterial"/> through the database, a legacy
    /// <see cref="ProjectileSpec.Material"/> by its key, and a round with none of them by the database's
    /// <see cref="MaterialDatabase.DefaultProjectileKey"/> (unset: <see cref="MaterialDefaultMissingException"/>). The solver
    /// calls this for every shot.
    /// </summary>
    public ProjectileSpec ResolveProjectile(ProjectileSpec p)
    {
        if (Resolver != null) return Resolver.ResolveProjectile(p);
        if (p.CustomMaterial == null)
            throw new InvalidOperationException($"Projectile '{p.Name}' has no resolved material and this model has no material table or database " +
                                                "(it was not built by ShipLayout3DBuilder or PlateTargets). Resolve it first with MaterialDatabase.Resolve(projectile, table).");
        return p;
    }
}

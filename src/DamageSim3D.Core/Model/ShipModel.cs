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

    /// <summary>Density of the module's contents (kg/m³), from its own mass and the box volume.</summary>
    public float FillDensityKgM3 => Box.Volume > 0 ? Spec.MassKg / Box.Volume : Spec.DensityKgM3;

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

    public ShipModel(ShipSpec spec, IReadOnlyList<Plate> plates, IReadOnlyList<Module> modules, IReadOnlyList<float> bulkheadStations,
        IReadOnlyList<Vector3> hullVertices, IReadOnlyList<(int, int, int)> hullIndices)
    {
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

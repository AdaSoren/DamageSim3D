namespace DamageSim3D.Core.Model;

public enum ArmourMaterial
{
    Rha,
    StainlessSteel,
    Aluminium,
    Titanium,
    Composite,
    StructuralSteel,
}

public enum ArmourZone
{
    Bow,
    Broadside,
    Dorsal,
    Ventral,
    Stern,
}

public enum ComponentCategory
{
    Reactor,
    Engine,
    FuelTank,
    Magazine,
    Bridge,
    Sensor,
    Weapon,
    Cargo,
    Structure,
}

public readonly record struct MaterialInfo(string Name, float RhaFactor, float DensityKgM3);

public static class Materials
{
    /// <summary>
    /// RHA-equivalent factor per mm of nominal thickness and density. Aluminium ~0.33 RHA by thickness (5083-style),
    /// stainless a little under RHA, composites better.
    /// </summary>
    public static MaterialInfo Get(ArmourMaterial m) => m switch
    {
        ArmourMaterial.Rha => new("RHA", 1.00f, 7850f),
        ArmourMaterial.StainlessSteel => new("Stainless steel", 0.90f, 8000f),
        ArmourMaterial.Aluminium => new("Aluminium", 0.33f, 2700f),
        ArmourMaterial.Titanium => new("Titanium", 0.65f, 4500f),
        ArmourMaterial.Composite => new("Composite", 1.25f, 3200f),
        ArmourMaterial.StructuralSteel => new("Structural steel", 0.70f, 7850f),
        _ => new("Unknown", 1f, 7850f),
    };
}

/// <summary>
/// One layer of a layered armour zone, outermost first: its material, thickness, and the empty gap (m) between the back of the
/// layer in front of it and this layer's front face. The first layer's gap is ignored (it sits on the hull surface).
/// </summary>
/// <remarks>A layer can also name its material by key (<see cref="Ref"/>): the key is looked up in <see cref="ShipSpec.Materials"/>,
/// then in the <see cref="MaterialDatabase"/> the ship is built with. Until the ship is built, such a layer's
/// <see cref="Material"/> is null.</remarks>
public sealed record ArmourLayer(MaterialSpec Material, float ThicknessMm, float GapBeforeM = 0f)
{
    /// <summary>Material key (see <see cref="Ref"/>); null when <see cref="Material"/> is given directly.</summary>
    public string? MaterialKey { get; init; }

    /// <summary>A layer whose material is named by key (resolved when the ship is built).</summary>
    public static ArmourLayer Ref(string materialKey, float thicknessMm, float gapBeforeM = 0f) =>
        new(null!, thicknessMm, gapBeforeM) { MaterialKey = materialKey ?? throw new ArgumentNullException(nameof(materialKey)) };
}

/// <summary>
/// Armour of one hull zone: a single plate of a built-in <see cref="Material"/> (the original form), a single plate of a
/// caller-supplied <see cref="Spec"/>, or a stack of <see cref="Layers"/> (bumper, gap, main belt...). Build the last two with
/// <see cref="Of"/> and <see cref="Layered"/>, which also fill <see cref="Material"/> (nearest preset, display only) and
/// <see cref="ThicknessMm"/> (total metal).
/// </summary>
public readonly record struct ZoneArmour(ArmourMaterial Material, float ThicknessMm)
{
    /// <summary>Caller-supplied material of a single-plate zone (null: the built-in <see cref="Material"/>).</summary>
    public MaterialSpec? Spec { get; init; }

    /// <summary>Layers of a layered zone, outermost first (null or empty: a single plate).</summary>
    public IReadOnlyList<ArmourLayer>? Layers { get; init; }

    /// <summary>True when the zone has two or more layers.</summary>
    public bool IsLayered => Layers is { Count: > 1 };

    /// <summary>The zone as layers: its <see cref="Layers"/>, or one layer of its single plate.</summary>
    public IReadOnlyList<ArmourLayer> EffectiveLayers =>
        Layers is { Count: > 0 } l ? l : new[] { new ArmourLayer(MaterialSpec, ThicknessMm) };

    /// <summary>
    /// Material of a single-plate zone named by key: looked up in <see cref="ShipSpec.Materials"/>, then in the
    /// <see cref="MaterialDatabase"/> the ship is built with. Wins over <see cref="Spec"/> and <see cref="Material"/>; ignored
    /// when <see cref="Layers"/> are given (each layer has its own material).
    /// </summary>
    public string? MaterialKey { get; init; }

    /// <summary>Material of the outer (or only) plate as a spec (null for a key reference that is not resolved yet).</summary>
    public MaterialSpec MaterialSpec => Layers is { Count: > 0 } l ? l[0].Material : Spec ?? MaterialSpec.FromPreset(Material);

    /// <summary>A single plate of <paramref name="spec"/> (a built-in preset instance gives exactly the enum form).</summary>
    public static ZoneArmour Of(MaterialSpec spec, float thicknessMm) =>
        spec.BuiltInPreset is { } p ? new ZoneArmour(p, thicknessMm) : new ZoneArmour(spec.NearestPreset, thicknessMm) { Spec = spec };

    /// <summary>A single plate of the material with key <paramref name="materialKey"/> (resolved when the ship is built).</summary>
    public static ZoneArmour Of(string materialKey, float thicknessMm) =>
        new(ArmourMaterial.Rha, thicknessMm) { MaterialKey = materialKey ?? throw new ArgumentNullException(nameof(materialKey)) };

    /// <summary>A layered zone, outermost layer first. One layer is the same as <see cref="Of(MaterialSpec, float)"/>.</summary>
    public static ZoneArmour Layered(params ArmourLayer[] layers)
    {
        if (layers == null || layers.Length == 0) throw new ArgumentException("At least one layer is needed.", nameof(layers));
        if (layers.Length == 1)
            return layers[0].Material is { } only ? Of(only, layers[0].ThicknessMm) : new ZoneArmour(ArmourMaterial.Rha, layers[0].ThicknessMm) { Layers = layers.ToArray() };
        return new ZoneArmour(layers[0].Material?.NearestPreset ?? ArmourMaterial.Rha, layers.Sum(l => l.ThicknessMm)) { Layers = layers.ToArray() };
    }
}

public sealed record ArmourSpec(ZoneArmour Bow, ZoneArmour Broadside, ZoneArmour Dorsal, ZoneArmour Ventral, ZoneArmour Stern)
{
    public ZoneArmour this[ArmourZone z] => z switch
    {
        ArmourZone.Bow => Bow,
        ArmourZone.Broadside => Broadside,
        ArmourZone.Dorsal => Dorsal,
        ArmourZone.Ventral => Ventral,
        _ => Stern,
    };

    /// <summary>Pulsar4X-style single armour value spread over the zones (bow/belt heavier, stern lighter).</summary>
    public static ArmourSpec FromBelt(ArmourMaterial mat, float beltMm) => new(
        new(mat, beltMm * 1.4f),
        new(mat, beltMm),
        new(mat, beltMm * 0.7f),
        new(mat, beltMm * 0.6f),
        new(mat, beltMm * 0.5f));

    /// <summary><see cref="FromBelt(ArmourMaterial, float)"/> with a caller-supplied material (same zone multipliers).</summary>
    public static ArmourSpec FromBelt(MaterialSpec mat, float beltMm) => new(
        ZoneArmour.Of(mat, beltMm * 1.4f),
        ZoneArmour.Of(mat, beltMm),
        ZoneArmour.Of(mat, beltMm * 0.7f),
        ZoneArmour.Of(mat, beltMm * 0.6f),
        ZoneArmour.Of(mat, beltMm * 0.5f));

    /// <summary>The same armour on every zone (e.g. one layered stack all round).</summary>
    public static ArmourSpec Uniform(ZoneArmour zone) => new(zone, zone, zone, zone, zone);
}

/// <summary>One internal component (one hitbox).</summary>
public sealed record ComponentSpec(string Id, string Name, ComponentCategory Category, float MassKg, float VolumeM3, float Hp)
{
    public float DensityKgM3 => VolumeM3 > 0 ? MassKg / VolumeM3 : 1000f;

    /// <summary>
    /// Caller-supplied structure material of the module (null: the built-in steel-like structure). Scales how much a round
    /// loses crossing it (by mass efficiency) and how fast fire and hot gas damage it (heat capacity, melting point, conductivity).
    /// </summary>
    public MaterialSpec? Material { get; init; }

    /// <summary>
    /// What a tank or hold holds (null: the gas / fire config's kerosene-like fuel). For fuel tanks its density, heat of
    /// combustion, ignition temperature and O₂ demand set the ship's fuel (see docs/materials.md, "Fuel").
    /// </summary>
    public MaterialSpec? Contents { get; init; }

    /// <summary>Structure material named by key (<see cref="ShipSpec.Materials"/>, then the materials database). Wins over <see cref="Material"/>.</summary>
    public string? MaterialKey { get; init; }

    /// <summary>Contents named by key (<see cref="ShipSpec.Materials"/>, then the materials database). Wins over <see cref="Contents"/>.</summary>
    public string? ContentsKey { get; init; }
}

/// <summary>A Pulsar4X-style ship specification the 3D layout is built from.</summary>
public sealed record ShipSpec(
    string Id,
    string Name,
    string ClassDescription,
    float LengthM,
    float BeamM,
    float HeightM,
    ArmourSpec Armour,
    IReadOnlyList<ComponentSpec> Components,
    float BulkheadMm = 10f,
    ArmourMaterial BulkheadMaterial = ArmourMaterial.StructuralSteel)
{
    /// <summary>Caller-supplied bulkhead material (null: the built-in <see cref="BulkheadMaterial"/>).</summary>
    public MaterialSpec? BulkheadSpec { get; init; }

    /// <summary>Bulkhead material named by key (<see cref="Materials"/>, then the materials database). Wins over <see cref="BulkheadSpec"/>.</summary>
    public string? BulkheadMaterialKey { get; init; }

    /// <summary>
    /// The ship's material table: key → caller-supplied <see cref="MaterialSpec"/> (for Pulsar4X: <c>MaterialProfile.Key</c> →
    /// the profile). Zones, layers, bulkheads, module structures, contents and projectiles refer to it by key
    /// (<see cref="ZoneArmour.MaterialKey"/>, <see cref="ArmourLayer.Ref"/>, ...). Keys are matched as the dictionary compares
    /// them (ordinal for a plain <see cref="Dictionary{TKey, TValue}"/>). A key not in the table is looked up in the
    /// <see cref="MaterialDatabase"/> the ship is built with (its entry needs a "profile"); unknown everywhere:
    /// <see cref="MaterialKeyNotFoundException"/> naming the key and where it is used. Part of the model fingerprint, sorted
    /// by key, so the insertion order does not matter.
    /// </summary>
    public IReadOnlyDictionary<string, MaterialSpec>? Materials { get; init; }

    /// <summary>The table's material with this key, or false.</summary>
    public bool TryGetMaterial(string key, out MaterialSpec spec)
    {
        spec = null!;
        return Materials != null && Materials.TryGetValue(key, out spec!) && spec != null;
    }

    /// <summary>The table's material with this key; throws <see cref="MaterialKeyNotFoundException"/> naming the known keys.</summary>
    public MaterialSpec GetMaterial(string key) =>
        TryGetMaterial(key, out var s) ? s : throw new MaterialKeyNotFoundException(key, "ShipSpec.Materials",
            $"Material key '{key}' is not in the material table of ship '{Id}' ({(Materials is { Count: > 0 } t ? string.Join(", ", t.Keys.OrderBy(k => k, StringComparer.Ordinal)) : "empty")}).");

    /// <summary>Rough displacement estimate (tonnes) from the hull envelope.</summary>
    public float EstimatedTonnage => LengthM * BeamM * HeightM * 0.55f * 0.35f;
}

namespace DamageSim3D.Core.Model;

/// <summary>
/// Legacy material names for sample ships and tests. Each value is only a material key (<see cref="LegacyMaterialKeys.KeyOf(ArmourMaterial)"/>):
/// "rha", "stainless-steel", "aluminium", "titanium", "composite", "structural-steel", resolved through the ship's material
/// table and the <see cref="MaterialDatabase"/> the ship is built with. Core has no numbers for them (the viewer's sample file
/// has). <see cref="Custom"/> marks a plate or zone whose material is a caller <see cref="MaterialSpec"/>.
/// </summary>
public enum ArmourMaterial
{
    Rha,
    StainlessSteel,
    Aluminium,
    Titanium,
    Composite,
    StructuralSteel,
    /// <summary>A caller-supplied material (the spec is on the zone, layer or plate); no key.</summary>
    Custom = 255,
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
/// Armour of one hull zone: a single plate of a legacy <see cref="Material"/> (a key into the material table / database), a
/// single plate of a caller-supplied <see cref="Spec"/> or <see cref="MaterialKey"/>, or a stack of <see cref="Layers"/> (bumper,
/// gap, main belt...). Build the spec and layered forms with <see cref="Of(MaterialSpec, float)"/> and <see cref="Layered"/>,
/// which set <see cref="Material"/> to <see cref="ArmourMaterial.Custom"/> and <see cref="ThicknessMm"/> to the total metal.
/// </summary>
public readonly record struct ZoneArmour(ArmourMaterial Material, float ThicknessMm)
{
    /// <summary>Caller-supplied material of a single-plate zone (null: <see cref="MaterialKey"/> or the legacy <see cref="Material"/> key).</summary>
    public MaterialSpec? Spec { get; init; }

    /// <summary>Layers of a layered zone, outermost first (null or empty: a single plate).</summary>
    public IReadOnlyList<ArmourLayer>? Layers { get; init; }

    /// <summary>True when the zone has two or more layers.</summary>
    public bool IsLayered => Layers is { Count: > 1 };

    /// <summary>The zone as layers: its <see cref="Layers"/>, or one layer of its single plate (a key reference for a key or legacy enum zone).</summary>
    public IReadOnlyList<ArmourLayer> EffectiveLayers =>
        Layers is { Count: > 0 } l ? l
        : Spec is { } s && MaterialKey == null ? new[] { new ArmourLayer(s, ThicknessMm) }
        : new[] { ArmourLayer.Ref(MaterialKey ?? LegacyMaterialKeys.KeyOf(Material), ThicknessMm) };

    /// <summary>
    /// Material of a single-plate zone named by key: looked up in <see cref="ShipSpec.Materials"/>, then in the
    /// <see cref="MaterialDatabase"/> the ship is built with. Wins over <see cref="Spec"/> and <see cref="Material"/>; ignored
    /// when <see cref="Layers"/> are given (each layer has its own material).
    /// </summary>
    public string? MaterialKey { get; init; }

    /// <summary>Material of the outer (or only) plate as a spec (null for a key or legacy enum zone that is not resolved yet).</summary>
    public MaterialSpec? MaterialSpec => Layers is { Count: > 0 } l ? l[0].Material : Spec;

    /// <summary>A single plate of <paramref name="spec"/>.</summary>
    public static ZoneArmour Of(MaterialSpec spec, float thicknessMm) =>
        new(ArmourMaterial.Custom, thicknessMm) { Spec = spec ?? throw new ArgumentNullException(nameof(spec)) };

    /// <summary>A single plate of the material with key <paramref name="materialKey"/> (resolved when the ship is built).</summary>
    public static ZoneArmour Of(string materialKey, float thicknessMm) =>
        new(ArmourMaterial.Custom, thicknessMm) { MaterialKey = materialKey ?? throw new ArgumentNullException(nameof(materialKey)) };

    /// <summary>A layered zone, outermost layer first. One layer is the same as <see cref="Of(MaterialSpec, float)"/>.</summary>
    public static ZoneArmour Layered(params ArmourLayer[] layers)
    {
        if (layers == null || layers.Length == 0) throw new ArgumentException("At least one layer is needed.", nameof(layers));
        if (layers.Length == 1)
            return layers[0].Material is { } only ? Of(only, layers[0].ThicknessMm) : new ZoneArmour(ArmourMaterial.Custom, layers[0].ThicknessMm) { Layers = layers.ToArray() };
        return new ZoneArmour(ArmourMaterial.Custom, layers.Sum(l => l.ThicknessMm)) { Layers = layers.ToArray() };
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
    /// Caller-supplied structure material of the module (null: no material; absorption and fire damage are the plain module
    /// values, factor 1, with no material lookup). Scales how much a round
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

    /// <summary>
    /// Placed ship (docs/placed-ship.md): the component's solids, ship frame. Null or empty: the component is packed as before.
    /// Given: the component is not packed; its hitbox is its solids, its volume (<see cref="Module.VolumeM3"/>) the sum of the
    /// solids less their hollows, and its compartment the space holding its solids' bounding-box centre X. Solids with
    /// <see cref="SolidSpec.IsContents"/> are its contents blocks (phase 7).
    /// </summary>
    public IReadOnlyList<SolidSpec>? Solids { get; init; }

    /// <summary>
    /// Phase 7: share (0..1) of the contents that brings its own oxidiser (solid propellant, a monopropellant, a mixed spill) and
    /// so burns without outside O₂. Null: 0. Lowers the gas sim's O₂ demand for the ship's fuel and sets how much of a spill
    /// burns at the hit when the module is on fire.
    /// </summary>
    public float? SelfOxidisedFraction { get; init; }

    /// <summary>
    /// Phase 7: mass (kg) of the module's structure that can burn (a magnesium, aluminium or titanium casing), a second fuel
    /// apart from the tank's contents. Null or 0: none. Burns only when its material (<see cref="BurnableMaterialKey"/>, else
    /// the structure material) has a heat of combustion.
    /// </summary>
    public float? BurnableMassKg { get; init; }

    /// <summary>Phase 7: material key of the burnable structure (<see cref="BurnableMassKg"/>); null: the structure material (<see cref="MaterialKey"/> / <see cref="Material"/>).</summary>
    public string? BurnableMaterialKey { get; init; }

    /// <summary>
    /// Burnable structure by material: one entry per material block of the module (a polymer shell and a metal frame, ...).
    /// Each burns as its own species, with its own material's heat of combustion, O₂ demand and burn rate
    /// (docs/fire.md, "Several burnable materials per module"). Null (default): only <see cref="BurnableMassKg"/>, as before.
    /// Cannot be combined with <see cref="BurnableMassKg"/> &gt; 0 (the builder throws).
    /// </summary>
    public IReadOnlyList<BurnableSpec>? Burnables { get; init; }

    /// <summary>True when the component has solids (it is placed, not packed).</summary>
    public bool IsPlaced => Solids is { Count: > 0 };
}

/// <summary>
/// One burnable material block of a module (<see cref="ComponentSpec.Burnables"/>): <see cref="MassKg"/> kg of
/// <see cref="MaterialKey"/> (resolved through the ship's material table and database) or of <see cref="Material"/> (wins when
/// set). It burns only when its material has a heat of combustion.
/// </summary>
public sealed record BurnableSpec(string? MaterialKey, float MassKg)
{
    /// <summary>Caller material (wins over <see cref="MaterialKey"/>).</summary>
    public MaterialSpec? Material { get; init; }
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
    ArmourMaterial? BulkheadMaterial = null)
{
    // Bulkhead material, first given wins: BulkheadMaterialKey, BulkheadSpec, BulkheadMaterial (a legacy key), then the
    // database's DefaultBulkheadKey; none: MaterialDefaultMissingException when the ship is built.

    /// <summary>Caller-supplied bulkhead material (null: <see cref="BulkheadMaterial"/>'s key, else the database's <see cref="MaterialDatabase.DefaultBulkheadKey"/>).</summary>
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

    /// <summary>
    /// Placed ship (docs/placed-ship.md): hull stations, aft to fore, in the caller's frame (+X nose, +Y port, +Z up, origin
    /// where the caller puts it; metres). At least 2, X strictly ascending; between stations the hull is linear. Null: the
    /// built-in octagon hull centred on the origin, from <see cref="LengthM"/>, <see cref="BeamM"/> and <see cref="HeightM"/>.
    /// Given: the hull mesh, <see cref="ShipLayout3DBuilder.SectionAt"/>, <see cref="ShipLayout3DBuilder.InsideHull"/>,
    /// <see cref="ShipLayout3DBuilder.HullVolumeBetween"/> and the gas spaces come from them, and the built model's spec has
    /// <see cref="LengthM"/> = last X − first X and <see cref="BeamM"/> = the widest YPort − YStarboard (<see cref="HeightM"/> is
    /// kept when positive, else 2 × the largest ZHalf).
    /// </summary>
    public IReadOnlyList<HullStationSpec>? Stations { get; init; }

    /// <summary>
    /// Placed ship: X of each transverse bulkhead, metres, strictly ascending and strictly inside the hull. The spaces between
    /// them (and the hull's ends) are the compartments, aft to fore. Null: the four bulkheads at 0.05, 0.32, 0.64 and 0.84 of L.
    /// </summary>
    public IReadOnlyList<float>? BulkheadX { get; init; }

    /// <summary>True when any placed-ship field is set (<see cref="Stations"/>, <see cref="BulkheadX"/> or a component's <see cref="ComponentSpec.Solids"/>).</summary>
    public bool IsPlaced => Stations != null || BulkheadX != null || Components.Any(c => c.IsPlaced);

    /// <summary>The hull's aft and fore X: the first and last station, else ±<see cref="LengthM"/>/2.</summary>
    public (float Aft, float Fore) HullExtentX => Stations is { Count: >= 2 } st ? (st[0].X, st[^1].X) : (-LengthM * 0.5f, LengthM * 0.5f);

    /// <summary>Rough displacement estimate (tonnes) from the hull envelope.</summary>
    public float EstimatedTonnage => LengthM * BeamM * HeightM * 0.55f * 0.35f;
}

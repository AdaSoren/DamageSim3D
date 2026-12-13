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

/// <summary>Armour of one hull zone.</summary>
public readonly record struct ZoneArmour(ArmourMaterial Material, float ThicknessMm);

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
}

/// <summary>One internal component (one hitbox).</summary>
public sealed record ComponentSpec(string Id, string Name, ComponentCategory Category, float MassKg, float VolumeM3, float Hp)
{
    public float DensityKgM3 => VolumeM3 > 0 ? MassKg / VolumeM3 : 1000f;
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
    /// <summary>Rough displacement estimate (tonnes) from the hull envelope.</summary>
    public float EstimatedTonnage => LengthM * BeamM * HeightM * 0.55f * 0.35f;
}

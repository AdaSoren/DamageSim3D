using DamageSim3D.Core.Model;

namespace DamageSim3D.Core.Ballistics;

public enum WarheadType
{
    /// <summary>Kinetic penetrator (railgun sabot / autocannon AP). No filler.</summary>
    AP,
    /// <summary>Armour-piercing high explosive: arms on a plate ≥ fuse sensitivity, bursts after the fuse delay distance.</summary>
    APHE,
    /// <summary>Shaped charge: narrow high-penetration jet along the impact axis plus a tight spall cone.</summary>
    HEAT,
    /// <summary>High-explosive squash head: inner-face spall along the plate normal without perforation.</summary>
    HESH,
    /// <summary>High explosive: external blast/fragmentation; breaches thin plates.</summary>
    HE,
}

public enum ProjectileMaterial
{
    Steel,
    Tungsten,
    /// <summary>Aluminium (≈2700 kg/m³): the standard projectile of hypervelocity / Whipple shield tests.</summary>
    Aluminium,
}

/// <summary>
/// Everything the solver needs to know about one round. Units: mm, kg, m/s, m. The penetrator material is the built-in
/// <see cref="Material"/> row unless a caller material is given: <see cref="CustomMaterial"/> (a <see cref="MaterialSpec"/>,
/// e.g. a Pulsar4X MaterialProfile) or <see cref="MaterialKey"/> (a key of the target ship's material table or of the
/// materials database). Those are resolved through the target ship's <see cref="MaterialDatabase"/> when fired
/// (docs/materials.md, "Projectile materials").
/// </summary>
public sealed record ProjectileSpec(
    string Name,
    WarheadType Warhead,
    float CalibreMm,
    float MassKg,
    float VelocityMs,
    float LengthCalibres = 4f,
    ProjectileMaterial Material = ProjectileMaterial.Steel,
    float ExplosiveKg = 0f,
    float FuseSensitivityMm = 15f,
    float FuseDelayM = 1.2f,
    float HeatPenetrationMm = 0f,
    float HeshPenetrationMm = 0f)
{
    /// <summary>Caller-supplied penetrator material (null: the built-in <see cref="Material"/> row). Wins over <see cref="Material"/>.</summary>
    public MaterialSpec? CustomMaterial { get; init; }

    /// <summary>Penetrator material by key (resolved when fired, see <see cref="ShipModel.ResolveProjectile"/>). Used when <see cref="CustomMaterial"/> is null.</summary>
    public string? MaterialKey { get; init; }

    /// <summary>The penetrator numbers in use: the caller material's (<see cref="MaterialSpec.Projectile"/>) or the built-in row.</summary>
    public ProjectileMaterialData MaterialData => CustomMaterial?.Projectile ?? ProjectileMaterialData.Of(Material);

    /// <summary>Hugoniot and melt data of the penetrator (hypervelocity breakup).</summary>
    public HypervelocityMaterial ShockMaterial => CustomMaterial is { } m ? m.Projectile.Shock : HypervelocityMaterials.Of(Material);

    /// <summary>The round turns a few degrees towards the plate normal on perforation (built-in: steel only).</summary>
    public bool Normalises => CustomMaterial is { } m ? m.Projectile.Normalises : Material == ProjectileMaterial.Steel;

    public float DensityKgM3 => CustomMaterial is { } cm ? cm.Projectile.DensityKgM3 : Material switch
    {
        ProjectileMaterial.Tungsten => 17500f,
        ProjectileMaterial.Aluminium => 2700f,
        _ => 7850f,
    };
    public float LengthMm => CalibreMm * LengthCalibres;

    /// <summary>De Marre K (lower = better penetrator).</summary>
    public float DeMarreK => CustomMaterial is { } cm ? cm.Projectile.DeMarreK : Material switch
    {
        ProjectileMaterial.Tungsten => 1900f,
        ProjectileMaterial.Aluminium => 3000f, // soft, light penetrator (game estimate)
        _ => 2400f,
    };

    /// <summary>Above this impact speed a non-penetrating round shatters instead of stopping intact.</summary>
    public float ShatterVelocityMs => CustomMaterial is { } cm ? cm.Projectile.ShatterVelocityMs : Material switch
    {
        ProjectileMaterial.Tungsten => 2200f,
        ProjectileMaterial.Aluminium => 700f,
        _ => 950f,
    };

    /// <summary>Impact angle (from plate normal) below which the round never ricochets / above which it always does.</summary>
    public (float MinDeg, float MaxDeg) RicochetWindow => Warhead switch
    {
        WarheadType.AP => CustomMaterial is { } cm
            ? cm.Projectile.HasFastRicochetWindow && VelocityMs > 2500 ? (cm.Projectile.FastRicochetMinDeg, cm.Projectile.FastRicochetMaxDeg) : (70f, 80f)
            : Material == ProjectileMaterial.Tungsten && VelocityMs > 2500 ? (78f, 86f) : (70f, 80f),
        WarheadType.APHE => (68f, 78f),
        WarheadType.HEAT => (74f, 84f),
        WarheadType.HESH => (73f, 80f),
        _ => (79f, 86f),
    };

    public bool IsKinetic => Warhead is WarheadType.AP or WarheadType.APHE;

    /// <summary>
    /// Kinetic penetration (mm RHA at 0°) at speed <paramref name="v"/>: De Marre, capped by a long-rod hydrodynamic
    /// limit (L·√(ρp/ρt), growing slowly with speed) so hypervelocity railgun slugs stay physical.
    /// APHE loses some penetration to its filler cavity.
    /// </summary>
    public float PenetrationAt(float v)
    {
        if (v <= 0f || !IsKinetic) return 0f;
        double dDm = CalibreMm / 100.0;
        double demarre = 100.0 * Math.Pow(v, 1.4283) * Math.Pow(MassKg, 0.7143) / (Math.Pow(DeMarreK, 1.4283) * Math.Pow(dDm, 1.0714));
        double hydro = LengthMm * Math.Sqrt(DensityKgM3 / 7850.0) * 1.4 * (1.0 + 0.12 * Math.Max(0.0, v - 1500.0) / 1000.0);
        double p = Math.Min(demarre, hydro);
        if (Warhead == WarheadType.APHE && MassKg > 0)
            p *= Math.Max(0.7, 1.0 - 2.0 * ExplosiveKg / MassKg);
        return (float)p;
    }

    /// <summary>Speed at which <see cref="PenetrationAt"/> equals <paramref name="penMm"/> (bisection; P is monotone in v).</summary>
    public float VelocityForPenetration(float penMm, float vMax)
    {
        if (penMm <= 0f) return 0f;
        float lo = 0f, hi = vMax;
        for (int i = 0; i < 24; i++)
        {
            float mid = 0.5f * (lo + hi);
            if (PenetrationAt(mid) < penMm) lo = mid; else hi = mid;
        }
        return hi;
    }

    /// <summary>HE plate-breach capability (mm RHA, angle-independent, armour-penetration style).</summary>
    public float HeBlastPenetrationMm => 10.5f * MathF.Sqrt(MathF.Max(ExplosiveKg, 0f));

    public float KineticEnergyJ(float v) => 0.5f * MassKg * v * v;

    /// <summary>
    /// Stable 64-bit hash of every field of the round, its material key and its caller material (with the materials-file
    /// entry and resolved numbers when resolved): for shot logs and replay caches.
    /// </summary>
    public ulong Fingerprint()
    {
        var h = new Fnv64();
        h.Add(Name ?? ""); h.Add((int)Warhead); h.Add(CalibreMm); h.Add(MassKg); h.Add(VelocityMs); h.Add(LengthCalibres); h.Add((int)Material);
        h.Add(ExplosiveKg); h.Add(FuseSensitivityMm); h.Add(FuseDelayM); h.Add(HeatPenetrationMm); h.Add(HeshPenetrationMm);
        if (MaterialKey != null) { h.Add("key"); h.Add(MaterialKey); }
        if (CustomMaterial != null) { h.Add("mat"); h.Add((long)CustomMaterial.ContentHash()); }
        return h.Value;
    }
}

public static class WeaponPresets
{
    /// <summary>Pulsar4X Expanse railgun: 25 mm tungsten slug, 3 calibres long, 6 km/s.</summary>
    public static readonly ProjectileSpec RailgunAp = new("Railgun AP (25 mm W slug, 6 km/s)", WarheadType.AP, 25f, 0.71f, 6000f, 3f, ProjectileMaterial.Tungsten);

    /// <summary>Pulsar4X heavy autocannon: 40 mm steel AP at 1.2 km/s.</summary>
    public static readonly ProjectileSpec AutocannonAp = new("Autocannon AP (40 mm, 1.2 km/s)", WarheadType.AP, 40f, 0.9f, 1200f, 4f);

    public static readonly ProjectileSpec Aphe = new("APHE (76 mm, 150 g filler)", WarheadType.APHE, 76f, 6.8f, 900f, 4f,
        ExplosiveKg: 0.15f, FuseSensitivityMm: 15f, FuseDelayM: 1.2f);

    public static readonly ProjectileSpec Heat = new("HEAT (105 mm shaped charge)", WarheadType.HEAT, 105f, 10.5f, 1100f, 4f,
        ExplosiveKg: 1.0f, HeatPenetrationMm: 400f);

    public static readonly ProjectileSpec Hesh = new("HESH (120 mm squash head)", WarheadType.HESH, 120f, 17f, 670f, 4f,
        ExplosiveKg: 4.0f, HeshPenetrationMm: 150f);

    public static readonly ProjectileSpec He = new("HE (155 mm, 7 kg TNT)", WarheadType.HE, 155f, 43f, 800f, 4.5f, ExplosiveKg: 7f);

    public static readonly IReadOnlyList<ProjectileSpec> All = new[] { RailgunAp, AutocannonAp, Aphe, Heat, Hesh, He };
}

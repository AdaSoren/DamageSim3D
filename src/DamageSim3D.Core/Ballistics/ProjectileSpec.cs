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

/// <summary>
/// Legacy penetrator material names: each is only a material key (<see cref="LegacyMaterialKeys.KeyOf(ProjectileMaterial)"/>:
/// "steel", "tungsten", "aluminium"), resolved through the target ship's table and database. Core has no numbers for them.
/// </summary>
public enum ProjectileMaterial
{
    Steel,
    Tungsten,
    /// <summary>Aluminium (≈2700 kg/m³): the standard projectile of hypervelocity / Whipple shield tests.</summary>
    Aluminium,
}

/// <summary>
/// The warhead's own case fragments (a fragmentation warhead): <see cref="Count"/> fragments of <see cref="MassKg"/> each,
/// thrown out evenly in all directions at <see cref="SpeedMs"/> when the charge goes off. Set on
/// <see cref="ProjectileSpec.Fragments"/> (contact bursts, HE and HESH) and <see cref="InternalDetonationSpec.Fragments"/>; null keeps
/// the solver's own fragment pattern. Bad values throw <see cref="ArgumentOutOfRangeException"/> when built.
/// See docs/contact-bursts.md.
/// </summary>
public sealed record WarheadFragmentsSpec
{
    public WarheadFragmentsSpec(int count, float massKg, float speedMs)
    {
        if (count <= 0) throw new ArgumentOutOfRangeException(nameof(count), count, "fragment count must be > 0");
        if (!float.IsFinite(massKg) || massKg <= 0f) throw new ArgumentOutOfRangeException(nameof(massKg), massKg, "fragment mass must be a finite number > 0 kg");
        if (!float.IsFinite(speedMs) || speedMs <= 0f) throw new ArgumentOutOfRangeException(nameof(speedMs), speedMs, "fragment speed must be a finite number > 0 m/s");
        Count = count; MassKg = massKg; SpeedMs = speedMs;
    }

    /// <summary>Number of fragments (&gt; 0). At most <see cref="MaxTraced"/> rays are traced; each carries its share of the mass.</summary>
    public int Count { get; }
    /// <summary>Mass of each fragment (kg, &gt; 0).</summary>
    public float MassKg { get; }
    /// <summary>Speed the fragments leave the burst at (m/s, &gt; 0).</summary>
    public float SpeedMs { get; }

    /// <summary>Most fragment rays traced per burst; more fragments are bundled (each ray carries Count / rays of the mass).</summary>
    public const int MaxTraced = 64;

    /// <summary>De Marre K used for a fragment (a compact steel chunk; "verify"). Lower = better penetrator.</summary>
    public const float FragmentDeMarreK = 2400f;
    /// <summary>Density (kg/m³) taken for a fragment's size (steel).</summary>
    public const float FragmentDensityKgM3 = 7850f;

    /// <summary>
    /// Penetration (mm RHA at 0°) of one fragment at <paramref name="speedMs"/>: De Marre for a sphere of the fragment's mass
    /// in steel, P = 100 v^1.4283 m^0.7143 / (K^1.4283 d^1.0714) (d in dm). 10 g at 1.5 km/s: about 16 mm.
    /// </summary>
    public float PenetrationMm(float speedMs)
    {
        if (speedMs <= 0f) return 0f;
        double d = 2 * Math.Cbrt(3 * MassKg / (4 * Math.PI * FragmentDensityKgM3)) * 10; // dm
        return (float)(100.0 * Math.Pow(speedMs, 1.4283) * Math.Pow(MassKg, 0.7143) / (Math.Pow(FragmentDeMarreK, 1.4283) * Math.Pow(d, 1.0714)));
    }

    public float KineticEnergyJ => 0.5f * Count * MassKg * SpeedMs * SpeedMs;
}

/// <summary>
/// An explosive detonation INSIDE the hull at a module (a magazine cook-off, a scuttling charge, a warhead that got in):
/// resolved by <see cref="BallisticSolver3D.Detonate"/> or <see cref="GasFire.DamageSession.Detonate(InternalDetonationSpec)"/>
/// with the same replay, gas / fire and snapshot paths as a shot. The blast spreads from the burst point through the
/// interior (weaker behind plates), opens bulkheads and hull plates it can breach, and the optional fragments fly until
/// stopped. See docs/contact-bursts.md, "Internal detonations". Bad values throw <see cref="ArgumentOutOfRangeException"/>.
/// </summary>
public sealed record InternalDetonationSpec
{
    private readonly float _kg;

    /// <param name="moduleIndex">The module it goes off in (<see cref="Model.Module.Index"/>; checked when resolved).</param>
    /// <param name="explosiveKg">Charge in kg of TNT, finite and &gt; 0.</param>
    /// <param name="seed">Seed of the fragment and blast-ray directions.</param>
    public InternalDetonationSpec(int moduleIndex, float explosiveKg, ulong seed = 1)
    {
        ModuleIndex = moduleIndex;
        ExplosiveKg = explosiveKg;
        Seed = seed;
    }

    public int ModuleIndex { get; init; }

    /// <summary>Charge (kg of TNT equivalent), finite and &gt; 0.</summary>
    public float ExplosiveKg
    {
        get => _kg;
        init => _kg = float.IsFinite(value) && value > 0f ? value
            : throw new ArgumentOutOfRangeException(nameof(ExplosiveKg), value, "explosive mass must be a finite number > 0 kg");
    }

    public ulong Seed { get; init; }

    /// <summary>Optional case fragments (null: blast only).</summary>
    public WarheadFragmentsSpec? Fragments { get; init; }

    /// <summary>Burst point in ship coordinates; null = the centre of the module's bounding box.</summary>
    public System.Numerics.Vector3? Point { get; init; }

    /// <summary>True (default): the module it goes off in is destroyed (a cook-off); false: it only takes the blast.</summary>
    public bool DestroysModule { get; init; } = true;

    /// <summary>
    /// Blast reach (m); null = <see cref="DefaultBlastRadiusPerCubeRootKg"/> × ∛kg. Damage falls as (1 − d/r)², so modules within
    /// about half of it are destroyed. Must be finite and &gt; 0 when set.
    /// </summary>
    public float? BlastRadiusM
    {
        get => _radius;
        init => _radius = value is not { } v || (float.IsFinite(v) && v > 0f) ? value
            : throw new ArgumentOutOfRangeException(nameof(BlastRadiusM), value, "blast radius must be a finite number > 0 m");
    }
    private readonly float? _radius;

    /// <summary>Blast damage (HP) at the burst point; null = 20 + 45 ∛kg (the HE breach's). Must be finite and ≥ 0 when set.</summary>
    public float? BlastPeakDamage
    {
        get => _peak;
        init => _peak = value is not { } v || (float.IsFinite(v) && v >= 0f) ? value
            : throw new ArgumentOutOfRangeException(nameof(BlastPeakDamage), value, "blast peak damage must be a finite number >= 0");
    }
    private readonly float? _peak;

    /// <summary>
    /// Default blast reach per ∛kg TNT (m): 5, so the damage reaches 5 ∛kg and destroys out to about 2.5 ∛kg of a 100 HP module
    /// at 651 kg (Pulsar's own cook-off rule: destroyed within 2.5 m × ∛kg, damaged within 5 m × ∛kg; "verify").
    /// </summary>
    public const float DefaultBlastRadiusPerCubeRootKg = 5f;

    /// <summary>The blast reach in use (m).</summary>
    public float EffectiveBlastRadiusM => BlastRadiusM ?? DefaultBlastRadiusPerCubeRootKg * MathF.Cbrt(ExplosiveKg);

    /// <summary>The blast damage at the burst point in use (HP).</summary>
    public float EffectiveBlastPeakDamage => BlastPeakDamage ?? 20f + 45f * MathF.Cbrt(ExplosiveKg);
}

/// <summary>
/// Everything the solver needs to know about one round. Units: mm, kg, m/s, m. The penetrator material is, first given wins,
/// <see cref="CustomMaterial"/> (a <see cref="MaterialSpec"/>, e.g. a Pulsar4X MaterialProfile), <see cref="MaterialKey"/> (a
/// key of the target ship's material table or of the materials database), the legacy <see cref="Material"/> (its key), or the
/// database's <see cref="MaterialDatabase.DefaultProjectileKey"/>. It is resolved through the target ship's table and
/// <see cref="MaterialDatabase"/> when fired (docs/materials.md, "Projectile materials"); the material properties
/// (<see cref="MaterialData"/>, <see cref="DeMarreK"/>, <see cref="PenetrationAt"/>, ...) need a resolved round
/// (<see cref="ShipModel.ResolveProjectile"/> or <see cref="MaterialDatabase.Resolve(ProjectileSpec, IReadOnlyDictionary{string, MaterialSpec})"/>).
/// </summary>
public sealed record ProjectileSpec(
    string Name,
    WarheadType Warhead,
    float CalibreMm,
    float MassKg,
    float VelocityMs,
    float LengthCalibres = 4f,
    ProjectileMaterial? Material = null,
    float ExplosiveKg = 0f,
    float FuseSensitivityMm = 15f,
    float FuseDelayM = 1.2f,
    float HeatPenetrationMm = 0f,
    float HeshPenetrationMm = 0f)
{
    /// <summary>Caller-supplied penetrator material (set by resolution when the round named a key, an enum or nothing). Wins over everything else.</summary>
    public MaterialSpec? CustomMaterial { get; init; }

    /// <summary>Penetrator material by key (resolved when fired, see <see cref="ShipModel.ResolveProjectile"/>). Used when <see cref="CustomMaterial"/> is null.</summary>
    public string? MaterialKey { get; init; }

    /// <summary>
    /// The warhead's own case fragments (HE and HESH contact bursts). Null (default): as before, the solver throws its own
    /// pattern. Set: the burst opens a plate its charge can breach (<see cref="HeBlastPenetrationMm"/> ≥ the plate's RHA, HESH
    /// too), its blast goes inside through the hole, and these fragments fly from the burst point until they are stopped
    /// (through the hole, or perforating the plate when it holds). See docs/contact-bursts.md.
    /// </summary>
    public WarheadFragmentsSpec? Fragments { get; init; }

    /// <summary>The penetrator numbers in use (<see cref="MaterialSpec.Projectile"/> of the resolved material). Unresolved round: InvalidOperationException.</summary>
    public ProjectileMaterialData MaterialData => CustomMaterial?.Projectile ?? throw new InvalidOperationException(
        $"Projectile '{Name}' has no resolved material ({(MaterialKey != null ? $"key '{MaterialKey}'" : Material is { } m ? $"ProjectileMaterial.{m}" : "none named")}). " +
        "Fire it at a ship (the ship resolves it) or resolve it with MaterialDatabase.Resolve(projectile, table) first.");

    /// <summary>Hugoniot and melt data of the penetrator (hypervelocity breakup).</summary>
    public HypervelocityMaterial ShockMaterial => MaterialData.Shock;

    /// <summary>The round turns a few degrees towards the plate normal on perforation (capped steel AP).</summary>
    public bool Normalises => MaterialData.Normalises;

    public float DensityKgM3 => MaterialData.DensityKgM3;
    public float LengthMm => CalibreMm * LengthCalibres;

    /// <summary>De Marre K (lower = better penetrator).</summary>
    public float DeMarreK => MaterialData.DeMarreK;

    /// <summary>Above this impact speed a non-penetrating round shatters instead of stopping intact.</summary>
    public float ShatterVelocityMs => MaterialData.ShatterVelocityMs;

    /// <summary>Impact angle (from plate normal) below which the round never ricochets / above which it always does.</summary>
    public (float MinDeg, float MaxDeg) RicochetWindow => Warhead switch
    {
        WarheadType.AP => MaterialData is { HasFastRicochetWindow: true } md && VelocityMs > 2500 ? (md.FastRicochetMinDeg, md.FastRicochetMaxDeg) : (70f, 80f),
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
        h.Add(Name ?? ""); h.Add((int)Warhead); h.Add(CalibreMm); h.Add(MassKg); h.Add(VelocityMs); h.Add(LengthCalibres); h.Add(Material is { } pm ? (int)pm : -1);
        h.Add(ExplosiveKg); h.Add(FuseSensitivityMm); h.Add(FuseDelayM); h.Add(HeatPenetrationMm); h.Add(HeshPenetrationMm);
        if (MaterialKey != null) { h.Add("key"); h.Add(MaterialKey); }
        if (CustomMaterial != null) { h.Add("mat"); h.Add((long)CustomMaterial.ContentHash()); }
        if (Fragments is { } f) { h.Add("frag"); h.Add(f.Count); h.Add(f.MassKg); h.Add(f.SpeedMs); }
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

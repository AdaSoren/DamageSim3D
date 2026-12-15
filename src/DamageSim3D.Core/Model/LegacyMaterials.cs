using System.Runtime.CompilerServices;
using DamageSim3D.Core.Ballistics;

namespace DamageSim3D.Core.Model;

/// <summary>
/// The material keys the legacy enums stand for. <see cref="ArmourMaterial"/> and <see cref="ProjectileMaterial"/> are a
/// convenience for sample ships and tests: an enum value is only a key, looked up in the ship's material table and then in the
/// <see cref="MaterialDatabase"/> the ship is built with (the viewer's sample file has entries for all of them). Core has no
/// numbers for them; a key that neither the table nor the database knows throws <see cref="MaterialKeyNotFoundException"/>.
/// </summary>
public static class LegacyMaterialKeys
{
    /// <summary>"rha", "stainless-steel", "aluminium", "titanium", "composite", "structural-steel".</summary>
    public static string KeyOf(ArmourMaterial m) => m switch
    {
        ArmourMaterial.Rha => "rha",
        ArmourMaterial.StainlessSteel => "stainless-steel",
        ArmourMaterial.Aluminium => "aluminium",
        ArmourMaterial.Titanium => "titanium",
        ArmourMaterial.Composite => "composite",
        ArmourMaterial.StructuralSteel => "structural-steel",
        _ => throw new ArgumentOutOfRangeException(nameof(m), m, "ArmourMaterial.Custom has no key: the plate's material is a caller MaterialSpec."),
    };

    /// <summary>"steel", "tungsten", "aluminium".</summary>
    public static string KeyOf(ProjectileMaterial m) => m switch
    {
        ProjectileMaterial.Tungsten => "tungsten",
        ProjectileMaterial.Aluminium => "aluminium",
        _ => "steel",
    };
}

/// <summary>
/// Snapshot and shot-log compatibility with data saved before Core dropped its built-in materials. Holds no material numbers,
/// only a 64-bit hash of the numbers each old built-in table had. A plate (or round) whose resolved numbers hash to one of them
/// is physically the old built-in material, so it keeps the old fingerprint form: the plate hashes as the enum value only, and
/// the round's <see cref="HitReplay3D.ProjectileMaterialHash"/> is 0. Any other numbers (a mod, another profile) give the full
/// material hash. Never used to pick physics.
/// </summary>
public static class LegacyFingerprints
{
    // Hashes of the pre-change built-in tables (main 23d2fcf): MaterialSpec.FromPreset(m) profile + key and every number of
    // MaterialDerivation.OfPreset(m); for rounds, the numbers of ProjectileMaterialData.Of(m) the solver uses.
    private static readonly (ulong Hash, ArmourMaterial Material)[] Armour =
    {
        (0xD7B6CE23010D1D2AUL, ArmourMaterial.Rha),
        (0x64E04E64FC56A25AUL, ArmourMaterial.StainlessSteel),
        (0x5CE5249180CFFED4UL, ArmourMaterial.Aluminium),
        (0xA4F4CEF19C5832C9UL, ArmourMaterial.Titanium),
        (0xF4E0EECC64B4EC08UL, ArmourMaterial.Composite),
        (0x82E8219EF4CA28B0UL, ArmourMaterial.StructuralSteel),
    };

    private static readonly (ulong Hash, ProjectileMaterial Material)[] Rounds =
    {
        (0x12527EFC0CC484F5UL, ProjectileMaterial.Steel),
        (0x088B2B27F8DB6F1BUL, ProjectileMaterial.Tungsten),
        (0x399C5AC27541FF3FUL, ProjectileMaterial.Aluminium),
    };

    private sealed class Box(ArmourMaterial? m) { public readonly ArmourMaterial? M = m; }
    private sealed class PBox(ProjectileMaterial? m) { public readonly ProjectileMaterial? M = m; }
    private static readonly ConditionalWeakTable<MaterialSpec, Box> ArmourCache = new();
    private static readonly ConditionalWeakTable<ProjectileMaterialData, PBox> RoundCache = new();

    /// <summary>The old built-in armour material whose numbers <paramref name="spec"/> has exactly (key, profile and every solver number), or null.</summary>
    public static ArmourMaterial? ArmourOf(MaterialSpec spec) => ArmourCache.GetValue(spec, s =>
    {
        ulong h = ArmourHash(s);
        foreach (var (hash, m) in Armour) if (hash == h) return new Box(m);
        return new Box(null);
    }).M;

    /// <summary>The old built-in round whose solver numbers <paramref name="data"/> has exactly, or null.</summary>
    public static ProjectileMaterial? RoundOf(ProjectileMaterialData data) => RoundCache.GetValue(data, d =>
    {
        ulong h = RoundHash(d);
        foreach (var (hash, m) in Rounds) if (hash == h) return new PBox(m);
        return new PBox(null);
    }).M;

    private static long F(float f) => BitConverter.SingleToInt32Bits(f);

    private static ulong Fnv(IEnumerable<long> xs)
    {
        ulong h = 14695981039346656037UL;
        foreach (long v in xs)
            for (int i = 0; i < 8; i++) { h ^= (byte)(v >> (8 * i)); h = unchecked(h * 1099511628211UL); }
        return h;
    }

    private static IEnumerable<long> Shock(HypervelocityMaterial x, bool full)
    {
        yield return F(x.DensityKgM3); yield return F(x.HugoniotC0KmS); yield return F(x.HugoniotS);
        if (full) { yield return F(x.YieldMPa); yield return F(x.BrinellHardness); yield return F(x.BarSoundSpeedKmS); }
        yield return F(x.MeltOnsetGPa); yield return F(x.MeltCompleteGPa);
    }

    /// <summary>Hash of a spec's key, profile fields and every solver number (names excluded).</summary>
    public static ulong ArmourHash(MaterialSpec s) => Fnv(ArmourValues(s, s.Derived));

    private static IEnumerable<long> ArmourValues(MaterialSpec s, DerivedMaterial d)
    {
        foreach (char c in s.Key ?? "") yield return c;
        foreach (double x in s.Fields()) yield return BitConverter.DoubleToInt64Bits(x);
        yield return (int)d.Class; yield return F(d.RhaFactor); yield return F(d.DensityKgM3);
        foreach (long v in Shock(d.Hypervelocity, true)) yield return v;
        foreach (float f in new[] { d.Brittleness, d.MultiHitLossPerHit, d.MultiHitFloor, d.ShatterSpeedScale, d.RicochetShiftDeg, d.SpallCountScale,
                     d.SpallPenetrationScale, d.MassEfficiency, d.FireVulnerability, d.HotGasThresholdScale, d.VaporisationOnsetGPa })
            yield return F(f);
    }

    /// <summary>Hash of the penetrator numbers the solver uses (density, De Marre K, shatter speed, normalising, fast window, Hugoniot and melt).</summary>
    public static ulong RoundHash(ProjectileMaterialData p) => Fnv(RoundValues(p));

    private static IEnumerable<long> RoundValues(ProjectileMaterialData p)
    {
        yield return F(p.DensityKgM3); yield return F(p.DeMarreK); yield return F(p.ShatterVelocityMs); yield return p.Normalises ? 1 : 0;
        yield return F(p.FastRicochetMinDeg); yield return F(p.FastRicochetMaxDeg);
        foreach (long v in Shock(p.Shock, false)) yield return v;
    }
}

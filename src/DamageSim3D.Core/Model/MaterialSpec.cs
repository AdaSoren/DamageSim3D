using System.Runtime.CompilerServices;
using DamageSim3D.Core.Ballistics;

namespace DamageSim3D.Core.Model;

/// <summary>
/// Physical properties of one material, SI units, supplied by the caller (or one of the built-in presets such as
/// <see cref="Rha"/>). The ten positional fields mirror Pulsar4X's <c>MaterialProfile</c> one to one and in the same order, so a
/// host can pass a profile straight through:
/// <code>new MaterialSpec(p.Key, p.DensityKgM3, p.HeatCapacityJKgK, p.ThermalConductivityWmK, p.MeltingPointK,
///     p.YieldStrengthPa, p.TensileStrengthPa, p.HardnessBrinell, p.Reflectivity, p.Elasticity)</code>
/// Every solver parameter is derived from these numbers (<see cref="Derived"/>, docs/materials.md). The optional init-only
/// fields refine the derivation when known; NaN (their default) means "not given, derive it". Zero, negative, NaN or infinite
/// positional fields are treated as missing and replaced by the documented fallbacks of <see cref="MaterialConstants"/>.
/// <para>Immutable. Two specs with equal fields are equal. The built-in presets are fixed instances: their solver numbers
/// are the original hard-coded tables, so ships built only from presets give exactly the results they always did; any
/// other spec (including a <c>with</c> copy of a preset) goes through the derivation.</para>
/// </summary>
/// <param name="Key">Name of the material, unique within a ship (Pulsar: <c>MaterialProfile.Key</c>).</param>
/// <param name="DensityKgM3">kg/m³.</param>
/// <param name="HeatCapacityJKgK">Specific heat, J/(kg·K).</param>
/// <param name="ThermalConductivityWmK">W/(m·K).</param>
/// <param name="MeltingPointK">Melting (or decomposition) point, K.</param>
/// <param name="YieldStrengthPa">Yield strength, Pa.</param>
/// <param name="TensileStrengthPa">Ultimate tensile strength, Pa.</param>
/// <param name="HardnessBrinell">Brinell hardness number (for very hard materials such as ceramics, the Vickers-equivalent number).</param>
/// <param name="Reflectivity">Share of beam energy reflected, 0..1. Carried through (and fingerprinted) but not used by the kinetic solver.</param>
/// <param name="Elasticity">0 (plastic) to 1 (elastic). Carried through (and fingerprinted); not used by the solver.</param>
public sealed record MaterialSpec(
    string Key,
    double DensityKgM3,
    double HeatCapacityJKgK,
    double ThermalConductivityWmK,
    double MeltingPointK,
    double YieldStrengthPa,
    double TensileStrengthPa,
    double HardnessBrinell,
    double Reflectivity = 0,
    double Elasticity = 0.5)
{
    // ---------------------------------------------------------------- optional fields (NaN / 0 = not given)

    /// <summary>Reflectivity edge onset, nm (Pulsar: <c>ReflectivityOnsetNm</c>). Pass-through only.</summary>
    public double ReflectivityOnsetNm { get; init; }
    /// <summary>Reflectivity edge, full value from here, nm (Pulsar: <c>ReflectivityFullNm</c>). Pass-through only.</summary>
    public double ReflectivityFullNm { get; init; }
    /// <summary>Elongation at break, 0..1 (e.g. 0.20 for 20 %). When given it sets the ductility instead of UTS / yield.</summary>
    public double FractureStrain { get; init; } = double.NaN;
    /// <summary>Hugoniot intercept C0 (≈ bulk sound speed), m/s. Default: a class-generic value.</summary>
    public double BulkSoundSpeedMs { get; init; } = double.NaN;
    /// <summary>Hugoniot slope s of U_s = C0 + s·u_p. Default: a class-generic value.</summary>
    public double HugoniotSlope { get; init; } = double.NaN;
    /// <summary>Young's modulus, Pa; gives the bar sound speed √(E/ρ) of the cratering law. Default: class-generic bar speed.</summary>
    public double YoungsModulusPa { get; init; } = double.NaN;
    /// <summary>Latent heat of fusion, J/kg. Default: <see cref="MaterialConstants.LatentFusionFallbackRatio"/> × c·(Tm − T0).</summary>
    public double LatentHeatFusionJKg { get; init; } = double.NaN;
    /// <summary>Boiling point, K. Informational (vapour onset in <see cref="DerivedMaterial.VaporisationOnsetGPa"/>).</summary>
    public double BoilingPointK { get; init; } = double.NaN;
    /// <summary>Latent heat of vaporisation, J/kg. Informational, as <see cref="BoilingPointK"/>.</summary>
    public double LatentHeatVaporisationJKg { get; init; } = double.NaN;
    /// <summary>Fuels: heat of combustion, J/kg. Default for a fuel tank's contents: the gas / fire config value (kerosene-like).</summary>
    public double HeatOfCombustionJKg { get; init; } = double.NaN;
    /// <summary>Fuels: ignition temperature of the vapour / spray, K. Default: the gas / fire config value.</summary>
    public double IgnitionTemperatureK { get; init; } = double.NaN;
    /// <summary>Fuels: kg O₂ burned per kg of fuel. Default: the gas / fire config value. Clamped to at least 0.1.</summary>
    public double StoichO2PerKg { get; init; } = double.NaN;

    // ---------------------------------------------------------------- built-in presets (the original hard-coded set)

    /// <summary>Rolled homogeneous armour. Solver numbers: RHA factor 1, the original RHA hypervelocity row.</summary>
    public static readonly MaterialSpec Rha = new("rha", 7850, 470, 40, 1773, 950e6, 1100e6, 300, 0.55, 0.5);
    /// <summary>Stainless steel (the Pulsar4X hull steel). Solver numbers: RHA factor 0.90, the original stainless row.</summary>
    public static readonly MaterialSpec StainlessSteel = new("stainless-steel", 8000, 500, 16.3, 1673, 450e6, 620e6, 200, 0.6, 0.5);
    /// <summary>Aluminium 5083 / 6061-T6 class. Solver numbers: RHA factor 0.33, the original aluminium row.</summary>
    public static readonly MaterialSpec Aluminium = new("aluminium", 2700, 900, 167, 925, 276e6, 310e6, 95, 0.9, 0.5);
    /// <summary>Titanium 6Al-4V. Solver numbers: RHA factor 0.65, the original titanium row.</summary>
    public static readonly MaterialSpec Titanium = new("titanium", 4500, 526, 6.7, 1878, 880e6, 950e6, 334, 0.55, 0.5);
    /// <summary>Notional composite armour (prototype value; not a physical material). Solver numbers: RHA factor 1.25, the original row.</summary>
    public static readonly MaterialSpec Composite = new("composite", 3200, 1000, 5, 1500, 600e6, 700e6, 300, 0.3, 0.5);
    /// <summary>Mild / structural steel (bulkheads). Solver numbers: RHA factor 0.70, the original structural steel row.</summary>
    public static readonly MaterialSpec StructuralSteel = new("structural-steel", 7850, 486, 50, 1723, 250e6, 400e6, 120, 0.55, 0.5);

    private static readonly MaterialSpec[] PresetTable = { Rha, StainlessSteel, Aluminium, Titanium, Composite, StructuralSteel };

    /// <summary>The built-in spec of a preset enum value.</summary>
    public static MaterialSpec FromPreset(ArmourMaterial m) => (uint)m < (uint)PresetTable.Length ? PresetTable[(int)m] : Rha;

    /// <summary>Every built-in preset, in <see cref="ArmourMaterial"/> order.</summary>
    public static IReadOnlyList<MaterialSpec> Presets => PresetTable;

    /// <summary>The preset this instance is (by reference), or null for a caller-supplied spec (a <c>with</c> copy of a preset is caller-supplied).</summary>
    public ArmourMaterial? BuiltInPreset
    {
        get
        {
            for (int i = 0; i < PresetTable.Length; i++)
                if (ReferenceEquals(PresetTable[i], this)) return (ArmourMaterial)i;
            return null;
        }
    }

    /// <summary>True for the built-in preset instances.</summary>
    public bool IsBuiltIn => BuiltInPreset != null;

    /// <summary>
    /// The preset to show for this material where only an enum fits (display, older data formats): the preset itself, else the
    /// preset of nearest density (ties: the earlier preset). Never used for physics of a caller-supplied spec.
    /// </summary>
    public ArmourMaterial NearestPreset
    {
        get
        {
            if (BuiltInPreset is { } p) return p;
            double rho = MaterialDerivation.Sanitize(this).DensityKgM3;
            int best = 0;
            for (int i = 1; i < PresetTable.Length; i++)
                if (Math.Abs(PresetTable[i].DensityKgM3 - rho) < Math.Abs(PresetTable[best].DensityKgM3 - rho)) best = i;
            return (ArmourMaterial)best;
        }
    }

    /// <summary>
    /// Every solver parameter of this material: the <see cref="Resolution"/>'s numbers when the spec was resolved through a
    /// <see cref="MaterialDatabase"/>, else the derivation (computed once per instance and cached) or a preset's fixed tables.
    /// </summary>
    public DerivedMaterial Derived => MaterialDerivation.Get(this);

    /// <summary>
    /// Set on specs that went through a <see cref="MaterialDatabase"/> (by <see cref="ShipLayout3DBuilder.Build(ShipSpec, MaterialDatabase)"/>,
    /// a session or <see cref="MaterialDatabase.Resolve(MaterialSpec, MaterialRole)"/>): the entry used and every resolved number.
    /// Null for a spec as the caller made it. A <c>with</c> copy keeps it; resolve again after changing fields. Not written by
    /// <see cref="WriteTo"/> (resolve again after reading).
    /// </summary>
    public ResolvedMaterial? Resolution { get; init; }

    /// <summary>The material as a penetrator: the <see cref="Resolution"/>'s numbers, else derived (docs/materials.md, "Projectile materials").</summary>
    public ProjectileMaterialData Projectile => Resolution?.Projectile ?? MaterialDerivation.GetProjectile(this);

    /// <summary>
    /// Builds a spec from exactly the fields of a Pulsar4X <c>MaterialProfile</c> (same names and order), including the
    /// reflectivity edge. The host does not need a DamageSim3D-specific mapping.
    /// </summary>
    public static MaterialSpec FromProfile(string key, double densityKgM3, double heatCapacityJKgK, double thermalConductivityWmK,
        double meltingPointK, double yieldStrengthPa, double tensileStrengthPa, double hardnessBrinell, double reflectivity = 0,
        double elasticity = 0.5, double reflectivityOnsetNm = 0, double reflectivityFullNm = 0) =>
        new(key, densityKgM3, heatCapacityJKgK, thermalConductivityWmK, meltingPointK, yieldStrengthPa, tensileStrengthPa, hardnessBrinell,
            reflectivity, elasticity)
        {
            ReflectivityOnsetNm = reflectivityOnsetNm,
            ReflectivityFullNm = reflectivityFullNm,
        };

    /// <summary>
    /// A stable 64-bit hash of every field (for fingerprints; same fields, same hash, on every machine), and of the
    /// <see cref="Resolution"/> when there is one.
    /// </summary>
    public ulong ContentHash()
    {
        ulong h = 14695981039346656037UL;
        void Mix(ulong v)
        {
            for (int i = 0; i < 8; i++) { h ^= (byte)(v >> (8 * i)); h = unchecked(h * 1099511628211UL); }
        }
        foreach (char ch in Key ?? "") { h ^= ch; h = unchecked(h * 1099511628211UL); }
        foreach (double d in Fields()) Mix((ulong)BitConverter.DoubleToInt64Bits(d));
        // Resolved through a materials file: the entry's canonical content and every resolved number (absent otherwise, so
        // specs as the caller made them hash as before).
        if (Resolution is { } r) { Mix(0x5245534F4C564544UL); Mix(r.Hash); }
        return h;
    }

    internal IEnumerable<double> Fields()
    {
        yield return DensityKgM3; yield return HeatCapacityJKgK; yield return ThermalConductivityWmK; yield return MeltingPointK;
        yield return YieldStrengthPa; yield return TensileStrengthPa; yield return HardnessBrinell; yield return Reflectivity; yield return Elasticity;
        yield return ReflectivityOnsetNm; yield return ReflectivityFullNm; yield return FractureStrain; yield return BulkSoundSpeedMs;
        yield return HugoniotSlope; yield return YoungsModulusPa; yield return LatentHeatFusionJKg; yield return BoilingPointK;
        yield return LatentHeatVaporisationJKg; yield return HeatOfCombustionJKg; yield return IgnitionTemperatureK; yield return StoichO2PerKg;
    }

    /// <summary>Writes every field (for a host's own save format). Read back with <see cref="ReadFrom"/>.</summary>
    public void WriteTo(BinaryWriter w)
    {
        w.Write(Key ?? "");
        foreach (double d in Fields()) w.Write(d);
    }

    /// <summary>Reads a spec written by <see cref="WriteTo"/>. A written built-in preset comes back as an equal caller-supplied copy.</summary>
    public static MaterialSpec ReadFrom(BinaryReader r)
    {
        string key = r.ReadString();
        var d = new double[21];
        for (int i = 0; i < d.Length; i++) d[i] = r.ReadDouble();
        return new MaterialSpec(key, d[0], d[1], d[2], d[3], d[4], d[5], d[6], d[7], d[8])
        {
            ReflectivityOnsetNm = d[9], ReflectivityFullNm = d[10], FractureStrain = d[11], BulkSoundSpeedMs = d[12], HugoniotSlope = d[13],
            YoungsModulusPa = d[14], LatentHeatFusionJKg = d[15], BoilingPointK = d[16], LatentHeatVaporisationJKg = d[17],
            HeatOfCombustionJKg = d[18], IgnitionTemperatureK = d[19], StoichO2PerKg = d[20],
        };
    }
}

/// <summary>Broad class a material is put in to pick generic shock data (see docs/materials.md).</summary>
public enum MaterialClass : byte
{
    Metal,
    /// <summary>Hard and brittle: ceramics, glass, brittle minerals.</summary>
    Ceramic,
    /// <summary>Melts or decomposes below <see cref="MaterialConstants.PolymerMaxMeltK"/>: plastics and resin-matrix composites.</summary>
    Polymer,
}

/// <summary>
/// Every number the solver uses for one material. For a built-in preset these are the original tables; for a caller-supplied
/// <see cref="MaterialSpec"/> they are derived (<see cref="MaterialDerivation"/>). All values are finite.
/// </summary>
/// <param name="RhaFactor">Line-of-sight thickness of RHA one mm of this material is worth against kinetic rounds.</param>
/// <param name="DensityKgM3">Density used for plugs, scabs and spall (kg/m³).</param>
/// <param name="Hypervelocity">Hugoniot, strength and melt data of the hypervelocity model.</param>
/// <param name="Brittleness">0 (ductile) to 1 (hard and brittle: cracks and shatters).</param>
/// <param name="MultiHitLossPerHit">Share of the RHA factor lost per earlier hit on the same plate (brittle materials).</param>
/// <param name="MultiHitFloor">The RHA factor never falls below this share of its intact value.</param>
/// <param name="ShatterSpeedScale">Multiplier on a round's shatter speed against this plate (hard faces shatter rounds sooner).</param>
/// <param name="RicochetShiftDeg">Shift of the round's ricochet window (negative: ricochets at shallower angles, hard faces).</param>
/// <param name="SpallCountScale">Multiplier on the number of spall fragments a perforation throws.</param>
/// <param name="SpallPenetrationScale">Multiplier on spall fragment penetration (light plates throw weak spall).</param>
/// <param name="MassEfficiency">RHA factor × ρ_RHA / ρ: protection per kg relative to RHA. Scales module absorption.</param>
/// <param name="FireVulnerability">Multiplier on module fire and hot-gas damage (1 = the built-in steel-like modules).</param>
/// <param name="HotGasThresholdScale">Multiplier on the hot-gas damage threshold temperature.</param>
public sealed record DerivedMaterial(
    string Name,
    bool IsBuiltIn,
    MaterialClass Class,
    float RhaFactor,
    float DensityKgM3,
    HypervelocityMaterial Hypervelocity,
    float Brittleness,
    float MultiHitLossPerHit,
    float MultiHitFloor,
    float ShatterSpeedScale,
    float RicochetShiftDeg,
    float SpallCountScale,
    float SpallPenetrationScale,
    float MassEfficiency,
    float FireVulnerability,
    float HotGasThresholdScale,
    float VaporisationOnsetGPa)
{
    /// <summary>RHA factor after <paramref name="priorHits"/> earlier hits on the same plate (brittle materials only).</summary>
    public float RhaFactorAfterHits(int priorHits)
    {
        if (MultiHitLossPerHit <= 0f || priorHits <= 0) return RhaFactor;
        float keep = MathF.Max(MultiHitFloor, MathF.Pow(1f - MultiHitLossPerHit, priorHits));
        return RhaFactor * keep;
    }
}

/// <summary>
/// Every constant of the material derivation, in one place (documented in docs/materials.md). Changing one changes the
/// results of caller-supplied materials only; the built-in presets do not use them.
/// </summary>
public static class MaterialConstants
{
    /// <summary>Ambient / initial temperature, K.</summary>
    public const double AmbientK = 293.15;
    /// <summary>Flow strength from hardness: σ ≈ 3.45 MPa per Brinell number (the UTS ≈ 3.45·HB rule of thumb for steels).</summary>
    public const double PaPerBrinell = 3.45e6;

    // ---- kinetic resistance (Forrestal cavity-expansion law, normalised to RHA)
    /// <summary>Reference impact speed of the penetration law, m/s (between autocannon and full-bore AP speeds).</summary>
    public const double ReferenceImpactSpeedMs = 1500;
    /// <summary>Target resistance R = this × flow strength × thermal factor (Tate / Rosenberg R_t ≈ 4–5.5 σ for metals).</summary>
    public const double ResistanceToStrength = 5.0;
    /// <summary>Share of plastic work turned into heat (Taylor–Quinney).</summary>
    public const double TaylorQuinney = 0.9;
    /// <summary>A material softened to its melting point keeps this share of its strength (crushed / molten debris still resists).</summary>
    public const double MinThermalStrengthShare = 0.1;

    // ---- brittleness, multi-hit, shatter, ricochet, spall
    /// <summary>UTS / yield above 1 + this counts as fully ductile (work hardening).</summary>
    public const double DuctileUtsYieldSpan = 0.15;
    /// <summary>Elongation at break at or above this counts as fully ductile (when <see cref="MaterialSpec.FractureStrain"/> is given).</summary>
    public const double DuctileFractureStrain = 0.10;
    /// <summary>Brinell hardness where brittleness starts to count / counts fully (smoothstep).</summary>
    public const double BrittleHardnessStart = 400, BrittleHardnessFull = 900;
    /// <summary>A brittle plate loses this share × brittleness of its RHA factor per earlier hit on the same plate.</summary>
    public const double MultiHitLoss = 0.35;
    /// <summary>... but keeps at least 1 − this × brittleness of it (comminuted ceramic still resists).</summary>
    public const double MultiHitMaxLoss = 0.6;
    /// <summary>Hardness of the plate the original shatter speeds and ricochet windows were set for (RHA), HB.</summary>
    public const double ReferenceHardness = 300;
    /// <summary>Shatter speed scale = √(ReferenceHardness / HB), clamped to this range.</summary>
    public const double MinShatterScale = 0.4, MaxShatterScale = 2.0;
    /// <summary>Ricochet window shift = −this × ln(HB / ReferenceHardness) degrees, clamped to ±<see cref="MaxRicochetShiftDeg"/>.</summary>
    public const double RicochetDegPerLogHardness = 4.0, MaxRicochetShiftDeg = 8.0;
    /// <summary>Spall count scale = (1 + brittleness) × (UTS_RHA / UTS)^this, clamped.</summary>
    public const double SpallStrengthExponent = 0.25, MinSpallCountScale = 0.5, MaxSpallCountScale = 2.5;
    /// <summary>Spall penetration scale = √(ρ / ρ_RHA), clamped.</summary>
    public const double MinSpallPenetrationScale = 0.3, MaxSpallPenetrationScale = 1.2;
    /// <summary>Module absorption is scaled by the mass efficiency, clamped to this range.</summary>
    public const double MinMassEfficiency = 0.05, MaxMassEfficiency = 4.0;

    // ---- material class
    /// <summary>Melting / decomposition below this: polymer or resin composite.</summary>
    public const double PolymerMaxMeltK = 800;
    /// <summary>At or above this hardness: ceramic class.</summary>
    public const double CeramicMinHardness = 700;
    /// <summary>UTS / yield at or below this with a melting point at or above <see cref="CeramicMinMeltK"/>: ceramic class.</summary>
    public const double BrittleUtsYieldRatio = 1.05, CeramicMinMeltK = 1500;

    // ---- shock (hypervelocity)
    /// <summary>
    /// Share of the shock's specific internal energy u_p²/2 left as heat after release, calibrated on the original table
    /// (aluminium and steel melt onsets give 0.16–0.17).
    /// </summary>
    public const double WasteHeatShare = 1.0 / 6.0;
    /// <summary>Latent heat of fusion when not given: this × c·(Tm − T0) (Al 0.69, Fe 0.38, Ti 0.35).</summary>
    public const double LatentFusionFallbackRatio = 0.5;
    /// <summary>Boiling point when not given: this × Tm; latent heat of vaporisation when not given: this × latent fusion.</summary>
    public const double BoilingFallbackRatio = 2.0, LatentVaporisationFallbackRatio = 8.0;
    /// <summary>Generic Hugoniot C0 (km/s), slope s and bar sound speed (km/s) per class: metal, ceramic, polymer.</summary>
    public static readonly (float C0, float S, float Bar) MetalShock = (4.6f, 1.45f, 5.0f), CeramicShock = (7.5f, 1.0f, 9.5f),
        PolymerShock = (2.9f, 1.5f, 2.0f);

    // ---- fire
    /// <summary>Reference module structure for fire damage (structural steel): c, Tm, k.</summary>
    public const double FireReferenceHeatCapacity = 486, FireReferenceMeltK = 1723, FireReferenceConductivity = 50;
    /// <summary>Fire vulnerability = E_ref / E × (k_ref / k)^this, E = c·(Tm − T0); clamped.</summary>
    public const double FireConductivityExponent = 0.15, MinFireVulnerability = 0.2, MaxFireVulnerability = 5.0;
    /// <summary>Conductivity factor of the fire vulnerability clamped to this range.</summary>
    public const double MinConductivityFactor = 0.6, MaxConductivityFactor = 1.6;
    /// <summary>Hot-gas damage threshold scale = Tm / Tm_ref, clamped.</summary>
    public const double MinHotGasThresholdScale = 0.5, MaxHotGasThresholdScale = 1.5;

    // ---- projectile (penetrator) derivation, used when a projectile material has no materials-file entry
    /// <summary>De Marre K of the reference penetrator (the built-in steel AP round).</summary>
    public const double ProjectileReferenceDeMarreK = 2400;
    /// <summary>Density of the reference penetrator, kg/m³.</summary>
    public const double ProjectileReferenceDensity = 7850;
    /// <summary>K = K_ref · (ρ_ref / ρ)^this · ...: fitted on the three built-in rounds (steel 2400, tungsten 1900, aluminium 3000; within 5 %).</summary>
    public const double DeMarreDensityExponent = 0.25;
    /// <summary>... · max(1, this / σ)^<see cref="SoftPenetratorExponent"/>: penetrators softer than this flow strength deform and lose (Pa).</summary>
    public const double SoftPenetratorStrengthPa = 300e6, SoftPenetratorExponent = 0.25;
    /// <summary>Shatter speed = this · (σ / <see cref="ProjectileReferenceFlowPa"/>)^<see cref="ShatterStrengthExponent"/> · (1 − <see cref="BrittleShatterLoss"/> · brittleness), m/s.</summary>
    public const double ProjectileReferenceShatterMs = 950, ProjectileReferenceFlowPa = 1380e6, ShatterStrengthExponent = 0.25, BrittleShatterLoss = 0.5;
    /// <summary>Penetrators at least this dense (kg/m³) get the heavy-metal rod's wider no-ricochet window above 2.5 km/s.</summary>
    public const double HeavyMetalDensity = 12000;
    /// <summary>That window, degrees from the plate normal (the built-in tungsten round's).</summary>
    public const float FastRicochetMinDeg = 78f, FastRicochetMaxDeg = 86f;
    /// <summary>A metal, ductile (ductility ≥ 0.5), not brittle penetrator at least this hard (HB) normalises like capped steel AP.</summary>
    public const double NormalisingMinHardness = 150;

    // ---- fallbacks for missing fields (0, negative, NaN or infinite)
    public const double FallbackDensity = 7850, FallbackHeatCapacity = 500, FallbackConductivity = 20, FallbackMeltK = 1700;
    /// <summary>Yield when nothing else is known, Pa; UTS = yield / this when only yield is known (and yield = this × UTS).</summary>
    public const double FallbackYieldPa = 250e6, YieldToUts = 0.8;
}

/// <summary>Turns a <see cref="MaterialSpec"/> into the solver's <see cref="DerivedMaterial"/> (formulas in docs/materials.md).</summary>
public static class MaterialDerivation
{
    private static readonly ConditionalWeakTable<MaterialSpec, DerivedMaterial> Cache = new();
    private static readonly ConditionalWeakTable<MaterialSpec, ProjectileMaterialData> ProjectileCache = new();

    /// <summary>The penetrator numbers of an unresolved spec (derived; cached per instance).</summary>
    public static ProjectileMaterialData GetProjectile(MaterialSpec spec) =>
        spec.Resolution?.Projectile ?? ProjectileCache.GetValue(spec, s => DeriveProjectile(s, Get(s)));

    /// <summary>
    /// Penetrator numbers from a profile and its solver numbers <paramref name="d"/> (docs/materials.md, "Projectile materials"):
    /// K = 2400·(7850/ρ)^0.25·max(1, 300 MPa/σ)^0.25; shatter speed = 950·(σ/1380 MPa)^0.25·(1 − 0.5·brittleness) m/s;
    /// normalises when metal, ductile, not brittle and HB ≥ 150; the 78–86° fast no-ricochet window when ρ ≥ 12000;
    /// shock data = <paramref name="d"/>'s with the penetrator density. σ is the flow strength max(3.45 MPa·HB, yield).
    /// </summary>
    public static ProjectileMaterialData DeriveProjectile(MaterialSpec raw, DerivedMaterial d, double densityKgM3 = double.NaN)
    {
        var s = Sanitize(raw);
        double sigma = FlowStrengthPa(s);
        double rho = Ok(densityKgM3) ? densityKgM3 : d.DensityKgM3;
        double k = MaterialConstants.ProjectileReferenceDeMarreK * Math.Pow(MaterialConstants.ProjectileReferenceDensity / rho, MaterialConstants.DeMarreDensityExponent)
                   * Math.Pow(Math.Max(1, MaterialConstants.SoftPenetratorStrengthPa / sigma), MaterialConstants.SoftPenetratorExponent);
        double shatter = MaterialConstants.ProjectileReferenceShatterMs
                         * Math.Pow(sigma / MaterialConstants.ProjectileReferenceFlowPa, MaterialConstants.ShatterStrengthExponent)
                         * (1 - MaterialConstants.BrittleShatterLoss * Math.Clamp(d.Brittleness, 0, 1));
        bool normalises = d.Class == MaterialClass.Metal && Ductility(raw, s) >= 0.5 && d.Brittleness < 0.5
                          && s.HardnessBrinell >= MaterialConstants.NormalisingMinHardness;
        bool heavy = rho >= MaterialConstants.HeavyMetalDensity;
        return new ProjectileMaterialData(d.Name, F(rho), F(k), F(shatter), normalises, heavy ? MaterialConstants.FastRicochetMinDeg : 0f,
            heavy ? MaterialConstants.FastRicochetMaxDeg : 0f, d.Hypervelocity with { DensityKgM3 = F(rho) });
    }
    private static readonly DerivedMaterial[] BuiltIn = BuildBuiltIns();

    /// <summary>The solver numbers of a built-in preset: exactly the original tables.</summary>
    public static DerivedMaterial OfPreset(ArmourMaterial m) => (uint)m < (uint)BuiltIn.Length ? BuiltIn[(int)m] : BuiltIn[0];

    /// <summary>The solver numbers of a spec (cached per instance).</summary>
    public static DerivedMaterial Get(MaterialSpec spec)
    {
        if (spec.Resolution is { } r) return r.Material;
        if (spec.BuiltInPreset is { } p) return BuiltIn[(int)p];
        return Cache.GetValue(spec, Derive);
    }

    private static DerivedMaterial[] BuildBuiltIns()
    {
        var all = new DerivedMaterial[6];
        for (int i = 0; i < all.Length; i++)
        {
            var m = (ArmourMaterial)i;
            var info = Materials.Get(m);
            all[i] = new DerivedMaterial(info.Name, true, m == ArmourMaterial.Composite ? MaterialClass.Ceramic : MaterialClass.Metal, info.RhaFactor,
                info.DensityKgM3, HypervelocityMaterials.Of(m), 0f, 0f, 1f, 1f, 0f, 1f, 1f, info.RhaFactor * 7850f / info.DensityKgM3, 1f, 1f, 0f);
        }
        return all;
    }

    private static bool Ok(double x) => double.IsFinite(x) && x > 0;

    /// <summary>
    /// The spec with every missing positional field (0, negative, NaN, infinite) replaced by its documented fallback:
    /// density 7850; c 500; k 20; Tm 1700 K; yield from UTS × 0.8, else HB·3.45 MPa × 0.8, else 250 MPa; UTS from
    /// max(yield / 0.8, HB·3.45 MPa) when missing and never below yield; HB from UTS / 3.45 MPa. Reflectivity is clamped to 0..1
    /// and elasticity to 0..1 (NaN → 0 and 0.5).
    /// </summary>
    public static MaterialSpec Sanitize(MaterialSpec s)
    {
        double rho = Ok(s.DensityKgM3) ? s.DensityKgM3 : MaterialConstants.FallbackDensity;
        double c = Ok(s.HeatCapacityJKgK) ? s.HeatCapacityJKgK : MaterialConstants.FallbackHeatCapacity;
        double k = Ok(s.ThermalConductivityWmK) ? s.ThermalConductivityWmK : MaterialConstants.FallbackConductivity;
        double tm = Ok(s.MeltingPointK) ? s.MeltingPointK : MaterialConstants.FallbackMeltK;
        double hb = Ok(s.HardnessBrinell) ? s.HardnessBrinell : double.NaN;
        double uts = Ok(s.TensileStrengthPa) ? s.TensileStrengthPa : double.NaN;
        double y = Ok(s.YieldStrengthPa) ? s.YieldStrengthPa : double.NaN;
        if (double.IsNaN(y)) y = !double.IsNaN(uts) ? uts * MaterialConstants.YieldToUts
            : !double.IsNaN(hb) ? hb * MaterialConstants.PaPerBrinell * MaterialConstants.YieldToUts : MaterialConstants.FallbackYieldPa;
        if (double.IsNaN(uts)) uts = Math.Max(y / MaterialConstants.YieldToUts, double.IsNaN(hb) ? 0 : hb * MaterialConstants.PaPerBrinell);
        uts = Math.Max(uts, y);
        if (double.IsNaN(hb)) hb = uts / MaterialConstants.PaPerBrinell;
        double refl = double.IsFinite(s.Reflectivity) ? Math.Clamp(s.Reflectivity, 0, 1) : 0;
        double el = double.IsFinite(s.Elasticity) ? Math.Clamp(s.Elasticity, 0, 1) : 0.5;
        return s with
        {
            DensityKgM3 = rho, HeatCapacityJKgK = c, ThermalConductivityWmK = k, MeltingPointK = tm, YieldStrengthPa = y,
            TensileStrengthPa = uts, HardnessBrinell = hb, Reflectivity = refl, Elasticity = el,
        };
    }

    /// <summary>Flow strength σ = max(3.45 MPa × HB, yield), Pa (of a sanitized spec).</summary>
    public static double FlowStrengthPa(MaterialSpec s) => Math.Max(MaterialConstants.PaPerBrinell * s.HardnessBrinell, s.YieldStrengthPa);

    /// <summary>
    /// Adiabatic thermal softening: f = max(0.1, 1 − ΔT / (Tm − T0)) with ΔT = 0.9·σ / (ρ·c), the temperature rise of the
    /// target material plastically worked to a strain of 1 at its flow strength (Johnson–Cook softening with m = 1).
    /// </summary>
    public static double ThermalStrengthShare(MaterialSpec s)
    {
        double dT = MaterialConstants.TaylorQuinney * FlowStrengthPa(s) / (s.DensityKgM3 * s.HeatCapacityJKgK);
        double span = s.MeltingPointK - MaterialConstants.AmbientK;
        double tStar = span > 1 ? dT / span : 1;
        return Math.Max(MaterialConstants.MinThermalStrengthShare, 1 - Math.Min(tStar, 1));
    }

    /// <summary>
    /// Forrestal rigid-projectile penetration per unit (m/A) at the reference speed: P ∝ ln(1 + ρ·v² / R) / ρ, with the target
    /// resistance R = 5·σ·f (of a sanitized spec).
    /// </summary>
    public static double RelativePenetration(MaterialSpec s, double speedMs = MaterialConstants.ReferenceImpactSpeedMs)
    {
        double r = MaterialConstants.ResistanceToStrength * FlowStrengthPa(s) * ThermalStrengthShare(s);
        return Math.Log(1 + s.DensityKgM3 * speedMs * speedMs / r) / s.DensityKgM3;
    }

    /// <summary>Ductility 0 (brittle) .. 1: from the fracture strain when given, else from UTS / yield (work hardening).</summary>
    public static double Ductility(MaterialSpec raw, MaterialSpec s)
    {
        if (Ok(raw.FractureStrain)) return Math.Clamp(raw.FractureStrain / MaterialConstants.DuctileFractureStrain, 0, 1);
        return Math.Clamp((s.TensileStrengthPa / s.YieldStrengthPa - 1) / MaterialConstants.DuctileUtsYieldSpan, 0, 1);
    }

    public static MaterialClass ClassOf(MaterialSpec s)
    {
        if (s.MeltingPointK < MaterialConstants.PolymerMaxMeltK) return MaterialClass.Polymer;
        if (s.HardnessBrinell >= MaterialConstants.CeramicMinHardness) return MaterialClass.Ceramic;
        if (s.TensileStrengthPa <= MaterialConstants.BrittleUtsYieldRatio * s.YieldStrengthPa && s.MeltingPointK >= MaterialConstants.CeramicMinMeltK)
            return MaterialClass.Ceramic;
        return MaterialClass.Metal;
    }

    private static double SmoothStep(double e0, double e1, double x)
    {
        double t = Math.Clamp((x - e0) / (e1 - e0), 0, 1);
        return t * t * (3 - 2 * t);
    }

    /// <summary>Peak shock pressure (GPa) whose post-release waste heat u_p²/2 × 1/6 equals <paramref name="energyJKg"/>.</summary>
    private static double ShockPressureForHeat(double energyJKg, double rhoKgM3, double c0KmS, double s)
    {
        double up = Math.Sqrt(2 * (energyJKg / 1e6) / MaterialConstants.WasteHeatShare); // km/s (1 km²/s² = 1 MJ/kg)
        return rhoKgM3 / 1000 * (c0KmS + s * up) * up;
    }

    private static float F(double x) => (float)x;

    /// <summary>Derives every solver number of a caller-supplied spec. Pure; never returns NaN or infinity.</summary>
    public static DerivedMaterial Derive(MaterialSpec raw) => Derive(raw, null, double.NaN, double.NaN);

    /// <summary>
    /// <see cref="Derive(MaterialSpec)"/> with a material class and Hugoniot C0 (km/s) / slope from a materials-file entry
    /// (null / NaN: not given), so the derived melt pressures use the entry's shock data.
    /// </summary>
    internal static DerivedMaterial Derive(MaterialSpec raw, MaterialClass? classOverride, double c0KmSOverride, double slopeOverride)
    {
        var s = Sanitize(raw);
        var rhaRef = MaterialSpec.Rha;
        double rho = s.DensityKgM3, rhoRef = rhaRef.DensityKgM3;

        // Kinetic resistance relative to RHA (a with-copy of the RHA preset gives exactly 1).
        double rf = RelativePenetration(rhaRef) / RelativePenetration(s);
        double me = Math.Clamp(rf * rhoRef / rho, MaterialConstants.MinMassEfficiency, MaterialConstants.MaxMassEfficiency);

        // Brittleness: hard and not ductile.
        double ductility = Ductility(raw, s);
        double hard = SmoothStep(MaterialConstants.BrittleHardnessStart, MaterialConstants.BrittleHardnessFull, s.HardnessBrinell);
        double brittle = (1 - ductility) * hard;

        double shatter = Math.Clamp(Math.Sqrt(MaterialConstants.ReferenceHardness / s.HardnessBrinell), MaterialConstants.MinShatterScale,
            MaterialConstants.MaxShatterScale);
        double rico = Math.Clamp(-MaterialConstants.RicochetDegPerLogHardness * Math.Log(s.HardnessBrinell / MaterialConstants.ReferenceHardness),
            -MaterialConstants.MaxRicochetShiftDeg, MaterialConstants.MaxRicochetShiftDeg);
        double spallN = Math.Clamp((1 + brittle) * Math.Pow(rhaRef.TensileStrengthPa / s.TensileStrengthPa, MaterialConstants.SpallStrengthExponent),
            MaterialConstants.MinSpallCountScale, MaterialConstants.MaxSpallCountScale);
        double spallPen = Math.Clamp(Math.Sqrt(rho / rhoRef), MaterialConstants.MinSpallPenetrationScale, MaterialConstants.MaxSpallPenetrationScale);

        // Shock data.
        var cls = classOverride ?? ClassOf(s);
        var generic = cls switch { MaterialClass.Ceramic => MaterialConstants.CeramicShock, MaterialClass.Polymer => MaterialConstants.PolymerShock, _ => MaterialConstants.MetalShock };
        double c0 = Ok(c0KmSOverride) ? c0KmSOverride : Ok(raw.BulkSoundSpeedMs) ? raw.BulkSoundSpeedMs / 1000 : generic.C0;
        double slope = Ok(slopeOverride) ? slopeOverride : Ok(raw.HugoniotSlope) ? raw.HugoniotSlope : generic.S;
        double bar = Ok(raw.YoungsModulusPa) ? Math.Sqrt(raw.YoungsModulusPa / rho) / 1000 : generic.Bar;
        double heatToMelt = s.HeatCapacityJKgK * Math.Max(s.MeltingPointK - MaterialConstants.AmbientK, 1);
        double lf = Ok(raw.LatentHeatFusionJKg) ? raw.LatentHeatFusionJKg : MaterialConstants.LatentFusionFallbackRatio * heatToMelt;
        double meltOnset = ShockPressureForHeat(heatToMelt, rho, c0, slope);
        double meltComplete = ShockPressureForHeat(heatToMelt + lf, rho, c0, slope);
        double tb = Ok(raw.BoilingPointK) ? Math.Max(raw.BoilingPointK, s.MeltingPointK) : MaterialConstants.BoilingFallbackRatio * s.MeltingPointK;
        double lv = Ok(raw.LatentHeatVaporisationJKg) ? raw.LatentHeatVaporisationJKg : MaterialConstants.LatentVaporisationFallbackRatio * lf;
        double vapour = ShockPressureForHeat(s.HeatCapacityJKgK * Math.Max(tb - MaterialConstants.AmbientK, 1) + lf + lv, rho, c0, slope);
        var hv = new HypervelocityMaterial(s.Key ?? "", F(rho), F(c0), F(slope), F(s.YieldStrengthPa / 1e6), F(s.HardnessBrinell), F(bar),
            F(meltOnset), F(Math.Max(meltComplete, meltOnset * 1.0001)));

        // Fire.
        double eRef = MaterialConstants.FireReferenceHeatCapacity * (MaterialConstants.FireReferenceMeltK - MaterialConstants.AmbientK);
        double kFactor = Math.Clamp(Math.Pow(MaterialConstants.FireReferenceConductivity / s.ThermalConductivityWmK, MaterialConstants.FireConductivityExponent),
            MaterialConstants.MinConductivityFactor, MaterialConstants.MaxConductivityFactor);
        double vuln = Math.Clamp(eRef / heatToMelt * kFactor, MaterialConstants.MinFireVulnerability, MaterialConstants.MaxFireVulnerability);
        double hot = Math.Clamp(s.MeltingPointK / MaterialConstants.FireReferenceMeltK, MaterialConstants.MinHotGasThresholdScale,
            MaterialConstants.MaxHotGasThresholdScale);

        return new DerivedMaterial(s.Key ?? "", false, cls, F(rf), F(rho), hv, F(brittle),
            F(MaterialConstants.MultiHitLoss * brittle), F(1 - MaterialConstants.MultiHitMaxLoss * brittle), F(shatter), F(rico), F(spallN),
            F(spallPen), F(me), F(vuln), F(hot), F(vapour));
    }
}

/// <summary>
/// A small key → <see cref="MaterialSpec"/> lookup, so blocks can refer to materials by key. Starts with the built-in presets
/// (keys "rha", "stainless-steel", "aluminium", "titanium", "composite", "structural-steel"); caller specs are added or replace
/// entries by key (ordinal). Not thread-safe while being filled; read-only use is safe.
/// </summary>
public sealed class MaterialRegistry
{
    private readonly Dictionary<string, MaterialSpec> _byKey = new(StringComparer.Ordinal);

    public MaterialRegistry(bool withPresets = true)
    {
        if (withPresets) foreach (var p in MaterialSpec.Presets) _byKey[p.Key] = p;
    }

    public MaterialRegistry Add(MaterialSpec spec)
    {
        _byKey[spec.Key] = spec;
        return this;
    }

    public bool TryGet(string key, out MaterialSpec spec) => _byKey.TryGetValue(key, out spec!);

    public MaterialSpec this[string key] => _byKey.TryGetValue(key, out var s) ? s : throw new KeyNotFoundException($"no material '{key}'");

    public IReadOnlyCollection<MaterialSpec> All => _byKey.Values;

    /// <summary>
    /// Reads a JSON array of materials: objects with "Key" and any of the <see cref="MaterialSpec"/> field names (missing
    /// numbers are 0 for the ten profile fields, i.e. fallbacks, and "not given" for the optional ones).
    /// </summary>
    public static MaterialRegistry FromJson(string json, bool withPresets = true)
    {
        var reg = new MaterialRegistry(withPresets);
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            double N(string name, double dflt)
            {
                foreach (var p in e.EnumerateObject())
                    if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase) && p.Value.ValueKind == System.Text.Json.JsonValueKind.Number)
                        return p.Value.GetDouble();
                return dflt;
            }
            string key = "";
            foreach (var p in e.EnumerateObject())
                if (string.Equals(p.Name, "Key", StringComparison.OrdinalIgnoreCase)) key = p.Value.GetString() ?? "";
            var spec = new MaterialSpec(key, N("DensityKgM3", 0), N("HeatCapacityJKgK", 0), N("ThermalConductivityWmK", 0), N("MeltingPointK", 0),
                N("YieldStrengthPa", 0), N("TensileStrengthPa", 0), N("HardnessBrinell", 0), N("Reflectivity", 0), N("Elasticity", 0.5))
            {
                ReflectivityOnsetNm = N("ReflectivityOnsetNm", 0), ReflectivityFullNm = N("ReflectivityFullNm", 0),
                FractureStrain = N("FractureStrain", double.NaN), BulkSoundSpeedMs = N("BulkSoundSpeedMs", double.NaN),
                HugoniotSlope = N("HugoniotSlope", double.NaN), YoungsModulusPa = N("YoungsModulusPa", double.NaN),
                LatentHeatFusionJKg = N("LatentHeatFusionJKg", double.NaN), BoilingPointK = N("BoilingPointK", double.NaN),
                LatentHeatVaporisationJKg = N("LatentHeatVaporisationJKg", double.NaN), HeatOfCombustionJKg = N("HeatOfCombustionJKg", double.NaN),
                IgnitionTemperatureK = N("IgnitionTemperatureK", double.NaN), StoichO2PerKg = N("StoichO2PerKg", double.NaN),
            };
            reg.Add(spec);
        }
        return reg;
    }
}

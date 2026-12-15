using DamageSim3D.Core.Model;

namespace DamageSim3D.Core.Ballistics;

/// <summary>What happened to a projectile at a thin plate, in the order of increasing impact speed.</summary>
public enum DebrisRegime : byte
{
    /// <summary>Below ~3 km/s (normal component): the projectile stays mostly intact.</summary>
    Ballistic,
    /// <summary>~3–6.5 km/s (Al on Al): the projectile shatters into solid fragments.</summary>
    Shatter,
    /// <summary>Above ~6.5 km/s (Al on Al): most of the debris is molten (and at the top end partly vaporised).</summary>
    Melt,
}

/// <summary>
/// Shock and strength properties used by the hypervelocity model. Hugoniot: U_s = C0 + S·u_p (km/s).
/// <see cref="MeltOnsetGPa"/>/<see cref="MeltCompleteGPa"/> are the peak shock pressures for incipient / complete melting on
/// release (approximate; see docs/hypervelocity.md). <see cref="BarSoundSpeedKmS"/> = √(E/ρ), the "C" of the cratering law.
/// </summary>
public readonly record struct HypervelocityMaterial(
    string Name, float DensityKgM3, float HugoniotC0KmS, float HugoniotS, float YieldMPa, float BrinellHardness,
    float BarSoundSpeedKmS, float MeltOnsetGPa, float MeltCompleteGPa);

/// <summary>Hypervelocity material table (targets: <see cref="ArmourMaterial"/>; projectiles: <see cref="ProjectileMaterial"/>).</summary>
public static class HypervelocityMaterials
{
    /// <summary>Armour/target properties. Densities match <see cref="Materials.Get"/>. Aluminium is treated as 6061-T6.</summary>
    public static HypervelocityMaterial Of(ArmourMaterial m) => m switch
    {
        ArmourMaterial.Rha => new("RHA", 7850f, 4.57f, 1.49f, 950f, 300f, 5.05f, 200f, 280f),
        ArmourMaterial.StainlessSteel => new("Stainless steel", 8000f, 4.58f, 1.49f, 450f, 200f, 4.91f, 200f, 280f),
        ArmourMaterial.Aluminium => new("Aluminium 6061-T6", 2700f, 5.35f, 1.34f, 276f, 95f, 5.06f, 65f, 90f),
        ArmourMaterial.Titanium => new("Titanium 6Al-4V", 4500f, 5.0f, 1.1f, 880f, 334f, 5.03f, 120f, 180f),
        ArmourMaterial.Composite => new("Composite (notional)", 3200f, 4.0f, 1.5f, 600f, 300f, 4.5f, 60f, 100f),
        ArmourMaterial.StructuralSteel => new("Structural steel", 7850f, 4.57f, 1.49f, 250f, 120f, 5.05f, 200f, 280f),
        _ => new("Unknown", 7850f, 4.57f, 1.49f, 500f, 200f, 5.05f, 200f, 280f),
    };

    /// <summary>Target properties of any material spec (the original row for a built-in preset, derived otherwise).</summary>
    public static HypervelocityMaterial Of(MaterialSpec m) => m.Derived.Hypervelocity;

    /// <summary>Projectile properties. Densities match <see cref="ProjectileSpec.DensityKgM3"/>.</summary>
    public static HypervelocityMaterial Of(ProjectileMaterial m) => m switch
    {
        ProjectileMaterial.Tungsten => new("Tungsten heavy alloy", 17500f, 4.03f, 1.24f, 1000f, 350f, 4.0f, 400f, 550f),
        ProjectileMaterial.Aluminium => new("Aluminium", 2700f, 5.35f, 1.34f, 276f, 95f, 5.06f, 65f, 90f),
        _ => new("Steel", 7850f, 4.57f, 1.49f, 1200f, 400f, 5.05f, 200f, 280f),
    };
}

/// <summary>How a projectile breaks up on one perforated plate (all fields 0 / Ballistic when <see cref="BlendWeight"/> is 0).</summary>
public readonly record struct BreakupResult(
    float BlendWeight,
    float FragmentedFraction,
    float ShockPressureGPa,
    float ProjectileParticleVelocityKmS,
    float MeltFraction,
    float LargestFragmentRatio,
    DebrisRegime Regime,
    float ProjectileDebrisMassKg,
    float BumperDebrisMassKg,
    float MeanSpeedMs,
    float MaxSpeedMs,
    float KineticEnergyJ,
    float HalfAngleDeg,
    float HoleDiameterMm,
    int FragmentCount)
{
    public float TotalMassKg => ProjectileDebrisMassKg + BumperDebrisMassKg;
    public float LargestFragmentDiameterMm(float projectileDiameterMm) => LargestFragmentRatio * projectileDiameterMm;
}

/// <summary>Outcome of a debris cloud meeting a plate.</summary>
public enum DebrisCloudOutcome : byte
{
    /// <summary>Nothing on the cloud axis: it flew clear.</summary>
    FlewClear,
    /// <summary>The plate held.</summary>
    Stopped,
    /// <summary>The spread load of the whole cloud tore the plate (rupture energy exceeded).</summary>
    PerforatedByLoading,
    /// <summary>The largest solid fragment cratered through the plate.</summary>
    PerforatedByFragment,
}

/// <summary>
/// Physics of the hypervelocity regime: projectile breakup on a thin plate into an expanding debris cloud, and the cloud's
/// attack on the next plate. Pure functions; constants are documented in docs/hypervelocity.md. The NASA ballistic limit
/// equations (<see cref="WhippleBle"/>) are NOT used here — they are only the yardstick in the tests.
/// </summary>
public static class HypervelocityModel
{
    /// <summary>Normal impact speed (km/s) where the hypervelocity blend starts (weight 0; classic behaviour, bit-identical).</summary>
    public const float BlendStartKmS = 2.5f;
    /// <summary>Normal impact speed (km/s) where the blend is complete (weight 1).</summary>
    public const float BlendEndKmS = 3.5f;
    /// <summary>
    /// Bumper areal-density ratio ρ_b·t_b / (ρ_p·d) at which a sphere is completely shocked and fragmented (0.25 is the
    /// adequate-bumper ratio used by Christiansen for S/d &lt; 30).
    /// </summary>
    public const float FullFragmentationRatio = 0.25f;
    /// <summary>Lateral release waves limit how far down a long rod the bumper shock can shatter it (in calibres).</summary>
    public const float MaxShockedLengthCalibres = 1.0f;
    /// <summary>Speed of the same-material impact whose shock pressure marks fragmentation onset (largest fragment ≈ projectile).</summary>
    public const float FragmentationOnsetKmS = 2.5f;
    /// <summary>Radial expansion speed of the debris = this × shock particle velocity in the projectile.</summary>
    public const float RadialExpansionFactor = 0.6f;
    /// <summary>Extra radial expansion of molten / vaporising debris (×(1 + this·melt fraction)).</summary>
    public const float MeltExpansionBoost = 0.5f;
    /// <summary>
    /// Calibrated: energy (normal component) a cloud must carry to tear a plate = K·σ_y·t²·R (plastic-hinge scaling,
    /// R = loaded radius). Fitted once to the Christiansen value at 7 km/s; see docs/hypervelocity.md.
    /// </summary>
    public const float RuptureEnergyFactor = 26f;
    /// <summary>Perforation when plate thickness ≤ this × crater depth P∞ (NASA single-wall convention ≈ 1.8).</summary>
    public const float PerforationFactor = 1.8f;
    /// <summary>Mean / largest fragment diameter ratio used for the fragment-count estimate.</summary>
    public const float MeanFragmentRatio = 0.4f;
    /// <summary>Bumper hole diameter D_h = d·(1 + HoleFactor·(t/d)^(1/3)·(V_n/C)^(2/3)) (engineering estimate).</summary>
    public const float HoleFactor = 2.0f;

    /// <summary>Smoothstep weight between the classic (0) and hypervelocity (1) models for a normal speed in m/s.</summary>
    public static float BlendWeight(float normalSpeedMs) => SmoothStep(BlendStartKmS, BlendEndKmS, normalSpeedMs / 1000f);

    public static float SmoothStep(float e0, float e1, float x)
    {
        float t = Math.Clamp((x - e0) / (e1 - e0), 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    /// <summary>
    /// Planar impedance match of a projectile hitting a target at <paramref name="vKmS"/>: returns peak pressure (GPa) and the
    /// particle-velocity jump in the projectile (km/s). Linear U_s–u_p Hugoniots, solved by bisection.
    /// </summary>
    public static (float PressureGPa, float ProjectileUpKmS) ShockState(in HypervelocityMaterial projectile, in HypervelocityMaterial target, float vKmS)
    {
        if (vKmS <= 0f) return (0f, 0f);
        double rp = projectile.DensityKgM3 / 1000.0, rt = target.DensityKgM3 / 1000.0;
        double lo = 0, hi = vKmS;
        for (int i = 0; i < 40; i++)
        {
            double ut = 0.5 * (lo + hi), up = vKmS - ut;
            double pt = rt * (target.HugoniotC0KmS + target.HugoniotS * ut) * ut;
            double pp = rp * (projectile.HugoniotC0KmS + projectile.HugoniotS * up) * up;
            if (pt < pp) lo = ut; else hi = ut;
        }
        double u = 0.5 * (lo + hi);
        return ((float)(rt * (target.HugoniotC0KmS + target.HugoniotS * u) * u), (float)(vKmS - u));
    }

    /// <summary>
    /// Cour-Palais / Christiansen single-plate crater depth P∞ (mm) of a compact fragment:
    /// P∞ = 5.24·d^(19/18)·H^(-1/4)·(ρ_f/ρ_t)^(1/2)·(V_n/C)^(2/3), cgs units inside (d in cm, H Brinell, C bar sound speed).
    /// </summary>
    public static float CraterDepthMm(float fragmentDiameterMm, float fragmentDensityKgM3, in HypervelocityMaterial target, float normalSpeedMs)
    {
        if (fragmentDiameterMm <= 0f || normalSpeedMs <= 0f) return 0f;
        double dCm = fragmentDiameterMm / 10.0;
        double p = 5.24 * Math.Pow(dCm, 19.0 / 18.0) * Math.Pow(target.BrinellHardness, -0.25) *
                   Math.Sqrt(fragmentDensityKgM3 / target.DensityKgM3) * Math.Pow(normalSpeedMs / 1000.0 / target.BarSoundSpeedKmS, 2.0 / 3.0);
        return (float)(p * 10.0);
    }

    /// <summary>
    /// Breakup of <paramref name="p"/> perforating a plate at speed <paramref name="v"/> (m/s, along the path) with impact
    /// cosine <paramref name="cosAngle"/>; <paramref name="residualSpeedMs"/> is the classic residual speed of the round.
    /// </summary>
    public static BreakupResult Breakup(ProjectileSpec p, float v, float cosAngle, ArmourMaterial plateMaterial, float plateThicknessMm, float residualSpeedMs) =>
        Breakup(p, v, cosAngle, HypervelocityMaterials.Of(plateMaterial), plateThicknessMm, residualSpeedMs);

    /// <summary><see cref="Breakup(ProjectileSpec, float, float, ArmourMaterial, float, float)"/> for any plate material (e.g. <see cref="MaterialSpec.Derived"/>).</summary>
    public static BreakupResult Breakup(ProjectileSpec p, float v, float cosAngle, in HypervelocityMaterial plateMaterial, float plateThicknessMm, float residualSpeedMs)
    {
        float cos = MathF.Max(cosAngle, 0.1f);
        float vn = v * cos;
        float w = BlendWeight(vn);
        if (w <= 0f) return default;
        var pm = HypervelocityMaterials.Of(p.Material);
        var tm = plateMaterial;
        float d = p.CalibreMm, len = MathF.Max(p.LengthMm, 1e-3f);
        float tLos = plateThicknessMm / cos;

        // Shock state in the projectile.
        var (pGPa, up) = ShockState(pm, tm, vn / 1000f);

        // Fragmented length: the bumper shock shatters a length that grows with its areal density (a sphere is fully shattered
        // at ρ_b t / (ρ_p d) = 0.25), capped by lateral release at ~1 calibre; the plate also erodes t·√(ρ_t/ρ_p) of rod.
        float a = tm.DensityKgM3 * tLos / (FullFragmentationRatio * pm.DensityKgM3 * MathF.Max(d, 1e-3f));
        float shocked = MathF.Min(a * (2f / 3f) * d, MaxShockedLengthCalibres * d);
        float eroded = tLos * MathF.Sqrt(tm.DensityKgM3 / pm.DensityKgM3);
        float fs = Math.Clamp(MathF.Max(shocked, eroded) / len, 0f, 1f);
        float frac = w * fs;

        // Melting and fragment size.
        float melt = SmoothStep(pm.MeltOnsetGPa, pm.MeltCompleteGPa, pGPa);
        var (pOnset, _) = ShockState(pm, pm, FragmentationOnsetKmS);
        float phiShock = pGPa > 0f ? MathF.Min(1f, pOnset / pGPa) : 1f;
        float phi = phiShock * MathF.Cbrt(MathF.Max(1f - melt, 0f));
        // In the blend zone the debris is still close to intact.
        phi = 1f + (phi - 1f) * w;

        // Masses and momentum: projectile debris sweeps a plug of plate (diameter d) along with it (inelastic).
        float mDebris = p.MassKg * frac;
        float plug = w * tm.DensityKgM3 * (tLos / 1000f) * MathF.PI * (d / 2000f) * (d / 2000f);
        float mTotal = mDebris + plug;
        float momentum = mDebris * residualSpeedMs;
        float vMean = mTotal > 0f ? momentum / mTotal : 0f;
        float energy = mTotal > 0f ? 0.5f * momentum * momentum / mTotal : 0f;
        float vMax = MathF.Max(vMean, 0.95f * residualSpeedMs);

        float radial = RadialExpansionFactor * up * 1000f * (1f + MeltExpansionBoost * melt);
        float half = Math.Clamp(MathF.Atan2(radial, MathF.Max(vMean, 1f)) * 180f / MathF.PI, 5f, 60f);

        float hole = d * (1f + HoleFactor * MathF.Cbrt(tLos / MathF.Max(d, 1e-3f)) * MathF.Pow(vn / 1000f / tm.BarSoundSpeedKmS, 2f / 3f));
        hole = 1.2f * d + (hole - 1.2f * d) * w;

        float phiMean = MathF.Max(MeanFragmentRatio * phi, 0.01f);
        float solid = frac * (1f - melt);
        int count = solid <= 0f ? 0 : (int)Math.Clamp(MathF.Round(solid / (phiMean * phiMean * phiMean)), 1f, 1e7f);

        var regime = w < 0.5f ? DebrisRegime.Ballistic : melt >= 0.5f ? DebrisRegime.Melt : DebrisRegime.Shatter;
        return new BreakupResult(w, frac, pGPa, up, melt, phi, regime, mDebris, plug, vMean, vMax, energy, half, hole, count);
    }

    /// <summary>Energy (J) a debris cloud must deliver (normal component) to tear a plate: K·σ_y·t²·R.</summary>
    public static float RuptureEnergyJ(ArmourMaterial plateMaterial, float thicknessMm, float loadRadiusM) =>
        RuptureEnergyJ(HypervelocityMaterials.Of(plateMaterial), thicknessMm, loadRadiusM);

    /// <summary><see cref="RuptureEnergyJ(ArmourMaterial, float, float)"/> for any plate material.</summary>
    public static float RuptureEnergyJ(in HypervelocityMaterial plateMaterial, float thicknessMm, float loadRadiusM)
    {
        var tm = plateMaterial;
        float t = thicknessMm / 1000f;
        return RuptureEnergyFactor * tm.YieldMPa * 1e6f * t * t * loadRadiusM;
    }

    /// <summary>Largest plate thickness (mm, normal) a single compact fragment perforates: k·P∞.</summary>
    public static float FragmentPerforationLimitMm(float fragmentDiameterMm, float fragmentDensityKgM3, ArmourMaterial plateMaterial, float normalSpeedMs) =>
        PerforationFactor * CraterDepthMm(fragmentDiameterMm, fragmentDensityKgM3, HypervelocityMaterials.Of(plateMaterial), normalSpeedMs);

    /// <summary><see cref="FragmentPerforationLimitMm(float, float, ArmourMaterial, float)"/> for any plate material.</summary>
    public static float FragmentPerforationLimitMm(float fragmentDiameterMm, float fragmentDensityKgM3, in HypervelocityMaterial plateMaterial, float normalSpeedMs) =>
        PerforationFactor * CraterDepthMm(fragmentDiameterMm, fragmentDensityKgM3, plateMaterial, normalSpeedMs);
}

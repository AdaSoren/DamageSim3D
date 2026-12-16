namespace DamageSim3D.Core.Bodies;

/// <summary>
/// Every tunable number of the asteroid hit scene (<see cref="AsteroidHit"/>). All are this project's choices or values from
/// memory, flagged "verify" where so (values checked against the literature on 17 Dec 2026 cite their source); pass your own instance (<c>AsteroidHitOptions.Default with { ... }</c>) to change them.
/// See docs/body-scenes.md, "Constants".
/// </summary>
public sealed record AsteroidHitOptions
{
    public static readonly AsteroidHitOptions Default = new();

    /// <summary>Newtonian gravitational constant (m³ kg⁻¹ s⁻²).</summary>
    public const double GravitationalConstant = 6.674e-11;
    /// <summary>Joules per kg of TNT.</summary>
    public const double DefaultTntJoulesPerKg = 4.184e6;

    // ---------------------------------------------------------------- disruption
    /// <summary>Q*_D law used when the body has no fixed <see cref="BodySpec.CatastrophicDisruptionJPerKg"/>.</summary>
    public DisruptionLaw Disruption { get; init; } = DisruptionLaw.BenzAsphaugBasalt3Kms;
    /// <summary>
    /// Largest remnant after Leinhardt &amp; Stewart (2012): M_lr / M = 1 − ½ Q/Q*_D below <see cref="SuperCatastrophicRatio"/>
    /// (1.8), and 0.1 (Q/Q*_D ÷ 1.8)^η above it, η = <see cref="SuperCatastrophicExponent"/> (−1.5). Leinhardt &amp; Stewart (2012),
    /// ApJ 745, 79, eqs. 5 and 44 (arXiv:1106.6084).
    /// </summary>
    public double SuperCatastrophicRatio { get; init; } = 1.8;
    /// <inheritdoc cref="SuperCatastrophicRatio"/>
    public double SuperCatastrophicExponent { get; init; } = -1.5;
    /// <summary>
    /// Q/Q*_D below which the disruption law takes no mass (the crater ejecta alone set the loss). From it to Q*_D the law's
    /// loss ½ Q/Q*_D is phased in linearly, reaching ½ the body at Q*_D. Default 0.1 (this project's choice, "verify": the
    /// Leinhardt &amp; Stewart law is fitted to collisions between comparable bodies, not to cratering).
    /// </summary>
    public double ErosionOnsetRatio { get; init; } = 0.1;

    // ---------------------------------------------------------------- ejecta and momentum
    /// <summary>
    /// Ejecta launch angle above the local surface (degrees). Only the normal component of the escaping ejecta's momentum,
    /// × sin(angle), pushes the body (the cone's sideways parts cancel). Default 45 (the launch angle
    /// assumed by Housen &amp; Holsapple 2011, which also notes experiments with ejecta leaving near 45°).
    /// </summary>
    public double EjectaLaunchAngleDeg { get; init; } = 45;
    /// <summary>
    /// True (default): an escaping fragment pushes with its speed at infinity, √(v² − v_esc²); false: with its launch speed v
    /// (as in some published β estimates).
    /// </summary>
    public bool UseSpeedAtInfinity { get; init; } = true;
    /// <summary>Crater depth / diameter of the bowl reported (default 0.2, a simple crater; "verify").</summary>
    public double CraterDepthToDiameter { get; init; } = 0.2;
    /// <summary>The crater radius is capped at this × the body's radius at the hit point (default 1); the result says when it is.</summary>
    public double CraterCapRadiusFraction { get; init; } = 1.0;
    /// <summary>
    /// Radius of the fractured (damaged) zone around a crater, in crater radii (default 2, "verify": fracturing and
    /// compaction reach one to a few crater radii). Its share of the body volume sets <see cref="AsteroidHitResult.Integrity"/>.
    /// </summary>
    public double DamageZoneRadiusFactor { get; init; } = 2;
    /// <summary>Points of the ejecta-momentum integral (Simpson in ln x; even, ≥ 8).</summary>
    public int EjectaIntegrationPoints { get; init; } = 256;

    // ---------------------------------------------------------------- explosions at contact or buried
    /// <summary>
    /// A contact or buried burst is turned into an equivalent impactor of the same coupled energy, of the target's density,
    /// moving at this speed (m/s), and then scaled like an impact. Default 5,000 ("verify": point-source equivalence of
    /// near-surface explosions and impacts, Holsapple 1993; the crater depends on it only weakly, as U^(μ − 2/3)).
    /// </summary>
    public double ExplosionEquivalentSpeedMs { get; init; } = 5_000;
    /// <summary>Share of a chemical contact burst's energy that goes into the body (the rest escapes with the products). Default 0.5 ("verify").</summary>
    public double ChemicalContactCoupling { get; init; } = 0.5;
    /// <summary>Share of a nuclear contact burst's energy that goes into the body (about half the radiation is emitted away). Default 0.5 ("verify").</summary>
    public double NuclearContactCoupling { get; init; } = 0.5;
    /// <summary>
    /// Depth-of-burst curve in TNT-scaled depth λ = d / W^(1/3) (m kg^(−1/3)): crater radius × G(λ), G rising from 1 at contact
    /// to <see cref="DepthOfBurstMaxCraterFactor"/> at <see cref="OptimumScaledDepth"/> and falling to 0 at
    /// <see cref="CamoufletScaledDepth"/> (a contained burst). The coupled share rises linearly from the contact value to 1 at
    /// the optimum depth. Defaults 0.8, 2.0 and 2.4, as <see cref="Planet.ImpactEffectOptions"/> ("verify": Earth
    /// depth-of-burst curves from memory).
    /// </summary>
    public double OptimumScaledDepth { get; init; } = 0.8;
    /// <inheritdoc cref="OptimumScaledDepth"/>
    public double DepthOfBurstMaxCraterFactor { get; init; } = 2.0;
    /// <inheritdoc cref="OptimumScaledDepth"/>
    public double CamoufletScaledDepth { get; init; } = 2.4;
    /// <summary>TNT equivalent (J/kg) for scaled depths and charge masses.</summary>
    public double TntJoulesPerKg { get; init; } = DefaultTntJoulesPerKg;

    // ---------------------------------------------------------------- nuclear stand-off
    /// <summary>Share of a nuclear yield emitted as X-rays (default 0.7; Santistevan et al. 2026, PSJ 7, 196, citing Glasstone &amp; Dolan 1977: about 70–80 %).</summary>
    public double XRayFraction { get; init; } = 0.7;
    /// <summary>Share of a nuclear yield emitted as neutrons (default 0.1, "verify": a few % for fission, 20–30 % for enhanced devices).</summary>
    public double NeutronFraction { get; init; } = 0.1;
    /// <summary>Areal mass (kg/m²) of the surface layer that absorbs the X-rays (default 0.02, "verify": keV X-rays in silicates, about 10 µm).</summary>
    public double XRayDepositionKgM2 { get; init; } = 0.02;
    /// <summary>Areal mass (kg/m²) of the layer that absorbs the neutrons (default 170: the 17 g/cm² penetration depth of energetic neutrons of Dearborn &amp; Bruck Syal 2011, LLNL-PROC-485160).</summary>
    public double NeutronDepositionKgM2 { get; init; } = 170;
    /// <summary>Specific energy (J/kg) to vaporise surface material and blow it off (default 1e7, "verify": silicates ≈ 10–15 MJ/kg).</summary>
    public double BlowOffEnergyJPerKg { get; init; } = 1.0e7;
    /// <summary>
    /// Share of the deposited energy that becomes kinetic energy of the blow-off (default 0.3, "verify"). The impulse per
    /// area is √(2 η m_b e), m_b = the blown-off areal mass (the layer, or e / <see cref="BlowOffEnergyJPerKg"/> if less).
    /// </summary>
    public double BlowOffEfficiency { get; init; } = 0.3;
    /// <summary>
    /// Share of the energy deposited at a stand-off that reaches the body's interior as a shock (the specific energy compared
    /// with Q*_D). Default 0.01 ("verify": most of it leaves with the blow-off or stays as heat in the layer).
    /// </summary>
    public double StandoffBulkCoupling { get; init; } = 0.01;
    /// <summary>Surface quadrature of the stand-off integral: polar × azimuthal cells (defaults 48 × 96).</summary>
    public int StandoffPolarCells { get; init; } = 48;
    /// <inheritdoc cref="StandoffPolarCells"/>
    public int StandoffAzimuthCells { get; init; } = 96;
    /// <summary>
    /// Chemical stand-off: share of the charge energy carried by its detonation products (default 0.5, "verify"). The products
    /// move at √(2 η E / m_c); the share of them that the body intercepts pushes it (β = 1, no crater).
    /// </summary>
    public double ChemicalProductEfficiency { get; init; } = 0.5;

    // ---------------------------------------------------------------- validity (never changes a number)
    /// <summary>Impact speed (m/s) below which the point-source crater scaling is flagged as outside its range (default 1,000, "verify").</summary>
    public double MinCraterScalingSpeedMs { get; init; } = 1_000;

    internal void Validate()
    {
        static void Pos(double v, string n) { if (!(double.IsFinite(v) && v > 0)) throw new ArgumentOutOfRangeException(n, v, $"{n} must be a finite number > 0"); }
        static void Share(double v, string n) { if (!(v >= 0 && v <= 1)) throw new ArgumentOutOfRangeException(n, v, $"{n} must be between 0 and 1"); }
        if (Disruption is null) throw new ArgumentException("Disruption law must be set", nameof(Disruption));
        if (!(SuperCatastrophicRatio > 1 && SuperCatastrophicRatio < 2)) throw new ArgumentOutOfRangeException(nameof(SuperCatastrophicRatio), SuperCatastrophicRatio, "must be between 1 and 2");
        if (!(SuperCatastrophicExponent < 0)) throw new ArgumentOutOfRangeException(nameof(SuperCatastrophicExponent), SuperCatastrophicExponent, "must be < 0");
        if (!(ErosionOnsetRatio >= 0 && ErosionOnsetRatio < 1)) throw new ArgumentOutOfRangeException(nameof(ErosionOnsetRatio), ErosionOnsetRatio, "must be ≥ 0 and < 1");
        if (!(EjectaLaunchAngleDeg > 0 && EjectaLaunchAngleDeg <= 90)) throw new ArgumentOutOfRangeException(nameof(EjectaLaunchAngleDeg), EjectaLaunchAngleDeg, "launch angle must be in (0, 90] degrees");
        Pos(CraterDepthToDiameter, nameof(CraterDepthToDiameter)); Pos(CraterCapRadiusFraction, nameof(CraterCapRadiusFraction));
        Pos(DamageZoneRadiusFactor, nameof(DamageZoneRadiusFactor));
        if (EjectaIntegrationPoints < 8) throw new ArgumentOutOfRangeException(nameof(EjectaIntegrationPoints), EjectaIntegrationPoints, "at least 8 points");
        Pos(ExplosionEquivalentSpeedMs, nameof(ExplosionEquivalentSpeedMs));
        Share(ChemicalContactCoupling, nameof(ChemicalContactCoupling)); Share(NuclearContactCoupling, nameof(NuclearContactCoupling));
        Pos(OptimumScaledDepth, nameof(OptimumScaledDepth)); Pos(DepthOfBurstMaxCraterFactor, nameof(DepthOfBurstMaxCraterFactor));
        if (!(CamoufletScaledDepth > OptimumScaledDepth)) throw new ArgumentOutOfRangeException(nameof(CamoufletScaledDepth), CamoufletScaledDepth, "camouflet depth must exceed the optimum depth");
        Pos(TntJoulesPerKg, nameof(TntJoulesPerKg));
        Share(XRayFraction, nameof(XRayFraction)); Share(NeutronFraction, nameof(NeutronFraction));
        if (XRayFraction + NeutronFraction > 1) throw new ArgumentOutOfRangeException(nameof(NeutronFraction), NeutronFraction, "X-ray + neutron fractions must not exceed 1");
        Pos(XRayDepositionKgM2, nameof(XRayDepositionKgM2)); Pos(NeutronDepositionKgM2, nameof(NeutronDepositionKgM2));
        Pos(BlowOffEnergyJPerKg, nameof(BlowOffEnergyJPerKg)); Share(BlowOffEfficiency, nameof(BlowOffEfficiency));
        Share(StandoffBulkCoupling, nameof(StandoffBulkCoupling)); Share(ChemicalProductEfficiency, nameof(ChemicalProductEfficiency));
        if (StandoffPolarCells < 4 || StandoffAzimuthCells < 8) throw new ArgumentOutOfRangeException(nameof(StandoffPolarCells), StandoffPolarCells, "stand-off quadrature needs at least 4 × 8 cells");
        if (!(MinCraterScalingSpeedMs >= 0)) throw new ArgumentOutOfRangeException(nameof(MinCraterScalingSpeedMs), MinCraterScalingSpeedMs, "must be ≥ 0");
    }

    /// <summary>Depth-of-burst crater factor G(λ) (G(0) = 1, 0 from the camouflet depth on).</summary>
    public double DepthOfBurstCraterFactor(double scaledDepth)
    {
        double l = Math.Max(0, scaledDepth), lo = OptimumScaledDepth, lc = CamoufletScaledDepth, g = DepthOfBurstMaxCraterFactor;
        if (l <= lo) { double x = l / lo; return 1 + (g - 1) * x * (2 - x); }
        if (l >= lc) return 0;
        double y = (l - lo) / (lc - lo);
        return g * (1 - y * y);
    }
}

namespace DamageSim3D.Core.Planet;

/// <summary>
/// Every constant of the closed-form impact effects and the colony damage model, in one place. Sources:
/// Collins, Melosh &amp; Marcus (2005), "Earth Impact Effects Program", Meteoritics &amp; Planetary Science 40(6) 817–840
/// (written "Collins" below); McGetchin et al. (1973) for the ejecta thickness power law; Glasstone &amp; Dolan (1977),
/// "The Effects of Nuclear Weapons", for overpressure and thermal damage levels. The Collins equations below were checked
/// against the paper's text (equation and table numbers are given with each constant). The fragility strengths, lethalities,
/// burial factor, fire loss and the structure classes' damage levels are this project's own choices; Collins' Table 4
/// (airblast damage) is used only as a reference for the overpressure classes. See docs/planet-impact.md, "Colonies".
/// </summary>
public static class ImpactEffectConstants
{
    // ---------------------------------------------------------------- units
    /// <summary>Joules per megaton of TNT (Collins).</summary>
    public const double JoulesPerMt = 4.184e15;
    /// <summary>Joules per kiloton of TNT.</summary>
    public const double JoulesPerKt = 4.184e12;

    // ---------------------------------------------------------------- atmosphere (Collins)
    /// <summary>Surface air pressure (Pa) used in the wind-speed formula.</summary>
    public const double AmbientPressurePa = 1e5;
    /// <summary>Speed of sound in air (m/s) used in the wind-speed formula.</summary>
    public const double SoundSpeedAir = 330;

    // ---------------------------------------------------------------- fireball and thermal radiation (Collins)
    /// <summary>Fireball radius R_f = 0.002 E^(1/3) (m, E in J; Collins eq. 32).</summary>
    public const double FireballCoefficient = 0.002;
    /// <summary>Luminous efficiency η: share of the impact energy radiated as heat (Collins use 3e-3).</summary>
    public const double LuminousEfficiency = 3e-3;
    /// <summary>Thermal thresholds scale with the energy as E_Mt^(1/6) from their 1 Mt values (Collins eq. 39).</summary>
    public const double ThermalThresholdExponent = 1.0 / 6.0;
    /// <summary>1 Mt thermal exposure (J/m²) for first-degree burns (Collins Table 1, from Glasstone &amp; Dolan).</summary>
    public const double FirstDegreeBurn1Mt = 1.3e5;
    /// <summary>1 Mt thermal exposure (J/m²) for second-degree burns.</summary>
    public const double SecondDegreeBurn1Mt = 2.5e5;
    /// <summary>1 Mt thermal exposure (J/m²) for third-degree burns.</summary>
    public const double ThirdDegreeBurn1Mt = 4.2e5;
    /// <summary>1 Mt thermal exposure (J/m²) at which plywood flames (light structures ignite).</summary>
    public const double PlywoodIgnites1Mt = 6.7e5;
    /// <summary>1 Mt thermal exposure (J/m²) at which clothing ignites.</summary>
    public const double ClothingIgnites1Mt = 1.0e6;

    // ---------------------------------------------------------------- seismic (Collins eqs. 40–42, Table 2)
    /// <summary>Seismic magnitude M = 0.67 log10(E) − 5.87 (E in J; a seismic efficiency of 1e-4 is folded in; eq. 40).</summary>
    public const double SeismicSlope = 0.67, SeismicOffset = 5.87;
    /// <summary>Effective magnitude below 60 km: M − 0.0238 r_km (eq. 41a).</summary>
    public const double SeismicNearSlopePerKm = 0.0238;
    /// <summary>Effective magnitude 60–700 km: M − 0.0048 r_km − 1.1644 (eq. 41b).</summary>
    public const double SeismicMidSlopePerKm = 0.0048, SeismicMidOffset = 1.1644;
    /// <summary>
    /// From 700 km on: M − 1.66 log10(Δ) − 6.399 (eq. 41c), with Δ the epicentral angle in radians, Δ = r / R_E (the paper
    /// defines Δ only this way: "given in radians by Δ = r/R_E", with eq. 4 and Fig. 1, and uses the same Δ in eqs. 37 and
    /// 49). The paper's worked example agrees: with radians a Ries-scale impact in L.A. gives an effective magnitude of about
    /// 3 at Denver and a Chicxulub-scale one about 4.3 at New York ("significant tremors"); with degrees it would be 0.1 and 1.4.
    /// The published fits do not join: at 700 km the effective magnitude drops by 0.28 (eq. 41b gives M − 4.524, eq. 41c
    /// M − 4.807 on a 6,371 km Earth). This is kept as published; it is a drop, so shaking still never grows with distance.
    /// </summary>
    public const double SeismicFarLogSlope = 1.66, SeismicFarOffset = 6.399;
    public const double SeismicNearLimitKm = 60, SeismicFarLimitKm = 700;
    /// <summary>Seismic wave speed for arrival times (Collins eq. 42: 5 km/s).</summary>
    public const double SeismicSpeed = 5_000;
    /// <summary>
    /// Effective magnitude → Modified Mercalli intensity (Collins Table 2, after Richter 1958): piecewise linear through the
    /// middle of each row, at the mean of the row's intensities. Rows: 0–1 none, 1–2 I, 2–3 I–II, 3–4 III–IV, 4–5 IV–V,
    /// 5–6 VI–VII, 6–7 VII–VIII, 7–8 IX–X, 8–9 X–XI, 9+ XII. The "none" row is given intensity I (the scale here runs 1–12),
    /// so the curve is flat at I below magnitude 1.5; it is clamped at XII above 9.5.
    /// </summary>
    public static readonly (double Magnitude, double Mercalli)[] MercalliTable =
        [(0.5, 1), (1.5, 1), (2.5, 1.5), (3.5, 3.5), (4.5, 4.5), (5.5, 6.5), (6.5, 7.5), (7.5, 9.5), (8.5, 10.5), (9.5, 12)];

    // ---------------------------------------------------------------- airblast (Collins, surface burst)
    /// <summary>p = (p_x r_x / 4 r1)(1 + 3 (r_x/r1)^1.3), r1 = r / E_kt^(1/3): the 1 kt surface-burst fit.</summary>
    public const double BlastPx = 75_000, BlastRx = 290, BlastExponent = 1.3;
    /// <summary>
    /// Air burst, regular reflection region (Collins eqs. 55–56): p = p0 exp(−β r1) with p0 = 3.14e11 z_b1^−2.6 and
    /// β = 34.87 z_b1^−1.73 (r1, z_b1 = distance from ground zero and burst height scaled to 1 kt, m).
    /// </summary>
    public const double AirBurstP0Coefficient = 3.14e11, AirBurstP0Exponent = -2.6, AirBurstBetaCoefficient = 34.87, AirBurstBetaExponent = -1.73;
    /// <summary>
    /// Inner edge of the Mach region r_m1 = 550 z_b1 / (1.2 (550 − z_b1)) (eq. 58; no Mach region from z_b1 = 550 m on). In
    /// the Mach region eq. 54 holds with r_x = 289 + 0.65 z_b1 (Collins, text before eq. 55).
    /// </summary>
    public const double MachLimitScaledHeightM = 550, MachDivisor = 1.2, MachRx0 = 289, MachRxPerHeight = 0.65;
    /// <summary>Glass windows shatter (Pa; Collins Table 4).</summary>
    public const double WindowsShatterPa = 6_900;

    // ---------------------------------------------------------------- ejecta (Collins after McGetchin et al. 1973)
    /// <summary>Ejecta deposit thickness t = D_tc⁴ / (112 r³) outside the transient crater.</summary>
    public const double EjectaDivisor = 112;

    // ---------------------------------------------------------------- crater scaling (Collins; used only when no simulation crater is available)
    /// <summary>D_tc = 1.161 (ρi/ρt)^(1/3) L^0.78 v^0.44 g^−0.22 sin^(1/3) θ.</summary>
    public const double CraterCoefficient = 1.161;
    /// <summary>Simple-to-complex transition diameter on the Earth (m).</summary>
    public const double ComplexCraterDiameterM = 3_200;
    /// <summary>Drag coefficient, scale height and surface air density used for entry and the water layer (Collins).</summary>
    public const double DragCoefficient = 2, ScaleHeightM = 8_000, SurfaceAirDensity = 1;
    public const double SeaWaterDensity = 1_000;
    /// <summary>
    /// Drag coefficient of the impactor in the water layer: 0.877, "the drag coefficient for a rigid sphere of water in the
    /// supersonic regime" (Collins et al. 2005, eq. 65*, citing Landau and Lifshitz 1959). Not the atmospheric 2.
    /// </summary>
    public const double WaterDragCoefficient = 0.877;
    /// <summary>Water-crater scaling constant: Collins et al. (2005) use 1.365 in place of 1.161 for the transient crater in the water.</summary>
    public const double WaterCraterCoefficient = 1.365;
    /// <summary>Target rock density for the crater scaling (kg/m³).</summary>
    public const double TargetRockDensity = 2_500;

    // ---------------------------------------------------------------- colony damage model (this project)
    /// <summary>The crater ring that also counts as destroyed: the collapsed rim and overturned flap, out to this × the crater radius.</summary>
    public const double RimZoneFactor = 1.25;
    /// <summary>Spread of the fragility curves: damage = 1 / (1 + (x50/x)^k) with this k (≈ a log-normal with β ≈ 0.35).</summary>
    public const double FragilitySteepness = 4.8;
    /// <summary>Spread of the Mercalli fragility: 1 / (1 + exp(−(I − I50)/s)) with this s (intensity units).</summary>
    public const double MercalliSpread = 0.45;
    /// <summary>"Damaged" (repairable, not destroyed) starts at this share of the destroying intensity.</summary>
    public const double DamagedShare = 1.0 / 3.0;
    /// <summary>Mercalli units below the destroying intensity at which structures count as damaged.</summary>
    public const double DamagedMercalliOffset = 2;
    /// <summary>Burial: a buried structure resists airblast and ejecta as if this much stronger per metre of cover (1 + z/2 m).</summary>
    public const double BurialStrengthPerM = 0.5;
    /// <summary>Cover (m) above which a buried structure takes no thermal damage.</summary>
    public const double ThermalShieldDepthM = 0.3;
    /// <summary>Share of an ignited structure that burns down (fire storms and spreading fires are not modelled).</summary>
    public const double FireLossShare = 0.8;

    /// <summary>
    /// Overpressure (Pa) that destroys half of the structures of a class (this project's levels). Compared with Collins
    /// Table 4 (after Glasstone &amp; Dolan): wood frame interior partitions blown down 22.9 kPa, wood frame almost completely
    /// collapses 26.8 kPa (Light 24 kPa sits between); multistorey wall-bearing severe cracking 38.5 kPa, collapse 42.6 kPa
    /// (Medium 41 kPa sits between); multistorey steel-framed office buildings, extreme frame distortion and incipient
    /// collapse 273 kPa, and highway truss bridges distorted 100 kPa, collapse 121 kPa. Heavy (140 kPa) also stands for
    /// reinforced concrete and is half destroyed well before the steel-frame row; Hardened has no row in the table.
    /// </summary>
    public static double BlastStrengthPa(StructureHardness h) => h switch
    {
        StructureHardness.Light => 24_000,     // ~3.5 psi: light frame, prefab, domes (Table 4: wood frame 22.9–26.8 kPa)
        StructureHardness.Medium => 41_000,    // ~6 psi: wall-bearing multistorey, industrial halls (Table 4: 38.5–42.6 kPa)
        StructureHardness.Heavy => 140_000,    // ~20 psi: reinforced concrete, steel frame (Table 4: steel frame incipient collapse 273 kPa)
        _ => 700_000,                          // ~100 psi: blast-hardened bunkers, silos
    };

    /// <summary>1 Mt thermal exposure (J/m²) that burns down half of a class (scaled by E_Mt^(1/6) at use); infinity = does not burn.</summary>
    public static double ThermalStrength1Mt(StructureHardness h) => h switch
    {
        StructureHardness.Light => PlywoodIgnites1Mt,
        StructureHardness.Medium => 2 * PlywoodIgnites1Mt,
        StructureHardness.Heavy => 4 * PlywoodIgnites1Mt,   // only contents through openings burn
        _ => double.PositiveInfinity,
    };

    /// <summary>Ejecta deposit thickness (m) that destroys half of a class (roof collapse, burial, ballistic blocks).</summary>
    public static double EjectaStrengthM(StructureHardness h) => h switch
    {
        StructureHardness.Light => 0.15,
        StructureHardness.Medium => 0.5,
        StructureHardness.Heavy => 1.5,
        _ => 4,
    };

    /// <summary>Modified Mercalli intensity that destroys half of a class.</summary>
    public static double SeismicStrengthMmi(StructureHardness h) => h switch
    {
        StructureHardness.Light => 9.8,
        StructureHardness.Medium => 9.5,     // ordinary masonry and halls fare worst
        StructureHardness.Heavy => 10.5,
        _ => 11.3,
    };

    /// <summary>Share of the people inside a destroyed structure who are killed, by mechanism.</summary>
    public static double Lethality(DamageMechanism m) => m switch
    {
        DamageMechanism.Crater => 1.0,
        DamageMechanism.Ejecta => 0.6,
        DamageMechanism.Airblast => 0.5,
        DamageMechanism.Thermal => 0.3,
        DamageMechanism.Seismic => 0.2,
        _ => 0,
    };

    /// <summary>Share of people caught outdoors with third-degree burns who die (no medical care modelled).</summary>
    public const double BurnLethality = 0.5;
}

/// <summary>
/// The impactor as the closed-form effects see it. <see cref="AngleDeg"/> is measured from the horizontal (90 = vertical),
/// as in <see cref="PlanetConfig.ImpactAngleDeg"/>. Two optional inputs (both null by default, which keeps every result
/// exactly as before): <see cref="ComesFromDeg"/>, the compass direction the impactor comes FROM, and
/// <see cref="AirBurst"/>, energy released in the air before the ground is reached. See docs/impactor-heading-airburst.md.
/// </summary>
public sealed record ImpactorSpec(double MassKg, double RadiusM, double SpeedMs, double AngleDeg)
{
    private readonly double? _comesFrom;

    /// <summary>
    /// Heading as the compass direction the impactor COMES FROM (where it is seen arriving from), in degrees clockwise from
    /// north: 0 = from the north, 90 = from the east, 180 = from the south, 270 = from the west. The impactor travels
    /// towards <see cref="DownrangeBearingDeg"/> = <see cref="ComesFromDeg"/> + 180. Example: a body arriving from the north-west
    /// has 315 and travels towards the south-east (135). Null (default): no heading; the damage pattern stays circular.
    /// Any finite value is accepted and taken modulo 360.
    /// </summary>
    public double? ComesFromDeg
    {
        get => _comesFrom;
        init => _comesFrom = value is not { } v || double.IsFinite(v) ? value
            : throw new ArgumentOutOfRangeException(nameof(ComesFromDeg), value, "heading must be a finite number of degrees");
    }

    /// <summary>Optional release of energy in the air (null = everything reaches the ground, as before).</summary>
    public AirBurstSpec? AirBurst { get; init; }

    /// <summary>
    /// Optional elongated shape (a rod; null = the sphere, as before). <see cref="RadiusM"/> stays the radius of the sphere of
    /// the same volume, so the density is unchanged; <see cref="Rod"/> fills it in. See docs/impactor-heading-airburst.md,
    /// "Elongated impactors".
    /// </summary>
    public PenetratorSpec? Penetrator { get; init; }

    /// <summary>
    /// A rod of <paramref name="massKg"/>, <paramref name="lengthM"/> long and <paramref name="diameterM"/> across: the radius is
    /// that of the sphere of the same volume (so the density is the rod's), and <see cref="Penetrator"/> is set (nose first
    /// unless <paramref name="yawDeg"/> is given).
    /// </summary>
    public static ImpactorSpec Rod(double massKg, double lengthM, double diameterM, double speedMs, double angleDeg, double yawDeg = 0)
    {
        var pen = new PenetratorSpec(lengthM, diameterM) { YawDeg = yawDeg };
        return new ImpactorSpec(massKg, pen.EquivalentSphereRadiusM, speedMs, angleDeg) { Penetrator = pen };
    }

    /// <summary>Compass direction (degrees clockwise from north) the impactor travels towards; NaN without a heading.</summary>
    public double DownrangeBearingDeg => _comesFrom is { } h ? Compass.Normalize(h + 180) : double.NaN;

    public double DiameterM => 2 * RadiusM;
    public double DensityKgM3 => MassKg / (4.0 / 3.0 * Math.PI * RadiusM * RadiusM * RadiusM);
    /// <summary>Kinetic energy ½mv² (J). Entry losses are ignored (for a 1 km stony body Collins give under 1 % speed loss).</summary>
    public double EnergyJ => 0.5 * MassKg * SpeedMs * SpeedMs;

    /// <summary>
    /// What reaches the ground after an air burst: the same speed, density, angle and heading, with the mass reduced so its
    /// kinetic energy is ½mv² − the air-burst energy (radius × the cube root of the mass share). Null when everything is
    /// released in the air. Without an air burst: this impactor.
    /// </summary>
    public ImpactorSpec? GroundRemnant()
    {
        if (AirBurst is null) return this;
        double f = 1 - AirBurst.FractionFor(this);
        if (!(f > 0)) return null;
        return this with
        {
            MassKg = MassKg * f, RadiusM = RadiusM * Math.Cbrt(f), AirBurst = null,
            // A rod keeps its diameter and loses length (same density).
            Penetrator = Penetrator is { } pen ? pen with { LengthM = pen.LengthM * f } : null,
        };
    }

    /// <summary>The impactor of a planet run (with its heading and air burst, if set).</summary>
    public static ImpactorSpec FromConfig(PlanetConfig c)
        => c.ImpactComesFromDeg is null && c.AirBurst is null
            ? new(c.ImpactorMassKg, c.ImpactorRadiusM, c.ImpactSpeed, c.ImpactAngleDeg)
            : new(c.ImpactorMassKg, c.ImpactorRadiusM, c.ImpactSpeed, c.ImpactAngleDeg) { ComesFromDeg = c.ImpactComesFromDeg, AirBurst = c.AirBurst };

    /// <summary>The reference asteroid of this repository: 1.5e12 kg, 500 m radius, 17.01 km/s, at <paramref name="angleDeg"/>.</summary>
    public static ImpactorSpec Reference(double angleDeg = 45) => new(1.5e12, 500, 17_010, angleDeg);
}

/// <summary>Distances (m from the impact point, along the surface) at which the named levels are reached. NaN when never reached.</summary>
public sealed record ImpactEffectRadii(
    double FireballRadiusM,
    double FireballHorizonM,
    double WindowsShatterM,
    double LightStructuresDestroyedM,
    double MediumStructuresDestroyedM,
    double HeavyStructuresDestroyedM,
    double ThirdDegreeBurnsM,
    double SecondDegreeBurnsM,
    double ClothingIgnitesM,
    double PlywoodIgnitesM,
    double Mercalli7M,
    double Mercalli9M,
    double EjectaOneMetreM,
    double EjectaTenCentimetresM);

/// <summary>
/// Closed-form regional effects of an impact after Collins et al. (2005): airblast, thermal radiation from the fireball
/// (with the fireball sinking below the horizon on a curved planet), seismic shaking and the ejecta deposit. Pure functions
/// of the impactor and the distance; independent of a simulation run, so tests and docs can check them on their own.
/// Distances are along the surface from the impact point (m).
/// </summary>
public sealed class ImpactEffects
{
    public readonly ImpactorSpec Impactor;
    /// <summary>The tunable oblique-impact and air-burst choices in use.</summary>
    public readonly ImpactEffectOptions Options;
    public readonly double PlanetRadiusM, Gravity;
    /// <summary>
    /// Energy (J) delivered at the ground: ½mv² of the impactor, less any air burst. This drives the crater, ejecta, seismic
    /// shaking and the surface-burst airblast and fireball. Without an air burst it is the whole kinetic energy.
    /// </summary>
    public readonly double EnergyJ, EnergyMt, EnergyKt;
    /// <summary>Kinetic energy ½mv² of the whole impactor (J), air burst included.</summary>
    public readonly double TotalEnergyJ;
    /// <summary>What reaches the ground (<see cref="ImpactorSpec.GroundRemnant"/>); null when everything bursts in the air.</summary>
    public readonly ImpactorSpec? GroundImpactor;
    /// <summary>Fireball radius (m): 0.002 E^(1/3).</summary>
    public readonly double FireballRadiusM;
    /// <summary>Time of the thermal radiation maximum (s): R_f / v.</summary>
    public readonly double MaxRadiationTimeS;
    /// <summary>Seismic (Richter) magnitude of the impact.</summary>
    public readonly double SeismicMagnitude;
    /// <summary>Transient crater diameter (m) the ejecta law uses (the simulation's, or Collins scaling on rock).</summary>
    public readonly double TransientCraterDiameterM;
    /// <summary>Ejecta thickness amplitude A in t = A / r³ (m⁴).</summary>
    public readonly double EjectaAmplitudeM4;

    // ---- heading (ImpactorSpec.ComesFromDeg)
    /// <summary>True when the impactor has a heading: the ejecta, airblast and heat then reach further downrange.</summary>
    public readonly bool IsOriented;
    /// <summary>Compass direction (degrees from north, clockwise) the impactor travels towards; NaN without a heading.</summary>
    public readonly double DownrangeBearingDeg;
    /// <summary>Asymmetry a = k cos θ of each mechanism (0 without a heading); see <see cref="ImpactEffectOptions.EjectaDownrangeStretch"/>.</summary>
    public readonly double EjectaAsymmetry, AirblastAsymmetry, ThermalAsymmetry, SeismicAsymmetry;

    // ---- air burst (ImpactorSpec.AirBurst)
    /// <summary>True when part or all of the energy is released in the air.</summary>
    public readonly bool HasAirBurst;
    /// <summary>Energy released in the air (J) and its height (m); 0 and NaN without an air burst.</summary>
    public readonly double AirBurstEnergyJ, AirBurstHeightM;
    /// <summary>Air-burst fireball radius (m): <see cref="ImpactEffectOptions.AirBurstFireballCoefficient"/> E_air^(1/3).</summary>
    public readonly double AirBurstFireballRadiusM;
    /// <summary>
    /// Distance (m) from the impact point to ground zero (the point under the burst), towards <see cref="ImpactorSpec.ComesFromDeg"/>:
    /// h / tan θ for a body with a heading (the burst happens up-range on the straight trajectory), else 0.
    /// </summary>
    public readonly double AirBurstGroundZeroOffsetM;
    /// <summary>The energy whose E^(1/6) scales the thermal thresholds: the ground energy, or the air-burst energy when nothing reaches the ground.</summary>
    public readonly double ThermalScaleEnergyJ;

    // ---- elongated impactor (ImpactorSpec.Penetrator)
    /// <summary>How the rod changed things (null for a sphere, or when nothing reaches the ground).</summary>
    public readonly PenetrationResult? Penetration;
    /// <summary>
    /// Ground energy (J) that reaches the air as blast and heat: <see cref="EnergyJ"/>, less what a deep-penetrating rod releases
    /// too deep to vent (× <see cref="PenetrationResult.AirCoupledFactor"/>). Equal to <see cref="EnergyJ"/> for a sphere.
    /// </summary>
    public readonly double AirCoupledEnergyJ;
    /// <summary>Transient crater depth (m): D_tc / 2√2 (Collins), at least the rod's vertical penetration depth.</summary>
    public readonly double TransientCraterDepthM;

    /// <summary>
    /// Whether these closed-form effects are valid for the impactor (speed and energy floors in <see cref="ImpactEffectOptions"/>).
    /// The numbers are the same either way. For an air burst with nothing reaching the ground, the energy is the air burst's.
    /// </summary>
    public readonly ImpactValidity Validity;

    private readonly double _cubeRootKt, _thermalScale, _airCubeRootKt, _airThermalToEquivalent;

    /// <param name="transientCraterDiameterM">Use this transient crater (e.g. from the simulation); NaN = Collins scaling on a rock target.</param>
    /// <param name="ejectaAmplitudeM4">Use this ejecta amplitude A (m⁴, t = A / r³); NaN = Collins: D_tc⁴ / 112.</param>
    /// <param name="options">Oblique-impact and air-burst choices; null = <see cref="ImpactEffectOptions.Default"/>.</param>
    public ImpactEffects(ImpactorSpec impactor, double planetRadiusM = 6_371_000, double gravity = 9.81,
        double transientCraterDiameterM = double.NaN, double ejectaAmplitudeM4 = double.NaN, ImpactEffectOptions? options = null)
    {
        Impactor = impactor;
        Options = options ?? ImpactEffectOptions.Default;
        PlanetRadiusM = planetRadiusM;
        Gravity = gravity;
        TotalEnergyJ = impactor.EnergyJ;
        HasAirBurst = impactor.AirBurst is not null;
        GroundImpactor = HasAirBurst ? impactor.GroundRemnant() : impactor;
        EnergyJ = HasAirBurst ? GroundImpactor?.EnergyJ ?? 0 : impactor.EnergyJ;
        EnergyMt = EnergyJ / ImpactEffectConstants.JoulesPerMt;
        EnergyKt = EnergyJ / ImpactEffectConstants.JoulesPerKt;
        Penetration = GroundImpactor?.Penetrator is not null && EnergyJ > 0 ? Penetrate(GroundImpactor, EnergyJ, Options) : null;
        AirCoupledEnergyJ = Penetration is { } pr ? EnergyJ * pr.AirCoupledFactor : EnergyJ;
        _cubeRootKt = Penetration is null ? Math.Cbrt(EnergyKt) : Math.Cbrt(AirCoupledEnergyJ / ImpactEffectConstants.JoulesPerKt);
        AirBurstEnergyJ = HasAirBurst ? impactor.AirBurst!.EnergyFor(impactor) : 0;
        AirBurstHeightM = HasAirBurst ? impactor.AirBurst!.HeightM : double.NaN;
        ThermalScaleEnergyJ = EnergyJ > 0 || !HasAirBurst ? EnergyJ : AirBurstEnergyJ;
        _thermalScale = Math.Pow(ThermalScaleEnergyJ / ImpactEffectConstants.JoulesPerMt, ImpactEffectConstants.ThermalThresholdExponent);
        FireballRadiusM = ImpactEffectConstants.FireballCoefficient * Math.Cbrt(AirCoupledEnergyJ);
        MaxRadiationTimeS = impactor.SpeedMs > 0 ? FireballRadiusM / impactor.SpeedMs : 0;
        SeismicMagnitude = EnergyJ > 0 ? ImpactEffectConstants.SeismicSlope * Math.Log10(EnergyJ) - ImpactEffectConstants.SeismicOffset : double.NegativeInfinity;
        if (Penetration is { } ps) SeismicMagnitude += ImpactEffectConstants.SeismicSlope * Math.Log10(ps.SeismicEnergyFactor);
        TransientCraterDiameterM = !double.IsNaN(transientCraterDiameterM) ? transientCraterDiameterM
            : GroundImpactor is null ? 0
            : Penetration is { } pc ? CollinsTransientCraterDiameterM(GroundImpactor, gravity) * pc.CraterFactor
            : CollinsTransientCraterDiameterM(GroundImpactor, gravity);
        Validity = ImpactValidity.Of(impactor.SpeedMs, EnergyJ > 0 || !HasAirBurst ? EnergyJ : AirBurstEnergyJ, Options);
        double d = TransientCraterDiameterM;
        TransientCraterDepthM = Math.Max(d / (2 * Math.Sqrt(2)), Penetration?.PenetrationDepthM ?? 0);
        EjectaAmplitudeM4 = double.IsNaN(ejectaAmplitudeM4) ? d * d * d * d / ImpactEffectConstants.EjectaDivisor : ejectaAmplitudeM4;

        IsOriented = impactor.ComesFromDeg is not null;
        DownrangeBearingDeg = impactor.DownrangeBearingDeg;
        if (IsOriented)
        {
            var o = Options;
            EjectaAsymmetry = o.Asymmetry(o.EjectaDownrangeStretch, impactor.AngleDeg);
            AirblastAsymmetry = o.Asymmetry(o.AirblastDownrangeStretch, impactor.AngleDeg);
            ThermalAsymmetry = o.Asymmetry(o.ThermalDownrangeStretch, impactor.AngleDeg);
            SeismicAsymmetry = o.Asymmetry(o.SeismicDownrangeStretch, impactor.AngleDeg);
        }
        if (HasAirBurst)
        {
            _airCubeRootKt = Math.Cbrt(AirBurstEnergyJ / ImpactEffectConstants.JoulesPerKt);
            AirBurstFireballRadiusM = Options.AirBurstFireballCoefficient * Math.Cbrt(AirBurstEnergyJ);
            // The air burst's heat expressed against thresholds scaled at ThermalScaleEnergyJ: × (E_scale / E_air)^(1/6).
            _airThermalToEquivalent = AirBurstEnergyJ > 0
                ? Math.Pow(ThermalScaleEnergyJ / AirBurstEnergyJ, ImpactEffectConstants.ThermalThresholdExponent) : 0;
            if (IsOriented && Options.AirBurstUprangeOfImpactPoint)
            {
                double tanT = Math.Tan(Math.Clamp(impactor.AngleDeg, 1, 90) * Math.PI / 180);
                AirBurstGroundZeroOffsetM = impactor.AngleDeg >= 90 ? 0 : Math.Min(AirBurstHeightM / tanT, 0.5 * Math.PI * planetRadiusM);
            }
        }
    }

    /// <summary>
    /// How far a mechanism's pattern reaches in a direction, relative to the circular pattern: (1 + a cos φ) / √(1 + a²/2),
    /// φ = the angle between <paramref name="bearingFromImpactDeg"/> and downrange. Exactly 1 without a heading.
    /// </summary>
    public double ReachFactor(DamageMechanism m, double bearingFromImpactDeg)
    {
        if (!IsOriented) return 1;
        double a = m switch
        {
            DamageMechanism.Ejecta => EjectaAsymmetry,
            DamageMechanism.Airblast => AirblastAsymmetry,
            DamageMechanism.Thermal => ThermalAsymmetry,
            DamageMechanism.Seismic => SeismicAsymmetry,
            _ => 0,
        };
        return a == 0 ? 1 : ImpactEffectOptions.Reach(a, bearingFromImpactDeg - DownrangeBearingDeg);
    }

    // ---------------------------------------------------------------- elongated impactors
    /// <summary>
    /// Tate–Alekseevskii steady-state penetration path (m) of a rod of length <paramref name="lengthM"/> at speed v: the
    /// interface speed u solves ½ρp(v−u)² + Y_p = ½ρt u² + R_t and the rod, eroding at v − u, gets L u / (v − u) deep
    /// (L √(ρp/ρt) when the strengths balance, the hydrodynamic limit). Capped by the rigid-body (Poncelet) depth
    /// (ρp L / ρt) ln(1 + ρt v² / 2R_t), which takes over when the rod does not erode.
    /// </summary>
    public static double TatePenetrationM(double lengthM, double rhoP, double rhoT, double v, double rt, double yp)
    {
        if (!(v > 0) || !(lengthM > 0) || !(rhoP > 0) || !(rhoT > 0)) return 0;
        double rigid = rt > 0 ? rhoP * lengthM / rhoT * Math.Log(1 + rhoT * v * v / (2 * rt)) : double.PositiveInfinity;
        double dR = rt - yp, u;
        if (Math.Abs(rhoP - rhoT) < 1e-9 * rhoP)
            u = (v * v - 2 * dR / rhoP) / (2 * v);
        else
        {
            double a = 0.5 * (rhoP - rhoT), b = -rhoP * v, c = 0.5 * rhoP * v * v - dR;
            double disc = b * b - 4 * a * c;
            if (disc < 0) return double.IsInfinity(rigid) ? 0 : rigid;
            u = (-b - Math.Sqrt(disc)) / (2 * a);
        }
        if (!(u > 0)) return 0;
        if (u >= v) return double.IsInfinity(rigid) ? 0 : rigid;
        return Math.Min(lengthM * u / (v - u), rigid);
    }

    /// <summary>Works out <see cref="PenetrationResult"/> for an impactor with a <see cref="ImpactorSpec.Penetrator"/>.</summary>
    public static PenetrationResult Penetrate(ImpactorSpec i, double energyJ, ImpactEffectOptions o)
    {
        var pen = i.Penetrator!;
        double rhoT = ImpactEffectConstants.TargetRockDensity;
        double path = TatePenetrationM(pen.LengthM, i.DensityKgM3, rhoT, i.SpeedMs, o.TargetResistancePa, o.PenetratorStrengthPa);
        double ldSpan = o.PenetratorFullLengthToDiameter - o.PenetratorSphereLengthToDiameter;
        double wLd = ldSpan > 0 ? Math.Clamp((pen.LengthToDiameter - o.PenetratorSphereLengthToDiameter) / ldSpan, 0, 1)
            : pen.LengthToDiameter >= o.PenetratorFullLengthToDiameter ? 1 : 0;
        double yawSpan = o.PenetratorYawNoneDeg - o.PenetratorYawFullDeg;
        double wYaw = yawSpan > 0 ? Math.Clamp((o.PenetratorYawNoneDeg - pen.YawDeg) / yawSpan, 0, 1) : pen.YawDeg <= o.PenetratorYawFullDeg ? 1 : 0;
        double w = wLd * wYaw;
        double weighted = w * path;
        double sinT = Math.Sin(Math.Clamp(i.AngleDeg, 1, 90) * Math.PI / 180);
        double depth = weighted * sinT;
        double sphereDepth = o.SphereCouplingDiameters * i.DiameterM;
        double coupling = Math.Max(sphereDepth, o.DepositionCentroidShare * depth);
        double w3 = Math.Cbrt(Math.Max(energyJ, 0) / o.TntJoulesPerKg);
        double lr = w3 > 0 ? coupling / w3 : 0, ls = w3 > 0 ? sphereDepth / w3 : 0;
        double crater = 1, seismic = 1, air = 1;
        if (lr > ls)
        {
            double gs = o.DepthOfBurstCraterCurve(ls), ss = o.SeismicCouplingCurve(ls), a = o.AirCouplingCurve(ls);
            crater = gs > 0 ? o.DepthOfBurstCraterCurve(lr) / gs : 1;
            seismic = ss > 0 ? o.SeismicCouplingCurve(lr) / ss : 1;
            air = a > 0 ? o.AirCouplingCurve(lr) / a : 1;
        }
        return new PenetrationResult(path, w, weighted, depth, coupling, sphereDepth, lr, ls, crater, seismic, air);
    }

    // ---------------------------------------------------------------- crater (Collins scaling, rock target, no water layer)
    /// <summary>Transient crater diameter (m) on a rock target: 1.161 (ρi/ρt)^(1/3) L^0.78 v^0.44 g^−0.22 sin^(1/3) θ.</summary>
    public static double CollinsTransientCraterDiameterM(ImpactorSpec i, double gravity = 9.81, double targetDensity = ImpactEffectConstants.TargetRockDensity)
    {
        double sinT = Math.Sin(Math.Clamp(i.AngleDeg, 1, 90) * Math.PI / 180);
        return ImpactEffectConstants.CraterCoefficient * Math.Cbrt(i.DensityKgM3 / targetDensity) * Math.Pow(i.DiameterM, 0.78)
               * Math.Pow(i.SpeedMs, 0.44) * Math.Pow(gravity, -0.22) * Math.Cbrt(sinT);
    }

    /// <summary>Final crater diameter (m) from a transient one: 1.25 D_tc (simple) or 1.17 D_tc^1.13 / D_c^0.13 (complex).</summary>
    public static double CollinsFinalCraterDiameterM(double transientDiameterM)
    {
        double simple = 1.25 * transientDiameterM;
        if (simple <= ImpactEffectConstants.ComplexCraterDiameterM) return simple;
        return 1.17 * Math.Pow(transientDiameterM, 1.13) / Math.Pow(ImpactEffectConstants.ComplexCraterDiameterM, 0.13);
    }

    /// <summary>
    /// Speed (m/s) left at the sea floor under <paramref name="waterDepthM"/> of water: v exp(−3 ρw C_D d / (2 ρi L sin θ)),
    /// Collins et al. (2005) eq. 65*. Before 17 Dec 2026 this used the atmospheric C_D = 2, which made the exponent 2.28× too large.
    /// </summary>
    /// <param name="dragCoefficient">Drag coefficient in water; default <see cref="ImpactEffectConstants.WaterDragCoefficient"/> (0.877).</param>
    public static double SeaFloorSpeed(ImpactorSpec i, double waterDepthM, double dragCoefficient = ImpactEffectConstants.WaterDragCoefficient)
    {
        double sinT = Math.Sin(Math.Clamp(i.AngleDeg, 1, 90) * Math.PI / 180);
        return i.SpeedMs * Math.Exp(-3 * ImpactEffectConstants.SeaWaterDensity * dragCoefficient * waterDepthM
                                    / (2 * i.DensityKgM3 * i.DiameterM * sinT));
    }

    // ---------------------------------------------------------------- airblast
    /// <summary>Peak overpressure (Pa) of the surface-burst airblast at distance r (m).</summary>
    /// <summary>
    /// Peak overpressure (Pa) at distance r (m). Without an air burst: the surface burst (<see cref="SurfaceBurstOverpressurePa"/>).
    /// With one: the larger of the surface burst of the ground energy and the air burst, ground zero taken at r too (the
    /// colony model uses each source's own distance).
    /// </summary>
    public double OverpressurePa(double r)
        => HasAirBurst ? Math.Max(SurfaceBurstOverpressurePa(r), AirBurstOverpressurePa(r)) : SurfaceBurstOverpressurePa(r);

    /// <summary>Peak overpressure (Pa) of the surface burst of the ground energy at distance r (m) from the impact point (Collins eq. 54).</summary>
    public double SurfaceBurstOverpressurePa(double r)
    {
        if (EnergyKt <= 0 || !(_cubeRootKt > 0)) return 0;
        double r1 = Math.Max(r, 1) / _cubeRootKt;
        const double px = ImpactEffectConstants.BlastPx, rx = ImpactEffectConstants.BlastRx;
        return px * rx / (4 * r1) * (1 + 3 * Math.Pow(rx / r1, ImpactEffectConstants.BlastExponent));
    }

    /// <summary>
    /// Peak overpressure (Pa) of the air burst at distance r (m) from ground zero (Collins eqs. 54–58): the exponential fit
    /// inside the regular reflection region, eq. 54 with r_x = 289 + 0.65 z_b1 in the Mach region. 0 without an air burst.
    /// </summary>
    public double AirBurstOverpressurePa(double r)
    {
        if (!(AirBurstEnergyJ > 0)) return 0;
        double r1 = Math.Max(r, 1) / _airCubeRootKt, z1 = AirBurstHeightM / _airCubeRootKt;
        const double lim = ImpactEffectConstants.MachLimitScaledHeightM;
        double rm1 = z1 >= lim ? double.PositiveInfinity : lim * z1 / (ImpactEffectConstants.MachDivisor * (lim - z1));
        if (r1 >= rm1)
        {
            double px = ImpactEffectConstants.BlastPx, rx = ImpactEffectConstants.MachRx0 + ImpactEffectConstants.MachRxPerHeight * z1;
            return px * rx / (4 * r1) * (1 + 3 * Math.Pow(rx / r1, ImpactEffectConstants.BlastExponent));
        }
        double p0 = ImpactEffectConstants.AirBurstP0Coefficient * Math.Pow(z1, ImpactEffectConstants.AirBurstP0Exponent);
        double beta = ImpactEffectConstants.AirBurstBetaCoefficient * Math.Pow(z1, ImpactEffectConstants.AirBurstBetaExponent);
        return p0 * Math.Exp(-beta * r1);
    }

    /// <summary>Peak wind speed (m/s) behind the blast front: (5p / 7P0) c0 / (1 + 6p / 7P0)^½.</summary>
    public double PeakWindMs(double r) => WindForOverpressure(OverpressurePa(r));

    /// <summary>Peak wind speed (m/s) behind a blast front of overpressure p (Pa), Collins eq. 59.</summary>
    public static double WindForOverpressure(double p)
    {
        double p0 = ImpactEffectConstants.AmbientPressurePa;
        return 5 * p / (7 * p0) * ImpactEffectConstants.SoundSpeedAir / Math.Sqrt(1 + 6 * p / (7 * p0));
    }

    // ---------------------------------------------------------------- thermal radiation
    /// <summary>
    /// Share of the fireball above the horizon at distance r on a sphere: f = (2/π)(δ − (h/R_f) sin δ), h = (1 − cos(r/R)) R,
    /// δ = arccos(h/R_f). 1 close in, 0 once the whole fireball is below the horizon.
    /// </summary>
    public double FireballVisibleFraction(double r)
    {
        double h = (1 - Math.Cos(r / PlanetRadiusM)) * PlanetRadiusM;
        if (h >= FireballRadiusM) return 0;
        double x = h / FireballRadiusM, delta = Math.Acos(x);
        return Math.Clamp(2 / Math.PI * (delta - x * Math.Sin(delta)), 0, 1);
    }

    /// <summary>Distance (m) beyond which the whole fireball is below the horizon.</summary>
    public double FireballHorizonM => PlanetRadiusM * Math.Acos(Math.Max(-1, 1 - FireballRadiusM / PlanetRadiusM));

    /// <summary>
    /// Thermal exposure (J/m²) at distance r as the damage thresholds see it. Without an air burst: the surface fireball,
    /// f η E / (2π r²) (<see cref="SurfaceThermalExposure"/>). With one: plus the air burst's heat (ground zero taken at r),
    /// scaled by (E_scale / E_air)^(1/6) so that it can be compared with thresholds scaled at <see cref="ThermalScaleEnergyJ"/>
    /// (Collins eq. 39 scaling applied to each source separately).
    /// </summary>
    public double ThermalExposure(double r)
        => HasAirBurst ? SurfaceThermalExposure(r) + _airThermalToEquivalent * AirBurstThermalExposure(r) : SurfaceThermalExposure(r);

    /// <summary>The air burst's heat as the thresholds see it (× (E_scale / E_air)^(1/6)), at distance r from ground zero.</summary>
    public double AirBurstThermalEquivalent(double r) => HasAirBurst ? _airThermalToEquivalent * AirBurstThermalExposure(r) : 0;

    /// <summary>
    /// Heat (J/m²) from the air burst at distance r (m) from ground zero: f η_air E_air / (4π D²), D = √(r² + h²) (at least the
    /// fireball radius), the point-source law for an explosion in the air ("verify": Glasstone &amp; Dolan, not in Collins
    /// et al., who give no thermal model for air bursts). f is the share of the fireball's disc above the horizon, with the
    /// centre at the burst height: x = (h_drop − h) / R_f, f = (δ − x sin δ) / π, δ = arccos x (1 when fully above).
    /// </summary>
    public double AirBurstThermalExposure(double r)
    {
        if (!(AirBurstEnergyJ > 0)) return 0;
        double drop = (1 - Math.Cos(r / PlanetRadiusM)) * PlanetRadiusM;
        double rf = AirBurstFireballRadiusM, x = (drop - AirBurstHeightM) / rf;
        if (x >= 1) return 0;
        double f = x <= -1 ? 1 : Math.Clamp((Math.Acos(x) - x * Math.Sqrt(1 - x * x)) / Math.PI, 0, 1);
        double d2 = Math.Max(r * r + AirBurstHeightM * AirBurstHeightM, rf * rf);
        return f * Options.AirBurstLuminousEfficiency * AirBurstEnergyJ / (4 * Math.PI * d2);
    }

    /// <summary>Thermal exposure (J/m²) of the surface fireball at distance r: f η E / (2π r²). Inside the fireball the value at its edge is used.</summary>
    public double SurfaceThermalExposure(double r)
    {
        if (!(AirCoupledEnergyJ > 0)) return 0;
        double rr = Math.Max(r, FireballRadiusM);
        return FireballVisibleFraction(r) * ImpactEffectConstants.LuminousEfficiency * AirCoupledEnergyJ / (2 * Math.PI * rr * rr);
    }

    /// <summary>A 1 Mt thermal threshold (J/m²) scaled to this impact's energy (× E_Mt^(1/6)).</summary>
    public double ScaledThermalThreshold(double threshold1Mt) => threshold1Mt * _thermalScale;

    // ---------------------------------------------------------------- seismic
    /// <summary>
    /// Effective seismic magnitude at distance r (m), Collins eq. 41a–c. Beyond 700 km the epicentral angle Δ = r / R (radians,
    /// R = <see cref="PlanetRadiusM"/>) is used; the published fits drop by 0.28 at 700 km (see
    /// <see cref="ImpactEffectConstants.SeismicFarOffset"/>).
    /// </summary>
    public double EffectiveMagnitude(double r)
    {
        double km = r / 1000, m = SeismicMagnitude;
        if (km < ImpactEffectConstants.SeismicNearLimitKm) return m - ImpactEffectConstants.SeismicNearSlopePerKm * km;
        if (km < ImpactEffectConstants.SeismicFarLimitKm) return m - ImpactEffectConstants.SeismicMidSlopePerKm * km - ImpactEffectConstants.SeismicMidOffset;
        return m - ImpactEffectConstants.SeismicFarLogSlope * Math.Log10(r / PlanetRadiusM) - ImpactEffectConstants.SeismicFarOffset;
    }

    /// <summary>Modified Mercalli intensity (1–12, continuous) at distance r.</summary>
    public double Mercalli(double r) => MercalliOf(EffectiveMagnitude(r));

    /// <summary>Effective magnitude → Mercalli intensity (piecewise linear through <see cref="ImpactEffectConstants.MercalliTable"/>).</summary>
    public static double MercalliOf(double magnitude)
    {
        var t = ImpactEffectConstants.MercalliTable;
        if (magnitude <= t[0].Magnitude) return t[0].Mercalli;
        for (int i = 1; i < t.Length; i++)
            if (magnitude <= t[i].Magnitude)
            {
                double f = (magnitude - t[i - 1].Magnitude) / (t[i].Magnitude - t[i - 1].Magnitude);
                return t[i - 1].Mercalli + f * (t[i].Mercalli - t[i - 1].Mercalli);
            }
        return t[^1].Mercalli;
    }

    /// <summary>Arrival time of the seismic shaking (s).</summary>
    public static double SeismicArrivalS(double r) => r / ImpactEffectConstants.SeismicSpeed;

    // ---------------------------------------------------------------- ejecta
    /// <summary>Ejecta deposit thickness (m) at r: A / r³, held at the rim value inside the transient crater radius.</summary>
    public double EjectaThicknessM(double r)
    {
        double rr = Math.Max(r, 0.5 * TransientCraterDiameterM);
        if (rr <= 0) return 0;
        return EjectaAmplitudeM4 / (rr * rr * rr);
    }

    // ---------------------------------------------------------------- radii
    /// <summary>Radii of the standard levels (useful to check against Collins et al. and for drawing rings).</summary>
    public ImpactEffectRadii Radii()
    {
        double Thermal(double oneMt) => RadiusWhere(r => ThermalExposure(r), ScaledThermalThreshold(oneMt));
        return new ImpactEffectRadii(
            FireballRadiusM, FireballHorizonM,
            RadiusWhere(OverpressurePa, ImpactEffectConstants.WindowsShatterPa),
            RadiusWhere(OverpressurePa, ImpactEffectConstants.BlastStrengthPa(StructureHardness.Light)),
            RadiusWhere(OverpressurePa, ImpactEffectConstants.BlastStrengthPa(StructureHardness.Medium)),
            RadiusWhere(OverpressurePa, ImpactEffectConstants.BlastStrengthPa(StructureHardness.Heavy)),
            Thermal(ImpactEffectConstants.ThirdDegreeBurn1Mt),
            Thermal(ImpactEffectConstants.SecondDegreeBurn1Mt),
            Thermal(ImpactEffectConstants.ClothingIgnites1Mt),
            Thermal(ImpactEffectConstants.PlywoodIgnites1Mt),
            RadiusWhere(Mercalli, 7),
            RadiusWhere(Mercalli, 9),
            RadiusWhere(EjectaThicknessM, 1),
            RadiusWhere(EjectaThicknessM, 0.1));
    }

    /// <summary>
    /// Largest distance (m, up to half the circumference) at which a quantity that falls with distance is still at least
    /// <paramref name="level"/>. Deterministic bisection; NaN if the level is not reached even at the impact point.
    /// </summary>
    public double RadiusWhere(Func<double, double> f, double level)
    {
        double lo = 1, hi = Math.PI * PlanetRadiusM;
        if (f(lo) < level) return double.NaN;
        if (f(hi) >= level) return hi;
        for (int i = 0; i < 100 && hi - lo > 0.5; i++)
        {
            double mid = 0.5 * (lo + hi);
            if (f(mid) >= level) lo = mid; else hi = mid;
        }
        return lo;
    }
}

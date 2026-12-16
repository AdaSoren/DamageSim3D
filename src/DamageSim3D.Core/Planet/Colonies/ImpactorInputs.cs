namespace DamageSim3D.Core.Planet;

/// <summary>
/// A body that releases part (or all) of its kinetic energy in the air before reaching the ground: a point release of
/// <see cref="EnergyFor"/> joules at <see cref="HeightM"/> above the ground. Give either <see cref="EnergyJ"/> or
/// <see cref="KineticFraction"/> (exactly one). What is not released in the air reaches the ground and makes a crater
/// (see <see cref="ImpactorSpec.GroundRemnant"/>); with all of it released in the air there is no crater.
/// Bad values throw <see cref="ArgumentOutOfRangeException"/> / <see cref="ArgumentException"/> (no clamping).
/// See docs/impactor-heading-airburst.md.
/// </summary>
public sealed record AirBurstSpec
{
    private readonly double _height;
    private readonly double? _energy, _fraction;

    /// <summary>Height of the burst above the ground (m), ≥ 0. 0 = released at ground level (still as an air burst).</summary>
    public double HeightM
    {
        get => _height;
        init => _height = double.IsFinite(value) && value >= 0 ? value
            : throw new ArgumentOutOfRangeException(nameof(HeightM), value, "air-burst height must be a finite number ≥ 0 m");
    }

    /// <summary>Energy released in the air (J), ≥ 0 and at most the impactor's kinetic energy. Null when <see cref="KineticFraction"/> is used.</summary>
    public double? EnergyJ
    {
        get => _energy;
        init => _energy = value is not { } v || (double.IsFinite(v) && v >= 0) ? value
            : throw new ArgumentOutOfRangeException(nameof(EnergyJ), value, "air-burst energy must be a finite number ≥ 0 J");
    }

    /// <summary>Share of the impactor's kinetic energy (½mv²) released in the air, 0–1. Null when <see cref="EnergyJ"/> is used.</summary>
    public double? KineticFraction
    {
        get => _fraction;
        init => _fraction = value is not { } v || (v >= 0 && v <= 1) ? value
            : throw new ArgumentOutOfRangeException(nameof(KineticFraction), value, "air-burst kinetic fraction must be between 0 and 1");
    }

    /// <summary>An air burst releasing <paramref name="energyJ"/> joules at <paramref name="heightM"/>.</summary>
    public static AirBurstSpec WithEnergy(double heightM, double energyJ) => new() { HeightM = heightM, EnergyJ = energyJ };

    /// <summary>An air burst releasing <paramref name="fraction"/> of the kinetic energy at <paramref name="heightM"/> (1 = no crater).</summary>
    public static AirBurstSpec WithFraction(double heightM, double fraction) => new() { HeightM = heightM, KineticFraction = fraction };

    /// <summary>
    /// The energy (J) released in the air for this impactor. Throws when neither or both of <see cref="EnergyJ"/> and
    /// <see cref="KineticFraction"/> are set, or when <see cref="EnergyJ"/> exceeds the kinetic energy.
    /// </summary>
    public double EnergyFor(ImpactorSpec impactor)
    {
        if (_energy.HasValue == _fraction.HasValue)
            throw new ArgumentException("an air burst needs exactly one of EnergyJ and KineticFraction");
        double ke = impactor.EnergyJ;
        if (_fraction is { } f) return f * ke;
        double e = _energy!.Value;
        if (e > ke)
            throw new ArgumentOutOfRangeException(nameof(EnergyJ), e, $"air-burst energy exceeds the impactor's kinetic energy ({ke:G4} J)");
        return e;
    }

    /// <summary>Share of the kinetic energy released in the air (0–1) for this impactor.</summary>
    public double FractionFor(ImpactorSpec impactor)
    {
        double ke = impactor.EnergyJ, e = EnergyFor(impactor);
        return _fraction ?? (ke > 0 ? e / ke : 1);
    }
}

/// <summary>
/// The tunable parts of the oblique-impact pattern and of the air burst that are this project's own choices (not from
/// Collins et al. 2005). Everything here can be changed by the caller: pass an instance to <see cref="ImpactEffects"/> or
/// <see cref="ColonyImpactContext.ClosedForm"/>. <see cref="Default"/> holds the values documented in
/// docs/impactor-heading-airburst.md.
/// </summary>
public sealed record ImpactEffectOptions
{
    public static readonly ImpactEffectOptions Default = new();

    // ---------------------------------------------------------------- oblique impacts (only used when ImpactorSpec.ComesFromDeg is set)
    /// <summary>
    /// Downrange stretch k of each mechanism's pattern: the asymmetry is a = k cos θ (θ = entry angle from the horizontal, so 0
    /// for a vertical impact), and a level reached at distance r₀ by the circular pattern is reached at
    /// r₀ (1 + a cos φ) / √(1 + a²/2) at angle φ from the downrange direction (the area inside every contour is unchanged).
    /// This project's choice ("verify"): ejecta are thrown preferentially downrange and missing up-range at low angles
    /// (laboratory experiments, Gault &amp; Wedekind 1978), and the vapour plume and its blast run downrange
    /// (Schultz 1996; Pierazzo &amp; Melosh 2000). The values are not fitted to data.
    /// </summary>
    public double EjectaDownrangeStretch { get; init; } = 0.6;
    /// <inheritdoc cref="EjectaDownrangeStretch"/>
    public double AirblastDownrangeStretch { get; init; } = 0.25;
    /// <inheritdoc cref="EjectaDownrangeStretch"/>
    public double ThermalDownrangeStretch { get; init; } = 0.25;
    /// <summary>Downrange stretch of the seismic shaking (0: shaking stays circular).</summary>
    public double SeismicDownrangeStretch { get; init; }
    /// <summary>Upper limit of the asymmetry a (must stay below 1 so the up-range reach stays positive).</summary>
    public double MaxAsymmetry { get; init; } = 0.9;

    // ---------------------------------------------------------------- air bursts (only used when ImpactorSpec.AirBurst is set)
    /// <summary>
    /// Share of the air-burst energy radiated as heat. Collins et al. give no thermal model for air bursts; the default
    /// re-uses their impact value 3e-3 ("verify": observed bolide light curves suggest a larger optical share, nuclear air
    /// bursts radiate about a third).
    /// </summary>
    public double AirBurstLuminousEfficiency { get; init; } = ImpactEffectConstants.LuminousEfficiency;
    /// <summary>Fireball radius of the air burst, R_f = c E^(1/3) (m, E in J); default Collins eq. 32 ("verify" for air bursts).</summary>
    public double AirBurstFireballCoefficient { get; init; } = ImpactEffectConstants.FireballCoefficient;
    /// <summary>
    /// True (default): an air burst on a body with a heading happens up-range of the impact point, at the point where the
    /// straight trajectory is at the burst height (ground zero h / tan θ up-range). False, or with no heading: ground zero
    /// is the impact point.
    /// </summary>
    public bool AirBurstUprangeOfImpactPoint { get; init; } = true;

    /// <summary>Asymmetry a = k cos θ (clamped to 0..<see cref="MaxAsymmetry"/>).</summary>
    public double Asymmetry(double stretch, double angleDeg)
        => angleDeg >= 90 ? 0 : Math.Clamp(stretch * Math.Cos(Math.Clamp(angleDeg, 0, 90) * Math.PI / 180), 0, MaxAsymmetry);

    /// <summary>The reach factor (1 + a cos φ) / √(1 + a²/2) at angle φ (degrees) from downrange.</summary>
    public static double Reach(double asymmetry, double angleFromDownrangeDeg)
        => (1 + asymmetry * Math.Cos(angleFromDownrangeDeg * Math.PI / 180)) / Math.Sqrt(1 + 0.5 * asymmetry * asymmetry);
}

/// <summary>Result of <see cref="AtmosphericEntry.Collins"/>: breakup and air-burst heights after Collins et al. (2005).</summary>
public sealed record EntryBreakup(
    // Yield strength used (Pa): the caller's, or eq. 9 from the density.
    double YieldStrengthPa,
    // I_f of eq. 12: ≥ 1 means the body reaches the ground intact.
    double IntactFactor,
    bool ReachesGroundIntact,
    // Breakup altitude z* (m, eq. 11); NaN when intact.
    double BreakupAltitudeM,
    // Air-burst altitude z_b (m, eq. 15) where the pancake reaches f_p L0; ≤ 0 when the swarm hits the ground first; NaN when intact.
    double AirBurstAltitudeM,
    // Speed at the breakup altitude (m/s, eq. 8).
    double SpeedAtBreakupMs,
    // Speed of the swarm at the air-burst altitude (m/s, eqs. 17 and 19); NaN when there is no air burst.
    double SpeedAtAirBurstMs)
{
    /// <summary>True when the body bursts above the ground (z_b &gt; 0).</summary>
    public bool BurstsInTheAir => !ReachesGroundIntact && AirBurstAltitudeM > 0;

    /// <summary>
    /// The air burst as Collins treat it: all the kinetic energy released at z_b (their Fig. 2a), or null when the body or
    /// its swarm reaches the ground. The caller may build its own <see cref="AirBurstSpec"/> instead.
    /// </summary>
    public AirBurstSpec? ToAirBurst() => BurstsInTheAir ? AirBurstSpec.WithFraction(AirBurstAltitudeM, 1) : null;
}

/// <summary>
/// Optional helper: where a body breaks up and bursts in the air, after the "pancake" model of Collins et al. (2005),
/// eqs. 8–19. Separate from the damage model: the caller may pass its own <see cref="AirBurstSpec"/> instead.
/// </summary>
public static class AtmosphericEntry
{
    /// <summary>Pancake factor f_p: the swarm has burst once it is this many times its original diameter (Collins: 7).</summary>
    public const double PancakeFactor = 7;
    /// <summary>Strength–density fit log10 Y = 2.107 + 0.0624 √ρ (Y in Pa, ρ in kg/m³; Collins eq. 9).</summary>
    public const double StrengthLogOffset = 2.107, StrengthLogSlope = 0.0624;
    /// <summary>Breakup altitude fit z* = −H (ln(Y / ρ0 v²) + 1.308 − 0.314 I_f − 1.303 √(1 − I_f)) (eq. 11).</summary>
    public const double BreakupA = 1.308, BreakupB = 0.314, BreakupC = 1.303;
    /// <summary>I_f = 4.07 C_D H Y / (ρ_i L0 v² sin θ) (eq. 12).</summary>
    public const double IntactCoefficient = 4.07;

    /// <summary>Collins eq. 9: yield strength (Pa) from the density (kg/m³). Established for 1,000–8,000 kg/m³.</summary>
    public static double YieldStrengthPa(double densityKgM3) => Math.Pow(10, StrengthLogOffset + StrengthLogSlope * Math.Sqrt(Math.Max(0, densityKgM3)));

    /// <summary>
    /// Breakup and air-burst altitudes for <paramref name="impactor"/> entering an exponential atmosphere. The speed is the
    /// speed at the top of the atmosphere; the angle is the entry angle from the horizontal.
    /// </summary>
    /// <param name="yieldStrengthPa">The body's strength; null = Collins eq. 9 from the density.</param>
    public static EntryBreakup Collins(ImpactorSpec impactor, double? yieldStrengthPa = null,
        double surfaceAirDensity = ImpactEffectConstants.SurfaceAirDensity, double scaleHeightM = ImpactEffectConstants.ScaleHeightM,
        double dragCoefficient = ImpactEffectConstants.DragCoefficient, double pancakeFactor = PancakeFactor)
    {
        double rhoI = impactor.DensityKgM3, l0 = impactor.DiameterM, v0 = impactor.SpeedMs, h = scaleHeightM, cd = dragCoefficient;
        double sinT = Math.Sin(Math.Clamp(impactor.AngleDeg, 1, 90) * Math.PI / 180);
        double y = yieldStrengthPa ?? YieldStrengthPa(rhoI);
        double rho(double z) => surfaceAirDensity * Math.Exp(-z / h);
        // Eq. 8: speed at altitude z while intact.
        double speed(double z) => v0 * Math.Exp(-3 * rho(z) * cd * h / (4 * rhoI * l0 * sinT));
        double iF = IntactCoefficient * cd * h * y / (rhoI * l0 * v0 * v0 * sinT);
        if (iF >= 1)
            return new EntryBreakup(y, iF, true, double.NaN, double.NaN, speed(0), double.NaN);
        double zs = -h * (Math.Log(y / (surfaceAirDensity * v0 * v0)) + BreakupA - BreakupB * iF - BreakupC * Math.Sqrt(1 - iF));
        double vs = speed(zs);
        // Eq. 16: dispersion length l = L0 sin θ √(ρ_i / (C_D ρ(z*))); eq. 15: z_b = z* − 2H ln(1 + (l / 2H) √(f_p² − 1)).
        double l = l0 * sinT * Math.Sqrt(rhoI / (cd * rho(zs)));
        double zb = zs - 2 * h * Math.Log(1 + l / (2 * h) * Math.Sqrt(pancakeFactor * pancakeFactor - 1));
        double vb = double.NaN;
        if (zb > 0)
        {
            // Eqs. 17 and 19 ("verify": the integral was read from a poorly extracted copy of the paper):
            // v(z_b) = v(z*) exp(−(3/4) C_D ρ(z*) / (ρ_i L0³ sin θ) · l L0² α (8(3 + α²) + 3α (l/H)(2 + α²)) / 24), α = √(f_p² − 1).
            double a = Math.Sqrt(pancakeFactor * pancakeFactor - 1);
            double integral = l * l0 * l0 / 24 * a * (8 * (3 + a * a) + 3 * a * (l / h) * (2 + a * a));
            vb = vs * Math.Exp(-0.75 * cd * rho(zs) / (rhoI * l0 * l0 * l0 * sinT) * integral);
        }
        return new EntryBreakup(y, iF, false, zs, zb, vs, vb);
    }
}

/// <summary>Compass helpers for headings (degrees clockwise from north).</summary>
public static class Compass
{
    /// <summary>Angle in [0, 360).</summary>
    public static double Normalize(double deg)
    {
        double d = deg % 360;
        if (d < 0) d += 360;
        return d;
    }

    /// <summary>Smallest angle (0–180°) between two compass directions.</summary>
    public static double Difference(double a, double b)
    {
        double d = Math.Abs(Normalize(a) - Normalize(b));
        return d > 180 ? 360 - d : d;
    }

    /// <summary>(east, north) unit vector of a compass direction; exact at multiples of 90°.</summary>
    public static (double East, double North) Unit(double deg)
    {
        double d = Normalize(deg);
        if (d == 0) return (0, 1);
        if (d == 90) return (1, 0);
        if (d == 180) return (0, -1);
        if (d == 270) return (-1, 0);
        double r = d * Math.PI / 180;
        return (Math.Sin(r), Math.Cos(r));
    }
}

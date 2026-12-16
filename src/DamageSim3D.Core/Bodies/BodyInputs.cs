namespace DamageSim3D.Core.Bodies;

/// <summary>A plain double-precision 3-vector in the body frame (m, m/s, kg·m/s, rad/s depending on use).</summary>
public readonly record struct BodyVector(double X, double Y, double Z)
{
    public static readonly BodyVector Zero = new(0, 0, 0);
    public static readonly BodyVector UnitX = new(1, 0, 0);

    public double Length => Math.Sqrt(X * X + Y * Y + Z * Z);
    public BodyVector Normalized() { double l = Length; return l > 0 ? new(X / l, Y / l, Z / l) : Zero; }
    public static BodyVector operator +(BodyVector a, BodyVector b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static BodyVector operator -(BodyVector a, BodyVector b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static BodyVector operator -(BodyVector a) => new(-a.X, -a.Y, -a.Z);
    public static BodyVector operator *(BodyVector a, double s) => new(a.X * s, a.Y * s, a.Z * s);
    public static BodyVector operator *(double s, BodyVector a) => new(a.X * s, a.Y * s, a.Z * s);
    public static double Dot(BodyVector a, BodyVector b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
    public static BodyVector Cross(BodyVector a, BodyVector b) => new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
    public bool IsFinite => double.IsFinite(X) && double.IsFinite(Y) && double.IsFinite(Z);
}

/// <summary>How a small body holds together (changes only how the outcome is named; see <see cref="AsteroidHitOutcome"/>).</summary>
public enum BodyStructure
{
    /// <summary>A coherent body with tensile strength: a hit above its shattering energy turns it into a rubble pile.</summary>
    Monolith,
    /// <summary>A gravitational aggregate (already shattered): only cratering or disruption.</summary>
    RubblePile,
}

/// <summary>
/// Point-source crater and ejecta scaling constants of the target, after Housen &amp; Holsapple (2011), "Ejecta from impact
/// craters", Icarus 211, Table 3 (checked against the paper, 17 Dec 2026). μ and ν are the coupling exponents, K (k in the paper) sets the
/// ejecta mass, C1 the ejecta speed, H1 the crater size in the gravity regime and H2 in the strength regime; ejecta leave
/// between N1 × the impactor radius and N2 × the crater radius, and P shapes the speed drop near the rim. Table 3 gives n2
/// separately for the two regimes: <see cref="N2"/> is the gravity-regime value (n2,G) and <see cref="N2Strength"/> the
/// strength-regime one (n2,S); where the table leaves one out, the other regime's value is borrowed (noted on each set).
/// <see cref="FromPorosity"/> picks one of three documented sets; any caller set can be passed on <see cref="BodySpec.Scaling"/>.
/// Bad values throw <see cref="ArgumentOutOfRangeException"/> when used.
/// </summary>
public sealed record EjectaScaling(double Mu, double Nu, double K, double C1, double H1, double H2, double N1, double N2, double P)
{
    /// <summary>
    /// n2 in the strength regime (n2,S of Housen &amp; Holsapple 2011 Table 3): ejecta reach this × the crater radius.
    /// NaN (default) = use <see cref="N2"/> in both regimes, as before this option existed.
    /// </summary>
    public double N2Strength { get; init; } = double.NaN;

    /// <summary>n2 used for a crater of the given regime: <see cref="N2Strength"/> in the strength regime when it is set, else <see cref="N2"/>.</summary>
    public double N2For(bool strengthRegime) => strengthRegime && double.IsFinite(N2Strength) ? N2Strength : N2;

    /// <summary>
    /// Non-porous rock (H&amp;H 2011 Table 3, curve C2, rock, porosity ≈ 0): μ 0.55, ν 0.4, k 0.3, C1 1.5, H2 1.1, n1 1.2,
    /// n2,G 1.5, n2,S 1, p 0.5. H1 is not given for rock; the water value of curve C1 (0.68) is borrowed.
    /// </summary>
    public static readonly EjectaScaling NonPorous = new(0.55, 0.4, 0.3, 1.5, 0.68, 1.1, 1.2, 1.5, 0.5) { N2Strength = 1.0 };
    /// <summary>
    /// Granular, moderately porous target (H&amp;H 2011 Table 3, curves C4 and C5, sand, 35 ± 5 %): μ 0.41, ν 0.4, k 0.3,
    /// C1 0.55, H1 0.59, n1 1.2, n2,G 1.3, p 0.3. H2 and n2,S are not given for sand; H2 0.4 is borrowed from curve C7
    /// (sand/fly ash, 45 %) and n2,G 1.3 is used in the strength regime too.
    /// </summary>
    public static readonly EjectaScaling Granular = new(0.41, 0.4, 0.3, 0.55, 0.59, 0.4, 1.2, 1.3, 0.3);
    /// <summary>
    /// Highly porous target (H&amp;H 2011 Table 3, curve C8, perlite/sand, 60 %): μ 0.35, ν 0.4, k 0.32, C1 0.6, H2 0.81,
    /// n1 1.2, n2,S 1, p 0.2. H1 and n2,G are not given; H1 0.59 and n2,G 1.3 are borrowed from sand (curves C4, C5).
    /// </summary>
    public static readonly EjectaScaling HighlyPorous = new(0.35, 0.4, 0.32, 0.6, 0.59, 0.81, 1.2, 1.3, 0.2) { N2Strength = 1.0 };

    /// <summary>Porosity below which <see cref="FromPorosity"/> gives <see cref="NonPorous"/> (default band edge, this project's choice).</summary>
    public const double GranularFromPorosity = 0.2;
    /// <summary>Porosity from which <see cref="FromPorosity"/> gives <see cref="HighlyPorous"/>.</summary>
    public const double HighlyPorousFromPorosity = 0.45;

    /// <summary>The default set for a porosity (0–1): <see cref="NonPorous"/> below 0.2, <see cref="Granular"/> to 0.45, else <see cref="HighlyPorous"/>.</summary>
    public static EjectaScaling FromPorosity(double porosity)
        => porosity < GranularFromPorosity ? NonPorous : porosity < HighlyPorousFromPorosity ? Granular : HighlyPorous;

    internal void Validate()
    {
        static void Pos(double v, string n) { if (!(double.IsFinite(v) && v > 0)) throw new ArgumentOutOfRangeException(n, v, $"{n} must be a finite number > 0"); }
        if (!(Mu > 0 && Mu < 1)) throw new ArgumentOutOfRangeException(nameof(Mu), Mu, "μ must be between 0 and 1");
        if (!(Nu >= 0 && Nu < 1)) throw new ArgumentOutOfRangeException(nameof(Nu), Nu, "ν must be between 0 and 1");
        Pos(K, nameof(K)); Pos(C1, nameof(C1)); Pos(H1, nameof(H1)); Pos(H2, nameof(H2)); Pos(N1, nameof(N1)); Pos(N2, nameof(N2));
        if (!double.IsNaN(N2Strength)) Pos(N2Strength, nameof(N2Strength));
        if (!(P >= 0 && double.IsFinite(P))) throw new ArgumentOutOfRangeException(nameof(P), P, "p must be a finite number ≥ 0");
    }
}

/// <summary>
/// Catastrophic-disruption threshold law Q*_D(R) = Qs (R / 1 cm)^a + B (ρ / 1000 kg m⁻³) (R / 1 cm)^b (J/kg), the form of
/// Benz &amp; Asphaug (1999). The first term is the strength regime (also the shattering threshold Q*_S of a monolith), the
/// second the gravity regime. Default: their basalt at 3 km/s (Q0 = 3.5e7 erg/g, a = −0.38, B = 0.3 erg cm³ g⁻², b = 1.36),
/// converted to J/kg (checked against Table 3 of the paper, arXiv:astro-ph/9907117, 17 Dec 2026). Pass any other law on <see cref="AsteroidHitOptions.Disruption"/>, or a fixed
/// value on <see cref="BodySpec.CatastrophicDisruptionJPerKg"/>.
/// </summary>
public sealed record DisruptionLaw(double StrengthCoefficientJPerKg, double StrengthExponent, double GravityCoefficientJPerKg, double GravityExponent)
{
    /// <summary>Benz &amp; Asphaug (1999) basalt, 3 km/s (Table 3: Q0 3.5e7 erg/g, B 0.3 erg cm³/g², a −0.38, b 1.36).</summary>
    public static readonly DisruptionLaw BenzAsphaugBasalt3Kms = new(3.5e3, -0.38, 0.3e-4, 1.36);

    /// <summary>Strength term (J/kg): the energy that shatters a monolith of this radius (Q*_S).</summary>
    public double StrengthTerm(double radiusM) => StrengthCoefficientJPerKg * Math.Pow(radiusM * 100, StrengthExponent);
    /// <summary>Gravity term (J/kg) for a body of this radius and bulk density.</summary>
    public double GravityTerm(double radiusM, double densityKgM3) => GravityCoefficientJPerKg * densityKgM3 / 1000 * Math.Pow(radiusM * 100, GravityExponent);
    /// <summary>Q*_D (J/kg): strength term + gravity term.</summary>
    public double QStarD(double radiusM, double densityKgM3) => StrengthTerm(radiusM) + GravityTerm(radiusM, densityKgM3);
}

/// <summary>
/// A small body (asteroid, moonlet, comet nucleus) as the hit scene sees it: a triaxial ellipsoid with semi-axes
/// <see cref="SemiAxisXM"/>, <see cref="SemiAxisYM"/>, <see cref="SemiAxisZM"/> along the body frame's axes, its bulk density,
/// porosity and strength. Every number comes from the caller; there are no built-in materials. Bad values throw
/// <see cref="ArgumentOutOfRangeException"/> when the spec is built. See docs/body-scenes.md.
/// </summary>
public sealed record BodySpec
{
    private readonly double _a, _b, _c, _rho, _phi, _y;
    private readonly double? _qd;

    /// <summary>A sphere of <paramref name="radiusM"/>.</summary>
    public BodySpec(double radiusM, double bulkDensityKgM3, double porosity, double strengthPa, BodyStructure structure)
        : this(radiusM, radiusM, radiusM, bulkDensityKgM3, porosity, strengthPa, structure) { }

    /// <summary>A triaxial ellipsoid with semi-axes along x, y and z (m).</summary>
    public BodySpec(double semiAxisXM, double semiAxisYM, double semiAxisZM, double bulkDensityKgM3, double porosity, double strengthPa, BodyStructure structure)
    {
        SemiAxisXM = semiAxisXM; SemiAxisYM = semiAxisYM; SemiAxisZM = semiAxisZM;
        BulkDensityKgM3 = bulkDensityKgM3; Porosity = porosity; StrengthPa = strengthPa; Structure = structure;
    }

    private static double PositiveFinite(double v, string name, string unit)
        => double.IsFinite(v) && v > 0 ? v : throw new ArgumentOutOfRangeException(name, v, $"{name} must be a finite number > 0 {unit}");

    /// <summary>Semi-axis along x (m), finite and &gt; 0.</summary>
    public double SemiAxisXM { get => _a; init => _a = PositiveFinite(value, nameof(SemiAxisXM), "m"); }
    /// <summary>Semi-axis along y (m), finite and &gt; 0.</summary>
    public double SemiAxisYM { get => _b; init => _b = PositiveFinite(value, nameof(SemiAxisYM), "m"); }
    /// <summary>Semi-axis along z (m), finite and &gt; 0.</summary>
    public double SemiAxisZM { get => _c; init => _c = PositiveFinite(value, nameof(SemiAxisZM), "m"); }
    /// <summary>Bulk density (kg/m³, pores included), finite and &gt; 0.</summary>
    public double BulkDensityKgM3 { get => _rho; init => _rho = PositiveFinite(value, nameof(BulkDensityKgM3), "kg/m³"); }

    /// <summary>Bulk porosity 0 ≤ φ &lt; 1. Picks the default <see cref="EjectaScaling"/> (<see cref="EjectaScaling.FromPorosity"/>).</summary>
    public double Porosity
    {
        get => _phi;
        init => _phi = value >= 0 && value < 1 ? value : throw new ArgumentOutOfRangeException(nameof(Porosity), value, "porosity must be ≥ 0 and < 1");
    }

    /// <summary>
    /// Crater strength Y (Pa, ≥ 0): the cohesion that resists cratering (a rubble pile: a few Pa to kPa; weak rock: about
    /// 1 MPa; hard rock: tens of MPa). 0 = strengthless (gravity-regime craters only).
    /// </summary>
    public double StrengthPa
    {
        get => _y;
        init => _y = double.IsFinite(value) && value >= 0 ? value : throw new ArgumentOutOfRangeException(nameof(StrengthPa), value, "strength must be a finite number ≥ 0 Pa");
    }

    public BodyStructure Structure { get; init; }

    /// <summary>Crater and ejecta scaling of this target; null = <see cref="EjectaScaling.FromPorosity"/>(<see cref="Porosity"/>).</summary>
    public EjectaScaling? Scaling { get; init; }

    /// <summary>Fixed catastrophic-disruption threshold Q*_D (J/kg, &gt; 0); null = <see cref="AsteroidHitOptions.Disruption"/> law.</summary>
    public double? CatastrophicDisruptionJPerKg
    {
        get => _qd;
        init => _qd = value is not { } v || (double.IsFinite(v) && v > 0) ? value
            : throw new ArgumentOutOfRangeException(nameof(CatastrophicDisruptionJPerKg), value, "Q*_D must be a finite number > 0 J/kg");
    }

    public double VolumeM3 => 4.0 / 3.0 * Math.PI * _a * _b * _c;
    public double MassKg => _rho * VolumeM3;
    /// <summary>Radius (m) of the sphere of the same volume, (abc)^(1/3): the size used by the disruption law.</summary>
    public double EquivalentRadiusM => Math.Cbrt(_a * _b * _c);
    /// <summary>The scaling in use.</summary>
    public EjectaScaling EffectiveScaling => Scaling ?? EjectaScaling.FromPorosity(_phi);

    /// <summary>Point on the surface in the direction <paramref name="direction"/> from the centre (need not be normalised).</summary>
    public BodyVector SurfacePoint(BodyVector direction)
    {
        var u = direction.Normalized();
        double s = u.X * u.X / (_a * _a) + u.Y * u.Y / (_b * _b) + u.Z * u.Z / (_c * _c);
        return u * (1 / Math.Sqrt(s));
    }

    /// <summary>Outward unit normal at a surface point.</summary>
    public BodyVector NormalAt(BodyVector surfacePoint)
        => new BodyVector(surfacePoint.X / (_a * _a), surfacePoint.Y / (_b * _b), surfacePoint.Z / (_c * _c)).Normalized();

    /// <summary>Principal moments of inertia (kg m²) about x, y and z: M (b² + c²) / 5 and so on.</summary>
    public BodyVector PrincipalMoments
    {
        get { double m = MassKg / 5; return new(m * (_b * _b + _c * _c), m * (_a * _a + _c * _c), m * (_a * _a + _b * _b)); }
    }
}

/// <summary>Kind of explosive on a <see cref="BodyHitSpec"/>.</summary>
public enum ExplosiveKind
{
    /// <summary>Chemical high explosive: at a stand-off only its detonation products reach the body.</summary>
    Chemical,
    /// <summary>Nuclear: at a stand-off its X-rays and neutrons heat and blow off a surface layer.</summary>
    Nuclear,
}

/// <summary>
/// One weapon hit on a small body: a kinetic impactor, an explosive (chemical or nuclear) at a height above the surface,
/// at contact or buried, or both (a missile: a body that hits and a warhead that goes off). Geometry is in the body frame:
/// <see cref="SurfaceDirection"/> points from the body centre to the hit point; <see cref="TravelDirection"/> is where the
/// impactor travels (default: straight down onto the surface at the hit point). Build with <see cref="Kinetic"/>,
/// <see cref="Nuclear"/>, <see cref="Chemical"/> or <see cref="Missile"/>, then use <c>with</c> to set the geometry. Bad
/// values throw <see cref="ArgumentOutOfRangeException"/> when built (or <see cref="ArgumentException"/> when resolved).
/// </summary>
public sealed record BodyHitSpec
{
    private readonly double _m, _v, _rhoI, _yield, _height;
    private readonly double? _chargeMass;
    private readonly BodyVector _surf = BodyVector.UnitX;
    private readonly BodyVector? _travel;

    /// <summary>Impactor mass (kg, ≥ 0; 0 = no kinetic part).</summary>
    public double ImpactorMassKg
    {
        get => _m;
        init => _m = double.IsFinite(value) && value >= 0 ? value : throw new ArgumentOutOfRangeException(nameof(ImpactorMassKg), value, "impactor mass must be a finite number ≥ 0 kg");
    }
    /// <summary>Impactor speed relative to the body (m/s, ≥ 0).</summary>
    public double ImpactorSpeedMs
    {
        get => _v;
        init => _v = double.IsFinite(value) && value >= 0 ? value : throw new ArgumentOutOfRangeException(nameof(ImpactorSpeedMs), value, "impactor speed must be a finite number ≥ 0 m/s");
    }
    /// <summary>Impactor bulk density (kg/m³, &gt; 0 when there is a kinetic part). Sets its radius as a sphere.</summary>
    public double ImpactorDensityKgM3
    {
        get => _rhoI;
        init => _rhoI = double.IsFinite(value) && value >= 0 ? value : throw new ArgumentOutOfRangeException(nameof(ImpactorDensityKgM3), value, "impactor density must be a finite number ≥ 0 kg/m³");
    }

    /// <summary>Explosive yield (J, ≥ 0; 0 = no explosive). 1 kt = 4.184e12 J.</summary>
    public double ExplosiveYieldJ
    {
        get => _yield;
        init => _yield = double.IsFinite(value) && value >= 0 ? value : throw new ArgumentOutOfRangeException(nameof(ExplosiveYieldJ), value, "yield must be a finite number ≥ 0 J");
    }
    public ExplosiveKind Explosive { get; init; } = ExplosiveKind.Chemical;

    /// <summary>
    /// Burst height above the surface along the local normal (m): &gt; 0 a stand-off burst, 0 at contact, &lt; 0 buried at
    /// −height. For a missile (<see cref="ImpactorMassKg"/> &gt; 0) only 0 or below: use <see cref="BurstDepthM"/>.
    /// </summary>
    public double BurstHeightM
    {
        get => _height;
        init => _height = double.IsFinite(value) ? value : throw new ArgumentOutOfRangeException(nameof(BurstHeightM), value, "burst height must be finite");
    }

    /// <summary>Burst depth (m, ≥ 0) below the surface: the same as <see cref="BurstHeightM"/> = −depth.</summary>
    public double BurstDepthM
    {
        get => Math.Max(0, -_height);
        init => _height = double.IsFinite(value) && value >= 0 ? -value : throw new ArgumentOutOfRangeException(nameof(BurstDepthM), value, "burst depth must be a finite number ≥ 0 m");
    }

    /// <summary>Chemical charge mass (kg) for a stand-off burst's products; null = yield / <see cref="AsteroidHitOptions.TntJoulesPerKg"/>.</summary>
    public double? ChargeMassKg
    {
        get => _chargeMass;
        init => _chargeMass = value is not { } v || (double.IsFinite(v) && v > 0) ? value : throw new ArgumentOutOfRangeException(nameof(ChargeMassKg), value, "charge mass must be a finite number > 0 kg");
    }

    /// <summary>Direction from the body centre to the hit point (body frame; any non-zero length). Default +x.</summary>
    public BodyVector SurfaceDirection
    {
        get => _surf;
        init => _surf = value.IsFinite && value.Length > 0 ? value : throw new ArgumentOutOfRangeException(nameof(SurfaceDirection), value, "surface direction must be a finite non-zero vector");
    }

    /// <summary>
    /// Direction the impactor travels (body frame; any non-zero length). Null (default) = straight into the surface at the hit
    /// point (against the local normal). Must point into the surface (a component against the normal).
    /// </summary>
    public BodyVector? TravelDirection
    {
        get => _travel;
        init => _travel = value is not { } v || (v.IsFinite && v.Length > 0) ? value : throw new ArgumentOutOfRangeException(nameof(TravelDirection), value, "travel direction must be a finite non-zero vector");
    }

    public bool HasKinetic => _m > 0 && _v > 0;
    public bool HasExplosive => _yield > 0;

    /// <summary>A kinetic impactor (no explosive).</summary>
    public static BodyHitSpec Kinetic(double massKg, double speedMs, double densityKgM3)
        => new() { ImpactorMassKg = massKg, ImpactorSpeedMs = speedMs, ImpactorDensityKgM3 = densityKgM3 };

    /// <summary>A nuclear burst of <paramref name="yieldKt"/> kt at <paramref name="heightM"/> (&gt; 0 stand-off, 0 contact, &lt; 0 buried).</summary>
    public static BodyHitSpec Nuclear(double yieldKt, double heightM)
        => new() { ExplosiveYieldJ = KtToJ(yieldKt), Explosive = ExplosiveKind.Nuclear, BurstHeightM = heightM };

    /// <summary>A chemical charge of <paramref name="kgTnt"/> kg TNT at <paramref name="heightM"/>.</summary>
    public static BodyHitSpec Chemical(double kgTnt, double heightM, double tntJoulesPerKg = AsteroidHitOptions.DefaultTntJoulesPerKg)
        => new() { ExplosiveYieldJ = KgToJ(kgTnt, tntJoulesPerKg), Explosive = ExplosiveKind.Chemical, BurstHeightM = heightM, ChargeMassKg = kgTnt > 0 ? kgTnt : null };

    /// <summary>
    /// A missile: a body of <paramref name="massKg"/> hitting at <paramref name="speedMs"/>, and a warhead of
    /// <paramref name="warheadKgTnt"/> kg TNT going off at contact or <paramref name="burstDepthM"/> under the surface.
    /// For a nuclear warhead use <c>with { Explosive = ExplosiveKind.Nuclear, ExplosiveYieldJ = ... }</c>.
    /// </summary>
    public static BodyHitSpec Missile(double massKg, double speedMs, double densityKgM3, double warheadKgTnt, double burstDepthM = 0,
        double tntJoulesPerKg = AsteroidHitOptions.DefaultTntJoulesPerKg)
        => Kinetic(massKg, speedMs, densityKgM3) with { ExplosiveYieldJ = KgToJ(warheadKgTnt, tntJoulesPerKg), BurstDepthM = burstDepthM };

    private static double KtToJ(double kt)
        => double.IsFinite(kt) && kt > 0 ? kt * 4.184e12 : throw new ArgumentOutOfRangeException(nameof(kt), kt, "yield must be a finite number > 0 kt");
    private static double KgToJ(double kg, double jPerKg)
        => double.IsFinite(kg) && kg >= 0 ? kg * jPerKg : throw new ArgumentOutOfRangeException(nameof(kg), kg, "charge must be a finite number ≥ 0 kg TNT");
}

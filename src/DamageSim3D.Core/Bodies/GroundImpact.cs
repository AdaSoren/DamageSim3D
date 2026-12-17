using DamageSim3D.Core.Planet;

namespace DamageSim3D.Core.Bodies;

/// <summary>
/// The ground a body hits (scene 2): its rock density, the planet's gravity and radius, the simple-to-complex crater
/// transition and an optional water layer. Every value comes from the caller (no built-in materials);
/// <see cref="EarthLike"/> fills in the Earth's gravity, radius and transition for a rock density the caller gives.
/// Bad values throw <see cref="ArgumentOutOfRangeException"/> when built.
/// </summary>
public sealed record GroundTargetSpec
{
    private readonly double _rho, _g = 9.81, _r = 6_371_000, _dc = 3_200, _water;

    /// <param name="densityKgM3">Target rock density (kg/m³), finite and &gt; 0.</param>
    public GroundTargetSpec(double densityKgM3) { DensityKgM3 = densityKgM3; }

    private static double Pos(double v, string n) => double.IsFinite(v) && v > 0 ? v : throw new ArgumentOutOfRangeException(n, v, $"{n} must be a finite number > 0");

    public double DensityKgM3 { get => _rho; init => _rho = Pos(value, nameof(DensityKgM3)); }
    /// <summary>Surface gravity (m/s²); default 9.81.</summary>
    public double GravityMs2 { get => _g; init => _g = Pos(value, nameof(GravityMs2)); }
    /// <summary>Planet radius (m); default 6,371 km. Used for the curvature terms of the effects.</summary>
    public double PlanetRadiusM { get => _r; init => _r = Pos(value, nameof(PlanetRadiusM)); }
    /// <summary>
    /// Final-crater diameter (m) where simple craters give way to complex ones; default 3,200 m (the Earth, Collins et al.).
    /// It scales roughly as 1/g on other bodies ("verify").
    /// </summary>
    public double SimpleToComplexDiameterM { get => _dc; init => _dc = Pos(value, nameof(SimpleToComplexDiameterM)); }
    /// <summary>Water depth over the rock (m, ≥ 0; default 0). The impactor is slowed by drag through it (Collins et al.).</summary>
    public double WaterDepthM
    {
        get => _water;
        init => _water = double.IsFinite(value) && value >= 0 ? value : throw new ArgumentOutOfRangeException(nameof(WaterDepthM), value, "water depth must be a finite number ≥ 0 m");
    }

    /// <summary>Earth gravity, radius and crater transition, with the caller's rock density (2,500 kg/m³ is what the colony model uses).</summary>
    public static GroundTargetSpec EarthLike(double densityKgM3) => new(densityKgM3);
}

/// <summary>
/// The numbers of the crater model that are fits or this project's choices (scene 2). Defaults: Collins, Melosh &amp; Marcus
/// (2005) for the crater, rim, breccia lens and melt; the rest flagged "verify". Pass your own with <c>with { ... }</c>.
/// </summary>
public sealed record GroundImpactOptions
{
    public static readonly GroundImpactOptions Default = new();

    /// <summary>Simple final crater: D_fr = this × D_tc (Collins: 1.25).</summary>
    public double SimpleFinalFactor { get; init; } = 1.25;
    /// <summary>Complex final crater: D_fr = c D_tc^p / D_c^(p − 1) (Collins: c = 1.17, p = 1.13).</summary>
    public double ComplexFinalCoefficient { get; init; } = 1.17;
    /// <inheritdoc cref="ComplexFinalCoefficient"/>
    public double ComplexFinalExponent { get; init; } = 1.13;
    /// <summary>Rim height h = this × D_tc⁴ / D_fr³ (Collins: 0.07; the ejecta law gives 8/112 = 0.0714 at the rim).</summary>
    public double RimHeightCoefficient { get; init; } = 0.07;
    /// <summary>Breccia lens volume V_br = this × D_fr³ (Collins: 0.032).</summary>
    public double BrecciaVolumeCoefficient { get; init; } = 0.032;
    /// <summary>Breccia lens thickness t_br = this × V_br (d_tc + h) / (d_tc D_fr²) (Collins: 2.8).</summary>
    public double BrecciaThicknessCoefficient { get; init; } = 2.8;
    /// <summary>Complex final depth d = c (D_fr / 1 km)^p km (Collins et al. 2005, Earth fit: d_fr = 0.4 D_fr^0.3).</summary>
    public double ComplexDepthCoefficientKm { get; init; } = 0.4;
    /// <inheritdoc cref="ComplexDepthCoefficientKm"/>
    public double ComplexDepthExponent { get; init; } = 0.3;
    /// <summary>Impact melt volume V_m = this × E sin θ (m³, E in J; Collins et al. 2005, eq. for V_m = 8.9e-12 E sin θ, for rock; "verify" for other targets).</summary>
    public double MeltVolumePerJoule { get; init; } = 8.9e-12;
    /// <summary>
    /// Radius of the flat floor of a complex crater, and of the melt lens of a simple one, as a share of the final radius
    /// (default 0.5, "verify": drawn shape only).
    /// </summary>
    public double FloorRadiusFraction { get; init; } = 0.5;
    /// <summary>Fallback breccia over a complex crater's floor, as a share of its final depth (default 0.1, "verify": drawn shape only).</summary>
    public double ComplexFallbackDepthFraction { get; init; } = 0.1;
    /// <summary>Continuous ejecta blanket edge, in final-crater radii from the centre (default 2: Collins et al. 2005 take ranges under two crater radii as the continuous ejecta blanket, citing Melosh 1989, p. 90).</summary>
    public double ContinuousBlanketRadii { get; init; } = 2;
    /// <summary>Depth of the fractured rock under the crater floor, in transient depths (default 1, "verify": drawn shape only).</summary>
    public double FractureDepthFactor { get; init; } = 1;
    /// <summary>Options passed to <see cref="ImpactEffects"/> (heading, air burst, rod and validity choices); null = their defaults.</summary>
    public ImpactEffectOptions? EffectOptions { get; init; }

    // ---------------------------------------------------------------- water layer (Collins et al. 2005 and the program's tsunami notes)
    /// <summary>Drag coefficient in the water: v_floor = v exp(−3 ρw C_D d / (2 ρi L sin θ)). Default 0.877 (Collins et al. 2005, eq. 65*).</summary>
    public double WaterDragCoefficient { get; init; } = ImpactEffectConstants.WaterDragCoefficient;
    /// <summary>Scaling constant of the transient crater in the water (default 1.365, in place of 1.161; Collins et al. 2005, "Effect of a water layer").</summary>
    public double WaterCraterCoefficient { get; init; } = ImpactEffectConstants.WaterCraterCoefficient;
    /// <summary>Density of the water (kg/m³, default 1,000): the target density of the water crater.</summary>
    public double WaterDensityKgM3 { get; init; } = ImpactEffectConstants.SeaWaterDensity;
    /// <summary>Maximum rim-wave amplitude = transient water crater diameter / this (default 14.1: the rim height D_tc/14.1), capped at the water depth.</summary>
    public double RimWaveDiameterDivisor { get; init; } = 14.1;
    /// <summary>Distance of the rim-wave maximum, in transient water crater diameters (default 0.75 = 3 D_tc / 4).</summary>
    public double RimWavePeakDiameters { get; init; } = 0.75;
    /// <summary>Collapse waves form only when the water is deeper than this × the impactor diameter (default 2).</summary>
    public double CollapseWaveDepthDiameters { get; init; } = 2;
    /// <summary>Largest collapse-wave amplitude = this × min(water crater depth, water depth) (default 0.06), at 2.5 water-crater diameters.</summary>
    public double CollapseWaveAmplitudeFactor { get; init; } = 0.06;

    internal void Validate()
    {
        static void Pos(double v, string n) { if (!(double.IsFinite(v) && v > 0)) throw new ArgumentOutOfRangeException(n, v, $"{n} must be a finite number > 0"); }
        Pos(SimpleFinalFactor, nameof(SimpleFinalFactor)); Pos(ComplexFinalCoefficient, nameof(ComplexFinalCoefficient)); Pos(ComplexFinalExponent, nameof(ComplexFinalExponent));
        Pos(RimHeightCoefficient, nameof(RimHeightCoefficient)); Pos(BrecciaVolumeCoefficient, nameof(BrecciaVolumeCoefficient)); Pos(BrecciaThicknessCoefficient, nameof(BrecciaThicknessCoefficient));
        Pos(ComplexDepthCoefficientKm, nameof(ComplexDepthCoefficientKm)); Pos(ComplexDepthExponent, nameof(ComplexDepthExponent));
        if (!(MeltVolumePerJoule >= 0 && double.IsFinite(MeltVolumePerJoule))) throw new ArgumentOutOfRangeException(nameof(MeltVolumePerJoule), MeltVolumePerJoule, "must be a finite number ≥ 0");
        if (!(FloorRadiusFraction > 0 && FloorRadiusFraction < 1)) throw new ArgumentOutOfRangeException(nameof(FloorRadiusFraction), FloorRadiusFraction, "must be between 0 and 1");
        if (!(ComplexFallbackDepthFraction >= 0 && ComplexFallbackDepthFraction < 1)) throw new ArgumentOutOfRangeException(nameof(ComplexFallbackDepthFraction), ComplexFallbackDepthFraction, "must be ≥ 0 and < 1");
        if (!(ContinuousBlanketRadii >= 1 && double.IsFinite(ContinuousBlanketRadii))) throw new ArgumentOutOfRangeException(nameof(ContinuousBlanketRadii), ContinuousBlanketRadii, "must be ≥ 1");
        Pos(FractureDepthFactor, nameof(FractureDepthFactor));
        Pos(WaterDragCoefficient, nameof(WaterDragCoefficient)); Pos(WaterCraterCoefficient, nameof(WaterCraterCoefficient));
        Pos(WaterDensityKgM3, nameof(WaterDensityKgM3)); Pos(RimWaveDiameterDivisor, nameof(RimWaveDiameterDivisor));
        Pos(RimWavePeakDiameters, nameof(RimWavePeakDiameters)); Pos(CollapseWaveDepthDiameters, nameof(CollapseWaveDepthDiameters));
        if (!(CollapseWaveAmplitudeFactor >= 0 && double.IsFinite(CollapseWaveAmplitudeFactor))) throw new ArgumentOutOfRangeException(nameof(CollapseWaveAmplitudeFactor), CollapseWaveAmplitudeFactor, "must be a finite number ≥ 0");
    }
}

/// <summary>One radial point of a crater profile. Elevations are relative to the original ground (m, up positive).</summary>
public readonly record struct CraterProfilePoint(
    // Distance from the impact point (m).
    double RadiusM,
    // Top of everything (crater floor inside, top of the ejecta outside).
    double SurfaceM,
    // Ejecta deposit on the original ground (m; 0 inside the final rim).
    double EjectaThicknessM,
    // Fallback breccia (the breccia lens of a simple crater, the fallback layer of a complex one) under the surface (m).
    double FallbackThicknessM,
    // Impact melt under the fallback (m).
    double MeltThicknessM,
    // Top of the rock that stayed in place (fractured near the crater): SurfaceM − fallback − melt (or − ejecta outside).
    double BedrockTopM);

/// <summary>
/// Result of <see cref="GroundImpact.Resolve"/>: the crater, its layers and the ejecta blanket of a body hitting the ground.
/// Lengths in m, volumes in m³, masses in kg. See docs/body-scenes.md, "Scene 2".
/// </summary>
public sealed record GroundImpactResult
{
    /// <summary>The closed-form effects behind these numbers (airblast, heat, shaking, radii): reuse them for colonies or the cross-section.</summary>
    public required ImpactEffects Effects { get; init; }
    public required GroundTargetSpec Target { get; init; }
    public required GroundImpactOptions Options { get; init; }
    /// <summary>Energy delivered at the ground (J), and in Mt TNT.</summary>
    public double EnergyJ { get; init; }
    public double EnergyMt => EnergyJ / ImpactEffectConstants.JoulesPerMt;
    /// <summary>Speed at the rock surface (m/s): the impact speed, less the drag of a water layer.</summary>
    public double RockImpactSpeedMs { get; init; }
    /// <summary>Whether the closed-form crater is inside its fitted range (<see cref="ImpactEffects.Validity"/>).</summary>
    public ImpactValidity Validity => Effects.Validity;

    public double TransientDiameterM { get; init; }
    /// <summary>Transient crater depth D_tc / 2√2 (at least a rod's penetration depth).</summary>
    public double TransientDepthM { get; init; }
    public double FinalDiameterM { get; init; }
    /// <summary>Final rim-to-floor depth (m).</summary>
    public double FinalDepthM { get; init; }
    public bool IsComplex { get; init; }
    /// <summary>Rim height above the original ground (m): Collins h = 0.07 D_tc⁴ / D_fr³ (the ejecta law gives 2 % more at the rim).</summary>
    public double RimHeightM { get; init; }
    /// <summary>Breccia lens (simple) or fallback layer (complex) thickness at the centre (m).</summary>
    public double FallbackThicknessM { get; init; }
    /// <summary>
    /// Impact melt volume (m³): Collins V_m = 8.9e-12 E sin θ with the energy at the rock, at most the transient crater's
    /// volume; and its thickness at the centre (m), drawn as a lens over the floor, at most the final depth.
    /// </summary>
    public double MeltVolumeM3 { get; init; }
    public double MeltThicknessM { get; init; }

    /// <summary>Ejecta thickness law t(r) = A / r³ outside the transient crater: A (m⁴).</summary>
    public double EjectaAmplitudeM4 { get; init; }
    /// <summary>Ejecta volume landed outside the transient crater radius (m³): 2πA / R_tc.</summary>
    public double EjectaVolumeM3 { get; init; }
    /// <summary>Ejecta mass (kg): <see cref="EjectaVolumeM3"/> × target density.</summary>
    public double EjectaMassKg { get; init; }
    /// <summary>Edge of the continuous ejecta blanket (m from the centre).</summary>
    public double ContinuousBlanketRadiusM { get; init; }
    /// <summary>Distances (m) at which the deposit is 1 m, 10 cm, 1 cm and 1 mm thick (NaN when not reached outside the crater).</summary>
    public double EjectaOneMetreRadiusM { get; init; }
    public double EjectaTenCentimetreRadiusM { get; init; }
    public double EjectaOneCentimetreRadiusM { get; init; }
    public double EjectaOneMillimetreRadiusM { get; init; }

    // ---------------------------------------------------------------- water layer (all 0 when the target has no water, or nothing reaches the surface)
    /// <summary>Speed of the body at the water surface (m/s): after any air burst, before the water slows it. 0 without water.</summary>
    public double WaterSurfaceSpeedMs { get; init; }
    /// <summary>
    /// Transient crater opened in the water (m across): Collins' scaling with 1.365 in place of 1.161, the water density as
    /// the target density and the speed at the water surface. 0 without water.
    /// </summary>
    public double WaterTransientDiameterM { get; init; }
    /// <summary>Depth of the transient crater in the water (m): <see cref="WaterTransientDiameterM"/> / 2√2. It can be deeper than the water.</summary>
    public double WaterTransientDepthM { get; init; }
    /// <summary>True when the transient water crater is at least as deep as the water, so it reaches the sea floor.</summary>
    public bool WaterCavityReachesSeaFloor { get; init; }
    /// <summary>Largest rim-wave amplitude (m): min(water crater diameter / 14.1, water depth), at <see cref="RimWavePeakRadiusM"/>.</summary>
    public double RimWaveAmplitudeM { get; init; }
    /// <summary>Distance from the centre (m) of the largest rim wave: 3/4 of the water crater diameter.</summary>
    public double RimWavePeakRadiusM { get; init; }
    /// <summary>Largest collapse-wave amplitude (m): 0.06 × min(water crater depth, water depth), only when the water is deeper than 2 impactor diameters; else 0.</summary>
    public double CollapseWaveAmplitudeM { get; init; }
    /// <summary>Distance (m) of the largest collapse wave: 2.5 water crater diameters. NaN when there is no collapse wave.</summary>
    public double CollapseWaveRadiusM { get; init; } = double.NaN;

    /// <summary>
    /// Rim-wave amplitude (m) at distance r from the centre: the maximum inside <see cref="RimWavePeakRadiusM"/>, then falling
    /// as 1/r. 0 without water.
    /// </summary>
    public double RimWaveAmplitudeAt(double r)
    {
        if (!(RimWaveAmplitudeM > 0)) return 0;
        r = Math.Abs(r);
        return r <= RimWavePeakRadiusM ? RimWaveAmplitudeM : RimWaveAmplitudeM * RimWavePeakRadiusM / r;
    }

    /// <summary>
    /// Elevation (m, above the sea floor) of the water surface at distance r at the transient stage, for the picture: inside the
    /// water crater a paraboloid bowl from its floor up to the rim (never below the rock surface <paramref name="rockSurfaceM"/>),
    /// outside it the still water level plus <see cref="RimWaveAmplitudeAt"/> (drawn shape, "verify"). Without water, 0.
    /// </summary>
    public double WaterSurfaceAt(double r, double rockSurfaceM = 0)
    {
        double h = Target.WaterDepthM;
        if (!(h > 0) || !(WaterTransientDiameterM > 0)) return h;
        r = Math.Abs(r);
        double rw = WaterTransientDiameterM / 2;
        if (r < rw)
        {
            double x = r / rw;
            double floor = h - WaterTransientDepthM;          // cavity floor at the centre
            double z = floor + (h + RimWaveAmplitudeM - floor) * x * x;
            return Math.Max(Math.Max(z, rockSurfaceM), 0);
        }
        return h + RimWaveAmplitudeAt(r);
    }

    /// <summary>Final crater radius (m).</summary>
    public double FinalRadiusM => FinalDiameterM / 2;

    /// <summary>Ejecta thickness (m) at distance r: A / r³ from the final rim on (0 inside it).</summary>
    public double EjectaThicknessAt(double r) => r < FinalRadiusM || !(r > 0) ? 0 : EjectaAmplitudeM4 / (r * r * r);

    /// <summary>
    /// The crater profile at distance r (m). Simple crater: a paraboloid bowl from the floor to the rim, a breccia lens
    /// (thickest at the centre) holding the melt near its base. Complex crater: a flat floor out to
    /// <see cref="GroundImpactOptions.FloorRadiusFraction"/> of the radius, then a parabolic wall; the melt sheet and the
    /// fallback lie on the floor. Outside the rim: the ejecta deposit on the original ground.
    /// </summary>
    public CraterProfilePoint ProfileAt(double r)
    {
        r = Math.Abs(r);
        double rf = FinalRadiusM;
        if (!(rf > 0) || r >= rf)
        {
            double t = EjectaThicknessAt(r);
            return new CraterProfilePoint(r, t, t, 0, 0, 0);
        }
        double floor = RimHeightM - FinalDepthM;     // apparent floor elevation
        double fr = Options.FloorRadiusFraction * rf;
        double surface, fallback, melt;
        double meltR = fr;
        double m = MeltThicknessM * Math.Max(0, 1 - r * r / (meltR * meltR));
        if (!IsComplex)
        {
            double x = r / rf;
            surface = floor + (RimHeightM - floor) * x * x;
            double lens = FallbackThicknessM * (1 - x * x);
            melt = Math.Min(m, lens);
            fallback = lens - melt;
        }
        else
        {
            surface = r <= fr ? floor : floor + (RimHeightM - floor) * Math.Pow((r - fr) / (rf - fr), 2);
            fallback = r <= fr ? FallbackThicknessM : FallbackThicknessM * Math.Max(0, 1 - (r - fr) / (rf - fr));
            melt = m;
        }
        return new CraterProfilePoint(r, surface, 0, fallback, melt, surface - fallback - melt);
    }

    /// <summary><paramref name="points"/> profile points from the centre out to <paramref name="maxRadiusM"/> (NaN = 3 final radii).</summary>
    public CraterProfilePoint[] Profile(int points = 128, double maxRadiusM = double.NaN)
    {
        if (points < 2) throw new ArgumentOutOfRangeException(nameof(points), points, "at least 2 points");
        double max = double.IsNaN(maxRadiusM) ? 3 * FinalRadiusM : maxRadiusM;
        if (!(max >= 0) || double.IsInfinity(max)) throw new ArgumentOutOfRangeException(nameof(maxRadiusM), maxRadiusM, "must be finite and ≥ 0");
        var res = new CraterProfilePoint[points];
        for (int i = 0; i < points; i++) res[i] = ProfileAt(max * i / (points - 1));
        return res;
    }
}

/// <summary>
/// Scene 2: a body hitting the ground, closed form (Collins, Melosh &amp; Marcus 2005, through <see cref="ImpactEffects"/>):
/// transient and final crater, rim, breccia lens or fallback, melt, the ejecta blanket and a radial profile. Microseconds
/// per call. A planet run (<see cref="PlanetImpactSim"/>) is not used: it is a fixed ocean-covered Earth with blocks of 250 m
/// and more and takes seconds; its <see cref="ColonyImpactContext"/> can be passed to <see cref="FromEffects"/> instead.
/// </summary>
public static class GroundImpact
{
    /// <summary>
    /// Resolves an impact of <paramref name="impactor"/> (its heading, air burst and rod shape are honoured) on
    /// <paramref name="target"/>. With all the energy released in the air there is no crater (every size 0).
    /// </summary>
    public static GroundImpactResult Resolve(ImpactorSpec impactor, GroundTargetSpec target, GroundImpactOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(impactor);
        ArgumentNullException.ThrowIfNull(target);
        var o = options ?? GroundImpactOptions.Default;
        o.Validate();
        if (!(double.IsFinite(impactor.MassKg) && impactor.MassKg > 0)) throw new ArgumentOutOfRangeException(nameof(impactor), impactor.MassKg, "impactor mass must be a finite number > 0 kg");
        if (!(double.IsFinite(impactor.RadiusM) && impactor.RadiusM > 0)) throw new ArgumentOutOfRangeException(nameof(impactor), impactor.RadiusM, "impactor radius must be a finite number > 0 m");
        if (!(double.IsFinite(impactor.SpeedMs) && impactor.SpeedMs > 0)) throw new ArgumentOutOfRangeException(nameof(impactor), impactor.SpeedMs, "impact speed must be a finite number > 0 m/s");
        if (!(impactor.AngleDeg > 0 && impactor.AngleDeg <= 90)) throw new ArgumentOutOfRangeException(nameof(impactor), impactor.AngleDeg, "impact angle must be in (0, 90] degrees from the horizontal");

        // What reaches the ground (after an air burst), slowed by any water, makes the crater.
        var probe = new ImpactEffects(impactor, target.PlanetRadiusM, target.GravityMs2, 0, double.NaN, o.EffectOptions);
        var ground = probe.GroundImpactor;
        double dtc = 0, rockSpeed = 0;
        if (ground is not null)
        {
            rockSpeed = target.WaterDepthM > 0 ? ImpactEffects.SeaFloorSpeed(ground, target.WaterDepthM, o.WaterDragCoefficient) : ground.SpeedMs;
            var atRock = target.WaterDepthM > 0 ? ground with { SpeedMs = rockSpeed } : ground;
            dtc = ImpactEffects.CollinsTransientCraterDiameterM(atRock, target.GravityMs2, target.DensityKgM3) * (probe.Penetration?.CraterFactor ?? 1);
        }
        var fx = new ImpactEffects(impactor, target.PlanetRadiusM, target.GravityMs2, dtc, double.NaN, o.EffectOptions);
        return Build(fx, target, o, rockSpeed, ground?.SpeedMs ?? 0);
    }

    /// <summary>
    /// The crater and ejecta of existing effects (e.g. <see cref="ColonyImpactContext.Effects"/>, closed form or from a
    /// planet run): their transient crater and ejecta law are used as they are.
    /// </summary>
    public static GroundImpactResult FromEffects(ImpactEffects effects, GroundTargetSpec target, GroundImpactOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(effects);
        ArgumentNullException.ThrowIfNull(target);
        var o = options ?? GroundImpactOptions.Default;
        o.Validate();
        double surface = effects.GroundImpactor?.SpeedMs ?? 0;
        // The effects' crater and speed are used as given (no water drag is taken off here, as before).
        return Build(effects, target, o, surface, surface);
    }

    /// <summary>Final crater diameter (m) from a transient one, with the caller's transition diameter.</summary>
    public static double FinalDiameterM(double transientDiameterM, double simpleToComplexDiameterM, GroundImpactOptions? options = null)
    {
        var o = options ?? GroundImpactOptions.Default;
        double simple = o.SimpleFinalFactor * transientDiameterM;
        if (simple <= simpleToComplexDiameterM) return simple;
        return o.ComplexFinalCoefficient * Math.Pow(transientDiameterM, o.ComplexFinalExponent) / Math.Pow(simpleToComplexDiameterM, o.ComplexFinalExponent - 1);
    }

    private static GroundImpactResult Build(ImpactEffects fx, GroundTargetSpec target, GroundImpactOptions o, double rockSpeed, double surfaceSpeed)
    {
        double dtc = fx.TransientCraterDiameterM;
        if (!(dtc > 0))
            return WithWater(new GroundImpactResult
            {
                Effects = fx, Target = target, Options = o, EnergyJ = fx.EnergyJ, RockImpactSpeedMs = rockSpeed,
                EjectaOneMetreRadiusM = double.NaN, EjectaTenCentimetreRadiusM = double.NaN, EjectaOneCentimetreRadiusM = double.NaN, EjectaOneMillimetreRadiusM = double.NaN,
            }, fx, target, o, surfaceSpeed);
        double dtcDepth = fx.TransientCraterDepthM;
        double dfr = FinalDiameterM(dtc, target.SimpleToComplexDiameterM, o);
        bool complex = o.SimpleFinalFactor * dtc > target.SimpleToComplexDiameterM;
        double a = fx.EjectaAmplitudeM4;
        // Collins' rim height (within 2 % of the ejecta law's thickness at the final rim, 8/112 = 0.0714).
        double rim = o.RimHeightCoefficient * Math.Pow(dtc, 4) / Math.Pow(dfr, 3);
        double depth, fallback;
        if (!complex)
        {
            double vbr = o.BrecciaVolumeCoefficient * dfr * dfr * dfr;
            fallback = o.BrecciaThicknessCoefficient * vbr * (dtcDepth + rim) / (dtcDepth * dfr * dfr);
            depth = dtcDepth + rim - fallback;
        }
        else
        {
            depth = 1000 * o.ComplexDepthCoefficientKm * Math.Pow(dfr / 1000, o.ComplexDepthExponent);
            fallback = o.ComplexFallbackDepthFraction * depth;
        }
        double sinT = Math.Sin(Math.Clamp(fx.Impactor.AngleDeg, 1, 90) * Math.PI / 180);
        // Melt from the energy at the rock (less what a water layer took), at most the transient crater's volume (Collins).
        double groundSpeed = fx.GroundImpactor?.SpeedMs ?? 0;
        double rockEnergy = groundSpeed > 0 ? fx.EnergyJ * Math.Min(1, rockSpeed * rockSpeed / (groundSpeed * groundSpeed)) : fx.EnergyJ;
        double vtc = Math.PI * dtc * dtc * dtcDepth / 8;
        double vm = Math.Min(o.MeltVolumePerJoule * rockEnergy * sinT, vtc);
        double meltR = o.FloorRadiusFraction * dfr / 2;
        // A lens of volume V_m: thickness t0 (1 − r²/R²) holds π t0 R² / 2; drawn no thicker than the final depth.
        double meltT = Math.Min(2 * vm / (Math.PI * meltR * meltR), depth);
        double rtc = dtc / 2;
        double Range(double t) { double r = Math.Cbrt(a / t); return r >= rtc ? r : double.NaN; }
        double vol = 2 * Math.PI * a / rtc;
        return WithWater(new GroundImpactResult
        {
            Effects = fx, Target = target, Options = o, EnergyJ = fx.EnergyJ, RockImpactSpeedMs = rockSpeed,
            TransientDiameterM = dtc, TransientDepthM = dtcDepth, FinalDiameterM = dfr, FinalDepthM = depth, IsComplex = complex,
            RimHeightM = rim, FallbackThicknessM = fallback, MeltVolumeM3 = vm, MeltThicknessM = meltT,
            EjectaAmplitudeM4 = a, EjectaVolumeM3 = vol, EjectaMassKg = vol * target.DensityKgM3,
            ContinuousBlanketRadiusM = o.ContinuousBlanketRadii * dfr / 2,
            EjectaOneMetreRadiusM = Range(1), EjectaTenCentimetreRadiusM = Range(0.1), EjectaOneCentimetreRadiusM = Range(0.01), EjectaOneMillimetreRadiusM = Range(0.001),
        }, fx, target, o, surfaceSpeed);
    }

    /// <summary>
    /// Adds the water layer: the transient crater in the water and the rim and collapse waves (Collins et al. 2005, "Effect of a
    /// water layer", and the Earth Impact Effects Program's tsunami notes, eqs. 10–13). Unchanged when there is no water.
    /// </summary>
    private static GroundImpactResult WithWater(GroundImpactResult g, ImpactEffects fx, GroundTargetSpec target, GroundImpactOptions o, double surfaceSpeed)
    {
        double h = target.WaterDepthM;
        if (!(h > 0) || fx.GroundImpactor is not { } gi || !(surfaceSpeed > 0)) return g;
        var atSurface = gi with { SpeedMs = surfaceSpeed };
        double dw = ImpactEffects.CollinsTransientCraterDiameterM(atSurface, target.GravityMs2, o.WaterDensityKgM3)
                    * (o.WaterCraterCoefficient / ImpactEffectConstants.CraterCoefficient) * (fx.Penetration?.CraterFactor ?? 1);
        double depth = dw / (2 * Math.Sqrt(2));
        bool collapse = h > o.CollapseWaveDepthDiameters * gi.DiameterM;
        return g with
        {
            WaterSurfaceSpeedMs = surfaceSpeed,
            WaterTransientDiameterM = dw,
            WaterTransientDepthM = depth,
            WaterCavityReachesSeaFloor = depth >= h,
            RimWaveAmplitudeM = Math.Min(dw / o.RimWaveDiameterDivisor, h),
            RimWavePeakRadiusM = o.RimWavePeakDiameters * dw,
            CollapseWaveAmplitudeM = collapse ? o.CollapseWaveAmplitudeFactor * Math.Min(depth, h) : 0,
            CollapseWaveRadiusM = collapse ? 2.5 * dw : double.NaN,
        };
    }
}

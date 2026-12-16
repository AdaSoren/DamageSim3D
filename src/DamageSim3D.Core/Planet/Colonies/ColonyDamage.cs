using System.Globalization;

namespace DamageSim3D.Core.Planet;

/// <summary>How a colony was hurt. <see cref="None"/>: nothing worth reporting.</summary>
public enum DamageMechanism { None, Crater, Ejecta, Airblast, Thermal, Seismic }

/// <summary>Overall state of a colony, for colour coding (green, yellow, orange, red).</summary>
public enum ColonyDamageLevel { Intact, Light, Heavy, Destroyed }

/// <summary>What the impact delivers at the colony centre.</summary>
public sealed record ColonyExposure(
    double DistanceM,
    double BearingDeg,
    // Share of the colony footprint inside the crater and its collapsed rim zone (0–1).
    double CraterShare,
    double EjectaThicknessM,
    double OverpressurePa,
    double PeakWindMs,
    double ThermalJPerM2,
    double FireballVisibleFraction,
    double EffectiveMagnitude,
    double Mercalli,
    double SeismicArrivalS,
    // Angle (0–180°) between the colony's bearing from the impact point and the downrange direction (0 = straight
    // downrange, 180 = straight up-range); NaN when the impactor has no heading.
    double DownrangeAngleDeg = double.NaN,
    // Distance (m) from ground zero of the air burst (the point under it); NaN without an air burst.
    double AirBurstDistanceM = double.NaN,
    // The air burst's own overpressure (Pa) and heat (J/m², physical, not threshold-scaled) at the colony centre; 0 without one.
    // OverpressurePa is the larger of this and the ground impact's; ThermalJPerM2 is the sum of both sources' heat.
    double AirBurstOverpressurePa = 0,
    double AirBurstThermalJPerM2 = 0);

/// <summary>One mechanism's share of the damage to a colony.</summary>
public sealed record MechanismDamage(
    DamageMechanism Mechanism,
    // Structures (by count) this mechanism alone would destroy.
    double StructuresDestroyedAlone,
    // People this mechanism alone would kill (share of the population).
    double CasualtiesAlone,
    // This mechanism's part of the combined casualties (shares add up to <see cref="ColonyDamageReport.CasualtyFraction"/>).
    double CasualtyShare,
    // This mechanism's part of the combined destroyed structures.
    double DestroyedShare,
    // Share of this mechanism's intensity at the colony centre that came from the air burst (0–1): airblast 1 when the air
    // burst's peak overpressure is the larger one, heat the air burst's part of the (threshold-scaled) heat; 0 for the
    // crater, ejecta and shaking, and without an air burst.
    double AirBurstShare = 0);

/// <summary>Damage to one kind of structure in a colony.</summary>
public sealed record StructureDamage(
    string Kind,
    StructureHardness Hardness,
    double BurialDepthM,
    int Count,
    // Share destroyed (all mechanisms combined).
    double DestroyedFraction,
    // Share at least damaged (includes the destroyed ones).
    double DamagedFraction,
    // Share each mechanism alone would destroy, indexed by <see cref="DamageMechanism"/>.
    IReadOnlyList<double> DestroyedAloneByMechanism)
{
    public double DestroyedCount => DestroyedFraction * Count;
}

/// <summary>What the impact did to one colony.</summary>
public sealed record ColonyDamageReport(
    string Name,
    long Population,
    double FootprintRadiusM,
    ColonyExposure Exposure,
    // Share of all structures (by count) destroyed.
    double StructuresDestroyedFraction,
    // Share of all structures at least damaged.
    double StructuresDamagedFraction,
    double CasualtyFraction,
    long Casualties,
    DamageMechanism MainCause,
    ColonyDamageLevel Level,
    IReadOnlyList<StructureDamage> Structures,
    IReadOnlyList<MechanismDamage> Mechanisms,
    // True when the impact had an air burst (ImpactorSpec.AirBurst) whose blast or heat reached this colony.
    bool AirBurstApplied = false,
    // False when the impactor is below the validity floor (ImpactEffects.Validity): the numbers are outside the fitted range,
    // use a simpler model. See ColonyImpactContext.Validity for the reason.
    bool ModelValid = true)
{
    public double DistanceM => Exposure.DistanceM;
}

/// <summary>What the colony evaluation needs from the impact: the closed-form effects plus the crater and ejecta law.</summary>
public sealed record ColonyImpactContext(
    ImpactEffects Effects,
    // Radius (m) of the crater that destroys everything inside it (the larger of the transient and final crater).
    double CraterRadiusM,
    double ImpactLatitudeDeg,
    double ImpactLongitudeDeg,
    // Where the crater and ejecta numbers came from (for reports).
    string Source)
{
    /// <summary>
    /// A context from closed-form scaling only (no simulation run): Collins crater on rock and Collins ejecta law. With an air
    /// burst the crater is that of the remnant reaching the ground (none when everything bursts in the air).
    /// </summary>
    public static ColonyImpactContext ClosedForm(ImpactorSpec impactor, double impactLatDeg = 0, double impactLonDeg = 0, double planetRadiusM = 6_371_000,
        double gravity = 9.81, ImpactEffectOptions? options = null)
    {
        var fx = new ImpactEffects(impactor, planetRadiusM, gravity, options: options);
        double rc = 0.5 * Math.Max(fx.TransientCraterDiameterM, ImpactEffects.CollinsFinalCraterDiameterM(fx.TransientCraterDiameterM));
        return new ColonyImpactContext(fx, rc, impactLatDeg, impactLonDeg, "closed form (Collins crater scaling and ejecta law)" + Describe(fx));
    }

    /// <summary>Whether the closed-form effects are valid for this impactor (<see cref="ImpactEffects.Validity"/>).</summary>
    public ImpactValidity Validity => Effects.Validity;

    /// <summary>"" for a plain impact; otherwise the heading and air burst in words (appended to <see cref="Source"/>).</summary>
    public static string Describe(ImpactEffects fx)
    {
        var ci = System.Globalization.CultureInfo.InvariantCulture;
        string s = "";
        if (fx.IsOriented) s += string.Create(ci, $"; heading: comes from {Compass.Normalize(fx.Impactor.ComesFromDeg!.Value):F1}°, downrange {fx.DownrangeBearingDeg:F1}°");
        if (fx.Penetration is { } pr)
            s += string.Create(ci, $"; rod {fx.GroundImpactor!.Penetrator!.LengthM:G3} m × {fx.GroundImpactor.Penetrator.DiameterM:G3} m (rod weight {pr.RodWeight:F2}): {pr.PenetrationDepthM:F1} m deep, energy released at {pr.CouplingDepthM:F1} m, crater × {pr.CraterFactor:F2}");
        if (fx.HasAirBurst)
            s += string.Create(ci, $"; air burst {fx.AirBurstEnergyJ:G4} J at {fx.AirBurstHeightM:F0} m ({fx.AirBurstEnergyJ / Math.Max(fx.TotalEnergyJ, double.Epsilon):P1} of ½mv²), ground zero {fx.AirBurstGroundZeroOffsetM / 1000:F1} km up-range")
                 + (fx.GroundImpactor is null ? ", no crater" : "");
        return s;
    }

    /// <summary>Latitude and longitude (degrees) of the point under the air burst (the impact point without a heading or air burst).</summary>
    public (double LatDeg, double LonDeg) AirBurstGroundZero()
        => Effects.AirBurstGroundZeroOffsetM > 0
            ? ColonyGeometry.Destination(ImpactLatitudeDeg, ImpactLongitudeDeg, Effects.AirBurstGroundZeroOffsetM, Effects.Impactor.ComesFromDeg!.Value, Effects.PlanetRadiusM)
            : (ImpactLatitudeDeg, ImpactLongitudeDeg);
}

/// <summary>
/// Turns an impact into per-colony damage: crater and collapsed rim, ejecta deposit, airblast, thermal radiation and seismic
/// shaking, each through a fragility curve per structure class, combined as independent hazards. Deterministic (no random
/// numbers; a fixed sampling pattern over each colony's footprint) and cheap (microseconds per colony).
/// See docs/planet-impact.md, "Colonies".
/// </summary>
public static class ColonyDamageModel
{
    /// <summary>Points over each colony's footprint (sunflower pattern, equal areas).</summary>
    public const int FootprintSamples = 19;
    private const int MechCount = 6; // indexed by DamageMechanism (0 = None unused)
    private static readonly DamageMechanism[] Mechs =
        [DamageMechanism.Crater, DamageMechanism.Ejecta, DamageMechanism.Airblast, DamageMechanism.Thermal, DamageMechanism.Seismic];

    /// <summary>Evaluates every colony (in order). Same input, same output, bit for bit.</summary>
    public static List<ColonyDamageReport> Evaluate(ColonyImpactContext ctx, IEnumerable<ColonySite> colonies)
        => colonies.Select(c => Evaluate(ctx, c)).ToList();

    /// <summary>Intensities at one surface distance from the impact point.</summary>
    private readonly struct Intensity(double crater, double ejecta, double blast, double thermal, double mmi)
    {
        public readonly double Crater = crater, Ejecta = ejecta, Blast = blast, Thermal = thermal, Mmi = mmi;
    }

    private static Intensity At(ColonyImpactContext ctx, double r)
    {
        var fx = ctx.Effects;
        double rc = ctx.CraterRadiusM, rim = ImpactEffectConstants.RimZoneFactor * rc;
        double crater = rc > 0 && r <= rc ? 1 : r >= rim ? 0 : (rim - r) / (rim - rc);
        return new Intensity(crater, fx.EjectaThicknessM(r), fx.OverpressurePa(r), fx.ThermalExposure(r), fx.Mercalli(r));
    }

    /// <summary>
    /// Intensities at a point <paramref name="r"/> from the impact point at compass bearing <paramref name="bearing"/>, and
    /// <paramref name="rAir"/> from the air burst's ground zero: used when the impactor has a heading or an air burst. Each
    /// mechanism's distance is divided by its reach factor in that direction; the crater stays circular.
    /// </summary>
    private static Intensity AtOriented(ColonyImpactContext ctx, double r, double bearing, double rAir)
    {
        var fx = ctx.Effects;
        double rc = ctx.CraterRadiusM, rim = ImpactEffectConstants.RimZoneFactor * rc;
        double crater = rc > 0 && r <= rc ? 1 : r >= rim ? 0 : (rim - r) / (rim - rc);
        double ejecta = fx.EjectaThicknessM(r / fx.ReachFactor(DamageMechanism.Ejecta, bearing));
        double blast = fx.SurfaceBurstOverpressurePa(r / fx.ReachFactor(DamageMechanism.Airblast, bearing));
        double heat = fx.SurfaceThermalExposure(r / fx.ReachFactor(DamageMechanism.Thermal, bearing));
        if (fx.HasAirBurst)
        {
            blast = Math.Max(blast, fx.AirBurstOverpressurePa(rAir));
            heat += fx.AirBurstThermalEquivalent(rAir);
        }
        return new Intensity(crater, ejecta, blast, heat, fx.Mercalli(r / fx.ReachFactor(DamageMechanism.Seismic, bearing)));
    }

    /// <summary>Where the air burst's ground zero sits relative to a colony centre, for moving footprint samples between the two frames.</summary>
    private readonly struct AirFrame(double dist, double cosD, double sinD)
    {
        public readonly double Dist = dist, CosD = cosD, SinD = sinD;

        /// <summary>Distance from ground zero of the point (along, right) metres from the colony centre in the impact point's frame.</summary>
        public double DistanceOf(double along, double right)
        {
            double a = Dist + along * CosD - right * SinD, b = along * SinD + right * CosD;
            return Math.Sqrt(a * a + b * b);
        }
    }

    /// <summary>Compass bearing from the impact point of the point (a, b): a metres along the colony's bearing, b to its right.</summary>
    private static double SampleBearing(double bearing, double a, double b) => bearing + Math.Atan2(b, a) * (180 / Math.PI);

    /// <summary>
    /// Logistic fragility in log space, 1 / (1 + (x50 / x)^k), written with logarithms: 1 / (1 + exp(k (ln x50 − ln x))).
    /// ln x = −∞ (nothing arrives) or ln x50 = +∞ (immune) give 0.
    /// </summary>
    private static double Fragility(double lnX, double lnX50)
    {
        if (double.IsNegativeInfinity(lnX) || double.IsPositiveInfinity(lnX50)) return 0;
        return 1 / (1 + Math.Exp(ImpactEffectConstants.FragilitySteepness * (lnX50 - lnX)));
    }

    private static double Ln(double x) => x > 0 ? Math.Log(x) : double.NegativeInfinity;

    private static double MercalliFragility(double mmi, double mmi50) => 1 / (1 + Math.Exp(-(mmi - mmi50) / ImpactEffectConstants.MercalliSpread));

    /// <summary>Destroying and damaging levels of one structure class (logarithms for the log-space curves), worked out once per colony.</summary>
    private readonly struct Levels
    {
        public readonly double LnEjecta, LnEjectaDamaged, LnBlast, LnBlastDamaged, LnHeat, LnHeatDamaged, Mmi, MmiDamaged;

        public Levels(ColonyImpactContext ctx, ColonyStructure s)
        {
            var h = s.Hardness;
            double burial = Math.Max(0, s.BurialDepthM);
            double cover = 1 + ImpactEffectConstants.BurialStrengthPerM * burial;
            double ds = ImpactEffectConstants.DamagedShare;
            double e50 = ImpactEffectConstants.EjectaStrengthM(h) * cover;
            LnEjecta = Math.Log(e50); LnEjectaDamaged = Math.Log(ds * e50);
            double p50 = (s.BlastStrengthPa ?? ImpactEffectConstants.BlastStrengthPa(h)) * cover;
            LnBlast = Math.Log(p50);
            LnBlastDamaged = Math.Log(burial > 0 ? ds * p50 : Math.Min(ds * p50, ImpactEffectConstants.WindowsShatterPa));
            bool shielded = burial >= ImpactEffectConstants.ThermalShieldDepthM;
            double t50 = shielded ? double.PositiveInfinity : ctx.Effects.ScaledThermalThreshold(ImpactEffectConstants.ThermalStrength1Mt(h));
            LnHeat = Math.Log(t50); LnHeatDamaged = Math.Log(ds * t50);
            Mmi = ImpactEffectConstants.SeismicStrengthMmi(h);
            MmiDamaged = Mmi - ImpactEffectConstants.DamagedMercalliOffset;
        }
    }

    /// <summary>Intensities at one point as the fragility curves use them.</summary>
    private readonly struct Sample(in Intensity it)
    {
        public readonly double Crater = it.Crater, LnEjecta = Ln(it.Ejecta), LnBlast = Ln(it.Blast), LnHeat = Ln(it.Thermal), Mmi = it.Mmi;
    }

    /// <summary>Share destroyed (and damaged) of one structure class by each mechanism at one point. Indexed by DamageMechanism.</summary>
    private static void StructureResponse(in Sample it, in Levels l, Span<double> destroyed, Span<double> damaged)
    {
        destroyed[(int)DamageMechanism.Crater] = it.Crater;
        damaged[(int)DamageMechanism.Crater] = it.Crater;
        destroyed[(int)DamageMechanism.Ejecta] = Fragility(it.LnEjecta, l.LnEjecta);
        damaged[(int)DamageMechanism.Ejecta] = Fragility(it.LnEjecta, l.LnEjectaDamaged);
        destroyed[(int)DamageMechanism.Airblast] = Fragility(it.LnBlast, l.LnBlast);
        damaged[(int)DamageMechanism.Airblast] = Fragility(it.LnBlast, l.LnBlastDamaged);
        destroyed[(int)DamageMechanism.Thermal] = ImpactEffectConstants.FireLossShare * Fragility(it.LnHeat, l.LnHeat);
        damaged[(int)DamageMechanism.Thermal] = Fragility(it.LnHeat, l.LnHeatDamaged);
        destroyed[(int)DamageMechanism.Seismic] = MercalliFragility(it.Mmi, l.Mmi);
        damaged[(int)DamageMechanism.Seismic] = MercalliFragility(it.Mmi, l.MmiDamaged);
    }

    /// <summary>Kill probability per mechanism for people outdoors (as in light structures, plus burns from the heat).</summary>
    private static void OutdoorResponse(in Sample it, in Levels light, double lnBurn, Span<double> kill)
    {
        kill[(int)DamageMechanism.Crater] = it.Crater;
        kill[(int)DamageMechanism.Ejecta] = ImpactEffectConstants.Lethality(DamageMechanism.Ejecta) * Fragility(it.LnEjecta, light.LnEjecta);
        kill[(int)DamageMechanism.Airblast] = ImpactEffectConstants.Lethality(DamageMechanism.Airblast) * Fragility(it.LnBlast, light.LnBlast);
        kill[(int)DamageMechanism.Thermal] = ImpactEffectConstants.BurnLethality * Fragility(it.LnHeat, lnBurn);
        kill[(int)DamageMechanism.Seismic] = 0;
    }

    /// <summary>Evaluates one colony.</summary>
    public static ColonyDamageReport Evaluate(ColonyImpactContext ctx, ColonySite c)
    {
        var fx = ctx.Effects;
        var (dist, bearing) = ColonyGeometry.DistanceAndBearing(ctx.ImpactLatitudeDeg, ctx.ImpactLongitudeDeg, c.LatitudeDeg, c.LongitudeDeg, fx.PlanetRadiusM);
        int ns = c.Structures.Count;
        // A heading or an air burst switches to the direction-aware intensities; otherwise the original circular path is used
        // unchanged (bit for bit).
        bool oriented = fx.IsOriented || fx.HasAirBurst;
        var air = new AirFrame(dist, 1, 0);
        double airDist = double.NaN;
        if (fx.HasAirBurst)
        {
            var (gzLat, gzLon) = ctx.AirBurstGroundZero();
            var (dg, bg) = ColonyGeometry.DistanceAndBearing(gzLat, gzLon, c.LatitudeDeg, c.LongitudeDeg, fx.PlanetRadiusM);
            double delta = (bearing - bg) * (Math.PI / 180);
            air = new AirFrame(dg, Math.Cos(delta), Math.Sin(delta));
            airDist = dg;
        }

        // People: occupancy weights (or counts) for the structures, plus the outdoor share.
        double occSum = 0, countSum = 0;
        foreach (var s in c.Structures) { occSum += Math.Max(0, s.Occupancy); countSum += Math.Max(0, s.Count); }
        double outdoor = Math.Clamp(c.OutdoorFraction, 0, 1);
        var w = new double[ns];
        for (int i = 0; i < ns; i++)
        {
            var s = c.Structures[i];
            double raw = occSum > 0 ? Math.Max(0, s.Occupancy) / occSum : countSum > 0 ? Math.Max(0, s.Count) / countSum : 0;
            w[i] = raw * (1 - outdoor);
        }
        if (ns == 0 || (occSum <= 0 && countSum <= 0)) outdoor = 1;

        // Average over the footprint: destroyed/damaged shares per structure and mechanism, and kill probability per mechanism.
        var dAlone = new double[ns * MechCount];
        var dComb = new double[ns];
        var gComb = new double[ns];
        var killAlone = new double[MechCount];
        double killComb = 0;
        Span<double> d = stackalloc double[MechCount], g = stackalloc double[MechCount], k = stackalloc double[MechCount], ko = stackalloc double[MechCount];
        Span<double> killSample = stackalloc double[MechCount];
        var levels = new Levels[ns];
        for (int i = 0; i < ns; i++) levels[i] = new Levels(ctx, c.Structures[i]);
        var outdoorLevels = new Levels(ctx, new ColonyStructure { Hardness = StructureHardness.Light });
        double lnBurn = Math.Log(fx.ScaledThermalThreshold(ImpactEffectConstants.ThirdDegreeBurn1Mt));
        double rFoot = Math.Max(0, c.FootprintRadiusM);
        const double golden = 2.399963229728653; // π (3 − √5)
        double invN = 1.0 / FootprintSamples;
        for (int sIdx = 0; sIdx < FootprintSamples; sIdx++)
        {
            double rr = rFoot * Math.Sqrt((sIdx + 0.5) * invN), th = sIdx * golden;
            double a = dist + rr * Math.Cos(th), b = rr * Math.Sin(th);
            var it = new Sample(oriented
                ? AtOriented(ctx, Math.Sqrt(a * a + b * b), SampleBearing(bearing, a, b), air.DistanceOf(rr * Math.Cos(th), rr * Math.Sin(th)))
                : At(ctx, Math.Sqrt(a * a + b * b)));
            killSample.Clear();
            double surviveAll = 1;
            // Outdoors.
            OutdoorResponse(it, outdoorLevels, lnBurn, ko);
            double so = 1;
            foreach (var m in Mechs) { killSample[(int)m] += outdoor * ko[(int)m]; so *= 1 - ko[(int)m]; }
            surviveAll -= outdoor * (1 - so);
            for (int i = 0; i < ns; i++)
            {
                StructureResponse(it, levels[i], d, g);
                double sd = 1, sg = 1, sk = 1;
                foreach (var m in Mechs)
                {
                    int mi = (int)m;
                    dAlone[i * MechCount + mi] += d[mi] * invN;
                    sd *= 1 - d[mi];
                    sg *= 1 - Math.Max(g[mi], d[mi]);
                    k[mi] = ImpactEffectConstants.Lethality(m) * d[mi];
                    killSample[mi] += w[i] * k[mi];
                    sk *= 1 - k[mi];
                }
                dComb[i] += (1 - sd) * invN;
                gComb[i] += (1 - sg) * invN;
                surviveAll -= w[i] * (1 - sk);
            }
            for (int mi = 0; mi < MechCount; mi++) killAlone[mi] += killSample[mi] * invN;
            killComb += (1 - surviveAll) * invN;
        }
        killComb = Math.Clamp(killComb, 0, 1);

        // Structures by kind, and totals by count.
        var structs = new List<StructureDamage>(ns);
        double totCount = 0, totDestroyed = 0, totDamaged = 0;
        var destroyedAloneTot = new double[MechCount];
        for (int i = 0; i < ns; i++)
        {
            var s = c.Structures[i];
            var alone = new double[MechCount];
            for (int mi = 0; mi < MechCount; mi++)
            {
                alone[mi] = dAlone[i * MechCount + mi];
                destroyedAloneTot[mi] += alone[mi] * s.Count;
            }
            double dc = Math.Clamp(dComb[i], 0, 1), gc = Math.Clamp(Math.Max(gComb[i], dComb[i]), 0, 1);
            structs.Add(new StructureDamage(s.Kind, s.Hardness, s.BurialDepthM, s.Count, dc, gc, alone));
            totCount += s.Count; totDestroyed += dc * s.Count; totDamaged += gc * s.Count;
        }
        double destroyedFrac = totCount > 0 ? totDestroyed / totCount : 0;
        double damagedFrac = totCount > 0 ? totDamaged / totCount : 0;

        // Split the combined tolls between mechanisms in proportion to their hazards −ln(1 − p).
        var mechs = new List<MechanismDamage>(Mechs.Length);
        double Hazard(double p) => -Math.Log(Math.Max(1e-12, 1 - Math.Clamp(p, 0, 1)));
        double hk = 0, hd = 0;
        foreach (var m in Mechs)
        {
            hk += Hazard(killAlone[(int)m]);
            hd += Hazard(totCount > 0 ? destroyedAloneTot[(int)m] / totCount : 0);
        }
        DamageMechanism main = DamageMechanism.None;
        double bestK = 0, bestD = 0;
        DamageMechanism mainD = DamageMechanism.None;
        foreach (var m in Mechs)
        {
            double ka = killAlone[(int)m], da = totCount > 0 ? destroyedAloneTot[(int)m] / totCount : 0;
            double kShare = hk > 0 ? killComb * Hazard(ka) / hk : 0;
            double dShare = hd > 0 ? destroyedFrac * Hazard(da) / hd : 0;
            mechs.Add(new MechanismDamage(m, da, ka, kShare, dShare, AirShare(m)));
            if (kShare > bestK) { bestK = kShare; main = m; }
            if (dShare > bestD) { bestD = dShare; mainD = m; }
        }
        if (killComb < 1e-4) main = destroyedFrac >= 1e-3 ? mainD : DamageMechanism.None;

        var exposure = Exposure(ctx, c, dist, bearing, rFoot, airDist, out bool airApplied);
        long casualties = (long)Math.Round(killComb * c.Population);
        return new ColonyDamageReport(c.Name, c.Population, rFoot, exposure, destroyedFrac, damagedFrac, killComb, casualties, main,
            LevelOf(destroyedFrac, damagedFrac, killComb), structs, mechs, airApplied, fx.Validity.IsValid);

        double AirShare(DamageMechanism m)
        {
            if (!fx.HasAirBurst) return 0;
            if (m == DamageMechanism.Airblast)
            {
                double pa = fx.AirBurstOverpressurePa(airDist);
                return pa > 0 && pa >= fx.SurfaceBurstOverpressurePa(dist / fx.ReachFactor(DamageMechanism.Airblast, bearing)) ? 1 : 0;
            }
            if (m == DamageMechanism.Thermal)
            {
                double ha = fx.AirBurstThermalEquivalent(airDist), hg = fx.SurfaceThermalExposure(dist / fx.ReachFactor(DamageMechanism.Thermal, bearing));
                return ha + hg > 0 ? ha / (ha + hg) : 0;
            }
            return 0;
        }
    }

    /// <summary>What arrives at the colony centre.</summary>
    private static ColonyExposure Exposure(ColonyImpactContext ctx, ColonySite c, double dist, double bearing, double rFoot, double airDist, out bool airApplied)
    {
        var fx = ctx.Effects;
        airApplied = false;
        if (!fx.IsOriented && !fx.HasAirBurst)
        {
            var centre = At(ctx, dist);
            return new ColonyExposure(dist, bearing, CraterShare(ctx, dist, rFoot), centre.Ejecta, centre.Blast, fx.PeakWindMs(dist),
                centre.Thermal, fx.FireballVisibleFraction(dist), fx.EffectiveMagnitude(dist), centre.Mmi, ImpactEffects.SeismicArrivalS(dist));
        }
        double rb = dist / fx.ReachFactor(DamageMechanism.Airblast, bearing), rt = dist / fx.ReachFactor(DamageMechanism.Thermal, bearing);
        double rs = dist / fx.ReachFactor(DamageMechanism.Seismic, bearing);
        double ejecta = fx.EjectaThicknessM(dist / fx.ReachFactor(DamageMechanism.Ejecta, bearing));
        double pg = fx.SurfaceBurstOverpressurePa(rb), hg = fx.SurfaceThermalExposure(rt);
        double pa = fx.HasAirBurst ? fx.AirBurstOverpressurePa(airDist) : 0, ha = fx.HasAirBurst ? fx.AirBurstThermalExposure(airDist) : 0;
        airApplied = fx.HasAirBurst && (pa > 0 || ha > 0);
        double p = Math.Max(pg, pa);
        double downrange = fx.IsOriented ? Compass.Difference(bearing, fx.DownrangeBearingDeg) : double.NaN;
        double mag = fx.EffectiveMagnitude(rs);
        return new ColonyExposure(dist, bearing, CraterShare(ctx, dist, rFoot), ejecta, p, ImpactEffects.WindForOverpressure(p),
            hg + ha, fx.FireballVisibleFraction(rt), mag, ImpactEffects.MercalliOf(mag), ImpactEffects.SeismicArrivalS(dist),
            downrange, airDist, pa, ha);
    }

    /// <summary>Share of a footprint disc inside the crater's destroying zone (same sampling as the damage).</summary>
    private static double CraterShare(ColonyImpactContext ctx, double dist, double rFoot)
    {
        double s = 0;
        const double golden = 2.399963229728653;
        for (int i = 0; i < FootprintSamples; i++)
        {
            double rr = rFoot * Math.Sqrt((i + 0.5) / FootprintSamples), th = i * golden;
            double a = dist + rr * Math.Cos(th), b = rr * Math.Sin(th);
            s += At(ctx, Math.Sqrt(a * a + b * b)).Crater;
        }
        return s / FootprintSamples;
    }

    /// <summary>Colour class: destroyed (≥ 90 % of structures or people), heavy (≥ 25 %), light (≥ 2 % destroyed or ≥ 25 % damaged or ≥ 0.1 % killed), else intact.</summary>
    public static ColonyDamageLevel LevelOf(double destroyed, double damaged, double killed)
    {
        double worst = Math.Max(destroyed, killed);
        if (worst >= 0.9) return ColonyDamageLevel.Destroyed;
        if (worst >= 0.25) return ColonyDamageLevel.Heavy;
        if (destroyed >= 0.02 || damaged >= 0.25 || killed >= 0.001) return ColonyDamageLevel.Light;
        return ColonyDamageLevel.Intact;
    }

    /// <summary>Marker colour for a level: green, yellow, orange, red.</summary>
    public static (byte R, byte G, byte B) LevelColour(ColonyDamageLevel l) => l switch
    {
        ColonyDamageLevel.Intact => (60, 200, 80),
        ColonyDamageLevel.Light => (240, 220, 40),
        ColonyDamageLevel.Heavy => (255, 140, 20),
        _ => (230, 30, 30),
    };

    /// <summary>A plain-text table, one row per colony.</summary>
    public static IEnumerable<string> Table(IEnumerable<ColonyDamageReport> reports)
    {
        var ci = CultureInfo.InvariantCulture;
        yield return "| colony | distance (km) | population | structures destroyed | damaged | killed | casualties | main cause | state | overpressure (kPa) | heat (MJ/m²) | Mercalli | ejecta (m) |";
        yield return "|---|---|---|---|---|---|---|---|---|---|---|---|---|";
        foreach (var r in reports)
        {
            var e = r.Exposure;
            yield return string.Create(ci,
                $"| {r.Name} | {e.DistanceM / 1000:F1} | {r.Population:N0} | {r.StructuresDestroyedFraction:P1} | {r.StructuresDamagedFraction:P1} | {r.CasualtyFraction:P1} | {r.Casualties:N0} | {r.MainCause} | {r.Level} | " +
                $"{e.OverpressurePa / 1000:G4} | {e.ThermalJPerM2 / 1e6:G3} | {e.Mercalli:F1} | {e.EjectaThicknessM:G3} |");
        }
    }

    /// <summary>Destroyed share by structure kind for one colony, as "kind 12 %, mine 0 %".</summary>
    public static string ByKind(ColonyDamageReport r) =>
        string.Join(", ", r.Structures.Select(s => string.Create(CultureInfo.InvariantCulture, $"{s.Kind}{(s.BurialDepthM > 0 ? $" (−{s.BurialDepthM:F0} m)" : "")} {s.DestroyedFraction:P0}")));
}

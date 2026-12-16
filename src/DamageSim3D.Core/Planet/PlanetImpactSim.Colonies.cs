namespace DamageSim3D.Core.Planet;

/// <summary>Where the colony assessment's crater and ejecta law came from.</summary>
public sealed record ColonyEjectaFit(
    double TransientRadiusM,
    double CraterRadiusM,
    // Solid ejecta volume (m³) the simulation landed (or has in flight) beyond the transient crater radius.
    double SimSolidVolumeBeyondRimM3,
    // Amplitude A (m⁴) of t = A / r³ fitted to that volume: A = V R / 2π.
    double SimAmplitudeM4,
    // Collins amplitude D_tc⁴ / 112 for the same transient crater.
    double CollinsAmplitudeM4,
    bool UsesSimulation);

public sealed partial class PlanetImpactSim
{
    /// <summary>Solid natural volume (m³) of every landed parcel, in landing order (same index as <see cref="Landings"/>).</summary>
    private readonly List<double> _landedSolidM3 = [];

    /// <summary>
    /// Damage to <see cref="PlanetConfig.Colonies"/>, filled by <see cref="Finish"/> when colonies were given (empty otherwise).
    /// </summary>
    public IReadOnlyList<ColonyDamageReport> ColonyReports { get; private set; } = [];

    /// <summary>Real time spent on the colony assessment in <see cref="Finish"/> (ms).</summary>
    public double ColonyEvaluationMs { get; private set; }

    /// <summary>
    /// The crater and ejecta law the colony assessment uses: the simulation's crater (the larger of the transient and final
    /// radius destroys everything inside), and an ejecta deposit t = A / r³ whose amplitude is fitted to the solid ejecta the
    /// simulation threw beyond the transient crater: A = V R_tc / 2π, so that ∫ t 2πr dr from R_tc outwards equals V.
    /// Before any crater exists, or with no solid ejecta, the closed-form Collins laws are used.
    /// </summary>
    public ColonyEjectaFit EjectaFit()
    {
        var tc = GridFrozen ? TransientCrater : MeasureCrater();
        var fc = GridFrozen ? FinalCrater : tc;
        double rt = tc.RadiusM, rc = Math.Max(tc.RadiusM, fc.RadiusM);
        double v = 0;
        for (int i = 0; i < Landings.Count; i++)
            if (Landings[i].RangeM > rt) v += _landedSolidM3[i];
        var props = PlanetMaterials.Props;
        foreach (var (p, _) in _flying.UnorderedItems)
        {
            if (SurfaceDistance(p.LX, p.LY, p.LZ) <= rt) continue;
            for (int k = 0; k < M; k++)
                if (props[k].Solid && p.Comp[k] != 0) v += p.Comp[k] * PlanetUnits.KgPerMassUnit / props[k].Density;
        }
        double d = 2 * rt;
        double collins = d * d * d * d / ImpactEffectConstants.EjectaDivisor;
        double sim = rt > 0 ? v * rt / (2 * Math.PI) : 0;
        return new ColonyEjectaFit(rt, rc, v, sim, collins, rt > 0 && v > 0);
    }

    /// <summary>The impact as the colony assessment sees it, from this run's impactor, crater and ejecta.</summary>
    public ColonyImpactContext ColonyContext()
    {
        var imp = ImpactorSpec.FromConfig(Config);
        double g = Planet.Gravity(Planet.R);
        var fit = EjectaFit();
        if (fit.TransientRadiusM <= 0)
            return ColonyImpactContext.ClosedForm(imp, Config.ImpactLatitudeDeg, Config.ImpactLongitudeDeg, Planet.R, g);
        var fx = new ImpactEffects(imp, Planet.R, g, 2 * fit.TransientRadiusM, fit.UsesSimulation ? fit.SimAmplitudeM4 : double.NaN);
        string src = (fit.UsesSimulation
            ? "simulation crater; ejecta law fitted to the simulation's solid ejecta"
            : "simulation crater; Collins ejecta law (no solid ejecta landed beyond the crater)") + ColonyImpactContext.Describe(fx);
        return new ColonyImpactContext(fx, fit.CraterRadiusM, Config.ImpactLatitudeDeg, Config.ImpactLongitudeDeg, src);
    }

    /// <summary>Assesses any list of colonies against this run (call after <see cref="Finish"/> for the final crater). Read only.</summary>
    public List<ColonyDamageReport> EvaluateColonies(IEnumerable<ColonySite> colonies) => ColonyDamageModel.Evaluate(ColonyContext(), colonies);
}

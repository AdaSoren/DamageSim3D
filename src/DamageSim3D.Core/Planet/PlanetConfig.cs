namespace DamageSim3D.Core.Planet;

/// <summary>
/// Tunables for the whole-planet impact simulation. Defaults are prototype values: physically motivated, tuned for a
/// readable result in about a minute of real time rather than for accuracy. Every field is a plain number so a config can
/// be copied and tweaked in tests. Use <see cref="Preset"/> for the named resolutions.
/// </summary>
public sealed class PlanetConfig
{
    /// <summary>Hard ceiling on worker threads, whatever <see cref="Threads"/> asks for (keeps laptops responsive).</summary>
    public const int ThreadCap = 6;

    /// <summary>Name shown in reports.</summary>
    public string Name = "medium";

    // ---- threads / resources
    /// <summary>Worker threads for the parallel passes (clamped to 1..<see cref="ThreadCap"/>). Results do not depend on it.</summary>
    public int Threads = ThreadCap;
    /// <summary>Stop the run with a clear message if the process working set grows past this (bytes).</summary>
    public long MemoryLimitBytes = 5_000_000_000;
    /// <summary>Stop the run cleanly (and still report) after this much wall-clock time (s).</summary>
    public double MaxWallSeconds = 900;

    // ---- octree
    /// <summary>Edge of a level-0 block (m). 32 of them span the 16,384 km domain cube around the Earth.</summary>
    public double BaseBlockM = 512_000;
    public int BaseCells = 32;
    /// <summary>Deepest level: 512 km / 2^10 = 500 m.</summary>
    public int MaxLevel = 10;
    /// <summary>Level used through the crater zone (normally the same as <see cref="MaxLevel"/>).</summary>
    public int FineLevel = 10;
    /// <summary>The finest level is allowed only within this distance of the impact point (m).</summary>
    public double FinestRadiusM = 8_000;
    /// <summary><see cref="FineLevel"/> is allowed within this distance (m); beyond it block size grows with distance.</summary>
    public double FineRadiusM = 8_000;
    /// <summary>Beyond <see cref="FineRadiusM"/> the allowed block edge is this fraction of the extra distance.</summary>
    public double GradeSlope = 0.125;
    /// <summary>Blocks whose centre is farther than this from the impact point never move: they are the absorbing far field (m).</summary>
    public double DynamicRadiusM = 60_000;
    /// <summary>Wake/sleep changes rebuild the face lists at most every this many steps (tree changes always rebuild at once).</summary>
    public int TopologyLag = 2;
    /// <summary>Regrid (split, merge, sleep) every this many steps.</summary>
    public int RegridInterval = 5;

    // ---- impactor
    public double ImpactorMassKg = 1.5e12;
    public double ImpactorRadiusM = 500;
    /// <summary>17.01 km/s gives ½mv² = 2.17e20 J for 1.5e12 kg.</summary>
    public double ImpactSpeed = 17_010;
    /// <summary>
    /// Angle from the horizontal (90 = vertical). Without <see cref="ImpactComesFromDeg"/> the trajectory tilts in the x–z
    /// plane, travelling towards +x (east), i.e. the impactor comes from the west.
    /// </summary>
    public double ImpactAngleDeg = 90;
    /// <summary>
    /// Heading: compass direction the impactor COMES FROM (degrees clockwise from north; 0 = from the north, 270 = from the
    /// west), as <see cref="ImpactorSpec.ComesFromDeg"/>. It turns the simulated trajectory about the vertical (+x east, +y
    /// north at the impact point) and orients the colony damage pattern. Null (default): the original east-travelling
    /// trajectory, and a circular colony pattern, exactly as before.
    /// </summary>
    public double? ImpactComesFromDeg;
    /// <summary>
    /// Optional air burst (<see cref="ImpactorSpec.AirBurst"/>). The simulation then places only the remnant that reaches the
    /// ground (same speed, mass reduced by the air-burst share, radius by its cube root; nothing when all of it bursts in the
    /// air), and the colony assessment adds the air burst's blast and heat. Null (default): as before.
    /// </summary>
    public AirBurstSpec? AirBurst;
    /// <summary>Leave the impactor out (rest-state tests).</summary>
    public bool NoImpactor;

    // ---- time
    public double Cfl = 0.4;
    public double MaxDt = 0.1;
    /// <summary>Cap on simulated time for the block grid (s).</summary>
    public double MaxSimSeconds = 300;

    // ---- "crater stopped changing"
    /// <summary>Crater (depth, radius, volume) is measured every this much simulated time (s).</summary>
    public double CraterSampleSeconds = 1.0;
    /// <summary>The crater counts as stable when, over this window (s) ...</summary>
    public double StableWindowSeconds = 4.0;
    /// <summary>... its missing volume and its depth each grew by less than this fraction of their current values ...</summary>
    public double StableFraction = 0.03;
    /// <summary>... it is at least this old (s) ...</summary>
    public double MinCraterSeconds = 5.0;
    /// <summary>... and at least this big (km³).</summary>
    public double MinCraterKm3 = 0.5;

    // ---- settle (after the grid stops)
    /// <summary>Run the column slope relaxation that stands in for the crater collapse (modification) stage.</summary>
    public bool Settle = true;
    /// <summary>Steepest stable slope of the solid surface after collapse (degrees). Low, as large craters collapse to shallow bowls.</summary>
    public double SettleSlopeDeg = 12;
    /// <summary>Sweep cap for the relaxation.</summary>
    public int SettleMaxSweeps = 4_000;

    // ---- safety
    /// <summary>Stop if the non-potential energy (everything but the gravity ledger) exceeds this multiple of the impact energy.</summary>
    public double EnergyBudgetLimit = 2.0;
    /// <summary>
    /// Stop if blocks hold more than this fraction of the impact energy as "negative heat" (kinetic + elastic above their
    /// energy). The total stays exact either way; this catches a broken split, which the budget ratio cannot see.
    /// </summary>
    public double EnergySplitLimit = 0.5;

    // ---- activity thresholds (split when above; merge when below a third of these)
    public double SplitSpeedFinest = 1_000, SplitPressureFinest = 1e9;
    public double SplitSpeedFine = 15, SplitPressureFine = 3e6, SplitFillFine = 0.02, SplitMixFine = 0.05;
    public double SplitSpeedMedium = 1, SplitPressureMedium = 3e5;
    public double SplitSpeedCoarse = 0.1, SplitPressureCoarse = 3e4;
    public int MediumLevel = 8, CoarseLevel = 5;
    public double MergeFactor = 1.0 / 3.0;
    /// <summary>An awake block falls asleep when slower than this (m/s) ...</summary>
    public double SleepSpeed = 0.02;
    /// <summary>... and its pressure changed by less than this since the last regrid (Pa) ...</summary>
    public double SleepPressureChange = 2e4;
    /// <summary>... and its pressure is within this of its resting pressure (Pa): a still but compressed block must not sleep.</summary>
    public double SleepOverpressure = 5e6;

    // ---- material strength (solid-dominated blocks)
    /// <summary>Cohesion (Pa) of damaged rock.</summary>
    public double Cohesion = 1e6;
    /// <summary>Friction coefficient applied to the effective (rock-only) pressure.</summary>
    public double Friction = 0.1;
    /// <summary>Above this speed (m/s) rock is treated as fluidised (no strength).</summary>
    public double FluidSpeed = 30;
    /// <summary>Upper bound on block speed (m/s); faster momentum is turned into heat.</summary>
    public double MaxSpeed = 40_000;
    /// <summary>Kinetic-energy clamp (no block motion beyond its energy). Off only for experiments.</summary>
    public bool EnergyClamp = true;

    // ---- ejecta
    /// <summary>Low-density or above-sea-level blocks moving outward faster than this (m/s) become ballistic parcels.</summary>
    public double LaunchSpeed = 300;
    /// <summary>"Low density": natural fill below this.</summary>
    public double LaunchFill = 0.3;
    /// <summary>Cap on parcels in flight (memory bound).</summary>
    public int MaxParcels = 2_000_000;

    // ---- colonies (read after the run; they never change the simulation)
    /// <summary>
    /// Colonies to assess when the run finishes (<see cref="PlanetImpactSim.ColonyReports"/>). Empty by default: then nothing
    /// is evaluated and the run is exactly as without colonies. <see cref="Clone"/> shares this list.
    /// </summary>
    public List<ColonySite> Colonies = [];
    /// <summary>Latitude and longitude (degrees) of the impact point, for placing colonies. The oblique trajectory heads east unless <see cref="ImpactComesFromDeg"/> is set.</summary>
    public double ImpactLatitudeDeg, ImpactLongitudeDeg;

    public int EffectiveThreads => Math.Clamp(Threads, 1, ThreadCap);

    public double BlockSize(int level) => BaseBlockM / (1 << level);

    public PlanetConfig Clone() => (PlanetConfig)MemberwiseClone();

    /// <summary>Names accepted by <see cref="Preset"/>, coarsest first.</summary>
    public static readonly string[] PresetNames = ["coarse", "medium", "fine"];

    /// <summary>
    /// Resolution presets. coarse: 1 km finest blocks; medium: 500 m; fine: 250 m. Everything else is shared, so the presets
    /// differ only in detail and cost.
    /// </summary>
    public static PlanetConfig Preset(string name)
    {
        var c = new PlanetConfig { Name = name };
        switch (name)
        {
            case "coarse": c.MaxLevel = c.FineLevel = 9; c.MediumLevel = 7; c.CoarseLevel = 4; break;
            case "medium": c.MaxLevel = c.FineLevel = 10; c.MediumLevel = 8; c.CoarseLevel = 5; break;
            case "fine": c.MaxLevel = c.FineLevel = 11; c.MediumLevel = 9; c.CoarseLevel = 6; break;
            default: throw new ArgumentException($"unknown planet preset '{name}' (use {string.Join(", ", PresetNames)})");
        }
        return c;
    }

    /// <summary>A small, fast configuration for tests: 2 km finest blocks, a 30 km dynamic zone, short horizons.</summary>
    public static PlanetConfig Quick() => new()
    {
        Name = "quick",
        MaxLevel = 8, FineLevel = 8, MediumLevel = 6, CoarseLevel = 4,
        FinestRadiusM = 8_000, FineRadiusM = 8_000, DynamicRadiusM = 30_000, GradeSlope = 0.25,
        MaxSimSeconds = 5, MaxWallSeconds = 120, Threads = 2,
    };
}

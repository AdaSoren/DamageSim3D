namespace DamageSim3D.Core.GasFire;

/// <summary>
/// Tunables for the adaptive gas / fire simulation. Defaults are prototype values: physically motivated, tuned for a
/// readable result rather than for accuracy. Every field is a plain number so a config can be copied and tweaked in tests.
/// </summary>
public sealed class GasFireConfig
{
    // ---- time / grid / budget
    /// <summary>Fixed time step (s).</summary>
    public double Dt = 0.02;
    /// <summary>Fine block edge length (m). Fine blocks sit on one global grid, so blocks of different volumes never overlap.</summary>
    public float CellSize = 0.25f;
    /// <summary>Hard cap on active fine blocks (interior cells + vent-plume cells) across the whole ship.</summary>
    public int MaxActiveFineBlocks = 4000;
    /// <summary>Cap on fine cells inside one coarse block.</summary>
    public int MaxCellsPerPatch = 1500;
    /// <summary>A coarse block keeps at least this fraction of its volume as coarse remainder.</summary>
    public double MaxPatchVolumeFraction = 0.6;
    /// <summary>Fine blocks kept free for vent plumes (patches cannot use them).</summary>
    public int PlumeReserve = 600;
    /// <summary>Cells added around a burning patch edge per patch per step.</summary>
    public int MaxGrowthPerStep = 48;
    /// <summary>
    /// Threads for the per-step relaxation of fine patches (docs/gasfire.md, "Cost of a hit"): 1 (default) runs on the calling
    /// thread; more lets blocks relax side by side; 0 or less uses the thread pool's choice. Each block's relaxation reads and
    /// writes only that block, so results are bit for bit the same for every value. A property, not a field: it is a speed
    /// setting, not a tuning value, so it is left out of the config fingerprint and snapshots.
    /// </summary>
    public int RelaxParallelism { get; set; } = 1;

    // ---- atmosphere / contents
    public double AmbientTemperature = 293.15;
    public double CabinPressure = 101_325;
    /// <summary>Fuel tank ullage pressure (Pa): tanks are lightly pressurised for feed.</summary>
    public double FuelTankPressure = 130_000;
    /// <summary>Oxygen mass fraction of breathable air.</summary>
    public double O2MassFraction = 0.232;
    public double FuelDensity = 800;
    /// <summary>Fraction of a tank's component mass that is fuel.</summary>
    public double FuelMassFraction = 0.9;
    /// <summary>Maximum liquid fill of a tank's internal volume.</summary>
    public double MaxFuelFill = 0.9;
    /// <summary>Free (gas) volume fraction of the space around the modules (frames, pipes, clutter take the rest).</summary>
    public double SpacePorosity = 0.85;

    // ---- flow
    /// <summary>Orifice discharge coefficient for gas.</summary>
    public double Cd = 0.62;
    /// <summary>Discharge coefficient for liquid fuel.</summary>
    public double CdLiquid = 0.3;
    /// <summary>At most this fraction of the pressure-equalising mass may cross a hole in one step (stability).</summary>
    public double MaxEqualiseFraction = 0.45;
    /// <summary>Neighbour pressure-relaxation strength per face per step (stable below 1/3).</summary>
    public double RelaxAlpha = 0.25;
    /// <summary>Remainder coupling strength per exposed face per step.</summary>
    public double RemainderAlpha = 0.12;
    /// <summary>Turbulent mixing: fraction of the smaller cell's gas swapped across each face per step.</summary>
    public double MixBeta = 0.03;
    /// <summary>Mixing on faces next to a burning cell (fire-driven turbulence pulls in fresh air).</summary>
    public double FireMixBeta = 0.1;
    /// <summary>Heat conduction fraction of the temperature difference per face per step.</summary>
    public double ConductionKappa = 0.04;
    /// <summary>Flows smaller than this fraction of the hole cell's gas per step bypass layered routing (the hole cell alone supplies them).</summary>
    public double DirectFlowFraction = 0.05;
    /// <summary>Holes merge into an existing hole of the same block pair closer than this (m).</summary>
    public float HoleMergeDistance = 0.75f;
    /// <summary>Hole area cap (m²).</summary>
    public double MaxHoleArea = 4.0;
    /// <summary>A hole goes idle once the pressure difference across it is below this (Pa) and nothing else flows.</summary>
    public double HoleSettlePressure = 500;

    // ---- vent plume
    /// <summary>A vent cone of fine blocks is spawned while the flow through a hole exceeds this (kg/s).</summary>
    public double PlumeMinFlow = 0.3;
    /// <summary>The plume is retired once the leak is slow: upstream mass / flow above this (s).</summary>
    public double PlumeSlowTau = 60;
    /// <summary>A plume lives at least this long (s) once spawned.</summary>
    public double MinPlumeLifetime = 1.0;
    public int PlumeSlices = 10;

    // ---- fire
    public double FuelHeatOfCombustion = 43e6;
    /// <summary>kg O₂ per kg fuel (kerosene-like).</summary>
    public double StoichO2PerFuel = 3.4;
    public double IgnitionTemperature = 600;
    /// <summary>Below this O₂ mass fraction a flame starves (air is 0.232).</summary>
    public double MinO2Fraction = 0.12;
    /// <summary>Local gas speed (m/s) above which a flame is blown out.</summary>
    public double BlowoutVelocity = 25;
    /// <summary>Below this pressure (Pa) a flame cannot be sustained.</summary>
    public double MinBurnPressure = 15_000;
    /// <summary>Burn rate per cell: base + per-kg-of-fuel, capped (kg/s).</summary>
    public double BurnRateBase = 0.002, BurnRatePerKgFuel = 0.5, MaxCellBurnRate = 0.02;
    /// <summary>Fraction of combustion heat kept by the gas (the rest goes into structure: see fire damage).</summary>
    public double HeatRetainedFraction = 0.3;
    public double FlameTemperatureCap = 2200;
    /// <summary>Gas cools towards ambient with this time constant (s): structure is a big heat sink.</summary>
    public double CoolingTimeConstant = 3.0;
    /// <summary>Coarse remainders of touched blocks cool towards ambient with this time constant (s).</summary>
    public double CoarseCoolingTimeConstant = 20.0;
    /// <summary>Liquid fuel leaking through a hole without a plume lands on the cells this many layers past the hole.</summary>
    public int SprayLayers = 4;
    /// <summary>An ignition kernel holds a cell hot for this long (s) so arriving fuel spray can catch.</summary>
    public double IgnitionKernelTime = 1.0;
    public double IgnitionKernelTemperature = 1300;
    /// <summary>Module HP lost per kg of fuel burned in or next to it.</summary>
    public double FireDamagePerKgFuel = 3.0;
    /// <summary>Module HP lost per second per adjacent cell, per 1000 K above <see cref="HotGasDamageThreshold"/>.</summary>
    public double HotGasDamageRate = 0.4;
    public double HotGasDamageThreshold = 600;
    /// <summary>When true the simulation subtracts fire damage from <see cref="Ballistics.ShipDamageState.Hp"/>.</summary>
    public bool FireDamagesModules = true;

    // ---- oxygen level (docs/fire.md)
    /// <summary>
    /// Burn rate scales with the local O₂ mass fraction as (Y_O₂ / <see cref="O2MassFraction"/>)^n: 1 in normal air, about
    /// 0.5 just above starvation, more in enriched air. 0 turns the scaling off.
    /// </summary>
    public double OxygenBurnRateExponent = 1.0;
    /// <summary>Cap on the oxygen burn-rate factor (pure O₂ would give 4.3 with n = 1).</summary>
    public double MaxOxygenBurnFactor = 4.0;
    /// <summary>
    /// The flame temperature cap rises by this much (K) between normal air and pure O₂, in proportion to the enrichment
    /// (Y_O₂ − air) / (1 − air). Less nitrogen to heat means a hotter flame.
    /// </summary>
    public double EnrichedFlameTemperatureGain = 800;
    /// <summary>The ignition temperature drops by this share between normal air and pure O₂ (in proportion to the enrichment).</summary>
    public double EnrichedIgnitionDrop = 0.25;

    // ---- leaked oxidiser (contents blocks whose material has an OxidiserFraction)
    /// <summary>A leak into a space below this pressure (Pa) goes straight overboard: the space is already open to vacuum.</summary>
    public double LeakVentBelowPressure = 5000;
    /// <summary>
    /// A leak raises its space to at most this pressure (Pa); the rest boils off overboard (the solver's record already
    /// counts it as lost). A liquid pool that boils over time is not modelled.
    /// </summary>
    public double LeakMaxPressure = 3 * 101_325;

    // ---- metal fires (burnable structure, ComponentSpec.BurnableMassKg)
    /// <summary>Burn rate of one module's burning structure in normal air (kg/s); scaled by the oxygen factor and fire.burnRateScale.</summary>
    public double MetalBurnRate = 0.05;
    /// <summary>Below this O₂ mass fraction a metal fire gets no oxygen from the air (metals burn in leaner air than hydrocarbons).</summary>
    public double MetalMinO2Fraction = 0.08;
    /// <summary>kg O₂ per kg metal when the material gives no StoichO2PerKg (magnesium to MgO: 0.66).</summary>
    public double MetalStoichO2PerKg = 0.66;

    // ---- merge back to coarse
    public double MinPatchLifetime = 0.5;
    public double MergeTemperatureTolerance = 25;
    public double MergePressureTolerance = 0.03;
    /// <summary>A patch may merge regardless of speed once its block is this close to vacuum (Pa).</summary>
    public double MergeLowPressure = 2000;

    // ---- elapsed-time catch-up (GasFireSim.CatchUpTo / DamageSession.AdvanceTo); not used by the fixed Step()
    /// <summary>
    /// Big catch-up steps are at most this fraction of the shortest flow time constant (mass ÷ flow of any hole or block,
    /// tank ullage ÷ liquid outflow). Smaller is more accurate and slower.
    /// </summary>
    public double CatchUpAccuracy = 0.1;
    /// <summary>Longest big catch-up step, in <see cref="Dt"/> ticks (a power of two; 4096 × 20 ms ≈ 82 s).</summary>
    public int CatchUpMaxStepTicks = 4096;
    /// <summary>
    /// During a catch-up, a fine patch that is this old (s), has no fire, no ignition kernel and no cell at or above the
    /// ignition temperature is folded back into its coarse block, even if it has not fully evened out yet.
    /// </summary>
    public double CatchUpSettleAfter = 20;
    /// <summary>During a catch-up, a vent plume older than this (s) is retired; the leak continues at coarse level.</summary>
    public double CatchUpPlumeMaxAge = 20;
    /// <summary>
    /// Steady fires: after this long (s) since the last hit or ignition, a catch-up samples the fire's burn and damage rates over
    /// <see cref="CatchUpFireSampleTicks"/> fixed steps, then extrapolates them over one big step.
    /// </summary>
    public double CatchUpFireAfter = 10;
    public int CatchUpFireSampleTicks = 50;
    /// <summary>
    /// A steady-fire big step is at most this fraction of the time the block's spare O₂ lasts at its sampled net decline,
    /// or the patch's fuel at the sampled burn rate.
    /// </summary>
    public double CatchUpFireAccuracy = 0.05;
    /// <summary>Longest steady-fire big step, in ticks (a power of two; 1024 × 20 ms ≈ 20 s).</summary>
    public int CatchUpFireMaxStepTicks = 1024;

    public GasFireConfig Clone() => (GasFireConfig)MemberwiseClone();
}

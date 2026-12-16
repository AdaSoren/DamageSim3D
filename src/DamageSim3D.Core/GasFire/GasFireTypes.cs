using System.Numerics;
using DamageSim3D.Core.Geometry;

namespace DamageSim3D.Core.GasFire;

/// <summary>Mass units and gas constants. All masses are integers (<see cref="KgPerUnit"/> kg each) so every transfer is exact.</summary>
public static class GasUnits
{
    /// <summary>One mass unit = 1 µg. A long holds up to ~9×10⁹ kg, far beyond any ship.</summary>
    public const double KgPerUnit = 1e-9;
    public const double UnitsPerKg = 1e9;
    /// <summary>Specific gas constant (J/kg/K); one value for every gas in the prototype.</summary>
    public const double R = 287.0;
    public const double Gamma = 1.4;
    public const double Cv = 718.0;

    public static long ToUnits(double kg) => kg <= 0 ? 0 : (long)Math.Floor(kg * UnitsPerKg);
    public static double ToKg(long units) => units * KgPerUnit;
}

/// <summary>
/// A parcel of material in transit. Gas is O₂ + inert (N₂ and combustion products); fuel is liquid (spray or pool).
/// <see cref="HeatW"/> is Σ(units × K) of the gas, so mixing parcels averages temperature by mass.
/// </summary>
public struct GasPacket
{
    public long O2, Inert, Fuel;
    public double HeatW;

    public readonly long Gas => O2 + Inert;
    public readonly long Total => O2 + Inert + Fuel;
    public readonly bool IsEmpty => O2 == 0 && Inert == 0 && Fuel == 0;
    public readonly double Temperature(double fallback) => Gas > 0 ? HeatW / Gas : fallback;

    public void Add(in GasPacket o)
    {
        O2 += o.O2; Inert += o.Inert; Fuel += o.Fuel; HeatW += o.HeatW;
    }

    /// <summary>Removes and returns weight/totalWeight of this packet (exact integer split; the last share takes the rest).</summary>
    public GasPacket TakeShare(long weight, long totalWeight)
    {
        if (weight <= 0) return default;
        if (weight >= totalWeight)
        {
            var all = this;
            this = default;
            return all;
        }
        // Double split, clamped: the remainder is formed by integer subtraction, so the total stays exact.
        double f = (double)weight / totalWeight;
        GasPacket r;
        r.O2 = Math.Min(O2, (long)(O2 * f));
        r.Inert = Math.Min(Inert, (long)(Inert * f));
        r.Fuel = Math.Min(Fuel, (long)(Fuel * f));
        long g = Gas;
        r.HeatW = g > 0 ? HeatW * ((double)(r.O2 + r.Inert) / g) : 0;
        O2 -= r.O2; Inert -= r.Inert; Fuel -= r.Fuel; HeatW -= r.HeatW;
        return r;
    }
}

/// <summary>Exact gas moves between containers (O₂, inert, temperature triples).</summary>
public static class GasOps
{
    /// <summary>Moves up to <paramref name="m"/> units of gas (same composition as the source) into <paramref name="into"/>. Returns units moved.</summary>
    public static long Take(ref long o2, ref long inert, double t, long m, ref GasPacket into)
    {
        long total = o2 + inert;
        if (m > total) m = total;
        if (m <= 0) return 0;
        long mo = (long)((double)m * o2 / total);
        if (mo > o2) mo = o2;
        if (mo < 0) mo = 0;
        long mi = m - mo;
        if (mi > inert) { mi = inert; mo = m - mi; }
        o2 -= mo; inert -= mi;
        into.O2 += mo; into.Inert += mi; into.HeatW += (double)m * t;
        return m;
    }

    /// <summary>Adds the gas of a packet (not its fuel), mixing temperature by mass.</summary>
    public static void Put(ref long o2, ref long inert, ref double t, in GasPacket p)
    {
        long g0 = o2 + inert, add = p.O2 + p.Inert;
        if (add <= 0) return;
        long g1 = g0 + add;
        t = ((double)g0 * t + p.HeatW) / g1;
        o2 += p.O2; inert += p.Inert;
    }
}

public enum BlockKind : byte
{
    /// <summary>Free air space of one hull section between bulkheads (around the modules).</summary>
    Space,
    /// <summary>The inside of one module box.</summary>
    Module,
}

/// <summary>One fine block. Lives inside a <see cref="FinePatch"/>; all masses are integer units.</summary>
public struct FineCell
{
    public int IX, IY, IZ;
    public Vector3 Center;
    public long O2, Inert, Fuel;
    /// <summary>Gas temperature (K).</summary>
    public double T;
    /// <summary>Local gas speed from flow through the cell this step (m/s).</summary>
    public float Speed;
    /// <summary>Static pressure (Pa) for display: p − ½ρv².</summary>
    public float StaticPressure;
    public bool Burning;
    /// <summary>Fuel burn rate this step (kg/s).</summary>
    public float BurnRate;
    /// <summary>Remaining ignition-kernel time (s).</summary>
    public float Kernel;
    /// <summary>Module that this cell's fire heats (own module for module cells, adjacent box for space cells, -1 none).</summary>
    public short AdjModule;
    /// <summary>Faces open to the coarse remainder of the same block.</summary>
    public byte Exposed;

    public readonly long Gas => O2 + Inert;
}

/// <summary>Fine cells refining part of one coarse block.</summary>
public sealed class FinePatch
{
    internal FineCell[] Cells = new FineCell[64];
    internal int[] Nbr = new int[64 * 6];
    internal GasPacket[] Inflow = new GasPacket[64];
    internal double[] ScratchP = new double[64];
    internal double[] ScratchT = new double[64];
    internal double[] ScratchDT = new double[64];
    internal readonly Dictionary<(int, int, int), int> Lookup = new();

    public int Count { get; internal set; }
    /// <summary>Bumped whenever cells are added (invalidates hole routing caches).</summary>
    public int Version { get; internal set; }
    public double CreatedAt { get; internal set; }
    public int BurningCells { get; internal set; }
    public bool HadFire { get; internal set; }
    internal int ExtinguishStarved, ExtinguishBlown, ExtinguishBurnedOut;
    /// <summary>Fuel and O₂ burned in this patch since the catch-up's fire-rate sampling window started.</summary>
    internal long WinFuel, WinO2;
    /// <summary>Block O₂ (cells + remainder) when the sampling window started.</summary>
    internal long WinStartO2;

    public ReadOnlySpan<FineCell> CellSpan => Cells.AsSpan(0, Count);
    public ref FineCell Cell(int i) => ref Cells[i];

    internal void EnsureCapacity(int n)
    {
        if (Cells.Length >= n) return;
        int cap = Math.Max(n, Cells.Length * 2);
        Array.Resize(ref Cells, cap);
        Array.Resize(ref Inflow, cap);
        Array.Resize(ref ScratchP, cap);
        Array.Resize(ref ScratchT, cap);
        Array.Resize(ref ScratchDT, cap);
        int old = Nbr.Length;
        Array.Resize(ref Nbr, cap * 6);
        for (int i = old; i < Nbr.Length; i++) Nbr[i] = -1;
    }
}

/// <summary>
/// One coarse material block: a module interior or a hull space. Untouched blocks are plain data and cost nothing per
/// step. The O2/Inert/Fuel/T fields are the coarse <i>remainder</i>: what is not currently held by fine cells.
/// </summary>
public sealed class CoarseBlock
{
    public int Index { get; init; }
    public BlockKind Kind { get; init; }
    public int ModuleIndex { get; init; } = -1;
    public int SpaceIndex { get; init; }
    public string Name { get; init; } = "";
    /// <summary>Module box, or the bounding box of the hull section for spaces.</summary>
    public Aabb Box { get; init; }
    /// <summary>Gas + liquid capacity (m³), after porosity.</summary>
    public double InternalVolume { get; init; }
    public double Porosity { get; init; }
    public bool IsFuelTank { get; init; }

    public long O2, Inert, Fuel;
    public double T;
    public FinePatch? Patch;

    // Per-step aggregates (whole block: remainder + cells).
    public double Pressure { get; internal set; }
    public double MeanTemperature { get; internal set; }
    public long TotalGas { get; internal set; }
    public long TotalO2 { get; internal set; }
    public long TotalFuel { get; internal set; }
    public double GasVolume { get; internal set; }
    public double CellGasVolume { get; internal set; }
    internal bool Touched;
    /// <summary>Block pressure when the simulation was created (Pa).</summary>
    public double InitialPressure { get; internal set; }
}

/// <summary>Cached BFS layering of a patch from a hole's cell, used to route flow to/from the hole.</summary>
internal sealed class RouteCache
{
    public FinePatch? Patch;
    public int Version = -1;
    public int RootVersion = -1;
    public int Root = -1;
    public int[] Dist = Array.Empty<int>();
    /// <summary>
    /// Per cell (by index), the face directions to neighbours one layer nearer the hole (bit d set: <c>Nbr[i·6+d]</c> has
    /// distance − 1) and one layer farther (distance + 1). Cached with the layering so Drain and Fill skip the face scans.
    /// </summary>
    public byte[] TowardMask = Array.Empty<byte>(), AwayMask = Array.Empty<byte>();
    /// <summary>False after the layering is rebuilt until the masks are refilled.</summary>
    public bool MasksValid;
    /// <summary>Reached cells by descending distance.</summary>
    public int[] Order = Array.Empty<int>();
    public int OrderCount;
    public int TotalExposed;
    public Vector3 MouthPos;
    public float MouthRadius, BfsMouthRadius = -1;
    /// <summary>Mouth position the cached BFS was built from (kept so a snapshot can rebuild the exact same layering).</summary>
    public Vector3 BfsMouthPos;
    public int MouthCount;
}

/// <summary>A cone of fine gas blocks streaming out of a hole: rays × slices, advected one way.</summary>
public sealed class Plume
{
    public Vector3 Origin { get; internal set; }
    public Vector3 Axis { get; internal set; }
    public Vector3[] RayDirs { get; internal set; } = Array.Empty<Vector3>();
    public int Slices { get; internal set; }
    public float SliceLength { get; internal set; }
    public float HalfAngleDeg { get; internal set; }
    /// <summary>+1: towards side B of the hole (along its normal); -1: towards side A.</summary>
    public int Sign { get; internal set; }
    public double CreatedAt { get; internal set; }
    public bool IntoVacuum { get; internal set; }
    internal long[] O2 = Array.Empty<long>(), Inert = Array.Empty<long>(), Fuel = Array.Empty<long>();
    internal double[] T = Array.Empty<double>();
    public float ExitSpeed { get; internal set; }

    public int CellCount => RayDirs.Length * Slices;
    public Vector3 CellPosition(int ray, int slice) => Origin + RayDirs[ray] * ((slice + 0.5f) * SliceLength);
    public float CellRadius(int slice) =>
        MathF.Max(0.06f, (slice + 0.5f) * SliceLength * MathF.Tan(HalfAngleDeg * MathF.PI / 180f) / MathF.Max(1f, MathF.Sqrt(RayDirs.Length) * 0.6f));
    public long CellGas(int ray, int slice) => O2[ray * Slices + slice] + Inert[ray * Slices + slice];
    public long CellFuel(int ray, int slice) => Fuel[ray * Slices + slice];
    public double CellTemperature(int ray, int slice) => T[ray * Slices + slice];

    public long TotalMass()
    {
        long s = 0;
        for (int i = 0; i < O2.Length; i++) s += O2[i] + Inert[i] + Fuel[i];
        return s;
    }
}

/// <summary>A breach connecting block A to block B (or vacuum when <see cref="BlockB"/> is -1). Normal points from A to B.</summary>
public sealed class Hole
{
    public int Id { get; init; }
    public Ballistics.BreachKind Kind { get; init; }
    public int BlockA { get; init; }
    public int BlockB { get; init; }
    public Vector3 Position { get; init; }
    public Vector3 Normal { get; init; }
    public double Area { get; internal set; }
    public bool Active { get; internal set; } = true;
    public double OpenedAt { get; init; }
    /// <summary>Signed gas flow, positive from A to B (kg/s).</summary>
    public double MassFlow { get; internal set; }
    public double FuelFlow { get; internal set; }
    public double ExitSpeed { get; internal set; }
    public Plume? Plume { get; internal set; }
    /// <summary>The vent cone was retired as a slow leak; it is not respawned until the hole grows.</summary>
    public bool PlumeRetired { get; internal set; }
    internal readonly RouteCache RouteA = new(), RouteB = new();

    public double Diameter => Math.Sqrt(4 * Area / Math.PI);
}

/// <summary>
/// Exact mass bookkeeping. At every step:
/// O₂: initial = in blocks + vented + burned;
/// fuel: initial = in blocks + vented + burned;
/// inert: initial + produced = in blocks + vented (combustion products = burned fuel + burned O₂).
/// </summary>
public sealed class GasFireLedger
{
    public long InitialO2, InitialInert, InitialFuel;
    public long VentedO2, VentedInert, VentedFuel;
    public long BurnedFuel, BurnedO2, ProducedInert;
    /// <summary>
    /// Metal fires: burnable structure held by the sim at the start plus later changes from hits (the solver burns a share
    /// at the hit), metal burned by the sim, and O₂ bound into the solid oxide (a sink: it leaves the gas).
    /// metal: initial = held + burned; O₂: initial = held + vented + burned + bound.
    /// </summary>
    public long InitialMetal, BurnedMetal, BoundO2;

    public long VentedGas => VentedO2 + VentedInert;
    public long InitialTotal => InitialO2 + InitialInert + InitialFuel;
    public long VentedTotal => VentedO2 + VentedInert + VentedFuel;
}

public enum GasFireEventKind : byte
{
    Breach,
    Refined,
    Merged,
    PlumeOpened,
    PlumeClosed,
    Ignited,
    FireStarved,
    FireBlownOut,
    FireBurnedOut,
    ModuleDestroyedByFire,
    /// <summary>Leaked oxidiser entered a space's air (Note gives kg of O₂).</summary>
    OxidiserLeak,
    /// <summary>Leaked oxidiser went overboard (the space is open to vacuum).</summary>
    OxidiserVented,
    MetalFireLit,
    MetalFireOut,
}

public readonly record struct GasFireEvent(double Time, GasFireEventKind Kind, int Block, Vector3 Position, string Note);

/// <summary>Running statistics for UI and benchmarks (timings are wall-clock and not part of determinism).</summary>
public sealed class GasFireStats
{
    public int ActiveFineBlocks, PatchCells, PlumeCells, Patches, Plumes, ActiveHoles, Holes, BurningCells;
    public int PeakActiveFineBlocks;
    public long Steps;
    /// <summary>Big coarse steps taken by elapsed-time catch-ups (<see cref="GasFireSim.CatchUpTo"/>).</summary>
    public long MacroSteps;
    /// <summary>Steady-fire big steps taken by elapsed-time catch-ups.</summary>
    public long FireMacroSteps;
    public double LastStepMicroseconds, TotalStepMicroseconds, MaxStepMicroseconds;
    public int Ignitions, Starved, BlownOut, BurnedOut;
    public double FireDamageHp;
    public int CapHits;
    /// <summary>Cumulative per-phase wall time (µs): hole flows + plumes, relaxation, fire + growth.</summary>
    public double FlowMicroseconds, RelaxMicroseconds, FireMicroseconds;
}

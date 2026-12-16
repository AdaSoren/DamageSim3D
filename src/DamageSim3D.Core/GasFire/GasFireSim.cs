using System.Diagnostics;
using System.Numerics;
using System.Text;
using DamageSim3D.Core.Ballistics;
using DamageSim3D.Core.Geometry;
using DamageSim3D.Core.Model;

namespace DamageSim3D.Core.GasFire;

/// <summary>
/// Adaptive block-based gas and fire simulation.
///
/// <para><b>Coarse blocks.</b> Every module interior and each of the five hull spaces (aft peak, engineering, midship, bow,
/// fore peak) is one coarse block holding O₂, inert gas, liquid fuel and a temperature. Untouched blocks are plain data:
/// <see cref="Step"/> returns immediately while nothing is breached or burning.</para>
///
/// <para><b>Refinement.</b> A breach (from <see cref="HitReplay3D.Breaches"/>) opens a <see cref="Hole"/> between two blocks
/// (or a block and vacuum) and splits the volume around it, on both sides, into fine cells on a global grid. A cell takes
/// exactly its volume share of the block's remainder. Flow through a hole uses the orifice equation (choked or subsonic)
/// from block pressures; the mass is routed through the fine cells towards the hole (BFS layers, upwind composition), so
/// cells near the hole carry the flow speed, composition and temperature of the drain. Strong flows stream out as a
/// <see cref="Plume"/>: a cone of fine gas blocks that carries mass, fuel spray, pressure and speed out of the hole and
/// deposits it in vacuum (vented) or in the neighbouring space.</para>
///
/// <para><b>Fire.</b> Cells with fuel, enough O₂, enough pressure and heat burn (O₂:fuel 3.4:1), heat up, conduct heat to
/// neighbours (spread), starve when O₂ runs out, are blown out by fast flow, and damage the module they are in or next to.
/// Burning edges grow the patch.</para>
///
/// <para><b>Merge.</b> Once a patch has no fire and its pressure, temperature and flow have settled, its cells are folded
/// back into the coarse block. All masses are integers, so split, merge and every transfer conserve mass exactly; the only
/// sinks are vented (to vacuum) and burned, both counted in <see cref="Ledger"/>.</para>
///
/// Deterministic: no RNG, fixed iteration order, fixed time step.
/// </summary>
public sealed partial class GasFireSim
{
    private static readonly (int X, int Y, int Z)[] Dirs = { (1, 0, 0), (-1, 0, 0), (0, 1, 0), (0, -1, 0), (0, 0, 1), (0, 0, -1) };
    /// <summary>Spaces of the built-in layout (aft peak, engineering, midship, bow, fore peak).</summary>
    public const int DefaultSpaceCount = 5;

    /// <summary>Number of coarse spaces: the ship's (<see cref="ShipModel.SpaceCount"/>; 5 for the built-in layout).</summary>
    public int SpaceCount => Ship.SpaceCount;

    public ShipModel Ship { get; }
    public GasFireConfig Config { get; }
    public IReadOnlyList<CoarseBlock> Blocks => _blocks;
    public IReadOnlyList<Hole> Holes => _holes;
    public IReadOnlyList<GasFireEvent> Events => _events;
    public GasFireLedger Ledger { get; } = new();
    public GasFireStats Stats { get; } = new();
    public double Time { get; private set; }

    /// <summary>
    /// Simulated time in whole <see cref="GasFireConfig.Dt"/> ticks. <see cref="Step"/> adds one; an elapsed-time catch-up
    /// (<see cref="CatchUpTo"/>) may add many at once. The catch-up clock works in ticks so that it never drifts.
    /// </summary>
    public long Tick { get; private set; }

    /// <summary>True while anything can still change: an active hole, a fine patch or a plume.</summary>
    public bool IsActive => _activeHoles > 0 || _patchCount > 0 || _plumeCount > 0 || _metalLitCount > 0;

    /// <summary>No fine blocks are active (all patches merged, all plumes retired). Slow coarse leaks may still run.</summary>
    public bool IsSettled => _patchCount == 0 && _plumeCount == 0;

    private readonly List<CoarseBlock> _blocks = new();
    private readonly List<Hole> _holes = new();
    private readonly List<GasFireEvent> _events = new();
    private readonly List<int> _touched = new();
    private readonly double[] _fireDamage;
    // Per module: fire / hot-gas damage multiplier and hot-gas threshold (1 and the config value unless a module material is given).
    private readonly double[] _fireVulnerability;
    private readonly double[] _hotGasThreshold;
    private readonly bool[] _moduleBurning;
    private readonly bool[] _moduleOpened;
    private readonly float _h;
    private readonly double _h3;
    private readonly double _coolFactor;
    private int _activeFine, _patchCount, _plumeCount, _activeHoles, _plumeCells;
    private readonly List<(float D2, int X, int Y, int Z)> _candidates = new();
    private int[]?[] _modulesNear = [];
    private int[] _bfsQueue = new int[64];
    private const int MaxEvents = 512;
    private double _ignitionTime = -1;
    private readonly HashSet<int> _ignitedNow = new();

    public GasFireSim(ShipModel ship, GasFireConfig? config = null)
    {
        Ship = ship;
        Config = ShipFuel.Apply(ship, config ?? new GasFireConfig());
        (_fireVulnerability, _hotGasThreshold) = ShipFuel.ModuleFireData(ship, Config);
        _h = Config.CellSize;
        _h3 = (double)_h * _h * _h;
        _coolFactor = Math.Exp(-Config.Dt / Config.CoolingTimeConstant);
        _fireDamage = new double[ship.Modules.Count];
        _moduleBurning = new bool[ship.Modules.Count];
        _moduleOpened = new bool[ship.Modules.Count];
        _winDamage = new double[ship.Modules.Count];
        BuildBlocks();
        InitMetal();
        foreach (var b in _blocks)
        {
            Ledger.InitialO2 += b.O2;
            Ledger.InitialInert += b.Inert;
            Ledger.InitialFuel += b.Fuel;
            Refresh(b);
            b.InitialPressure = b.Pressure;
        }
        CaptureBaseline();
    }

    // ================================================================ construction

    private void BuildBlocks()
    {
        var spec = Ship.Spec;
        float L = spec.LengthM;
        var cfg = Config;
        double tAmb = cfg.AmbientTemperature;
        for (int s = 0; s < SpaceCount; s++)
        {
            float x0 = Ship.SpaceBoundsX[s], x1 = Ship.SpaceBoundsX[s + 1];
            double hull = ShipLayout3DBuilder.HullVolumeBetween(spec, x0, x1);
            double mods = 0;
            foreach (var m in Ship.Modules)
                if (m.Space == s) mods += m.VolumeM3;
            double vint = Math.Max(1.0, hull - mods) * cfg.SpacePorosity;
            var box = new Aabb(new Vector3(x0, Ship.Bounds.Min.Y, Ship.Bounds.Min.Z), new Vector3(x1, Ship.Bounds.Max.Y, Ship.Bounds.Max.Z));
            var b = new CoarseBlock
            {
                Index = _blocks.Count, Kind = BlockKind.Space, SpaceIndex = s, Name = Ship.SpaceNames[s], Box = box,
                InternalVolume = vint, Porosity = cfg.SpacePorosity, T = tAmb,
            };
            FillAir(b, cfg.CabinPressure, vint);
            _blocks.Add(b);
        }
        foreach (var m in Ship.Modules)
        {
            bool tank = m.Category == ComponentCategory.FuelTank;
            double por = m.Category switch
            {
                ComponentCategory.FuelTank => 0.95,
                ComponentCategory.Structure => 0.8,
                ComponentCategory.Bridge => 0.7,
                ComponentCategory.Cargo => 0.5,
                ComponentCategory.Sensor => 0.4,
                ComponentCategory.Weapon or ComponentCategory.Magazine => 0.3,
                _ => 0.2,
            };
            double vint = Math.Max(0.05, m.VolumeM3 * por);
            var b = new CoarseBlock
            {
                Index = _blocks.Count, Kind = BlockKind.Module, ModuleIndex = m.Index, SpaceIndex = m.Space,
                Name = m.Name, Box = m.Box, InternalVolume = vint, Porosity = por, IsFuelTank = tank, T = tAmb,
            };
            if (tank)
            {
                double fuelKg = Math.Min(cfg.FuelMassFraction * m.Spec.MassKg, cfg.MaxFuelFill * vint * cfg.FuelDensity);
                b.Fuel = GasUnits.ToUnits(fuelKg);
                FillAir(b, cfg.FuelTankPressure, vint - fuelKg / cfg.FuelDensity);
            }
            else FillAir(b, cfg.CabinPressure, vint);
            _blocks.Add(b);
        }
        _modulesNear = new int[]?[_blocks.Count];
    }

    private void FillAir(CoarseBlock b, double p, double vGas)
    {
        double kg = p * vGas / (GasUnits.R * b.T);
        long units = GasUnits.ToUnits(kg);
        b.O2 = (long)(units * Config.O2MassFraction);
        b.Inert = units - b.O2;
    }

    /// <summary>
    /// Scenario setup: spills <paramref name="kg"/> of liquid fuel into a block's coarse remainder (for example a fuel pool
    /// in a hull space). Added to <see cref="GasFireLedger.InitialFuel"/>, so the ledger stays balanced.
    /// </summary>
    public void AddFuel(CoarseBlock b, double kg)
    {
        long u = GasUnits.ToUnits(kg);
        b.Fuel += u;
        Ledger.InitialFuel += u;
        Refresh(b);
    }

    public CoarseBlock BlockForModule(int moduleIndex) => _blocks[SpaceCount + moduleIndex];
    public CoarseBlock SpaceBlock(int space) => _blocks[Math.Clamp(space, 0, SpaceCount - 1)];

    public int SpaceIndexAt(float x)
    {
        int s = 0;
        foreach (var st in Ship.BulkheadStations) if (x > st) s++;
        return s;
    }

    // ================================================================ aggregates / geometry

    private void Refresh(CoarseBlock b)
    {
        long o2 = b.O2, gas = b.O2 + b.Inert, fuel = b.Fuel;
        double heat = (double)gas * b.T;
        var p = b.Patch;
        if (p != null)
        {
            var cells = p.Cells;
            for (int i = 0; i < p.Count; i++)
            {
                ref var c = ref cells[i];
                long g = c.O2 + c.Inert;
                o2 += c.O2; gas += g; fuel += c.Fuel;
                heat += (double)g * c.T;
            }
        }
        b.TotalGas = gas; b.TotalO2 = o2; b.TotalFuel = fuel;
        b.MeanTemperature = gas > 0 ? heat / gas : b.T;
        double vint = b.InternalVolume;
        b.GasVolume = b.IsFuelTank ? Math.Max(0.05 * vint, vint - GasUnits.ToKg(fuel) / Config.FuelDensity) : vint;
        b.CellGasVolume = _h3 * b.Porosity * (b.GasVolume / vint);
        b.Pressure = GasUnits.ToKg(gas) * GasUnits.R * b.MeanTemperature / b.GasVolume;
    }

    /// <summary>Keeps a block's cached pressure current after gas moved in or out (temperature assumed unchanged).</summary>
    private static void Bump(CoarseBlock b, long dGas, long dFuel = 0)
    {
        b.TotalGas += dGas;
        b.TotalFuel += dFuel;
        b.Pressure = GasUnits.ToKg(b.TotalGas) * GasUnits.R * b.MeanTemperature / b.GasVolume;
    }

    private double RemainderVolume(CoarseBlock b)
    {
        int n = b.Patch?.Count ?? 0;
        return Math.Max(b.GasVolume - n * b.CellGasVolume, 0.02 * b.GasVolume);
    }

    private bool Inside(CoarseBlock b, Vector3 c)
    {
        if (b.Kind == BlockKind.Module) return b.Box.Contains(c);
        if (c.X < b.Box.Min.X || c.X > b.Box.Max.X) return false;
        if (!ShipLayout3DBuilder.InsideHull(Ship.Spec, c, 0.05f)) return false;
        // Only modules whose X range overlaps the block's can contain a point inside it (same answer as testing them all).
        var mods = Ship.Modules;
        foreach (int i in ModulesNear(b)) if (mods[i].Box.Contains(c)) return false;
        return true;
    }

    /// <summary>
    /// Per block: the modules whose X range comes within one fine cell of the block's (ascending index). A point inside the
    /// block can only be inside, or within <see cref="NearestModule"/>'s reach of, one of these; testing just these gives
    /// exactly the answers of testing every module (a speed-up for long ships with many modules).
    /// </summary>
    private int[] ModulesNear(CoarseBlock b)
    {
        if (_modulesNear[b.Index] is { } cached) return cached;
        var mods = Ship.Modules;
        var list = new List<int>();
        float lo = b.Box.Min.X - _h, hi = b.Box.Max.X + _h;
        for (int i = 0; i < mods.Count; i++)
            if (mods[i].Box.Max.X >= lo && mods[i].Box.Min.X <= hi) list.Add(i);
        return _modulesNear[b.Index] = list.ToArray();
    }

    private Vector3 CellCenter(int ix, int iy, int iz) => new((ix + 0.5f) * _h, (iy + 0.5f) * _h, (iz + 0.5f) * _h);
    private (int, int, int) KeyOf(Vector3 p) => ((int)MathF.Floor(p.X / _h), (int)MathF.Floor(p.Y / _h), (int)MathF.Floor(p.Z / _h));

    private void Touch(CoarseBlock b)
    {
        if (b.Touched) return;
        b.Touched = true;
        int idx = _touched.BinarySearch(b.Index);
        if (idx < 0) _touched.Insert(~idx, b.Index);
    }

    private void AddEvent(GasFireEventKind kind, int block, Vector3 pos, string note)
    {
        if (_events.Count < MaxEvents) _events.Add(new GasFireEvent(Time, kind, block, pos, note));
    }

    // ================================================================ refinement (split)

    /// <summary>Fine cells patches may still take: the global cap minus active blocks, keeping a reserve for vent plumes.</summary>
    private int PatchBudget() =>
        Math.Min(Config.MaxActiveFineBlocks - _activeFine, Config.MaxActiveFineBlocks - Config.PlumeReserve - (_activeFine - _plumeCells));

    private int PatchCap(CoarseBlock b) =>
        (int)Math.Min(Config.MaxCellsPerPatch, Math.Floor(Config.MaxPatchVolumeFraction * b.InternalVolume / (_h3 * b.Porosity)));

    /// <summary>
    /// Splits the part of <paramref name="b"/> within <paramref name="radius"/> of <paramref name="center"/> into fine cells
    /// (nearest first, within the per-block and global caps). Returns the number of cells added. Exactly mass-conserving.
    /// </summary>
    public int Refine(CoarseBlock b, Vector3 center, float radius)
    {
        Refresh(b);
        int budget = Math.Min(PatchBudget(), PatchCap(b) - (b.Patch?.Count ?? 0));
        if (budget <= 0) { Stats.CapHits++; return 0; }
        var p = b.Patch;
        _candidates.Clear();
        int x0 = (int)MathF.Floor((center.X - radius) / _h), x1 = (int)MathF.Floor((center.X + radius) / _h);
        int y0 = (int)MathF.Floor((center.Y - radius) / _h), y1 = (int)MathF.Floor((center.Y + radius) / _h);
        int z0 = (int)MathF.Floor((center.Z - radius) / _h), z1 = (int)MathF.Floor((center.Z + radius) / _h);
        float r2 = radius * radius;
        for (int ix = x0; ix <= x1; ix++)
        for (int iy = y0; iy <= y1; iy++)
        for (int iz = z0; iz <= z1; iz++)
        {
            var c = CellCenter(ix, iy, iz);
            float d2 = Vector3.DistanceSquared(c, center);
            if (d2 > r2) continue;
            if (p != null && p.Lookup.ContainsKey((ix, iy, iz))) continue;
            if (!Inside(b, c)) continue;
            _candidates.Add((d2, ix, iy, iz));
        }
        if (_candidates.Count == 0) return 0;
        _candidates.Sort((a, c) =>
        {
            int k = a.D2.CompareTo(c.D2);
            if (k != 0) return k;
            k = a.X.CompareTo(c.X);
            if (k != 0) return k;
            k = a.Y.CompareTo(c.Y);
            return k != 0 ? k : a.Z.CompareTo(c.Z);
        });
        if (p == null)
        {
            p = b.Patch = new FinePatch { CreatedAt = Time };
            _patchCount++;
            Touch(b);
        }
        int added = 0;
        for (int k = 0; k < _candidates.Count && added < budget; k++)
        {
            var (_, ix, iy, iz) = _candidates[k];
            AddCell(b, p, ix, iy, iz);
            added++;
        }
        if (added < _candidates.Count) Stats.CapHits++;
        p.Version++;
        Refresh(b);
        return added;
    }

    private void AddCell(CoarseBlock b, FinePatch p, int ix, int iy, int iz)
    {
        var center = CellCenter(ix, iy, iz);
        double vc = b.CellGasVolume, vr = RemainderVolume(b);
        double frac = Math.Min(0.5, vc / vr);
        var g = default(GasPacket);
        GasOps.Take(ref b.O2, ref b.Inert, b.T, (long)((b.O2 + b.Inert) * frac), ref g);
        long fuel = (long)(b.Fuel * frac);
        b.Fuel -= fuel;

        int idx = p.Count;
        p.EnsureCapacity(idx + 1);
        p.Count = idx + 1;
        var cell = new FineCell
        {
            IX = ix, IY = iy, IZ = iz, Center = center, O2 = g.O2, Inert = g.Inert, Fuel = fuel, T = b.T,
            AdjModule = (short)(b.Kind == BlockKind.Module ? b.ModuleIndex : NearestModule(b, center)),
        };
        for (int d = 0; d < 6; d++)
        {
            var (dx, dy, dz) = Dirs[d];
            if (p.Lookup.TryGetValue((ix + dx, iy + dy, iz + dz), out int j))
            {
                p.Nbr[idx * 6 + d] = j;
                p.Nbr[j * 6 + (d ^ 1)] = idx;
                p.Cells[j].Exposed--;
            }
            else
            {
                p.Nbr[idx * 6 + d] = -1;
                if (Inside(b, CellCenter(ix + dx, iy + dy, iz + dz))) cell.Exposed++;
            }
        }
        p.Cells[idx] = cell;
        p.Lookup[(ix, iy, iz)] = idx;
        _activeFine++;
    }

    /// <summary>The module within 0.75 cell of <paramref name="c"/> (a point inside <paramref name="b"/>), the last one on ties.</summary>
    private int NearestModule(CoarseBlock b, Vector3 c)
    {
        int best = -1;
        float bestD = 0.75f * _h;
        var mods = Ship.Modules;
        foreach (int i in ModulesNear(b))
        {
            float d = mods[i].Box.DistanceTo(c);
            if (d <= bestD) { bestD = d; best = i; }
        }
        return best;
    }

    // ================================================================ merge

    /// <summary>Folds every fine cell of <paramref name="b"/> back into its coarse remainder (exact).</summary>
    public void Merge(CoarseBlock b)
    {
        var p = b.Patch;
        if (p == null) return;
        for (int i = 0; i < p.Count; i++)
        {
            ref var c = ref p.Cells[i];
            var g = new GasPacket { O2 = c.O2, Inert = c.Inert, HeatW = (double)(c.O2 + c.Inert) * c.T };
            GasOps.Put(ref b.O2, ref b.Inert, ref b.T, g);
            b.Fuel += c.Fuel;
        }
        _activeFine -= p.Count;
        AddEvent(GasFireEventKind.Merged, b.Index, p.Count > 0 ? p.Cells[0].Center : b.Box.Center, $"{b.Name}: {p.Count} fine blocks merged back");
        b.Patch = null;
        _patchCount--;
        Refresh(b);
    }

    /// <summary>Merges every patch and flushes every plume (used by tests and the viewer's reset).</summary>
    public void MergeAll()
    {
        foreach (var h in _holes) if (h.Plume != null) RetirePlume(h);
        foreach (int bi in _touched.ToArray()) Merge(_blocks[bi]);
    }

    private bool ReadyToMerge(CoarseBlock b)
    {
        var p = b.Patch!;
        var cfg = Config;
        if (Time - p.CreatedAt < cfg.MinPatchLifetime || p.BurningCells > 0) return false;
        double vr = RemainderVolume(b), vc = b.CellGasVolume;
        double pr = GasUnits.ToKg(b.O2 + b.Inert) * GasUnits.R * b.T / vr;
        double tol = Math.Max(pr, 2000) * cfg.MergePressureTolerance;
        bool lowP = b.Pressure < cfg.MergeLowPressure;
        // A strong vent (a live plume) on this block keeps the fine detail; slow quasi-steady leaks do not.
        if (!lowP)
            foreach (var h in _holes)
                if (h.Plume != null && (h.BlockA == b.Index || h.BlockB == b.Index)) return false;
        for (int i = 0; i < p.Count; i++)
        {
            ref var c = ref p.Cells[i];
            if (c.Kernel > 0f) return false;
            if (Math.Abs(c.T - b.T) > cfg.MergeTemperatureTolerance) return false;
            double pc = GasUnits.ToKg(c.O2 + c.Inert) * GasUnits.R * c.T / vc;
            if (Math.Abs(pc - pr) > tol && !lowP) return false;
        }
        return true;
    }

    // ================================================================ breaches & ignition

    /// <summary>Feeds one shot's breaches and fuel-fire events into the simulation.</summary>
    public void ApplyShot(HitReplay3D replay, ShipDamageState? state = null)
    {
        _lastShotTime = Time;
        ResetFireWindow();
        var breaches = replay.HasBreaches ? replay.Breaches : null;
        if (breaches != null)
        {
            var order = Enumerable.Range(0, breaches.Count).OrderByDescending(i => breaches[i].DiameterM).ThenBy(i => i).ToArray();
            foreach (int i in order) AddBreach(breaches[i]);

            // Incendiary sources (bursts, jets, detonations) light any fuel already spilled into the space they open into.
            foreach (int i in order)
            {
                var br = breaches[i];
                if (br.Source is not (SegmentKind.BurstFragment or SegmentKind.HeatJet or SegmentKind.Detonation or SegmentKind.HeFragment)) continue;
                var (a, bb) = EndpointsOf(br);
                foreach (var blk in new[] { a, bb })
                {
                    if (blk == null || blk.Kind != BlockKind.Space) continue;
                    Refresh(blk);
                    if (blk.TotalFuel > GasUnits.ToUnits(0.05)) Ignite(blk, br.Position, 0.6f);
                }
            }
        }
        foreach (var e in replay.Events)
        {
            if (e.Kind != EventKind.FuelFire) continue;
            int mi = -1;
            float best = float.MaxValue;
            for (int m = 0; m < Ship.Modules.Count; m++)
            {
                if (Ship.Modules[m].Category != ComponentCategory.FuelTank) continue;
                float d = Vector3.DistanceSquared(Ship.Modules[m].Box.Center, e.Position);
                if (d < best) { best = d; mi = m; }
            }
            if (mi < 0) continue;
            var mb = BlockForModule(mi);
            bool any = false;
            if (breaches != null)
            {
                foreach (var br in breaches)
                {
                    if (br.Kind != BreachKind.ModuleWall || br.ModuleIndex != mi) continue;
                    any = true;
                    Ignite(mb, br.Position - br.Normal * (_h * 0.6f), 0.6f);
                    Ignite(SpaceBlock(mb.SpaceIndex), br.Position + br.Normal * (_h * 0.6f), 0.6f);
                }
            }
            if (!any) Ignite(mb, mb.Box.Center, 0.75f);
        }
        ApplyContents(replay, state);
        if (state != null) SyncFireFlags(state);
    }

    private (CoarseBlock A, CoarseBlock? B) EndpointsOf(BreachRecord br) => br.Kind switch
    {
        BreachKind.Hull => (SpaceBlock(SpaceIndexAt(br.Position.X)), null),
        BreachKind.Bulkhead => BulkheadSides(br.Position.X),
        _ => (BlockForModule(br.ModuleIndex), SpaceBlock(BlockForModule(br.ModuleIndex).SpaceIndex)),
    };

    private (CoarseBlock A, CoarseBlock B) BulkheadSides(float x)
    {
        var st = Ship.BulkheadStations;
        int k = 0;
        for (int i = 1; i < st.Count; i++) if (MathF.Abs(st[i] - x) < MathF.Abs(st[k] - x)) k = i;
        return (SpaceBlock(k), SpaceBlock(k + 1));
    }

    /// <summary>Opens (or enlarges) a hole for one breach and refines both sides around it.</summary>
    public Hole AddBreach(BreachRecord br)
    {
        var (a, b) = EndpointsOf(br);
        var n = br.Kind == BreachKind.Bulkhead ? Vector3.UnitX : br.Normal;
        double area = Math.PI * br.DiameterM * br.DiameterM * 0.25;
        if (br.Kind == BreachKind.ModuleWall && br.ModuleDestroyed && !_moduleOpened[br.ModuleIndex])
        {
            _moduleOpened[br.ModuleIndex] = true;
            var box = Ship.Modules[br.ModuleIndex].Box;
            area = Math.Max(area, Math.Min(2.0, 0.04 * box.SurfaceArea));
        }
        int bIdx = b?.Index ?? -1;
        Hole? hole = null;
        foreach (var h in _holes)
        {
            if (h.BlockA == a.Index && h.BlockB == bIdx && Vector3.Distance(h.Position, br.Position) < Config.HoleMergeDistance)
            {
                hole = h;
                break;
            }
        }
        if (hole != null)
        {
            hole.Area = Math.Min(Config.MaxHoleArea, hole.Area + area);
            hole.PlumeRetired = false;
        }
        else
        {
            hole = new Hole
            {
                Id = _holes.Count, Kind = br.Kind, BlockA = a.Index, BlockB = bIdx, Position = br.Position, Normal = n, OpenedAt = Time,
                Area = Math.Min(Config.MaxHoleArea, area), Active = false,
            };
            _holes.Add(hole);
            SetActive(hole, true);
            AddEvent(GasFireEventKind.Breach, a.Index, br.Position,
                $"{br.Kind} breach {a.Name} -> {(b?.Name ?? "vacuum")} ({br.DiameterM * 100:F1} cm)");
        }
        Touch(a);
        if (b != null) Touch(b);

        float d = (float)hole.Diameter;
        float radius = Math.Clamp(0.5f + 3f * d, 0.6f, 1.75f);
        int added = Refine(a, br.Position - n * (_h * 0.6f), radius);
        if (b != null) added += Refine(b, br.Position + n * (_h * 0.6f), radius);
        if (added > 0) AddEvent(GasFireEventKind.Refined, a.Index, br.Position, $"{added} fine blocks around the hole");

        // Wake every hole of both blocks (pressures will change).
        foreach (var h in _holes)
        {
            if (h.BlockA == a.Index || h.BlockB == a.Index || (b != null && (h.BlockA == b.Index || h.BlockB == b.Index)))
                SetActive(h, true);
        }
        return hole;
    }

    private void SetActive(Hole h, bool on)
    {
        if (h.Active == on) return;
        h.Active = on;
        _activeHoles += on ? 1 : -1;
    }

    /// <summary>Starts an ignition kernel: refines around <paramref name="pos"/> if needed and holds those cells hot.</summary>
    public void Ignite(CoarseBlock b, Vector3 pos, float radius)
    {
        if (b.Patch == null || !b.Patch.Lookup.ContainsKey(KeyOf(pos))) Refine(b, pos, MathF.Max(radius, 0.75f));
        var p = b.Patch;
        if (p == null) return;
        float r2 = radius * radius;
        int lit = 0;
        for (int i = 0; i < p.Count; i++)
        {
            ref var c = ref p.Cells[i];
            if (Vector3.DistanceSquared(c.Center, pos) > r2) continue;
            c.Kernel = (float)Config.IgnitionKernelTime;
            c.T = Math.Max(c.T, Config.IgnitionKernelTemperature);
            lit++;
        }
        if (_ignitionTime != Time) { _ignitionTime = Time; _ignitedNow.Clear(); }
        if (lit > 0 && _ignitedNow.Add(b.Index))
        {
            Stats.Ignitions++;
            AddEvent(GasFireEventKind.Ignited, b.Index, pos, $"Ignition source in {b.Name}");
        }
    }

    // ================================================================ step

    /// <summary>Advances one fixed step. Near-free (a flag check) while nothing is breached or burning.</summary>
    public void Step(ShipDamageState? state = null)
    {
        double dt = Config.Dt;
        if (!IsActive)
        {
            Time += dt;
            Tick++;
            Stats.LastStepMicroseconds = 0;
            return;
        }
        long t0 = Stopwatch.GetTimestamp();

        foreach (int bi in _touched)
        {
            var b = _blocks[bi];
            Refresh(b);
            var p = b.Patch;
            if (p == null) continue;
            for (int i = 0; i < p.Count; i++) p.Cells[i].Speed = 0f;
        }

        long t1 = Stopwatch.GetTimestamp();
        for (int i = 0; i < _holes.Count; i++)
        {
            var h = _holes[i];
            if (!h.Active)
            {
                // Idle holes wake up when flow elsewhere has changed the pressure across them.
                double pa = _blocks[h.BlockA].Pressure, pb = h.BlockB >= 0 ? _blocks[h.BlockB].Pressure : 0;
                if (Math.Abs(pa - pb) < Config.HoleSettlePressure * 2) continue;
                SetActive(h, true);
            }
            FlowHole(h, dt, false);
        }
        for (int i = 0; i < _holes.Count; i++)
            if (_holes[i].Plume != null) AdvectPlume(_holes[i], dt);
        long t2 = Stopwatch.GetTimestamp();

        Array.Clear(_moduleBurning);
        double coarseCool = Math.Exp(-dt / Config.CoarseCoolingTimeConstant), tAmb = Config.AmbientTemperature;
        if (Config.RelaxParallelism == 1 || _touched.Count < 2)
        {
            foreach (int bi in _touched)
            {
                var b = _blocks[bi];
                b.T = tAmb + (b.T - tAmb) * coarseCool;
                if (b.Patch == null) continue;
                Relax(b);
            }
        }
        else
        {
            // Cooling and relaxing a block touch only that block (its remainder and its own patch), so blocks run side by side
            // with exactly the serial results.
            var opts = new ParallelOptions { MaxDegreeOfParallelism = Config.RelaxParallelism > 0 ? Config.RelaxParallelism : -1 };
            Parallel.ForEach(_touched, opts, bi =>
            {
                var b = _blocks[bi];
                b.T = tAmb + (b.T - tAmb) * coarseCool;
                if (b.Patch != null) Relax(b);
            });
        }
        long t3 = Stopwatch.GetTimestamp();
        foreach (int bi in _touched)
        {
            var b = _blocks[bi];
            if (b.Patch != null) Fire(b, dt);
        }
        foreach (int bi in _touched)
        {
            var b = _blocks[bi];
            if (b.Patch is { BurningCells: > 0 }) Grow(b);
        }
        BurnMetal(dt, state);
        long t4 = Stopwatch.GetTimestamp();
        Stats.FlowMicroseconds += Stopwatch.GetElapsedTime(t1, t2).TotalMilliseconds * 1000;
        Stats.RelaxMicroseconds += Stopwatch.GetElapsedTime(t2, t3).TotalMilliseconds * 1000;
        Stats.FireMicroseconds += Stopwatch.GetElapsedTime(t3, t4).TotalMilliseconds * 1000;

        if (state != null) ApplyFireDamage(state);
        else Array.Clear(_fireDamage);

        // Retire plumes of slow leaks; idle quiet holes.
        foreach (var h in _holes)
        {
            if (h.Plume != null && ShouldRetirePlume(h)) RetirePlume(h);
        }

        if (Stats.Steps % 5 == 0)
        {
            foreach (int bi in _touched.ToArray())
            {
                var b = _blocks[bi];
                if (b.Patch != null && ReadyToMerge(b)) Merge(b);
            }
        }

        if (state != null) SyncFireFlags(state);

        Time += dt;
        Tick++;
        _winTicks++;
        Stats.Steps++;
        double us = Stopwatch.GetElapsedTime(t0).TotalMilliseconds * 1000.0;
        Stats.LastStepMicroseconds = us;
        Stats.TotalStepMicroseconds += us;
        Stats.MaxStepMicroseconds = Math.Max(Stats.MaxStepMicroseconds, us);
        UpdateStats();
    }

    /// <summary>Steps until <see cref="IsSettled"/> (no fine blocks) or <paramref name="maxSeconds"/> of simulated time. Returns steps taken.</summary>
    public int RunUntilSettled(double maxSeconds, ShipDamageState? state = null)
    {
        int steps = 0;
        double end = Time + maxSeconds;
        while (!IsSettled && Time < end) { Step(state); steps++; }
        return steps;
    }

    private void UpdateStats()
    {
        int plumeCells = 0, burning = 0, patchCells = 0;
        foreach (var h in _holes) if (h.Plume != null) plumeCells += h.Plume.CellCount;
        foreach (int bi in _touched)
        {
            var p = _blocks[bi].Patch;
            if (p == null) continue;
            patchCells += p.Count;
            burning += p.BurningCells;
        }
        Stats.PatchCells = patchCells;
        Stats.PlumeCells = plumeCells;
        Stats.ActiveFineBlocks = _activeFine;
        Stats.PeakActiveFineBlocks = Math.Max(Stats.PeakActiveFineBlocks, _activeFine);
        Stats.Patches = _patchCount;
        Stats.Plumes = _plumeCount;
        Stats.ActiveHoles = _activeHoles;
        Stats.Holes = _holes.Count;
        Stats.BurningCells = burning;
    }

    // ================================================================ hole flow

    private static double Orifice(double cdA, double pu, double tu, double pd)
    {
        if (pu <= pd || pu <= 0 || cdA <= 0) return 0;
        double r = pd / pu;
        double k = cdA * pu / Math.Sqrt(GasUnits.R * tu);
        if (r <= 0.5283) return k * 0.6847;
        const double g = GasUnits.Gamma;
        double term = 2 * g / (g - 1) * (Math.Pow(r, 2 / g) - Math.Pow(r, (g + 1) / g));
        return k * Math.Sqrt(Math.Max(term, 0));
    }

    /// <summary>
    /// Flow through one hole over <paramref name="dt"/>. The fixed step (<paramref name="macro"/> false) moves
    /// min(ṁ·dt, 45 % of the equalising mass). A catch-up macro step (only ever taken while no fine blocks exist and the step
    /// is a small fraction of every flow time constant) uses the exponential form x_eq·(1 − e^(−ṁ·dt/x_eq)), which is exact
    /// for choked venting to vacuum, and never opens a vent plume.
    /// </summary>
    private void FlowHole(Hole h, double dt, bool macro)
    {
        var cfg = Config;
        var a = _blocks[h.BlockA];
        var b = h.BlockB >= 0 ? _blocks[h.BlockB] : null;
        double pA = a.Pressure, pB = b?.Pressure ?? 0;
        double dp = pA - pB;
        int sign = dp >= 0 ? 1 : -1;
        var up = sign > 0 ? a : b!;
        var down = sign > 0 ? b : a;
        var upRoute = sign > 0 ? h.RouteA : h.RouteB;
        var downRoute = sign > 0 ? h.RouteB : h.RouteA;
        var upPos = h.Position - h.Normal * (sign * _h * 0.6f);
        var downPos = h.Position + h.Normal * (sign * _h * 0.6f);

        float mouth = (float)(0.5 * h.Diameter);
        h.RouteA.MouthRadius = mouth;
        h.RouteB.MouthRadius = mouth;
        var pkt = default(GasPacket);
        double fl = 0;
        if (Math.Abs(dp) > 1.0)
        {
            // Big catch-up steps move gas between coarse remainders only: a large pulse forced through fine cells would
            // flood them; the cells exchange with the remainder in the fixed steps that follow.
            if (!macro) EnsureRoot(upRoute, up, upPos);
            double tUp = !macro && upRoute.Root >= 0 ? up.Patch!.Cells[upRoute.Root].T : up.T;
            double pUp = Math.Max(pA, pB), pDown = Math.Min(pA, pB);
            if (up.IsFuelTank) fl = Math.Clamp(GasUnits.ToKg(up.TotalFuel) / cfg.FuelDensity / up.InternalVolume, 0, 0.95);
            double mdot = Orifice(cfg.Cd * h.Area * (1 - fl), pUp, tUp, pDown);
            // Mass that would equalise the two block pressures: dp / (R·Tu/Vu + R·Td/Vd); all of it for vacuum.
            double kU = GasUnits.R * up.MeanTemperature / up.GasVolume;
            double xEq = down == null ? GasUnits.ToKg(up.TotalGas) : (pUp - pDown) / (kU + GasUnits.R * down.MeanTemperature / down.GasVolume);
            double rhoU = pUp / (GasUnits.R * tUp);
            double m = macro
                ? (xEq > 0 && mdot > 0 ? xEq * (1 - Math.Exp(-mdot * dt / xEq)) : 0)
                : Math.Min(mdot * dt, cfg.MaxEqualiseFraction * Math.Max(xEq, 0));
            long mu = GasUnits.ToUnits(m);
            if (mu > 0)
            {
                if (macro) GasOps.Take(ref up.O2, ref up.Inert, up.T, mu, ref pkt);
                else pkt = Drain(up, upRoute, mu, dt);
            }
            Bump(up, -pkt.Gas);
            h.ExitSpeed = Math.Min(Math.Sqrt(GasUnits.Gamma * GasUnits.R * tUp), mdot / Math.Max(rhoU * cfg.Cd * h.Area, 1e-9));
            if (pkt.Gas > 0 && !macro) MarkMouthSpeed(up, upRoute, (float)h.ExitSpeed);

            // Liquid fuel pushed out of a pressurised tank.
            if (fl > 0 && pUp - pDown > 1000)
            {
                double fkg = cfg.CdLiquid * h.Area * fl * Math.Sqrt(2 * cfg.FuelDensity * (pUp - pDown)) * dt;
                long want = GasUnits.ToUnits(fkg);
                if (macro)
                {
                    long got = Math.Min(want, up.Fuel);
                    up.Fuel -= got;
                    pkt.Fuel += got;
                }
                else pkt.Fuel += TakeFuel(up, upRoute, want);
                Bump(up, 0, -pkt.Fuel);
            }
        }
        h.MassFlow = sign * GasUnits.ToKg(pkt.Gas) / dt;
        h.FuelFlow = GasUnits.ToKg(pkt.Fuel) / dt;
        if (pkt.IsEmpty) h.ExitSpeed = 0;

        double flow = GasUnits.ToKg(pkt.Total) / dt;
        if (h.Plume != null && h.Plume.Sign != sign && !pkt.IsEmpty) RetirePlume(h);
        if (!macro && h.Plume == null && !h.PlumeRetired && flow >= cfg.PlumeMinFlow && SlowTau(h, up) < cfg.PlumeSlowTau) CreatePlume(h, sign);

        if (h.Plume != null) Inject(h.Plume, ref pkt);
        else if (!pkt.IsEmpty && macro) DeliverCoarse(down, ref pkt);
        else if (!pkt.IsEmpty) Deliver(down, downRoute, downPos, ref pkt);

        if (Math.Abs(dp) < cfg.HoleSettlePressure && h.FuelFlow == 0 && h.Plume == null) SetActive(h, false);
    }

    /// <summary>The cells in the hole's opening move at the orifice exit speed (this is what blows flames out at a breach).</summary>
    private static void MarkMouthSpeed(CoarseBlock b, RouteCache rc, float v)
    {
        var p = b.Patch;
        if (p == null || rc.Root < 0 || rc.Patch != p) return;
        if (rc.Version == p.Version && rc.MouthCount > 0)
        {
            for (int k = 0; k < rc.MouthCount; k++)
            {
                ref var c = ref p.Cells[rc.Order[rc.OrderCount - 1 - k]];
                if (c.Speed < v) c.Speed = v;
            }
        }
        else if (p.Cells[rc.Root].Speed < v) p.Cells[rc.Root].Speed = v;
    }

    private double SlowTau(Hole h, CoarseBlock up)
    {
        // Gas only: a weeping liquid leak through a small hole is quasi-steady and needs no fine detail.
        double f = Math.Abs(h.MassFlow);
        return f <= 1e-9 ? double.PositiveInfinity : GasUnits.ToKg(up.TotalGas) / f;
    }

    private long TakeFuel(CoarseBlock b, RouteCache rc, long want)
    {
        long got = 0;
        if (rc.Root >= 0 && b.Patch != null)
        {
            ref var c = ref b.Patch.Cells[rc.Root];
            long t = Math.Min(want, c.Fuel);
            c.Fuel -= t; got += t;
        }
        long r = Math.Min(want - got, b.Fuel);
        b.Fuel -= r; got += r;
        return got;
    }

    /// <summary>Delivers a packet into a block's coarse remainder (or vacuum), bypassing fine cells (big catch-up steps).</summary>
    private void DeliverCoarse(CoarseBlock? down, ref GasPacket pkt)
    {
        if (down == null)
        {
            Ledger.VentedO2 += pkt.O2; Ledger.VentedInert += pkt.Inert; Ledger.VentedFuel += pkt.Fuel;
            pkt = default;
            return;
        }
        Bump(down, pkt.Gas, pkt.Fuel);
        down.Fuel += pkt.Fuel;
        GasOps.Put(ref down.O2, ref down.Inert, ref down.T, pkt);
        pkt = default;
    }

    private void Deliver(CoarseBlock? down, RouteCache downRoute, Vector3 pos, ref GasPacket pkt)
    {
        if (down == null)
        {
            Ledger.VentedO2 += pkt.O2; Ledger.VentedInert += pkt.Inert; Ledger.VentedFuel += pkt.Fuel;
            pkt = default;
            return;
        }
        EnsureRoot(downRoute, down, pos);
        if (pkt.Fuel > 0 && down.Patch != null) EnsureRoute(downRoute, down, downRoute.MouthPos);
        Bump(down, pkt.Gas, pkt.Fuel);
        if (pkt.Fuel > 0) DepositFuel(down, downRoute, pos, pkt.Fuel, spread: true);
        pkt.Fuel = 0;
        Fill(down, downRoute, ref pkt);
    }

    /// <summary>Fuel spray landing at <paramref name="pos"/> (plume ray end) or, with <paramref name="spread"/>, over the first cell layers past the hole.</summary>
    private void DepositFuel(CoarseBlock b, RouteCache rc, Vector3 pos, long fuel, bool spread = false)
    {
        var p = b.Patch;
        if (p != null)
        {
            if (spread && rc.Root >= 0 && rc.Patch == p && rc.Version == p.Version)
            {
                // Spray fans out: share it over the cells 1..SprayLayers layers from the hole.
                int maxD = Config.SprayLayers, cnt = 0;
                for (int k = 0; k < rc.OrderCount; k++) { int d = rc.Dist[rc.Order[k]]; if (d >= 1 && d <= maxD) cnt++; }
                if (cnt > 0)
                {
                    long left = fuel;
                    for (int k = 0; k < rc.OrderCount && cnt > 0; k++)
                    {
                        int i = rc.Order[k];
                        int d = rc.Dist[i];
                        if (d < 1 || d > maxD) continue;
                        long part = left / cnt;
                        p.Cells[i].Fuel += part;
                        left -= part; cnt--;
                    }
                    return;
                }
            }
            if (p.Lookup.TryGetValue(KeyOf(pos), out int j)) { p.Cells[j].Fuel += fuel; return; }
            if (rc.Root >= 0 && rc.Patch == p) { p.Cells[rc.Root].Fuel += fuel; return; }
        }
        b.Fuel += fuel;
    }

    // ---------------------------------------------------------------- routing through fine cells

    /// <summary>Finds the hole's cell in the block's patch (cheap; cells are only ever appended so indices stay valid).</summary>
    private void EnsureRoot(RouteCache rc, CoarseBlock b, Vector3 pos)
    {
        var p = b.Patch;
        rc.MouthPos = pos;
        if (p == null) { rc.Patch = null; rc.Root = -1; rc.OrderCount = 0; rc.Version = -1; return; }
        if (rc.Patch == p && rc.RootVersion == p.Version) return;
        if (rc.Patch != p) rc.Version = -1;
        rc.Patch = p; rc.RootVersion = p.Version;
        int n = p.Count;
        if (!p.Lookup.TryGetValue(KeyOf(pos), out int root))
        {
            root = 0;
            float best = float.MaxValue;
            for (int i = 0; i < n; i++)
            {
                float d = Vector3.DistanceSquared(p.Cells[i].Center, pos);
                if (d < best) { best = d; root = i; }
            }
        }
        if (root != rc.Root) rc.Version = -1;
        rc.Root = root;
    }

    private void EnsureRoute(RouteCache rc, CoarseBlock b, Vector3 pos)
    {
        EnsureRoot(rc, b, pos);
        var p = b.Patch;
        if (p == null || (rc.Version == p.Version && rc.BfsMouthRadius == rc.MouthRadius)) return;
        rc.Version = p.Version;
        rc.BfsMouthRadius = rc.MouthRadius;
        rc.BfsMouthPos = rc.MouthPos;
        int n = p.Count;
        int root = rc.Root;
        if (rc.Dist.Length < n) { rc.Dist = new int[Math.Max(n, rc.Dist.Length * 2)]; rc.Order = new int[rc.Dist.Length]; }
        if (_bfsQueue.Length < n) _bfsQueue = new int[Math.Max(n, _bfsQueue.Length * 2)];
        Array.Fill(rc.Dist, -1, 0, n);
        int head = 0, tail = 0;
        _bfsQueue[tail++] = root;
        rc.Dist[root] = 0;
        // The hole mouth: every cell within the hole radius of the breach is a layer-0 cell (big holes are many cells wide).
        float mr = rc.MouthRadius + 0.5f * _h;
        if (rc.MouthRadius > 0.5f * _h)
        {
            float mr2 = mr * mr;
            var mp = rc.MouthPos;
            for (int i = 0; i < n; i++)
            {
                if (i == root || Vector3.DistanceSquared(p.Cells[i].Center, mp) > mr2) continue;
                rc.Dist[i] = 0;
                _bfsQueue[tail++] = i;
            }
        }
        rc.MouthCount = tail;
        while (head < tail)
        {
            int i = _bfsQueue[head++];
            for (int d = 0; d < 6; d++)
            {
                int j = p.Nbr[i * 6 + d];
                if (j < 0 || rc.Dist[j] >= 0) continue;
                rc.Dist[j] = rc.Dist[i] + 1;
                _bfsQueue[tail++] = j;
            }
        }
        // Descending distance = reverse BFS order.
        int exposed = 0;
        for (int k = 0; k < tail; k++)
        {
            int i = _bfsQueue[tail - 1 - k];
            rc.Order[k] = i;
            exposed += p.Cells[i].Exposed;
        }
        rc.OrderCount = tail;
        rc.TotalExposed = exposed;
        rc.MasksValid = false;
    }

    /// <summary>Fills the route's per-cell toward / away face masks for the current layering (on first use after a rebuild).</summary>
    private static void EnsureMasks(RouteCache rc, FinePatch p)
    {
        if (rc.MasksValid) return;
        rc.MasksValid = true;
        if (rc.TowardMask.Length < rc.Dist.Length) { rc.TowardMask = new byte[rc.Dist.Length]; rc.AwayMask = new byte[rc.Dist.Length]; }
        var dist = rc.Dist;
        var nbr = p.Nbr;
        for (int k = 0; k < rc.OrderCount; k++)
        {
            int i = rc.Order[k];
            int d0 = dist[i];
            byte toward = 0, away = 0;
            for (int d = 0; d < 6; d++)
            {
                int j = nbr[i * 6 + d];
                if (j < 0) continue;
                int dj = dist[j];
                if (dj == d0 - 1) toward |= (byte)(1 << d);
                else if (dj == d0 + 1) away |= (byte)(1 << d);
            }
            rc.TowardMask[i] = toward;
            rc.AwayMask[i] = away;
        }
    }

    /// <summary>
    /// Takes <paramref name="m"/> units of gas out of block <paramref name="b"/> through the hole at the route root. Every
    /// reached cell gives its volume share (uniform depressurisation); the remainder's share enters through the exposed
    /// faces; everything is passed layer by layer towards the hole, mixing as it goes (upwind composition).
    /// </summary>
    private GasPacket Drain(CoarseBlock b, RouteCache rc, long m, double dt)
    {
        var result = default(GasPacket);
        var p = b.Patch;
        if (p == null || rc.Root < 0)
        {
            GasOps.Take(ref b.O2, ref b.Inert, b.T, m, ref result);
            return result;
        }
        ref var rootCell = ref p.Cells[rc.Root];
        if (m < Config.DirectFlowFraction * (rootCell.O2 + rootCell.Inert))
        {
            // Small leak: the hole cell supplies it; relaxation refills the cell from its neighbours.
            long got = GasOps.Take(ref rootCell.O2, ref rootCell.Inert, rootCell.T, m, ref result);
            AddSpeed(ref rootCell, got, b.CellGasVolume, (double)_h * _h * dt);
            return result;
        }
        EnsureRoute(rc, b, rc.MouthPos);
        EnsureMasks(rc, p);
        int n = rc.OrderCount;
        long s = (long)(m * (b.CellGasVolume / b.GasVolume));
        if (s * n > m) s = m / n;
        long mr = m - s * n;
        var order = rc.Order;
        var inflow = p.Inflow;
        for (int k = 0; k < n; k++) inflow[order[k]] = default;
        var rp = default(GasPacket);
        GasOps.Take(ref b.O2, ref b.Inert, b.T, mr, ref rp);
        SpreadToExposed(p, rc, ref rp);

        double h2dt = (double)_h * _h * dt, vc = b.CellGasVolume;
        var cells = p.Cells;
        var dist = rc.Dist;
        var toward = rc.TowardMask;
        var nbr = p.Nbr;
        for (int k = 0; k < n; k++)
        {
            int i = order[k];
            ref var c = ref cells[i];
            ref var inf = ref inflow[i];
            GasOps.Put(ref c.O2, ref c.Inert, ref c.T, inf);
            long want = inf.Gas + s;
            var o = default(GasPacket);
            long moved = GasOps.Take(ref c.O2, ref c.Inert, c.T, want, ref o);
            AddSpeed(ref c, moved, vc, h2dt);
            if (dist[i] == 0) { result.Add(o); continue; }
            uint mask = toward[i];
            int cnt = BitOperations.PopCount(mask);
            while (mask != 0)
            {
                int d = BitOperations.TrailingZeroCount(mask);
                mask &= mask - 1;
                inflow[nbr[i * 6 + d]].Add(o.TakeShare(1, cnt));
                cnt--;
            }
        }
        return result;
    }

    /// <summary>Puts gas into block <paramref name="b"/> at the route root and spreads it outwards layer by layer.</summary>
    private void Fill(CoarseBlock b, RouteCache rc, ref GasPacket gas)
    {
        var p = b.Patch;
        if (gas.Gas <= 0) { gas = default; return; }
        if (p == null || rc.Root < 0)
        {
            GasOps.Put(ref b.O2, ref b.Inert, ref b.T, gas);
            gas = default;
            return;
        }
        ref var rootCell = ref p.Cells[rc.Root];
        if (gas.Gas < Config.DirectFlowFraction * (rootCell.O2 + rootCell.Inert))
        {
            GasOps.Put(ref rootCell.O2, ref rootCell.Inert, ref rootCell.T, gas);
            AddSpeed(ref rootCell, gas.Gas, b.CellGasVolume, (double)_h * _h * Config.Dt);
            gas = default;
            return;
        }
        EnsureRoute(rc, b, rc.MouthPos);
        EnsureMasks(rc, p);
        int n = rc.OrderCount;
        long m = gas.Gas;
        long s = (long)(m * (b.CellGasVolume / b.GasVolume));
        if (s * n > m) s = m / n;
        var order = rc.Order;
        var inflow = p.Inflow;
        for (int k = 0; k < n; k++) inflow[order[k]] = default;
        gas.Fuel = 0;
        // Bfs order is descending distance, so the mouth cells are the last MouthCount entries.
        for (int k = 0, left = rc.MouthCount; k < rc.MouthCount; k++, left--)
            inflow[order[n - 1 - k]].Add(gas.TakeShare(1, left));
        gas = default;
        var toRem = default(GasPacket);
        double h2dt = (double)_h * _h * Config.Dt, vc = b.CellGasVolume;
        var cells = p.Cells;
        var away = rc.AwayMask;
        var nbr = p.Nbr;
        for (int k = n - 1; k >= 0; k--)
        {
            int i = order[k];
            ref var c = ref cells[i];
            ref var inf = ref inflow[i];
            GasOps.Put(ref c.O2, ref c.Inert, ref c.T, inf);
            long outM = inf.Gas - s;
            if (outM <= 0) continue;
            uint mask = away[i];
            int cnt = BitOperations.PopCount(mask);
            int e = c.Exposed;
            long total = cnt + e;
            if (total == 0) continue;
            var o = default(GasPacket);
            long moved = GasOps.Take(ref c.O2, ref c.Inert, c.T, outM, ref o);
            AddSpeed(ref c, moved, vc, h2dt);
            while (mask != 0)
            {
                int d = BitOperations.TrailingZeroCount(mask);
                mask &= mask - 1;
                inflow[nbr[i * 6 + d]].Add(o.TakeShare(1, total));
                total--;
            }
            if (e > 0) toRem.Add(o.TakeShare(e, total));
        }
        GasOps.Put(ref b.O2, ref b.Inert, ref b.T, toRem);
    }

    private static void AddSpeed(ref FineCell c, long moved, double vc, double h2dt)
    {
        if (moved <= 0) return;
        double rho = Math.Max(GasUnits.ToKg(c.O2 + c.Inert + moved) / vc, 1e-3);
        c.Speed = (float)Math.Min(2000.0, c.Speed + GasUnits.ToKg(moved) / (rho * h2dt));
    }

    private static void SpreadToExposed(FinePatch p, RouteCache rc, ref GasPacket rp)
    {
        if (rp.IsEmpty) return;
        if (rc.TotalExposed == 0) { p.Inflow[rc.Root].Add(rp); rp = default; return; }
        long remaining = rc.TotalExposed;
        for (int k = 0; k < rc.OrderCount && remaining > 0; k++)
        {
            int i = rc.Order[k];
            int e = p.Cells[i].Exposed;
            if (e == 0) continue;
            p.Inflow[i].Add(rp.TakeShare(e, remaining));
            remaining -= e;
        }
    }

    // ---------------------------------------------------------------- plume (vent cone of fine blocks)

    private void CreatePlume(Hole h, int sign)
    {
        float d = (float)h.Diameter;
        int rays = d < 0.08f ? 7 : 19;
        int slices = Config.PlumeSlices;
        if (_activeFine + rays * slices > Config.MaxActiveFineBlocks) { Stats.CapHits++; return; }
        bool vac = sign > 0 && h.BlockB < 0;
        float half = vac ? 28f : 16f;
        var axis = Vector3.Normalize(h.Normal * sign);
        var helper = MathF.Abs(axis.Z) < 0.9f ? Vector3.UnitZ : Vector3.UnitX;
        var u = Vector3.Normalize(Vector3.Cross(axis, helper));
        var w = Vector3.Cross(axis, u);
        var dirs = new Vector3[rays];
        dirs[0] = axis;
        for (int r = 1; r < rays; r++)
        {
            bool inner = r <= 6;
            float ang = (inner ? half * 0.5f : half) * MathF.PI / 180f;
            int k = inner ? r - 1 : r - 7;
            int ringN = inner ? 6 : 12;
            float phi = (k + (inner ? 0f : 0.5f)) * 2f * MathF.PI / ringN;
            dirs[r] = Vector3.Normalize(axis * MathF.Cos(ang) + (u * MathF.Cos(phi) + w * MathF.Sin(phi)) * MathF.Sin(ang));
        }
        int nCells = rays * slices;
        var pl = new Plume
        {
            Origin = h.Position + axis * 0.02f, Axis = axis, RayDirs = dirs, Slices = slices, SliceLength = MathF.Max(_h, MathF.Min(0.5f, d)),
            HalfAngleDeg = half, Sign = sign, CreatedAt = Time, IntoVacuum = vac,
            O2 = new long[nCells], Inert = new long[nCells], Fuel = new long[nCells], T = new double[nCells],
        };
        Array.Fill(pl.T, Config.AmbientTemperature);
        h.Plume = pl;
        _plumeCount++;
        _activeFine += nCells;
        _plumeCells += nCells;
        AddEvent(GasFireEventKind.PlumeOpened, h.BlockA, h.Position, $"Vent cone ({rays}x{slices} blocks{(vac ? ", to vacuum" : "")})");
    }

    private static void Inject(Plume pl, ref GasPacket pkt)
    {
        int rays = pl.RayDirs.Length;
        for (int r = 0; r < rays; r++)
        {
            var part = pkt.TakeShare(1, rays - r);
            int i = r * pl.Slices;
            long g0 = pl.O2[i] + pl.Inert[i], add = part.Gas;
            if (add > 0) pl.T[i] = ((double)g0 * pl.T[i] + part.HeatW) / (g0 + add);
            pl.O2[i] += part.O2; pl.Inert[i] += part.Inert; pl.Fuel[i] += part.Fuel;
        }
    }

    private void AdvectPlume(Hole h, double dt)
    {
        var pl = h.Plume!;
        pl.ExitSpeed = (float)Math.Max(h.ExitSpeed, 50);
        double f = Math.Min(1.0, pl.ExitSpeed * dt / pl.SliceLength);
        int S = pl.Slices;
        CoarseBlock? dest = pl.Sign > 0 ? (h.BlockB >= 0 ? _blocks[h.BlockB] : null) : _blocks[h.BlockA];
        var route = pl.Sign > 0 ? h.RouteB : h.RouteA;
        var toDest = default(GasPacket);
        for (int r = 0; r < pl.RayDirs.Length; r++)
        {
            int baseI = r * S;
            // Last slice empties into the destination.
            int last = baseI + S - 1;
            toDest.O2 += pl.O2[last]; toDest.Inert += pl.Inert[last];
            toDest.HeatW += (double)(pl.O2[last] + pl.Inert[last]) * pl.T[last];
            if (pl.Fuel[last] > 0)
            {
                if (dest == null) Ledger.VentedFuel += pl.Fuel[last];
                else
                {
                    EnsureRoot(route, dest, h.Position + pl.Axis * (_h * 0.6f));
                    DepositFuel(dest, route, pl.CellPosition(r, S - 1), pl.Fuel[last]);
                }
            }
            pl.O2[last] = pl.Inert[last] = pl.Fuel[last] = 0;
            for (int s = S - 2; s >= 0; s--)
            {
                int a = baseI + s, b = a + 1;
                long mo = f >= 0.999 ? pl.O2[a] : (long)(pl.O2[a] * f);
                long mi = f >= 0.999 ? pl.Inert[a] : (long)(pl.Inert[a] * f);
                long mf = f >= 0.999 ? pl.Fuel[a] : (long)(pl.Fuel[a] * f);
                long g0 = pl.O2[b] + pl.Inert[b], add = mo + mi;
                if (add > 0) pl.T[b] = ((double)g0 * pl.T[b] + (double)add * pl.T[a]) / (g0 + add);
                pl.O2[a] -= mo; pl.Inert[a] -= mi; pl.Fuel[a] -= mf;
                pl.O2[b] += mo; pl.Inert[b] += mi; pl.Fuel[b] += mf;
            }
        }
        if (toDest.Gas > 0)
        {
            if (dest == null) { Ledger.VentedO2 += toDest.O2; Ledger.VentedInert += toDest.Inert; }
            else
            {
                EnsureRoot(route, dest, h.Position + pl.Axis * (_h * 0.6f));
                Bump(dest, toDest.Gas);
                Fill(dest, route, ref toDest);
            }
        }
    }

    private bool ShouldRetirePlume(Hole h)
    {
        var pl = h.Plume!;
        if (Time - pl.CreatedAt < Config.MinPlumeLifetime) return false;
        double flow = Math.Abs(h.MassFlow) + h.FuelFlow;
        var up = pl.Sign > 0 ? _blocks[h.BlockA] : _blocks[h.BlockB];
        return flow < Config.PlumeMinFlow * 0.5 || SlowTau(h, up) > Config.PlumeSlowTau || up.Pressure < 3000;
    }

    /// <summary>Flushes a plume's contents to its destination and frees its fine blocks.</summary>
    private void RetirePlume(Hole h)
    {
        var pl = h.Plume!;
        CoarseBlock? dest = pl.Sign > 0 ? (h.BlockB >= 0 ? _blocks[h.BlockB] : null) : _blocks[h.BlockA];
        var route = pl.Sign > 0 ? h.RouteB : h.RouteA;
        var all = default(GasPacket);
        for (int i = 0; i < pl.O2.Length; i++)
        {
            all.O2 += pl.O2[i]; all.Inert += pl.Inert[i]; all.Fuel += pl.Fuel[i];
            all.HeatW += (double)(pl.O2[i] + pl.Inert[i]) * pl.T[i];
        }
        Deliver(dest, route, h.Position + pl.Axis * (_h * 0.6f), ref all);
        _activeFine -= pl.CellCount;
        _plumeCells -= pl.CellCount;
        _plumeCount--;
        h.Plume = null;
        h.PlumeRetired = true;
        AddEvent(GasFireEventKind.PlumeClosed, h.BlockA, h.Position, "Vent cone merged (slow leak continues coarse)");
    }

    // ================================================================ in-patch relaxation, mixing, conduction

    private void Relax(CoarseBlock b)
    {
        var p = b.Patch!;
        var cfg = Config;
        int n = p.Count;
        var cells = p.Cells;
        var P = p.ScratchP;
        var Ts = p.ScratchT;
        var dT = p.ScratchDT;
        var inflow = p.Inflow;
        double vc = b.CellGasVolume, vr = RemainderVolume(b);
        double rT = GasUnits.R;
        for (int i = 0; i < n; i++)
        {
            ref var c = ref cells[i];
            Ts[i] = c.T;
            P[i] = GasUnits.ToKg(c.O2 + c.Inert) * rT * c.T / vc;
            inflow[i] = default;
            dT[i] = 0;
        }
        double pr = GasUnits.ToKg(b.O2 + b.Inert) * rT * b.T / vr;
        var toRem = default(GasPacket);
        double alpha = cfg.RelaxAlpha, alphaR = cfg.RemainderAlpha, beta = cfg.MixBeta, betaFire = cfg.FireMixBeta, kappa = cfg.ConductionKappa;
        var nbr = p.Nbr;
        for (int i = 0; i < n; i++)
        {
            ref var ci = ref cells[i];
            int i6 = i * 6;
            for (int d = 0; d < 6; d += 2)
            {
                int j = nbr[i6 + d];
                if (j < 0) continue;
                ref var cj = ref cells[j];
                double dp = P[i] - P[j];
                if (Math.Abs(dp) > 0.5)
                {
                    int upI = dp > 0 ? i : j, dn = dp > 0 ? j : i;
                    long m = (long)(alpha * Math.Abs(dp) * vc / (2 * rT * Ts[upI]) * GasUnits.UnitsPerKg);
                    ref var cu = ref cells[upI];
                    GasOps.Take(ref cu.O2, ref cu.Inert, cu.T, m, ref inflow[dn]);
                }
                double bf = ci.Burning || cj.Burning ? betaFire : beta;
                long mm = (long)(bf * Math.Min(ci.O2 + ci.Inert, cj.O2 + cj.Inert));
                if (mm > 0)
                {
                    GasOps.Take(ref ci.O2, ref ci.Inert, ci.T, mm, ref inflow[j]);
                    GasOps.Take(ref cj.O2, ref cj.Inert, cj.T, mm, ref inflow[i]);
                }
                double q = kappa * (Ts[i] - Ts[j]);
                dT[i] -= q; dT[j] += q;
            }
            int e = ci.Exposed;
            if (e > 0)
            {
                double dp = P[i] - pr;
                if (Math.Abs(dp) > 0.5)
                {
                    double tUp = dp > 0 ? Ts[i] : b.T;
                    long m = (long)(alphaR * e * Math.Abs(dp) * vc / (rT * tUp) * GasUnits.UnitsPerKg);
                    if (dp > 0) GasOps.Take(ref ci.O2, ref ci.Inert, ci.T, m, ref toRem);
                    else GasOps.Take(ref b.O2, ref b.Inert, b.T, m, ref inflow[i]);
                }
                long mm = (long)((ci.Burning ? betaFire : beta) * e * (ci.O2 + ci.Inert));
                if (mm > 0)
                {
                    GasOps.Take(ref ci.O2, ref ci.Inert, ci.T, mm, ref toRem);
                    GasOps.Take(ref b.O2, ref b.Inert, b.T, mm, ref inflow[i]);
                }
                dT[i] -= kappa * e * (Ts[i] - b.T);
            }
        }
        for (int i = 0; i < n; i++)
        {
            ref var c = ref cells[i];
            GasOps.Put(ref c.O2, ref c.Inert, ref c.T, inflow[i]);
            c.T = Math.Max(3.0, c.T + dT[i]);
            double rho = GasUnits.ToKg(c.O2 + c.Inert) / vc;
            double pc = rho * rT * c.T;
            c.StaticPressure = (float)Math.Max(0, pc - 0.5 * rho * c.Speed * c.Speed);
        }
        GasOps.Put(ref b.O2, ref b.Inert, ref b.T, toRem);
    }

    // ================================================================ fire

    private void Fire(CoarseBlock b, double dt)
    {
        var p = b.Patch!;
        var cfg = Config;
        var cells = p.Cells;
        double vc = b.CellGasVolume, tAmb = cfg.AmbientTemperature;
        int burningBefore = p.BurningCells, burning = 0, starved = 0, blown = 0, burnedOut = 0;
        Vector3 firePos = default;
        for (int i = 0; i < p.Count; i++)
        {
            ref var c = ref cells[i];
            c.BurnRate = 0f;
            if (c.Kernel > 0f)
            {
                c.Kernel = MathF.Max(0f, c.Kernel - (float)dt);
                if (c.T < cfg.IgnitionKernelTemperature) c.T = cfg.IgnitionKernelTemperature;
            }
            long gas = c.O2 + c.Inert;
            double o2f = gas > 0 ? (double)c.O2 / gas : 0;
            double pc = GasUnits.ToKg(gas) * GasUnits.R * c.T / vc;
            if (c.Burning)
            {
                if (c.Fuel <= 0) { c.Burning = false; burnedOut++; }
                else if (c.Speed > cfg.BlowoutVelocity) { c.Burning = false; blown++; }
                else if (o2f < cfg.MinO2Fraction || pc < cfg.MinBurnPressure) { c.Burning = false; starved++; }
            }
            else if (c.Fuel > 0 && c.T >= IgnitionTemperatureAt(o2f) && o2f >= cfg.MinO2Fraction && pc >= cfg.MinBurnPressure)
            {
                // Lights even in fast flow; the blowout check above puts it out again next step.
                c.Burning = true;
            }
            int mod = c.AdjModule;
            if (c.Burning)
            {
                double rate = Math.Min(cfg.MaxCellBurnRate, cfg.BurnRateBase + cfg.BurnRatePerKgFuel * GasUnits.ToKg(c.Fuel)) * OxygenBurnFactor(o2f);
                long fb = Math.Min(c.Fuel, (long)(rate * dt * GasUnits.UnitsPerKg));
                long o2n = (long)Math.Round(fb * cfg.StoichO2PerFuel);
                if (o2n > c.O2)
                {
                    fb = (long)(c.O2 / cfg.StoichO2PerFuel);
                    o2n = Math.Min(c.O2, (long)Math.Round(fb * cfg.StoichO2PerFuel));
                }
                if (fb <= 0) { c.Burning = false; starved++; }
                else
                {
                    c.Fuel -= fb; c.O2 -= o2n; c.Inert += fb + o2n;
                    Ledger.BurnedFuel += fb; Ledger.BurnedO2 += o2n; Ledger.ProducedInert += fb + o2n;
                    p.WinFuel += fb; p.WinO2 += o2n;
                    double fkg = GasUnits.ToKg(fb);
                    double gkg = GasUnits.ToKg(c.O2 + c.Inert);
                    c.T = Math.Min(FlameCapAt(o2f), c.T + fkg * cfg.FuelHeatOfCombustion * cfg.HeatRetainedFraction / (gkg * GasUnits.Cv));
                    c.BurnRate = (float)(fkg / dt);
                    if (mod >= 0) { _fireDamage[mod] += fkg * cfg.FireDamagePerKgFuel * _fireVulnerability[mod]; _moduleBurning[mod] = true; }
                    burning++;
                    firePos = c.Center;
                }
            }
            c.T = tAmb + (c.T - tAmb) * _coolFactor;
            if (mod >= 0 && c.T > _hotGasThreshold[mod])
                _fireDamage[mod] += cfg.HotGasDamageRate * (c.T - _hotGasThreshold[mod]) / 1000.0 * dt * _fireVulnerability[mod];
        }
        Stats.Starved += starved; Stats.BlownOut += blown; Stats.BurnedOut += burnedOut;
        p.ExtinguishStarved += starved; p.ExtinguishBlown += blown; p.ExtinguishBurnedOut += burnedOut;
        if (burningBefore == 0 && burning > 0)
        {
            p.HadFire = true;
            p.ExtinguishStarved = p.ExtinguishBlown = p.ExtinguishBurnedOut = 0;
            AddEvent(GasFireEventKind.Ignited, b.Index, firePos, $"Fire in {b.Name}");
        }
        else if (burningBefore > 0 && burning == 0)
        {
            var kind = p.ExtinguishBlown >= p.ExtinguishStarved && p.ExtinguishBlown >= p.ExtinguishBurnedOut ? GasFireEventKind.FireBlownOut
                : p.ExtinguishStarved >= p.ExtinguishBurnedOut ? GasFireEventKind.FireStarved : GasFireEventKind.FireBurnedOut;
            string why = kind switch
            {
                GasFireEventKind.FireBlownOut => "blown out by venting flow",
                GasFireEventKind.FireStarved => "starved of oxygen",
                _ => "burned out (no fuel)",
            };
            AddEvent(kind, b.Index, b.Box.Center, $"Fire in {b.Name} {why}");
        }
        p.BurningCells = burning;
    }

    /// <summary>Enrichment above normal air: 0 at or below air, 1 in pure O₂.</summary>
    private double Enrichment(double o2f)
    {
        double air = Config.O2MassFraction;
        return air >= 1 ? 0 : Math.Clamp((o2f - air) / (1 - air), 0, 1);
    }

    /// <summary>Burn-rate factor of the local O₂ mass fraction: (Y / Y_air)^n, capped (docs/fire.md).</summary>
    internal double OxygenBurnFactor(double o2f)
    {
        var cfg = Config;
        if (cfg.OxygenBurnRateExponent == 0 || o2f <= 0) return o2f <= 0 && cfg.OxygenBurnRateExponent != 0 ? 0 : 1;
        double r = o2f / cfg.O2MassFraction;
        double f = cfg.OxygenBurnRateExponent == 1 ? r : Math.Pow(r, cfg.OxygenBurnRateExponent);
        return Math.Min(cfg.MaxOxygenBurnFactor, f);
    }

    /// <summary>Flame temperature cap: the config cap in air, rising with enrichment.</summary>
    private double FlameCapAt(double o2f) => Config.FlameTemperatureCap + Config.EnrichedFlameTemperatureGain * Enrichment(o2f);

    /// <summary>Ignition temperature: the config value in air or leaner, lower in enriched air.</summary>
    private double IgnitionTemperatureAt(double o2f) => Config.IgnitionTemperature * (1 - Config.EnrichedIgnitionDrop * Enrichment(o2f));

    /// <summary>Burning cells on the patch edge pull neighbouring coarse volume into the patch so the fire can spread.</summary>
    private void Grow(CoarseBlock b)
    {
        var p = b.Patch!;
        int budget = Math.Min(Config.MaxGrowthPerStep, Math.Min(PatchBudget(), PatchCap(b) - p.Count));
        if (budget <= 0) return;
        int n = p.Count, added = 0;
        for (int i = 0; i < n && added < budget; i++)
        {
            ref var c = ref p.Cells[i];
            if (!c.Burning || c.Exposed == 0) continue;
            int ix = c.IX, iy = c.IY, iz = c.IZ;
            for (int d = 0; d < 6 && added < budget; d++)
            {
                if (p.Nbr[i * 6 + d] >= 0) continue;
                var (dx, dy, dz) = Dirs[d];
                var key = (ix + dx, iy + dy, iz + dz);
                if (p.Lookup.ContainsKey(key) || !Inside(b, CellCenter(key.Item1, key.Item2, key.Item3))) continue;
                AddCell(b, p, key.Item1, key.Item2, key.Item3);
                added++;
            }
        }
        if (added > 0) { p.Version++; Refresh(b); }
    }

    private void ApplyFireDamage(ShipDamageState state)
    {
        if (!Config.FireDamagesModules) { Array.Clear(_fireDamage); return; }
        for (int m = 0; m < _fireDamage.Length; m++)
        {
            double dmg = _fireDamage[m];
            if (dmg <= 0) continue;
            _fireDamage[m] = 0;
            float before = state.Hp[m];
            if (before <= 0f) continue;
            float after = MathF.Max(0f, before - (float)dmg);
            state.Hp[m] = after;
            _winDamage[m] += before - after;
            Stats.FireDamageHp += before - after;
            if (after <= 0f)
                AddEvent(GasFireEventKind.ModuleDestroyedByFire, SpaceCount + m, Ship.Modules[m].Box.Center, $"{Ship.Modules[m].Name} destroyed by fire");
        }
    }

    /// <summary>While the adaptive sim runs, a module's fire flag means "fine cells are burning in or next to it".</summary>
    private void SyncFireFlags(ShipDamageState state)
    {
        for (int m = 0; m < _moduleBurning.Length; m++)
        {
            bool burning = _moduleBurning[m];
            if (!burning)
            {
                // Pending ignition kernels keep a freshly lit module flagged until the kernel either catches or dies.
                var p = BlockForModule(m).Patch;
                if (p != null)
                    for (int i = 0; i < p.Count && !burning; i++) burning = p.Cells[i].Kernel > 0f && p.Cells[i].Fuel > 0;
            }
            state.OnFire[m] = burning;
        }
        SyncMetal(state);
    }

    // ================================================================ inspection

    /// <summary>Totals of every species currently held anywhere (coarse remainders, fine cells, plumes).</summary>
    public (long O2, long Inert, long Fuel) Totals()
    {
        long o2 = 0, inert = 0, fuel = 0;
        foreach (var b in _blocks)
        {
            o2 += b.O2; inert += b.Inert; fuel += b.Fuel;
            var p = b.Patch;
            if (p == null) continue;
            for (int i = 0; i < p.Count; i++) { o2 += p.Cells[i].O2; inert += p.Cells[i].Inert; fuel += p.Cells[i].Fuel; }
        }
        foreach (var h in _holes)
        {
            var pl = h.Plume;
            if (pl == null) continue;
            for (int i = 0; i < pl.O2.Length; i++) { o2 += pl.O2[i]; inert += pl.Inert[i]; fuel += pl.Fuel[i]; }
        }
        return (o2, inert, fuel);
    }

    /// <summary>Checks the exact mass ledger. Returns an empty string when it balances, else a description.</summary>
    public string CheckConservation()
    {
        var (o2, inert, fuel) = Totals();
        var l = Ledger;
        var sb = new StringBuilder();
        if (o2 + l.VentedO2 + l.BurnedO2 + l.BoundO2 != l.InitialO2) sb.Append($"O2 off by {o2 + l.VentedO2 + l.BurnedO2 + l.BoundO2 - l.InitialO2}; ");
        long metal = 0;
        foreach (long u in _metal) metal += u;
        if (metal + l.BurnedMetal != l.InitialMetal) sb.Append($"metal off by {metal + l.BurnedMetal - l.InitialMetal}; ");
        if (fuel + l.VentedFuel + l.BurnedFuel != l.InitialFuel) sb.Append($"fuel off by {fuel + l.VentedFuel + l.BurnedFuel - l.InitialFuel}; ");
        if (inert + l.VentedInert != l.InitialInert + l.ProducedInert) sb.Append($"inert off by {inert + l.VentedInert - l.InitialInert - l.ProducedInert}; ");
        if (l.ProducedInert != l.BurnedFuel + l.BurnedO2) sb.Append("products != burned fuel + O2; ");
        if (o2 + inert + fuel + l.VentedTotal + l.BoundO2 != l.InitialTotal) sb.Append("total mass off; ");
        return sb.ToString();
    }

    /// <summary>Serialises the full simulation state (no wall-clock timings) for bit-exact determinism checks.</summary>
    public byte[] ToDeterministicBytes()
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms, Encoding.UTF8);
        w.Write(Time);
        var l = Ledger;
        foreach (long v in new[] { l.InitialO2, l.InitialInert, l.InitialFuel, l.VentedO2, l.VentedInert, l.VentedFuel, l.BurnedFuel, l.BurnedO2, l.ProducedInert })
            w.Write(v);
        foreach (var b in _blocks)
        {
            w.Write(b.O2); w.Write(b.Inert); w.Write(b.Fuel); w.Write(b.T);
            var p = b.Patch;
            w.Write(p?.Count ?? -1);
            if (p == null) continue;
            for (int i = 0; i < p.Count; i++)
            {
                ref var c = ref p.Cells[i];
                w.Write(c.IX); w.Write(c.IY); w.Write(c.IZ); w.Write(c.O2); w.Write(c.Inert); w.Write(c.Fuel); w.Write(c.T);
                w.Write(c.Speed); w.Write(c.Burning); w.Write(c.Kernel); w.Write(c.Exposed);
            }
        }
        w.Write(_holes.Count);
        foreach (var h in _holes)
        {
            w.Write(h.Area); w.Write(h.Active); w.Write(h.MassFlow); w.Write(h.FuelFlow);
            var pl = h.Plume;
            w.Write(pl != null);
            if (pl == null) continue;
            for (int i = 0; i < pl.O2.Length; i++) { w.Write(pl.O2[i]); w.Write(pl.Inert[i]); w.Write(pl.Fuel[i]); w.Write(pl.T[i]); }
        }
        w.Write(_events.Count);
        foreach (var e in _events) { w.Write(e.Time); w.Write((byte)e.Kind); w.Write(e.Block); }
        if (_hasMetal)
        {
            w.Write(Ledger.InitialMetal); w.Write(Ledger.BurnedMetal); w.Write(Ledger.BoundO2);
            for (int m = 0; m < _metal.Length; m++) { w.Write(_metal[m]); w.Write(_metalLit[m]); }
        }
        w.Flush();
        return ms.ToArray();
    }
}

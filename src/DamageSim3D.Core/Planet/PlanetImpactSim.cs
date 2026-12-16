using System.Diagnostics;

namespace DamageSim3D.Core.Planet;

/// <summary>Why a run stopped.</summary>
public enum PlanetStopReason { None, CraterStable, SimTimeCap, WallClockCap, EnergyBudget, EnergySplit, LedgerDrift, MemoryLimit, Unstable }

/// <summary>
/// Whole-planet impact on nested octree blocks. The Earth starts as 409.6 km blocks; blocks split (down to 100 m) where
/// material moves or its pressure leaves the resting value, and merge back when calm. Each block holds integer masses
/// per material (tonnes), a momentum vector and an integer energy (kJ) relative to rest. All transfers move whole units,
/// so the mass and energy ledgers are exact. See docs/planet-impact.md.
/// </summary>
public sealed partial class PlanetImpactSim
{
    public const int M = PlanetMaterials.Count;

    public readonly PlanetConfig Config;
    public readonly PlanetModel Planet;
    private readonly int _threads;

    /// <summary>Half the domain cube edge (m); the cube is centred on the Earth's centre.</summary>
    public readonly double Half;
    public readonly int BaseN;
    private readonly double[] _h;
    /// <summary>Impact point on the sea surface (on the +z axis).</summary>
    public readonly double ImpX, ImpY, ImpZ;

    // ---------------------------------------------------------------- node storage (structure of arrays)
    private int _cap, _count;
    private byte[] _level = [];
    private int[] _ix = [], _iy = [], _iz = [], _parent = [], _child = [];
    private bool[] _used = [];
    private long[] _mass = [], _rest = [];
    private double[] _px = [], _py = [], _pz = [];
    private long[] _u = [];
    private double[] _prC = [], _phiC = [], _elRest = [], _void = [];
    private bool[] _awake = [], _zone = [], _touched = [];
    private double[] _lastP = [];
    private Nb[]?[] _nb = [];
    private int _gen = 1;
    private readonly Stack<int> _freeBlocks = new();

    private struct Nb
    {
        public int Node;
        public byte Dir; // 0 −x, 1 +x, 2 −y, 3 +y, 4 −z, 5 +z
        public double Area, Pf;
    }

    // ---------------------------------------------------------------- ledgers
    /// <summary>Initial mass per material (t), whole planet plus impactor.</summary>
    public readonly Int128[] InitialMass = new Int128[M];
    public readonly long[] EscapedMass = new long[M];
    /// <summary>Total energy units at t = 0 (impactor kinetic + its potential above sea level).</summary>
    public Int128 InitialEnergy { get; private set; }
    /// <summary>Potential energy relative to rest (kJ), changed only by whole-unit exchanges with block or parcel energy.</summary>
    public Int128 PotentialLedger { get; private set; }
    public long EscapedEnergy { get; private set; }
    /// <summary>Kinetic energy of the impactor (J): the reference for the energy budget.</summary>
    public double ImpactEnergyJ { get; private set; }

    // ---------------------------------------------------------------- run state
    public double Time { get; private set; }
    public long Steps { get; private set; }
    public double LastDt { get; private set; }
    /// <summary>True once the block grid has stopped (crater stable or a cap): later landings and the settle do not wake it.</summary>
    public bool GridFrozen { get; private set; }
    private bool _topoDirty = true;
    private int _topoGen = -1;
    public PlanetStopReason StopReason { get; private set; }
    public string StopMessage { get; private set; } = "";
    public readonly PlanetStats Stats = new();
    /// <summary>Simulated time at which the crater stopped changing (NaN if it never did).</summary>
    public double StableTime { get; private set; } = double.NaN;
    /// <summary>Crater and run state sampled every <see cref="PlanetConfig.CraterSampleSeconds"/> of simulated time.</summary>
    public readonly List<PlanetSample> History = [];
    private readonly Stopwatch _wall = new();
    public double WallSeconds => _wall.Elapsed.TotalSeconds;

    public PlanetImpactSim(PlanetConfig? config = null, PlanetModel? planet = null)
    {
        Config = config ?? new PlanetConfig();
        Planet = planet ?? new PlanetModel();
        _threads = Config.EffectiveThreads;
        BaseN = Config.BaseCells;
        Half = 0.5 * BaseN * Config.BaseBlockM;
        _h = new double[Config.MaxLevel + 2];
        for (int l = 0; l < _h.Length; l++) _h[l] = Config.BlockSize(l);
        ImpX = 0; ImpY = 0; ImpZ = Planet.R;

        Grow(BaseN * BaseN * BaseN + 4096);
        _count = BaseN * BaseN * BaseN;
        Span<double> mk = stackalloc double[M];
        for (int k = 0; k < BaseN; k++)
            for (int j = 0; j < BaseN; j++)
                for (int i = 0; i < BaseN; i++)
                {
                    int n = (k * BaseN + j) * BaseN + i;
                    InitNode(n, 0, i, j, k, -1);
                    Centre(n, out double cx, out double cy, out double cz);
                    Planet.CubeMasses(cx, cy, cz, _h[0], mk);
                    for (int m = 0; m < M; m++)
                    {
                        long t = (long)Math.Round(mk[m] / PlanetUnits.KgPerMassUnit);
                        _rest[n * M + m] = t;
                        _mass[n * M + m] = t;
                    }
                    CacheRest(n);
                }
        for (int n = 0; n < _count; n++)
            for (int m = 0; m < M; m++) InitialMass[m] += _mass[n * M + m];

        if (!Config.NoImpactor && (Config.AirBurst is null || ImpactorSpec.FromConfig(Config).GroundRemnant() is not null)) PlaceImpactor();
        else PreRefine(ImpX, ImpY, ImpZ, 1_500);
        InitialEnergy = SumEnergyUnits() + PotentialLedger;
    }

    // ---------------------------------------------------------------- geometry helpers
    public int Count => _count;
    public bool IsLeaf(int n) => _used[n] && _child[n] < 0;
    public int LevelOf(int n) => _level[n];
    public double SizeOf(int n) => _h[_level[n]];
    public bool IsAwake(int n) => _awake[n];
    public bool InZone(int n) => _zone[n];
    public long MassOf(int n, int m) => _mass[n * M + m];
    public long RestOf(int n, int m) => _rest[n * M + m];
    public long EnergyOf(int n) => _u[n];

    public void Centre(int n, out double cx, out double cy, out double cz)
    {
        double h = _h[_level[n]];
        cx = -Half + (_ix[n] + 0.5) * h;
        cy = -Half + (_iy[n] + 0.5) * h;
        cz = -Half + (_iz[n] + 0.5) * h;
    }

    public (double X, double Y, double Z) CentreOf(int n)
    {
        Centre(n, out double x, out double y, out double z);
        return (x, y, z);
    }

    public (double X, double Y, double Z) VelocityOf(int n)
    {
        double m = TotalMass(n) * PlanetUnits.KgPerMassUnit;
        return m > 0 ? (_px[n] / m, _py[n] / m, _pz[n] / m) : (0, 0, 0);
    }

    public long TotalMass(int n)
    {
        long s = 0;
        for (int m = 0; m < M; m++) s += _mass[n * M + m];
        return s;
    }

    public long TotalRest(int n)
    {
        long s = 0;
        for (int m = 0; m < M; m++) s += _rest[n * M + m];
        return s;
    }

    private double DistanceToImpact(int n)
    {
        Centre(n, out double cx, out double cy, out double cz);
        double hh = 0.5 * _h[_level[n]];
        double dx = Math.Max(0, Math.Abs(cx - ImpX) - hh), dy = Math.Max(0, Math.Abs(cy - ImpY) - hh), dz = Math.Max(0, Math.Abs(cz - ImpZ) - hh);
        return Math.Sqrt(dx * dx + dy * dy + dz * dz);
    }

    private void Grow(int need)
    {
        if (need <= _cap) return;
        int c = Math.Max(need, (int)(_cap * 1.5) + 1024);
        Array.Resize(ref _level, c); Array.Resize(ref _ix, c); Array.Resize(ref _iy, c); Array.Resize(ref _iz, c);
        Array.Resize(ref _parent, c); Array.Resize(ref _child, c); Array.Resize(ref _used, c);
        Array.Resize(ref _mass, c * M); Array.Resize(ref _rest, c * M);
        Array.Resize(ref _px, c); Array.Resize(ref _py, c); Array.Resize(ref _pz, c); Array.Resize(ref _u, c);
        Array.Resize(ref _prC, c); Array.Resize(ref _phiC, c); Array.Resize(ref _elRest, c); Array.Resize(ref _void, c);
        Array.Resize(ref _awake, c); Array.Resize(ref _zone, c); Array.Resize(ref _touched, c); Array.Resize(ref _lastP, c);
        Array.Resize(ref _nb, c);
        Array.Resize(ref _pIdx, c);
        for (int i = _cap; i < c; i++) _pIdx[i] = -1;
        _cap = c;
    }

    private void InitNode(int n, int level, int i, int j, int k, int parent)
    {
        _level[n] = (byte)level; _ix[n] = i; _iy[n] = j; _iz[n] = k; _parent[n] = parent; _child[n] = -1; _used[n] = true;
        for (int m = 0; m < M; m++) { _mass[n * M + m] = 0; _rest[n * M + m] = 0; }
        _px[n] = _py[n] = _pz[n] = 0; _u[n] = 0;
        _awake[n] = false; _touched[n] = false; _nb[n] = null;
        Centre(n, out double cx, out double cy, out double cz);
        double dx = cx - ImpX, dy = cy - ImpY, dz = cz - ImpZ;
        _zone[n] = Math.Sqrt(dx * dx + dy * dy + dz * dz) <= Config.DynamicRadiusM;
    }

    /// <summary>Caches the resting centre pressure, potential and resting elastic energy of a block.</summary>
    private void CacheRest(int n)
    {
        Centre(n, out double cx, out double cy, out double cz);
        double r = Math.Sqrt(cx * cx + cy * cy + cz * cz);
        _prC[n] = Planet.RestPressure(r);
        _phiC[n] = Planet.PhiRel(r);
        double v = Cube(_h[_level[n]]);
        Span<long> rest = _rest.AsSpan(n * M, M);
        var mix = Mix(rest);
        _elRest[n] = ElasticEnergy(1.0, _prC[n], mix, v);
        _void[n] = Math.Max(0, v - mix.NaturalVolume);
        _lastP[n] = _prC[n];
    }

    private static double Cube(double h) => h * h * h;

    /// <summary>
    /// Compression relative to rest. Added natural volume first fills the block's resting void (sky or a part-filled surface
    /// block) without compressing anything; only the excess compresses. Removed volume decompresses (φ below 1).
    /// </summary>
    private static double CompressionPhi(double dvn, double voidVol, double v)
    {
        if (dvn > 0) dvn = Math.Max(0, dvn - voidVol);
        return 1.0 + dvn / v;
    }

    // ---------------------------------------------------------------- equation of state
    internal readonly struct MixProps
    {
        public readonly double K, N, Gamma, SolidFrac, NaturalVolume;
        public MixProps(double k, double n, double g, double s, double nv) { K = k; N = n; Gamma = g; SolidFrac = s; NaturalVolume = nv; }
    }

    /// <summary>Mixture constants: Reuss bulk modulus and volume-averaged Tait exponent; Grüneisen Γ by mass.</summary>
    internal static MixProps Mix(ReadOnlySpan<long> masses)
    {
        double vn = 0, invK = 0, n = 0, gm = 0, mt = 0, solid = 0;
        var props = PlanetMaterials.Props;
        for (int k = 0; k < M; k++)
        {
            long mu = masses[k];
            if (mu <= 0) continue;
            double kg = mu * PlanetUnits.KgPerMassUnit;
            double v = kg / props[k].Density;
            vn += v; invK += v / props[k].BulkModulus; n += v * props[k].TaitN; gm += kg * props[k].Gruneisen; mt += kg;
            if (props[k].Solid) solid += v;
        }
        if (vn <= 0) return new MixProps(props[(int)PlanetMaterial.Water].BulkModulus, 7, 0.4, 0, 0);
        return new MixProps(vn / invK, n / vn, gm / mt, solid / vn, vn);
    }

    /// <summary>Cold pressure p(φ) = P_r + (P_r + K/n)(φⁿ − 1), clamped at zero.</summary>
    internal static double ColdPressure(double phi, double pr, in MixProps mix)
    {
        double a = pr + mix.K / mix.N;
        double p = pr + a * (Math.Pow(Math.Max(phi, 0), mix.N) - 1.0);
        return p > 0 ? p : 0;
    }

    /// <summary>
    /// Stored elastic energy (J) of a block of volume v at fill φ: V·φ·∫p/φ'² dφ' from the cavitation point, consistent
    /// with <see cref="ColdPressure"/> (dE = −p dV per unit mass).
    /// </summary>
    internal static double ElasticEnergy(double phi, double pr, in MixProps mix, double v)
    {
        double n = mix.N, b = mix.K / n, a = pr + b;
        double phiC = Math.Pow(b / a, 1.0 / n);
        if (phi <= phiC) return 0;
        double e = phi * (a * (Math.Pow(phi, n - 1) - Math.Pow(phiC, n - 1)) / (n - 1) + b * (1.0 / phi - 1.0 / phiC));
        return e > 0 ? e * v : 0;
    }

    /// <summary>Derived state of one block for one step.</summary>
    internal struct Cell
    {
        public double MassKg, Rho, Phi, Fill, P, Pp, Pr, C, Z, R, Vx, Vy, Vz, Eth, Solid, Ke, El, Pw;
        public bool Sky, Ghost;
    }

    /// <summary>Computes pressure, sound speed and so on for a block. Far-field blocks (ghosts) report their resting state.</summary>
    internal Cell Derive(int n)
    {
        Cell c = default;
        double h = _h[_level[n]], v = h * h * h;
        Span<long> mass = _mass.AsSpan(n * M, M), rest = _rest.AsSpan(n * M, M);
        long mt = 0, rt = 0;
        double dvn = 0;
        var props = PlanetMaterials.Props;
        for (int k = 0; k < M; k++)
        {
            mt += mass[k]; rt += rest[k];
            long d = mass[k] - rest[k];
            if (d != 0) dvn += d * PlanetUnits.KgPerMassUnit / props[k].Density;
        }
        c.MassKg = mt * PlanetUnits.KgPerMassUnit;
        c.Rho = c.MassKg / v;
        c.Pr = _prC[n];
        c.Sky = rt == 0;
        bool ghost = !_zone[n];
        c.Ghost = ghost;
        var mix = Mix(ghost ? rest : mass);
        c.Fill = mix.NaturalVolume / v;
        c.Solid = mix.SolidFrac;
        if (ghost)
        {
            // Absorbing far field: always seen at rest.
            c.Phi = 1; c.P = c.Pr; c.Pp = 0; c.R = c.Sky ? 0 : 1;
            double rr = rt * PlanetUnits.KgPerMassUnit / v;
            c.C = rr > 0 ? Math.Sqrt((mix.K + mix.N * c.Pr) / rr) : 0;
            c.Z = rr * c.C;
            return c;
        }
        c.Phi = CompressionPhi(dvn, _void[n], v);
        double pc = ColdPressure(c.Phi, c.Pr, mix);
        c.El = ElasticEnergy(c.Phi, c.Pr, mix, v);
        if (c.MassKg > 0)
        {
            c.Vx = _px[n] / c.MassKg; c.Vy = _py[n] / c.MassKg; c.Vz = _pz[n] / c.MassKg;
            c.Ke = 0.5 * (_px[n] * c.Vx + _py[n] * c.Vy + _pz[n] * c.Vz);
        }
        c.Eth = _u[n] * PlanetUnits.JPerEnergyUnit - c.Ke - (c.El - _elRest[n]);
        double pth = c.Eth > 0 && c.MassKg > 0 ? mix.Gamma * c.Eth / v : 0;
        c.P = pc + pth;
        c.Pp = c.P - c.Pr;
        c.R = c.Sky ? 0 : (double)mt / rt;
        if (c.Rho > 0)
        {
            double a = c.Pr + mix.K / mix.N;
            double c2 = (pc > 0 ? mix.N * a * Math.Pow(c.Phi, mix.N) : 0) / c.Rho + (1 + mix.Gamma) * pth / c.Rho;
            c.C = Math.Sqrt(Math.Max(c2, 0));
        }
        c.Z = c.Rho * c.C;
        return c;
    }

    // ---------------------------------------------------------------- energy / mass sums
    /// <summary>Σ block energy units over all leaves.</summary>
    public Int128 SumEnergyUnits()
    {
        Int128 s = 0;
        for (int n = 0; n < _count; n++) if (IsLeaf(n)) s += _u[n];
        return s;
    }

    /// <summary>Σ block mass per material over all leaves (t).</summary>
    public Int128[] SumMass()
    {
        var s = new Int128[M];
        for (int n = 0; n < _count; n++)
            if (IsLeaf(n))
                for (int m = 0; m < M; m++) s[m] += _mass[n * M + m];
        return s;
    }

    /// <summary>Empty string when both ledgers balance exactly; otherwise a description of the drift.</summary>
    public string CheckLedgers()
    {
        var grid = SumMass();
        var sb = new System.Text.StringBuilder();
        for (int m = 0; m < M; m++)
        {
            Int128 inParcels = 0;
            foreach (var (p, _) in _flying.UnorderedItems) inParcels += p.Comp[m];
            Int128 now = grid[m] + inParcels + EscapedMass[m];
            if (now != InitialMass[m]) sb.Append($"mass[{PlanetMaterials.Name(m)}] drift {now - InitialMass[m]} t; ");
        }
        Int128 e = SumEnergyUnits() + PotentialLedger + EscapedEnergy;
        foreach (var (p, _) in _flying.UnorderedItems) e += p.Energy;
        if (e != InitialEnergy) sb.Append($"energy drift {e - InitialEnergy} kJ; ");
        return sb.ToString();
    }

    // ---------------------------------------------------------------- impactor
    private void PlaceImpactor()
    {
        var c = Config;
        double ang = c.ImpactAngleDeg * Math.PI / 180.0;
        // Velocity: down (−z) tilted toward +x for oblique impacts.
        double vx = c.ImpactSpeed * Math.Cos(ang), vz = -c.ImpactSpeed * Math.Sin(ang), vy = 0;
        if (c.ImpactComesFromDeg is { } from)
        {
            // Heading: travel towards from + 180 (compass, +x east, +y north); exact at multiples of 90°.
            var (east, north) = Compass.Unit(from + 180);
            double horiz = vx;
            vx = horiz * east; vy = horiz * north;
        }
        double ux = vx / c.ImpactSpeed, uz = vz / c.ImpactSpeed, uy = vy / c.ImpactSpeed;
        // With an air burst only the remnant that reaches the ground is placed (same speed).
        double impactorMassKg = c.ImpactorMassKg, impactorRadiusM = c.ImpactorRadiusM;
        if (c.AirBurst is not null && ImpactorSpec.FromConfig(c).GroundRemnant() is { } remnant)
            (impactorMassKg, impactorRadiusM) = (remnant.MassKg, remnant.RadiusM);
        // Sphere centre one radius back along the trajectory from the contact point (plus 1 m).
        // Start in blocks with no resting mass: lift the sphere to the next finest-level block boundary above sea level.
        double hf = _h[c.MaxLevel];
        double top = -Half + Math.Ceiling((ImpZ + Half) / hf) * hf;
        double back = impactorRadiusM + (top - ImpZ) + 1.0;
        double sx = ImpX - ux * back, sy = uy != 0 ? ImpY - uy * back : ImpY, sz = ImpZ - uz * back;
        PreRefine(sx, sy, sz, impactorRadiusM + 2.5 * _h[c.MaxLevel]);

        // Volume weights by sub-sampling each leaf that touches the sphere.
        var cells = new List<(int Node, double W)>();
        double rad = impactorRadiusM;
        for (int n = 0; n < _count; n++)
        {
            if (!IsLeaf(n) || _level[n] < c.MaxLevel - 1) continue;
            Centre(n, out double cx, out double cy, out double cz);
            double h = _h[_level[n]];
            double dx = cx - sx, dy = cy - sy, dz = cz - sz;
            if (Math.Sqrt(dx * dx + dy * dy + dz * dz) > rad + h) continue;
            const int s = 8;
            int hits = 0;
            for (int a = 0; a < s; a++)
                for (int b = 0; b < s; b++)
                    for (int d = 0; d < s; d++)
                    {
                        double px = cx - 0.5 * h + (a + 0.5) * h / s - sx, py = cy - 0.5 * h + (b + 0.5) * h / s - sy, pz = cz - 0.5 * h + (d + 0.5) * h / s - sz;
                        if (px * px + py * py + pz * pz <= rad * rad) hits++;
                    }
            if (hits > 0) cells.Add((n, hits));
        }
        long total = (long)Math.Round(impactorMassKg / PlanetUnits.KgPerMassUnit);
        var shares = LargestRemainder(total, cells.Select(x => x.W).ToArray());
        const int imp = (int)PlanetMaterial.Impactor;
        double ke = 0;
        Int128 pe = 0;
        for (int i = 0; i < cells.Count; i++)
        {
            int n = cells[i].Node;
            long mu = shares[i];
            if (mu == 0) continue;
            _mass[n * M + imp] += mu;
            InitialMass[imp] += mu;
            double kg = mu * PlanetUnits.KgPerMassUnit;
            _px[n] += kg * vx; _pz[n] += kg * vz;
            if (vy != 0) _py[n] += kg * vy;
            double k = 0.5 * kg * c.ImpactSpeed * c.ImpactSpeed;
            ke += k;
            // Block energy = its kinetic energy plus the elastic change of adding the impactor to its contents.
            var cell = Derive(n);
            _u[n] += PlanetUnits.EnergyUnits(cell.Ke + (cell.El - _elRest[n]));
            pe += PlanetUnits.EnergyUnits(kg * _phiC[n]);
            _awake[n] = true; _touched[n] = true;
        }
        ImpactEnergyJ = ke;
        PotentialLedger = pe;
    }

    /// <summary>Sum of the block momenta (kg m/s) in the simulation frame (tests: right after construction this is the impactor's).</summary>
    internal (double Px, double Py, double Pz) TotalMomentumForTests()
    {
        double px = 0, py = 0, pz = 0;
        for (int n = 0; n < _count; n++) { px += _px[n]; py += _py[n]; pz += _pz[n]; }
        return (px, py, pz);
    }

    /// <summary>Splits every leaf within <paramref name="radius"/> of a point down to the finest level (2:1 balanced).</summary>
    private void PreRefine(double x, double y, double z, double radius)
    {
        bool changed = true;
        while (changed)
        {
            changed = false;
            int cnt = _count;
            for (int n = 0; n < cnt; n++)
            {
                if (!IsLeaf(n) || _level[n] >= Config.MaxLevel) continue;
                Centre(n, out double cx, out double cy, out double cz);
                double hh = 0.5 * _h[_level[n]];
                double dx = Math.Max(0, Math.Abs(cx - x) - hh), dy = Math.Max(0, Math.Abs(cy - y) - hh), dz = Math.Max(0, Math.Abs(cz - z) - hh);
                if (dx * dx + dy * dy + dz * dz > radius * radius) continue;
                Split(n);
                changed = true;
            }
        }
        _gen++;
    }

    /// <summary>Splits <paramref name="total"/> into whole shares proportional to the weights (largest remainder; ties by index).</summary>
    internal static long[] LargestRemainder(long total, ReadOnlySpan<double> weights)
    {
        int n = weights.Length;
        var res = new long[n];
        if (n == 0) return res;
        bool neg = total < 0;
        long t = neg ? -total : total;
        double ws = 0;
        for (int i = 0; i < n; i++) ws += Math.Max(0, weights[i]);
        if (ws <= 0)
        {
            for (int i = 0; i < n; i++) res[i] = t / n;
            long left = t - t / n * n;
            for (int i = 0; i < left; i++) res[i]++;
        }
        else
        {
            long given = 0;
            Span<double> frac = stackalloc double[n];
            for (int i = 0; i < n; i++)
            {
                double exact = (double)t * (Math.Max(0, weights[i]) / ws);
                long f = (long)Math.Floor(exact);
                if (f < 0) f = 0;
                if (given + f > t) f = t - given;
                res[i] = f; given += f; frac[i] = exact - f;
            }
            long rem = t - given;
            if (rem > 0)
            {
                // Hand out the remainder by largest fraction (ties: lower index), cycling if it ever exceeds n.
                var order = new int[n];
                for (int i = 0; i < n; i++) order[i] = i;
                var fr = frac.ToArray();
                Array.Sort(order, (x, y) => fr[y] != fr[x] ? fr[y].CompareTo(fr[x]) : x.CompareTo(y));
                for (int i = 0; rem > 0; i = (i + 1) % n) { res[order[i]]++; rem--; }
            }
        }
        if (neg) for (int i = 0; i < n; i++) res[i] = -res[i];
        return res;
    }
}

/// <summary>One sample of the crater-over-time record.</summary>
public readonly record struct PlanetSample(double Time, long Steps, double WallS, double DepthM, double RadiusM, double VolumeKm3,
    double KeFraction, double BudgetRatio, int Leaves, int Awake, int Flying, long Launched, double NegativeHeatFraction);

/// <summary>Running statistics of a planet-impact run.</summary>
public sealed class PlanetStats
{
    public int Leaves, Awake, Participants, Faces;
    public int PeakLeaves, PeakAwake;
    public int[] LeavesByLevel = new int[16], PeakByLevel = new int[16];
    public double KeGridJ;
    public double MaxBudgetRatio;
    /// <summary>Largest "negative heat" seen at a crater sample, as a fraction of the impact energy (energy split error).</summary>
    public double MaxNegativeHeatFraction;
    public long Launched, Landed, Escaped, LaunchSkippedCap;
    public double EscapedMassKg;
    public int Flying, PeakFlying;
    public double LaunchedMassKg, LandedMassKg;
    public double LastLandingTime;
    public double MaxStepMs, TotalStepMs;
    public long VelocityCaps, KeClamps;
    public double FrictionHeatJ;
    public double RegridPeExchangeKj;
    public long Splits, Merges, TopologyRebuilds;
    /// <summary>Wall time per step phase (ms): topology, derive+dt, faces, gather, ejecta, regrid, checks.</summary>
    public readonly double[] PhaseMs = new double[7];
    public static readonly string[] PhaseNames = ["topology", "derive", "faces", "gather", "ejecta", "regrid", "checks"];
}

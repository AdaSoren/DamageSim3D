using System.Diagnostics;

namespace DamageSim3D.Core.Planet;

public sealed partial class PlanetImpactSim
{
    // ---------------------------------------------------------------- per-step work arrays (reused)
    private int[] _pIdx = [];
    private int[] _awakeList = [];
    private int _nAwake;
    private int[] _pList = [];
    private int _nPart;
    private Cell[] _cells = [];
    private double[] _lambda = [];
    private int[] _pFaceStart = [], _pFaces = [];

    private int _nFaces;
    private int[] _fA = [], _fB = [];
    private byte[] _fAxis = [];
    private double[] _fArea = [], _fPf = [], _fUs = [], _fPs = [], _fDm = [];
    private long[] _fMass = [];
    private long[] _fUA = [], _fUB = [], _fPE = [];
    private double[] _fPA = [], _fPB = [];
    private int[] _ownCount = [], _ownStart = [];

    private const int Chunk = 512;

    /// <summary>Runs body(start, end) over [0, n) in fixed chunks; the chunking does not depend on the thread count.</summary>
    private void ForChunks(int n, Action<int, int, int> body)
    {
        int chunks = (n + Chunk - 1) / Chunk;
        if (chunks <= 1 || _threads <= 1)
        {
            for (int c = 0; c < chunks; c++) body(c, c * Chunk, Math.Min(n, (c + 1) * Chunk));
            return;
        }
        Parallel.For(0, chunks, new ParallelOptions { MaxDegreeOfParallelism = _threads },
            c => body(c, c * Chunk, Math.Min(n, (c + 1) * Chunk)));
    }

    private static void Ensure<T>(ref T[] a, int n)
    {
        // Keeps the contents: some lists are filled incrementally.
        if (a.Length < n) Array.Resize(ref a, Math.Max(n, a.Length * 3 / 2 + 256));
    }

    /// <summary>Advances the block grid (if not settled) and the ejecta by one step. Returns false once the run has stopped.</summary>
    public bool Step()
    {
        if (StopReason != PlanetStopReason.None) return false;
        if (!_wall.IsRunning) _wall.Start();
        var sw = Stopwatch.StartNew();

        long t0 = Stopwatch.GetTimestamp();
        // Rebuild when the tree changed, or (at most every TopologyLag steps) when blocks woke or slept. Woken blocks are
        // already face neighbours of awake ones, so they exchange with them meanwhile; they only miss their other faces.
        if (_topoGen != _gen || (_topoDirty && Steps - _lastTopoStep >= Config.TopologyLag))
        {
            _lastTopoStep = Steps;
            for (int i = 0; i < _nPart; i++) _pIdx[_pList[i]] = -1;
            BuildAwakeList();
            EnsureNeighbours();
            BuildFaces();
            _topoDirty = false;
            _topoGen = _gen;
            Stats.TopologyRebuilds++;
        }
        Lap(0, ref t0);
        DeriveParticipants();
        double dt = ComputeDt();
        Lap(1, ref t0);
        FacePass1(dt);
        ComputeLimiter();
        FacePass2(dt);
        Lap(2, ref t0);
        double ke = Gather(dt);
        Stats.KeGridJ = ke;
        Lap(3, ref t0);
        LaunchEjecta();
        LandParcels(Time + dt);
        Lap(4, ref t0);

        Time += dt;
        LastDt = dt;
        Steps++;
        if (Steps % Config.RegridInterval == 0) Regrid();
        Lap(5, ref t0);
        CheckStops(ke);
        Lap(6, ref t0);

        double ms = sw.Elapsed.TotalMilliseconds;
        Stats.TotalStepMs += ms;
        Stats.MaxStepMs = Math.Max(Stats.MaxStepMs, ms);
        return StopReason == PlanetStopReason.None;
    }

    private long _lastTopoStep = long.MinValue / 2;

    private void Lap(int phase, ref long t0)
    {
        long t1 = Stopwatch.GetTimestamp();
        Stats.PhaseMs[phase] += (t1 - t0) * 1000.0 / Stopwatch.Frequency;
        t0 = t1;
    }

    private void BuildAwakeList()
    {
        _nAwake = 0;
        for (int n = 0; n < _count; n++)
        {
            if (!_awake[n] || !IsLeaf(n)) continue;
            Ensure(ref _awakeList, _nAwake + 1);
            _awakeList[_nAwake++] = n;
        }
        Stats.Awake = _nAwake;
        Stats.PeakAwake = Math.Max(Stats.PeakAwake, _nAwake);
    }

    private void EnsureNeighbours()
    {
        ForChunks(_nAwake, (_, s, e) =>
        {
            for (int i = s; i < e; i++)
            {
                int n = _awakeList[i];
                _nb[n] ??= ComputeNeighbours(n);
            }
        });
    }

    /// <summary>The face neighbours of a leaf (2:1 balanced octree), with the resting pressure averaged over each face.</summary>
    private Nb[] ComputeNeighbours(int n)
    {
        var list = new List<Nb>(8);
        int l = _level[n];
        int lim = BaseN << l;
        double h = _h[l];
        Centre(n, out double cx, out double cy, out double cz);
        for (int dir = 0; dir < 6; dir++)
        {
            int axis = dir >> 1, sgn = (dir & 1) == 1 ? 1 : -1;
            int i = _ix[n], j = _iy[n], k = _iz[n];
            if (axis == 0) i += sgn; else if (axis == 1) j += sgn; else k += sgn;
            if (i < 0 || j < 0 || k < 0 || i >= lim || j >= lim || k >= lim) continue;
            int q = Locate(l, i, j, k);
            if (_level[q] < l || _child[q] < 0)
            {
                double fx = cx, fy = cy, fz = cz;
                if (axis == 0) fx += sgn * 0.5 * h; else if (axis == 1) fy += sgn * 0.5 * h; else fz += sgn * 0.5 * h;
                list.Add(new Nb { Node = q, Dir = (byte)dir, Area = h * h, Pf = FacePressure(fx, fy, fz, axis, h) });
            }
            else
            {
                // Finer neighbour: the four children on the facing side (leaves under 2:1 balance).
                int want = sgn > 0 ? 0 : 1;
                double hc = _h[l + 1];
                for (int c = 0; c < 8; c++)
                {
                    int bit = axis == 0 ? c & 1 : axis == 1 ? (c >> 1) & 1 : (c >> 2) & 1;
                    if (bit != want) continue;
                    int ch = _child[q] + c;
                    Centre(ch, out double qx, out double qy, out double qz);
                    if (axis == 0) qx -= sgn * 0.5 * hc; else if (axis == 1) qy -= sgn * 0.5 * hc; else qz -= sgn * 0.5 * hc;
                    list.Add(new Nb { Node = ch, Dir = (byte)dir, Area = hc * hc, Pf = FacePressure(qx, qy, qz, axis, hc) });
                }
            }
        }
        return list.ToArray();
    }

    /// <summary>Resting pressure averaged over a 3×3 grid on a face.</summary>
    private double FacePressure(double fx, double fy, double fz, int axis, double s)
    {
        double sum = 0;
        for (int a = -1; a <= 1; a++)
            for (int b = -1; b <= 1; b++)
            {
                double x = fx, y = fy, z = fz, da = a * s / 3, db = b * s / 3;
                if (axis == 0) { y += da; z += db; } else if (axis == 1) { x += da; z += db; } else { x += da; y += db; }
                sum += Planet.RestPressure(Math.Sqrt(x * x + y * y + z * z));
            }
        return sum / 9;
    }

    /// <summary>The node at level ≤ <paramref name="l"/> containing grid cell (i, j, k) of level l.</summary>
    internal int Locate(int l, int i, int j, int k)
    {
        int node = ((k >> l) * BaseN + (j >> l)) * BaseN + (i >> l);
        for (int d = 0; d < l; d++)
        {
            int ch = _child[node];
            if (ch < 0) return node;
            int bit = l - 1 - d;
            node = ch + (((i >> bit) & 1) | (((j >> bit) & 1) << 1) | (((k >> bit) & 1) << 2));
        }
        return node;
    }

    /// <summary>The leaf containing a point, or −1 outside the domain.</summary>
    public int LeafAt(double x, double y, double z)
    {
        double h0 = _h[0];
        int i = (int)Math.Floor((x + Half) / h0), j = (int)Math.Floor((y + Half) / h0), k = (int)Math.Floor((z + Half) / h0);
        if (i < 0 || j < 0 || k < 0 || i >= BaseN || j >= BaseN || k >= BaseN) return -1;
        int node = (k * BaseN + j) * BaseN + i;
        while (_child[node] >= 0)
        {
            Centre(node, out double cx, out double cy, out double cz);
            node = _child[node] + (x >= cx ? 1 : 0) + (y >= cy ? 2 : 0) + (z >= cz ? 4 : 0);
        }
        return node;
    }

    private void BuildFaces()
    {
        Ensure(ref _ownCount, _nAwake + 1);
        Ensure(ref _ownStart, _nAwake + 1);
        ForChunks(_nAwake, (_, s, e) =>
        {
            for (int i = s; i < e; i++)
            {
                int n = _awakeList[i], c = 0;
                foreach (var nb in _nb[n]!) if (Owns(n, nb)) c++;
                _ownCount[i] = c;
            }
        });
        int total = 0;
        for (int i = 0; i < _nAwake; i++) { _ownStart[i] = total; total += _ownCount[i]; }
        _nFaces = total;
        Ensure(ref _fA, total); Ensure(ref _fB, total); Ensure(ref _fAxis, total); Ensure(ref _fArea, total); Ensure(ref _fPf, total);
        Ensure(ref _fUs, total); Ensure(ref _fPs, total); Ensure(ref _fDm, total); Ensure(ref _fMass, total * M);
        Ensure(ref _fUA, total); Ensure(ref _fUB, total); Ensure(ref _fPE, total); Ensure(ref _fPA, total * 3); Ensure(ref _fPB, total * 3);
        ForChunks(_nAwake, (_, s, e) =>
        {
            for (int i = s; i < e; i++)
            {
                int n = _awakeList[i], f = _ownStart[i];
                foreach (var nb in _nb[n]!)
                {
                    if (!Owns(n, nb)) continue;
                    bool plus = (nb.Dir & 1) == 1;
                    _fA[f] = plus ? n : nb.Node;
                    _fB[f] = plus ? nb.Node : n;
                    _fAxis[f] = (byte)(nb.Dir >> 1);
                    _fArea[f] = nb.Area;
                    _fPf[f] = nb.Pf;
                    f++;
                }
            }
        });
        Stats.Faces = total;

        // Participants: awake leaves first (in node order), then sleeping / far-field neighbours in order of first use.
        _nPart = 0;
        Ensure(ref _pList, _nAwake + total + 1);
        for (int i = 0; i < _nAwake; i++) { _pIdx[_awakeList[i]] = _nPart; _pList[_nPart++] = _awakeList[i]; }
        for (int f = 0; f < total; f++)
        {
            int a = _fA[f], b = _fB[f];
            if (_pIdx[a] < 0) { _pIdx[a] = _nPart; _pList[_nPart++] = a; }
            if (_pIdx[b] < 0) { _pIdx[b] = _nPart; _pList[_nPart++] = b; }
        }
        Stats.Participants = _nPart;
        Ensure(ref _pFaceStart, _nPart + 1);
        Ensure(ref _pFaces, 2 * total);
        Array.Clear(_pFaceStart, 0, _nPart + 1);
        for (int f = 0; f < total; f++) { _pFaceStart[_pIdx[_fA[f]] + 1]++; _pFaceStart[_pIdx[_fB[f]] + 1]++; }
        for (int p = 0; p < _nPart; p++) _pFaceStart[p + 1] += _pFaceStart[p];
        Ensure(ref _ownCount, _nPart);
        Array.Clear(_ownCount, 0, _nPart);
        for (int f = 0; f < total; f++)
        {
            int pa = _pIdx[_fA[f]], pb = _pIdx[_fB[f]];
            _pFaces[_pFaceStart[pa] + _ownCount[pa]++] = f;
            _pFaces[_pFaceStart[pb] + _ownCount[pb]++] = f;
        }
    }

    /// <summary>Each face is computed once: by the finer side, by the + side between equals, or by the only awake side.</summary>
    private bool Owns(int n, in Nb nb)
    {
        int q = nb.Node;
        if (!_awake[q] || !IsLeaf(q)) return true;
        int ln = _level[n], lq = _level[q];
        if (ln > lq) return true;
        if (ln < lq) return false;
        return (nb.Dir & 1) == 1;
    }

    private void DeriveParticipants()
    {
        Ensure(ref _cells, _nPart);
        ForChunks(_nPart, (_, s, e) =>
        {
            for (int p = s; p < e; p++)
            {
                int n = _pList[p];
                var c = Derive(n);
                // Hydrostatic water pressure at the block centre (for the effective rock pressure in the friction law).
                Centre(n, out double x, out double y, out double z);
                double r = Math.Sqrt(x * x + y * y + z * z);
                c.Pw = r < Planet.R ? PlanetMaterials.Props[(int)PlanetMaterial.Water].Density * Planet.Gravity(r) * (Planet.R - r) : 0;
                if (c.MassKg > 0 && c.C < MinSoundSpeed) { c.C = MinSoundSpeed; c.Z = c.Rho * c.C; }
                _cells[p] = c;
            }
        });
    }

    /// <summary>Floor on the sound speed of blocks holding mass, so loose debris still exchanges momentum on contact.</summary>
    private const double MinSoundSpeed = 50;

    private double ComputeDt()
    {
        int chunks = (_nAwake + Chunk - 1) / Chunk;
        var mins = new double[Math.Max(chunks, 1)];
        ForChunks(_nAwake, (ci, s, e) =>
        {
            double best = double.MaxValue;
            for (int p = s; p < e; p++)
            {
                ref var c = ref _cells[p];
                if (c.MassKg <= 0 || c.Fill < 1e-3) continue;
                double sp = Math.Sqrt(c.Vx * c.Vx + c.Vy * c.Vy + c.Vz * c.Vz);
                double t = _h[_level[_pList[p]]] / (sp + c.C);
                if (t < best) best = t;
            }
            mins[ci] = best;
        });
        double m = mins.Min();
        double dt = m == double.MaxValue ? Config.MaxDt : Config.Cfl * m;
        dt = Math.Min(dt, Config.MaxDt);
        if (LastDt > 0) dt = Math.Min(dt, 1.25 * LastDt);
        return dt;
    }

    /// <summary>Describes the block that limits the time step (diagnostics).</summary>
    public string DtLimiter()
    {
        double best = double.MaxValue;
        int bi = -1;
        for (int p = 0; p < _nAwake; p++)
        {
            ref var c = ref _cells[p];
            if (c.MassKg <= 0 || c.Fill < 1e-3) continue;
            double sp = Math.Sqrt(c.Vx * c.Vx + c.Vy * c.Vy + c.Vz * c.Vz);
            double t = _h[_level[_pList[p]]] / (sp + c.C);
            if (t < best) { best = t; bi = p; }
        }
        if (bi < 0) return "none";
        var cc = _cells[bi];
        int n = _pList[bi];
        Centre(n, out double x, out double y, out double z);
        double spd = Math.Sqrt(cc.Vx * cc.Vx + cc.Vy * cc.Vy + cc.Vz * cc.Vz);
        return $"L{_level[n]} alt={Math.Sqrt(x * x + y * y + z * z) - Planet.R:F0} fill={cc.Fill:F3} solid={cc.Solid:F2} v={spd:F0} c={cc.C:F0} " +
               $"P={cc.P:E2} Pr={cc.Pr:E2} phi={cc.Phi:F3} eth/m={(cc.MassKg > 0 ? cc.Eth / cc.MassKg : 0):E2} sky={cc.Sky}";
    }

    private static double Axis(in Cell c, int axis) => axis == 0 ? c.Vx : axis == 1 ? c.Vy : c.Vz;

    /// <summary>Face pressure seen from one side: the block's pressure change plus the resting pressure carried to the face.</summary>
    private static double Recon(in Cell c, double pf)
    {
        if (c.Ghost) return pf;
        if (c.Sky) return c.P;
        double p = c.Pp + pf - (1.0 - c.R) * (pf - c.Pr);
        return p > 0 ? p : 0;
    }

    /// <summary>Acoustic Riemann solve per face: contact speed u*, contact pressure p*, and the desired mass flux.</summary>
    private void FacePass1(double dt)
    {
        var cfg = Config;
        ForChunks(_nFaces, (_, s, e) =>
        {
            for (int f = s; f < e; f++)
            {
                ref var a = ref _cells[_pIdx[_fA[f]]];
                ref var b = ref _cells[_pIdx[_fB[f]]];
                int ax = _fAxis[f];
                double pf = _fPf[f];
                double ua = Axis(a, ax), ub = Axis(b, ax);
                double pa = Recon(a, pf), pb = Recon(b, pf);
                double za = a.Z, zb = b.Z, sz = za + zb;
                double us, ps;
                if (a.MassKg <= 0 && b.MassKg <= 0 && !a.Ghost && !b.Ghost) { us = 0; ps = 0; }
                else if (sz <= 0) { us = 0; ps = 0; }
                else
                {
                    double dp = pa - pb;
                    if (a.Solid >= 0.5 && b.Solid >= 0.5 && !a.Sky && !b.Sky
                        && Math.Abs(ua) < cfg.FluidSpeed && Math.Abs(ub) < cfg.FluidSpeed)
                    {
                        // Coulomb friction on the lithostatic load (resting pressure less pore water), not on the
                        // shock overpressure: otherwise a compressed zone "holds itself up" and jams.
                        double peff = Math.Max(0, 0.5 * (a.Pr + b.Pr) - 0.5 * (a.Pw + b.Pw));
                        double y2 = 2 * (cfg.Cohesion + cfg.Friction * peff);
                        dp = dp > y2 ? dp - y2 : dp < -y2 ? dp + y2 : 0;
                    }
                    us = (za * ua + zb * ub + dp) / sz;
                    ps = pa + za * ((pb - pa) + zb * (ua - ub)) / sz;
                    if (ps < 0) ps = 0;
                }
                _fUs[f] = us;
                _fPs[f] = ps;
                double rho = us > 0 ? a.Rho : b.Rho;
                _fDm[f] = rho * us * _fArea[f] * dt;
            }
        });
    }

    /// <summary>Scales a donor's outflow so it never gives away more than 80 % of its mass in one step.</summary>
    private void ComputeLimiter()
    {
        Ensure(ref _lambda, _nPart);
        ForChunks(_nPart, (_, s, e) =>
        {
            for (int p = s; p < e; p++)
            {
                double outflow = 0;
                for (int q = _pFaceStart[p]; q < _pFaceStart[p + 1]; q++)
                {
                    int f = _pFaces[q];
                    double dm = _fDm[f];
                    bool isA = _pIdx[_fA[f]] == p;
                    if ((isA && dm > 0) || (!isA && dm < 0)) outflow += Math.Abs(dm);
                }
                double m = _cells[p].MassKg;
                _lambda[p] = outflow > 0.8 * m ? (outflow > 0 ? 0.8 * m / outflow : 0) : 1.0;
            }
        });
    }

    /// <summary>Whole-unit transfers per face: masses by material, momentum, energy (advected + pressure work) and the gravity exchange.</summary>
    private void FacePass2(double dt)
    {
        ForChunks(_nFaces, (_, s, e) =>
        {
            for (int f = s; f < e; f++)
            {
                int na = _fA[f], nb = _fB[f];
                int pa = _pIdx[na], pb = _pIdx[nb];
                ref var a = ref _cells[pa];
                ref var b = ref _cells[pb];
                int ax = _fAxis[f];
                double us = _fUs[f], ps = _fPs[f], area = _fArea[f];
                bool aDonor = us > 0;
                int dn = aDonor ? na : nb;
                double lam = _lambda[aDonor ? pa : pb];
                double dm = Math.Abs(_fDm[f]) * lam;
                long units = (long)(dm / PlanetUnits.KgPerMassUnit);
                long dmTot = 0;
                long donorTot = 0;
                for (int k = 0; k < M; k++) donorTot += _mass[dn * M + k];
                double ppx = 0, ppy = 0, ppz = 0;
                long adv = 0, pe = 0;
                if (units > 0 && donorTot > 0)
                {
                    if (units > donorTot) units = donorTot;
                    for (int k = 0; k < M; k++)
                    {
                        long mk = _mass[dn * M + k];
                        long t = mk == 0 ? 0 : (long)((Int128)units * mk / donorTot);
                        _fMass[f * M + k] = aDonor ? t : -t;
                        dmTot += t;
                    }
                    double kg = dmTot * PlanetUnits.KgPerMassUnit;
                    ref var d = ref (aDonor ? ref a : ref b);
                    ppx = kg * d.Vx; ppy = kg * d.Vy; ppz = kg * d.Vz;
                    adv = (long)((Int128)_u[dn] * dmTot / donorTot);
                    double dphi = _phiC[nb] - _phiC[na];
                    pe = PlanetUnits.EnergyUnits((aDonor ? kg : -kg) * dphi);
                }
                else
                {
                    for (int k = 0; k < M; k++) _fMass[f * M + k] = 0;
                }
                // Momentum: advected (donor → receiver), then pressure and well-balanced gravity on the face.
                double sgn = aDonor ? 1 : -1;
                double fa = (-ps + a.R * _fPf[f]) * area * dt, fb = (ps - b.R * _fPf[f]) * area * dt;
                int o = f * 3;
                _fPA[o] = -sgn * ppx; _fPA[o + 1] = -sgn * ppy; _fPA[o + 2] = -sgn * ppz;
                _fPB[o] = sgn * ppx; _fPB[o + 1] = sgn * ppy; _fPB[o + 2] = sgn * ppz;
                _fPA[o + ax] += fa;
                _fPB[o + ax] += fb;
                // Energy: advected share, pressure work p*·u*, and the potential change paid by the receiver.
                long work = PlanetUnits.EnergyUnits(ps * us * lam * area * dt);
                long ua = -work, ub = work;
                if (aDonor) { ua -= adv; ub += adv - pe; }
                else { ub -= adv; ua += adv - pe; }
                _fUA[f] = ua; _fUB[f] = ub; _fPE[f] = pe;
            }
        });
    }

    /// <summary>Applies every face's transfers to its blocks (fixed face order), then gravity on sky blocks, rock strength, the speed cap and the energy clamp.</summary>
    private double Gather(double dt)
    {
        var cfg = Config;
        int chunks = (_nPart + Chunk - 1) / Chunk;
        var keSum = new double[Math.Max(chunks, 1)];
        var heat = new double[Math.Max(chunks, 1)];
        var caps = new long[Math.Max(chunks, 1)];
        var clamps = new long[Math.Max(chunks, 1)];
        var bad = new int[Math.Max(chunks, 1)];
        var woke = new int[Math.Max(chunks, 1)];
        ForChunks(_nPart, (ci, s, e) =>
        {
            Span<long> dm = stackalloc long[M];
            for (int p = s; p < e; p++)
            {
                int n = _pList[p];
                ref var c = ref _cells[p];
                dm.Clear();
                double dpx = 0, dpy = 0, dpz = 0;
                long du = 0;
                bool changed = false;
                for (int q = _pFaceStart[p]; q < _pFaceStart[p + 1]; q++)
                {
                    int f = _pFaces[q];
                    bool isA = _fA[f] == n;
                    int o = f * 3;
                    for (int k = 0; k < M; k++)
                    {
                        long t = _fMass[f * M + k];
                        if (t != 0) { dm[k] += isA ? -t : t; changed = true; }
                    }
                    if (isA) { dpx += _fPA[o]; dpy += _fPA[o + 1]; dpz += _fPA[o + 2]; du += _fUA[f]; }
                    else { dpx += _fPB[o]; dpy += _fPB[o + 1]; dpz += _fPB[o + 2]; du += _fUB[f]; }
                }
                if (dpx != 0 || dpy != 0 || dpz != 0 || du != 0) changed = true;
                long mt = 0;
                for (int k = 0; k < M; k++)
                {
                    long v = _mass[n * M + k] + dm[k];
                    if (v < 0) bad[ci]++;
                    _mass[n * M + k] = v;
                    mt += v;
                }
                _u[n] += du;
                _px[n] += dpx; _py[n] += dpy; _pz[n] += dpz;
                if (c.Ghost) continue;

                Centre(n, out double x, out double y, out double z);
                double r = Math.Sqrt(x * x + y * y + z * z);
                if (c.Sky && c.MassKg > 0)
                {
                    double g = Planet.Gravity(r) * c.MassKg * dt / r;
                    _px[n] -= g * x; _py[n] -= g * y; _pz[n] -= g * z;
                    changed = true;
                }
                double mkg = mt * PlanetUnits.KgPerMassUnit;
                if (mkg <= 0) { _px[n] = _py[n] = _pz[n] = 0; }
                else
                {
                    double p2 = _px[n] * _px[n] + _py[n] * _py[n] + _pz[n] * _pz[n];
                    double speed = Math.Sqrt(p2) / mkg;
                    double h = _h[_level[n]];
                    // Rock strength: Coulomb-style stop of slow, solid-dominated blocks (kinetic energy → heat).
                    if (!c.Sky && c.Solid >= 0.5 && speed > 0 && speed < cfg.FluidSpeed && c.Rho > 0)
                    {
                        double y2 = cfg.Cohesion + cfg.Friction * Math.Max(0, c.Pr - c.Pw);
                        double dv = y2 / (c.Rho * h) * dt;
                        double ns = Math.Max(0, speed - dv);
                        double f = ns / speed;
                        heat[ci] += 0.5 * mkg * (speed * speed - ns * ns);
                        _px[n] *= f; _py[n] *= f; _pz[n] *= f;
                        speed = ns;
                    }
                    if (speed > cfg.MaxSpeed)
                    {
                        double f = cfg.MaxSpeed / speed;
                        _px[n] *= f; _py[n] *= f; _pz[n] *= f;
                        speed = cfg.MaxSpeed;
                        caps[ci]++;
                    }
                    // Energy clamp.
                    double ke = 0.5 * mkg * speed * speed;
                    var mix = Mix(_mass.AsSpan(n * M, M));
                    double v = h * h * h, dvn = 0;
                    for (int k = 0; k < M; k++)
                    {
                        long d = _mass[n * M + k] - _rest[n * M + k];
                        if (d != 0) dvn += d * PlanetUnits.KgPerMassUnit / PlanetMaterials.Props[k].Density;
                    }
                    double el = ElasticEnergy(CompressionPhi(dvn, _void[n], v), _prC[n], mix, v);
                    // Mechanical energy (kinetic + elastic) may exceed the block energy only by the shortfall the block
                    // already had at the start of the step: motion can never deepen a shortfall (no energy is made), but a
                    // block compressed beyond what it paid for can still re-expand, turning elastic into kinetic energy.
                    double avail = _u[n] * PlanetUnits.JPerEnergyUnit - (el - _elRest[n]) + Math.Max(0, -c.Eth);
                    if (cfg.EnergyClamp && ke > avail)
                    {
                        double f = avail > 0 ? Math.Sqrt(avail / ke) : 0;
                        _px[n] *= f; _py[n] *= f; _pz[n] *= f;
                        ke = avail > 0 ? avail : 0;
                        clamps[ci]++;
                    }
                    keSum[ci] += ke;
                }
                if (changed && !_awake[n] && _zone[n]) { _awake[n] = true; woke[ci]++; }
                if (changed) _touched[n] = true;
            }
        });
        Int128 pe = 0;
        for (int f = 0; f < _nFaces; f++) pe += _fPE[f];
        PotentialLedger += pe;
        Stats.FrictionHeatJ += heat.Sum();
        Stats.VelocityCaps += caps.Sum();
        Stats.KeClamps += clamps.Sum();
        if (woke.Sum() > 0) _topoDirty = true;
        if (bad.Sum() > 0) Stop(PlanetStopReason.Unstable, "a block mass went negative (limiter failure)");
        double ke2 = 0;
        for (int i = 0; i < keSum.Length; i++) ke2 += keSum[i];
        return ke2;
    }

    private void Stop(PlanetStopReason reason, string message)
    {
        if (StopReason != PlanetStopReason.None) return;
        StopReason = reason;
        StopMessage = message;
    }

    private long _lastMemCheck;

    private void CheckStops(double ke)
    {
        var cfg = Config;
        if (StopReason != PlanetStopReason.None) return;
        double ratio = EnergyBudgetRatio();
        Stats.MaxBudgetRatio = Math.Max(Stats.MaxBudgetRatio, ratio);
        if (ratio > cfg.EnergyBudgetLimit)
        {
            Stop(PlanetStopReason.EnergyBudget,
                $"ENERGY BUDGET EXCEEDED: non-potential energy is {ratio:F2}× the impact energy (limit {cfg.EnergyBudgetLimit:F1}×) at t = {Time:F1} s");
            return;
        }
        if (Steps - _lastMemCheck >= 200)
        {
            _lastMemCheck = Steps;
            using var proc = Process.GetCurrentProcess();
            long ws = proc.WorkingSet64;
            if (ws > cfg.MemoryLimitBytes)
            {
                Stop(PlanetStopReason.MemoryLimit, $"MEMORY LIMIT: working set {ws / 1e9:F2} GB exceeds {cfg.MemoryLimitBytes / 1e9:F1} GB at t = {Time:F1} s");
                return;
            }
            string drift = CheckLedgers();
            if (drift.Length > 0) { Stop(PlanetStopReason.LedgerDrift, "LEDGER DRIFT: " + drift); return; }
        }
        if (LastDt < 1e-7) { Stop(PlanetStopReason.Unstable, $"time step collapsed to {LastDt:E2} s at t = {Time:F2} s"); return; }
        if (WallSeconds > cfg.MaxWallSeconds)
        {
            Stop(PlanetStopReason.WallClockCap, $"wall-clock cap of {cfg.MaxWallSeconds:F0} s reached at t = {Time:F1} s (not settled)");
            return;
        }
        if (Time >= cfg.MaxSimSeconds)
        {
            Stop(PlanetStopReason.SimTimeCap, $"simulated-time cap of {cfg.MaxSimSeconds:F0} s reached (not settled)");
            return;
        }
        if (Time >= _nextSample)
        {
            _nextSample += cfg.CraterSampleSeconds;
            Sample(ke);
            double neg = History[^1].NegativeHeatFraction;
            Stats.MaxNegativeHeatFraction = Math.Max(Stats.MaxNegativeHeatFraction, neg);
            if (neg > cfg.EnergySplitLimit)
            {
                Stop(PlanetStopReason.EnergySplit,
                    $"ENERGY SPLIT BROKEN: blocks hold {neg:P0} of the impact energy as negative heat (elastic + kinetic above their energy; limit {cfg.EnergySplitLimit:P0}) at t = {Time:F1} s");
                return;
            }
            if (CraterStable(out string why))
            {
                StableTime = Time;
                Stop(PlanetStopReason.CraterStable, why);
            }
        }
    }

    private double _nextSample;

    /// <summary>One row of the crater-over-time record.</summary>
    private void Sample(double ke)
    {
        var c = MeasureCrater();
        double neg = ImpactEnergyJ > 0 ? -MeasureEnergy().NegativeHeatJ / ImpactEnergyJ : 0;
        History.Add(new PlanetSample(Time, Steps, WallSeconds, c.DepthM, c.RadiusM, c.VolumeKm3, ke / ImpactEnergyJ, EnergyBudgetRatio(),
            Stats.Leaves, Stats.Awake, _flying.Count, Stats.Launched, neg));
    }

    /// <summary>
    /// "The crater has stopped changing": after <see cref="PlanetConfig.MinCraterSeconds"/>, the missing volume and the
    /// central depth both grew by less than <see cref="PlanetConfig.StableFraction"/> of their current values over the last
    /// <see cref="PlanetConfig.StableWindowSeconds"/>. A shrinking crater (wall collapse has begun) also counts as stopped.
    /// </summary>
    private bool CraterStable(out string why)
    {
        var cfg = Config;
        why = "";
        if (Time < cfg.MinCraterSeconds || History.Count < 2) return false;
        var now = History[^1];
        if (now.VolumeKm3 < cfg.MinCraterKm3) return false;
        PlanetSample? past = null;
        for (int i = History.Count - 1; i >= 0; i--)
            if (now.Time - History[i].Time >= cfg.StableWindowSeconds - 1e-9) { past = History[i]; break; }
        if (past is not { } p) return false;
        double dv = now.VolumeKm3 - p.VolumeKm3, dd = now.DepthM - p.DepthM;
        if (dv > cfg.StableFraction * now.VolumeKm3 || dd > cfg.StableFraction * Math.Max(now.DepthM, 1)) return false;
        why = $"crater stopped growing at t = {Time:F1} s: over the last {cfg.StableWindowSeconds:F0} s volume changed " +
              $"{dv:+0.0;-0.0} km³ ({100 * dv / now.VolumeKm3:+0.0;-0.0} %) and depth {dd:+0;-0} m (threshold +{100 * cfg.StableFraction:F0} %)";
        return true;
    }

    /// <summary>Everything except the gravity ledger, as a multiple of the impact energy. Exactly 1 + (rest potential − potential now)/E.</summary>
    public double EnergyBudgetRatio()
    {
        if (ImpactEnergyJ <= 0) return 0;
        return (double)(InitialEnergy - PotentialLedger) * PlanetUnits.JPerEnergyUnit / ImpactEnergyJ;
    }
}

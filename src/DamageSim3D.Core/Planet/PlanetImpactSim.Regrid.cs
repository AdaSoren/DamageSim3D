namespace DamageSim3D.Core.Planet;

public sealed partial class PlanetImpactSim
{
    /// <summary>Split where active, merge where calm, put quiet blocks to sleep. Serial and in node order (deterministic).</summary>
    public void Regrid()
    {
        var cfg = Config;
        // Decisions are made in parallel (read-only), then applied serially in node order: deterministic.
        // Splits: up to three passes so a shock entering big blocks reaches its target size quickly.
        for (int pass = 0; pass < 3; pass++)
        {
            int cnt0 = _count;
            Ensure(ref _flag, cnt0);
            ForChunks(cnt0, (_, s, e) =>
            {
                for (int n = s; n < e; n++)
                    _flag[n] = IsLeaf(n) && _zone[n] && _touched[n] && _level[n] < cfg.MaxLevel && TargetLevel(n, false) > _level[n];
            });
            bool any = false;
            for (int n = 0; n < cnt0; n++)
                if (_flag[n] && IsLeaf(n)) { Split(n); any = true; }
            if (!any) break;
        }
        // Merges: one level per regrid. The activity test runs in parallel; the balance test and the merge are serial.
        int cnt = _count;
        Ensure(ref _flag, cnt);
        ForChunks(cnt, (_, s, e) =>
        {
            for (int n = s; n < e; n++) _flag[n] = _used[n] && _child[n] >= 0 && ChildrenCalm(n);
        });
        for (int n = 0; n < cnt; n++)
            if (_flag[n] && _used[n] && _child[n] >= 0 && CanMerge(n)) Merge(n);
        // Sleep.
        cnt = _count;
        Ensure(ref _flag, cnt);
        Ensure(ref _newP, cnt);
        ForChunks(cnt, (_, s, e) =>
        {
            for (int n = s; n < e; n++)
            {
                _flag[n] = false;
                if (!IsLeaf(n) || !_awake[n]) continue;
                var c = Derive(n);
                double sp = Math.Sqrt(c.Vx * c.Vx + c.Vy * c.Vy + c.Vz * c.Vz);
                _flag[n] = sp < cfg.SleepSpeed && Math.Abs(c.P - _lastP[n]) < cfg.SleepPressureChange
                           && Math.Abs(c.Pp) < cfg.SleepOverpressure;
                _newP[n] = c.P;
            }
        });
        for (int n = 0; n < cnt; n++)
        {
            if (!IsLeaf(n) || !_awake[n]) continue;
            _lastP[n] = _newP[n];
            if (_flag[n]) { _awake[n] = false; _topoDirty = true; }
        }
        CountLeaves();
    }

    /// <summary>Leaf counts by level (also tracks the peaks).</summary>
    public void CountLeaves()
    {
        var by = Stats.LeavesByLevel;
        Array.Clear(by);
        int total = 0;
        for (int n = 0; n < _count; n++)
            if (IsLeaf(n)) { by[_level[n]]++; total++; }
        Stats.Leaves = total;
        Stats.PeakLeaves = Math.Max(Stats.PeakLeaves, total);
        for (int l = 0; l < by.Length; l++) Stats.PeakByLevel[l] = Math.Max(Stats.PeakByLevel[l], by[l]);
    }

    /// <summary>Largest level allowed at a block's distance from the impact point.</summary>
    private int DistanceLevel(int n)
    {
        var cfg = Config;
        if (!_zone[n]) return 0;
        double d = DistanceToImpact(n);
        if (d < cfg.FinestRadiusM) return cfg.MaxLevel;
        if (d < cfg.FineRadiusM) return cfg.FineLevel;
        double h = cfg.GradeSlope * (d - cfg.FineRadiusM);
        int l = (int)Math.Floor(Math.Log2(cfg.BaseBlockM / Math.Max(h, 1)));
        return Math.Clamp(l, 0, cfg.FineLevel);
    }

    /// <summary>The level a block's activity asks for (speed, pressure change, fill change, changed contents), capped by distance.</summary>
    private int TargetLevel(int n, bool forMerge)
    {
        var cfg = Config;
        var c = Derive(n);
        double f = forMerge ? cfg.MergeFactor : 1.0;
        double sp = Math.Sqrt(c.Vx * c.Vx + c.Vy * c.Vy + c.Vz * c.Vz);
        double pp = Math.Abs(c.Pp);
        double v = Cube(_h[_level[n]]), changed = 0;
        for (int k = 0; k < M; k++)
        {
            long d = _mass[n * M + k] - _rest[n * M + k];
            if (d != 0) changed += Math.Abs(d) * PlanetUnits.KgPerMassUnit / PlanetMaterials.Props[k].Density;
        }
        changed /= v;
        int la;
        if (sp > cfg.SplitSpeedFinest * f || pp > cfg.SplitPressureFinest * f) la = cfg.MaxLevel;
        else if (sp > cfg.SplitSpeedFine * f || pp > cfg.SplitPressureFine * f || Math.Abs(c.Phi - 1) > cfg.SplitFillFine * f
                 || changed > cfg.SplitMixFine * f) la = cfg.FineLevel;
        else if (sp > cfg.SplitSpeedMedium * f || pp > cfg.SplitPressureMedium * f) la = cfg.MediumLevel;
        else if (sp > cfg.SplitSpeedCoarse * f || pp > cfg.SplitPressureCoarse * f) la = cfg.CoarseLevel;
        else la = 0;
        return Math.Min(la, DistanceLevel(n));
    }

    private bool IsPristine(int n)
    {
        if (_u[n] != 0 || _px[n] != 0 || _py[n] != 0 || _pz[n] != 0) return false;
        for (int k = 0; k < M; k++) if (_mass[n * M + k] != _rest[n * M + k]) return false;
        return true;
    }

    private int AllocBlock()
    {
        if (_freeBlocks.Count > 0) return _freeBlocks.Pop();
        Grow(_count + 8);
        int first = _count;
        _count += 8;
        return first;
    }

    /// <summary>Splits a leaf, first splitting any coarser face neighbour so neighbours never differ by more than one level.</summary>
    internal void Split(int n)
    {
        int l = _level[n];
        int lim = BaseN << l;
        for (int dir = 0; dir < 6; dir++)
        {
            int axis = dir >> 1, sgn = (dir & 1) == 1 ? 1 : -1;
            int i = _ix[n], j = _iy[n], k = _iz[n];
            if (axis == 0) i += sgn; else if (axis == 1) j += sgn; else k += sgn;
            if (i < 0 || j < 0 || k < 0 || i >= lim || j >= lim || k >= lim) continue;
            int q = Locate(l, i, j, k);
            if (_level[q] < l && _child[q] < 0) Split(q);
        }
        DoSplit(n);
    }

    /// <summary>Drops the cached neighbour lists that refer to this leaf (its face neighbours; the relation is symmetric).</summary>
    private void InvalidateAround(int n)
    {
        var list = _nb[n] ?? ComputeNeighbours(n);
        foreach (var nb in list) _nb[nb.Node] = null;
        _nb[n] = null;
    }

    private void DoSplit(int n)
    {
        InvalidateAround(n);
        int l = _level[n] + 1;
        bool pristine = IsPristine(n);
        int first = AllocBlock();
        for (int c = 0; c < 8; c++)
            InitNode(first + c, l, 2 * _ix[n] + (c & 1), 2 * _iy[n] + ((c >> 1) & 1), 2 * _iz[n] + ((c >> 2) & 1), n);
        _child[n] = first;
        double h = _h[l];

        // Resting masses: the parent's, shared by the analytic layer masses of each child (exact integer split).
        Span<double> w = stackalloc double[8 * M];
        Span<double> mk = stackalloc double[M];
        for (int c = 0; c < 8; c++)
        {
            Centre(first + c, out double cx, out double cy, out double cz);
            Planet.CubeMasses(cx, cy, cz, h, mk);
            for (int k = 0; k < M; k++) w[c * M + k] = mk[k];
        }
        Span<double> wk = stackalloc double[8];
        Span<double> eq = stackalloc double[8];
        eq.Fill(1);
        for (int k = 0; k < M; k++)
        {
            long r = _rest[n * M + k];
            for (int c = 0; c < 8; c++) wk[c] = w[c * M + k];
            var s = LargestRemainder(r, wk);
            for (int c = 0; c < 8; c++) _rest[(first + c) * M + k] = s[c];
        }
        // Present masses: pristine → the resting ones; otherwise a deficit scales with the resting shares, an excess is shared by volume.
        for (int k = 0; k < M; k++)
        {
            long m = _mass[n * M + k], r = _rest[n * M + k];
            if (pristine)
            {
                for (int c = 0; c < 8; c++) _mass[(first + c) * M + k] = _rest[(first + c) * M + k];
            }
            else if (m >= r)
            {
                var s = LargestRemainder(m - r, eq);
                for (int c = 0; c < 8; c++) _mass[(first + c) * M + k] = _rest[(first + c) * M + k] + s[c];
            }
            else
            {
                for (int c = 0; c < 8; c++) wk[c] = _rest[(first + c) * M + k];
                var s = LargestRemainder(m, wk);
                for (int c = 0; c < 8; c++) _mass[(first + c) * M + k] = s[c];
            }
        }
        long mt = TotalMass(n);
        Span<double> cm = stackalloc double[8];
        int heaviest = 0;
        for (int c = 0; c < 8; c++)
        {
            cm[c] = TotalMass(first + c);
            if (cm[c] > cm[heaviest]) heaviest = c;
        }
        var us = LargestRemainder(_u[n], mt > 0 ? cm : eq);
        double before = (TotalMass(n) - TotalRest(n)) * PlanetUnits.KgPerMassUnit * _phiC[n], after = 0;
        for (int c = 0; c < 8; c++)
        {
            int ch = first + c;
            double frac = mt > 0 ? cm[c] / mt : 0;
            _px[ch] = _px[n] * frac; _py[ch] = _py[n] * frac; _pz[ch] = _pz[n] * frac;
            _u[ch] = us[c];
            CacheRest(ch);
            after += (TotalMass(ch) - TotalRest(ch)) * PlanetUnits.KgPerMassUnit * _phiC[ch];
            _awake[ch] = _awake[n] && _zone[ch];
            _touched[ch] = _touched[n] && !pristine || _awake[ch];
            _lastP[ch] = _lastP[n];
        }
        // Moving mass from the parent centre to the child centres changes its potential energy: exchange it, exactly.
        long dpe = PlanetUnits.EnergyUnits(after - before);
        if (dpe != 0)
        {
            PotentialLedger += dpe;
            _u[first + heaviest] -= dpe;
            Stats.RegridPeExchangeKj += dpe;
        }
        for (int k = 0; k < M; k++) { _mass[n * M + k] = 0; _rest[n * M + k] = 0; }
        _px[n] = _py[n] = _pz[n] = 0; _u[n] = 0; _awake[n] = false; _nb[n] = null;
        _gen++;
        Stats.Splits++;
    }

    private bool[] _flag = [];
    private double[] _newP = [];

    /// <summary>All eight children are leaves whose activity no longer asks for their level.</summary>
    private bool ChildrenCalm(int n)
    {
        int first = _child[n];
        for (int c = 0; c < 8; c++) if (_child[first + c] >= 0) return false;
        int lc = _level[n] + 1;
        for (int c = 0; c < 8; c++)
        {
            int ch = first + c;
            if (!_touched[ch] && !_awake[ch]) continue; // untouched: target 0
            if (TargetLevel(ch, true) >= lc) return false;
        }
        return true;
    }

    private bool CanMerge(int n)
    {
        int first = _child[n];
        for (int c = 0; c < 8; c++) if (_child[first + c] >= 0) return false;
        int lc = _level[n] + 1;
        // Balance: no neighbour of the merged block may be two levels finer.
        int lim = BaseN << lc;
        for (int c = 0; c < 8; c++)
        {
            int ch = first + c;
            for (int axis = 0; axis < 3; axis++)
            {
                int bit = axis == 0 ? c & 1 : axis == 1 ? (c >> 1) & 1 : (c >> 2) & 1;
                int sgn = bit == 1 ? 1 : -1; // outward from the parent
                int i = _ix[ch], j = _iy[ch], k = _iz[ch];
                if (axis == 0) i += sgn; else if (axis == 1) j += sgn; else k += sgn;
                if (i < 0 || j < 0 || k < 0 || i >= lim || j >= lim || k >= lim) continue;
                int q = Locate(lc, i, j, k);
                if (_level[q] == lc && _child[q] >= 0) return false;
            }
        }
        return true;
    }

    private void Merge(int n)
    {
        int first = _child[n];
        for (int c = 0; c < 8; c++) InvalidateAround(first + c);
        double before = 0;
        bool awake = false, touched = false;
        double lastP = 0;
        for (int c = 0; c < 8; c++)
        {
            int ch = first + c;
            for (int k = 0; k < M; k++) { _mass[n * M + k] += _mass[ch * M + k]; _rest[n * M + k] += _rest[ch * M + k]; }
            _px[n] += _px[ch]; _py[n] += _py[ch]; _pz[n] += _pz[ch]; _u[n] += _u[ch];
            before += (TotalMass(ch) - TotalRest(ch)) * PlanetUnits.KgPerMassUnit * _phiC[ch];
            awake |= _awake[ch]; touched |= _touched[ch];
            lastP += _lastP[ch] / 8;
            _used[ch] = false; _nb[ch] = null; _awake[ch] = false;
        }
        _freeBlocks.Push(first);
        _child[n] = -1;
        CacheRest(n);
        double after = (TotalMass(n) - TotalRest(n)) * PlanetUnits.KgPerMassUnit * _phiC[n];
        long dpe = PlanetUnits.EnergyUnits(after - before);
        if (dpe != 0)
        {
            PotentialLedger += dpe;
            _u[n] -= dpe;
            Stats.RegridPeExchangeKj += dpe;
        }
        _awake[n] = awake && _zone[n];
        _touched[n] = touched && !IsPristine(n);
        _lastP[n] = lastP;
        _nb[n] = null;
        _gen++;
        Stats.Merges++;
    }

    /// <summary>Wakes every leaf within a radius of a point (tests and the rest-state check).</summary>
    public int WakeAround(double x, double y, double z, double radius)
    {
        int c = 0;
        for (int n = 0; n < _count; n++)
        {
            if (!IsLeaf(n) || !_zone[n]) continue;
            Centre(n, out double cx, out double cy, out double cz);
            double dx = cx - x, dy = cy - y, dz = cz - z;
            if (dx * dx + dy * dy + dz * dz <= radius * radius) { _awake[n] = true; c++; }
        }
        _topoDirty = true;
        return c;
    }
}

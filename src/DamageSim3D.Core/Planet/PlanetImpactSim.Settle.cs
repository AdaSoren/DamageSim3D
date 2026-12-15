namespace DamageSim3D.Core.Planet;

/// <summary>What the settle did.</summary>
public readonly record struct SettleReport(int Columns, int FixedColumns, int Sweeps, long Moves, double MovedKm3, double HeatJ, double MaxExcessM, bool Converged);

public sealed partial class PlanetImpactSim
{
    /// <summary>Crater when the grid stopped (the transient crater, before the settle).</summary>
    public CraterMeasure TransientCrater { get; private set; }
    /// <summary>Crater after the remaining ejecta landed and the settle ran.</summary>
    public CraterMeasure FinalCrater { get; private set; }
    public SettleReport Settled { get; private set; }
    /// <summary>Energy breakdown when the grid froze (before late landings and the settle).</summary>
    public EnergyBreakdown EnergyAtFreeze { get; private set; }
    /// <summary>Kinetic energy left in the grid when it froze (J); it is turned into heat.</summary>
    public double FrozenKineticJ { get; private set; }

    /// <summary>
    /// Ends the run after <see cref="Step"/> returned false: freezes the grid (all block motion stops; its kinetic energy
    /// becomes heat, exactly, because block energy already includes it), lands every parcel still in flight (closed form,
    /// in landing order), then runs the settle. Cheap compared with the dynamic phase.
    /// </summary>
    public void Finish()
    {
        GridFrozen = true;
        TransientCrater = MeasureCrater();
        EnergyAtFreeze = MeasureEnergy();
        double ke = 0;
        for (int n = 0; n < _count; n++)
        {
            if (!IsLeaf(n)) continue;
            long mt = TotalMass(n);
            if (mt > 0) ke += 0.5 * (_px[n] * _px[n] + _py[n] * _py[n] + _pz[n] * _pz[n]) / (mt * PlanetUnits.KgPerMassUnit);
            _px[n] = _py[n] = _pz[n] = 0;
        }
        FrozenKineticJ = ke;
        LandParcels(double.PositiveInfinity);
        for (int n = 0; n < _count; n++) if (IsLeaf(n)) { _px[n] = _py[n] = _pz[n] = 0; } // landed momentum stops too
        if (Config.Settle) Settled = SettleCrater();
        FinalCrater = MeasureCrater();
        CountLeaves();
        if (Config.Colonies.Count > 0)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            ColonyReports = EvaluateColonies(Config.Colonies);
            ColonyEvaluationMs = sw.Elapsed.TotalMilliseconds;
        }
    }

    // ---------------------------------------------------------------- column slope relaxation
    private sealed class SettleColumn
    {
        public int[] Blocks = [];   // finest-level leaves, top to bottom (block i spans [Top − (i+1)·s, Top − i·s])
        public double Top;
        public double Height;       // solid surface: bottom of the column + solid natural volume / area
        public double Curvature;    // drop of the resting surface at this column, x²/2R (subtracted when comparing heights)
        public bool Fixed;
    }

    /// <summary>
    /// The crater-collapse (modification) stage, done cheaply instead of simulated: solid material slides from any column
    /// whose solid surface stands more than tan(<see cref="PlanetConfig.SettleSlopeDeg"/>) × column width above a neighbour,
    /// half the excess per move, until no slope is too steep. Masses move in whole tonnes between finest-level blocks;
    /// water displaced by arriving rock moves up the column. Each move exchanges m·ΔΦ between the potential ledger and the
    /// receiving block's energy (heat), so both ledgers stay exact. Columns that reach a coarser block are left fixed.
    /// </summary>
    private SettleReport SettleCrater()
    {
        var cfg = Config;
        double s = _h[cfg.MaxLevel];
        double half = Math.Min(cfg.FineRadiusM, cfg.DynamicRadiusM);
        int nc = (int)Math.Floor(half / s);
        int w = 2 * nc;
        double zTop = ImpZ + 3_000, zBot = ImpZ - 14_000;
        var cols = new SettleColumn[w * w];
        int fixedCount = 0;
        var list = new List<int>();
        for (int j = 0; j < w; j++)
            for (int i = 0; i < w; i++)
            {
                double x = ImpX + (i - nc + 0.5) * s, y = ImpY + (j - nc + 0.5) * s;
                var col = new SettleColumn();
                list.Clear();
                // Collect finest-level blocks downward until the first coarser one (or the floor of the search).
                for (double z = zTop - 0.5 * s; z > zBot; z -= s)
                {
                    int leaf = LeafAt(x, y, z);
                    if (leaf < 0 || !_zone[leaf]) { col.Fixed = true; break; }
                    if (_level[leaf] != cfg.MaxLevel) break;
                    list.Add(leaf);
                }
                // Usable only if the column ends in full rock (so everything below is undisturbed) and lies inside the zone.
                if (list.Count < 2 || SolidNV(list[^1]) < 0.95 * s * s * s) col.Fixed = true;
                double r2 = (x - ImpX) * (x - ImpX) + (y - ImpY) * (y - ImpY);
                if (Math.Sqrt(r2) > half - s) col.Fixed = true;
                col.Blocks = list.ToArray();
                col.Top = zTop;
                col.Curvature = r2 / (2 * Planet.R);
                if (col.Fixed) fixedCount++;
                else col.Height = (zTop - list.Count * s) + SolidVolume(list) / (s * s);
                cols[j * w + i] = col;
            }

        double slope = Math.Tan(cfg.SettleSlopeDeg * Math.PI / 180) * s;
        double tol = Math.Max(0.02 * s, 2.0);
        long moves = 0;
        double moved = 0, heat = 0, maxExcess = 0;
        int sweep;
        bool converged = false;
        Span<int> dI = [1, -1, 0, 0], dJ = [0, 0, 1, -1];
        for (sweep = 0; sweep < cfg.SettleMaxSweeps; sweep++)
        {
            maxExcess = 0;
            for (int j = 0; j < w; j++)
                for (int i = 0; i < w; i++)
                {
                    var a = cols[j * w + i];
                    if (a.Fixed) continue;
                    // Steepest downhill neighbour.
                    int best = -1;
                    double bestEx = tol;
                    for (int d = 0; d < 4; d++)
                    {
                        int ii = i + dI[d], jj = j + dJ[d];
                        if (ii < 0 || jj < 0 || ii >= w || jj >= w) continue;
                        var b = cols[jj * w + ii];
                        if (b.Fixed) continue;
                        double ex = (a.Height + a.Curvature) - (b.Height + b.Curvature) - slope;
                        if (ex > bestEx) { bestEx = ex; best = jj * w + ii; }
                    }
                    if (best < 0) continue;
                    maxExcess = Math.Max(maxExcess, bestEx);
                    double vol = 0.5 * bestEx * s * s;
                    double got = MoveSolid(a, cols[best], vol, s, ref heat);
                    if (got <= 0) continue;
                    moves++;
                    moved += got;
                }
            if (maxExcess <= tol) { converged = true; break; }
        }
        return new SettleReport(w * w - fixedCount, fixedCount, sweep, moves, moved / 1e9, heat, maxExcess, converged);
    }

    private double SolidVolume(IEnumerable<int> blocks)
    {
        double v = 0;
        foreach (int n in blocks) v += SolidNV(n);
        return v;
    }

    private double SolidNV(int n)
    {
        double v = 0;
        var props = PlanetMaterials.Props;
        for (int k = 0; k < M; k++)
            if (props[k].Solid && _mass[n * M + k] > 0) v += _mass[n * M + k] * PlanetUnits.KgPerMassUnit / props[k].Density;
        return v;
    }

    private double BlockNV(int n)
    {
        double v = 0;
        var props = PlanetMaterials.Props;
        for (int k = 0; k < M; k++)
            if (_mass[n * M + k] > 0) v += _mass[n * M + k] * PlanetUnits.KgPerMassUnit / props[k].Density;
        return v;
    }

    /// <summary>Moves about <paramref name="vol"/> m³ (natural) of solid from the top of column a onto the surface of column b. Returns the volume moved.</summary>
    private double MoveSolid(SettleColumn a, SettleColumn b, double vol, double s, ref double heat)
    {
        var props = PlanetMaterials.Props;
        // Receiving block: the one holding b's solid surface (its solid-bearing top), else the lowest block with room.
        int target = SurfaceBlock(b, s);
        if (target < 0) return 0;
        double left = vol, moved = 0;
        foreach (int src in a.Blocks)
        {
            if (left <= 0) break;
            double sv = SolidNV(src);
            if (sv <= 0) continue;
            double f = Math.Min(1.0, left / sv);
            for (int k = 0; k < M; k++)
            {
                if (!props[k].Solid) continue;
                long t = (long)Math.Floor(_mass[src * M + k] * f);
                if (t <= 0) continue;
                heat += Transfer(src, target, k, t);
                double nv = t * PlanetUnits.KgPerMassUnit / props[k].Density;
                left -= nv; moved += nv;
            }
            if (f < 1.0) break;
        }
        if (moved <= 0) return 0;
        a.Height -= moved / (s * s);
        b.Height += moved / (s * s);
        Overflow(b, target, ref heat);
        return moved;
    }

    /// <summary>The block holding the column's compacted solid surface height.</summary>
    private static int SurfaceBlock(SettleColumn c, double s)
    {
        var bl = c.Blocks;
        if (bl.Length == 0) return -1;
        int i = (int)Math.Floor((c.Top - c.Height) / s);
        return bl[Math.Clamp(i, 0, bl.Length - 1)];
    }

    /// <summary>If a block holds more natural volume than it has room for, pushes water (then solid) up the column.</summary>
    private void Overflow(SettleColumn c, int start, ref double heat)
    {
        var bl = c.Blocks;
        int idx = Array.IndexOf(bl, start);
        const int water = (int)PlanetMaterial.Water;
        var props = PlanetMaterials.Props;
        for (int i = idx; i > 0; i--)
        {
            int n = bl[i], up = bl[i - 1];
            double v = Cube(_h[_level[n]]);
            double excess = BlockNV(n) - v;
            if (excess <= 0) break;
            long tw = Math.Min(_mass[n * M + water], (long)Math.Ceiling(excess * props[water].Density / PlanetUnits.KgPerMassUnit));
            if (tw > 0) { heat += Transfer(n, up, water, tw); excess -= tw * PlanetUnits.KgPerMassUnit / props[water].Density; }
            if (excess <= 0) continue;
            double sv = SolidNV(n);
            if (sv <= 0) continue;
            double f = Math.Min(1.0, excess / sv);
            for (int k = 0; k < M; k++)
            {
                if (!props[k].Solid) continue;
                long t = (long)Math.Ceiling(_mass[n * M + k] * f);
                t = Math.Min(t, _mass[n * M + k]);
                if (t > 0) heat += Transfer(n, up, k, t);
            }
        }
    }

    /// <summary>Moves t tonnes of material k from block a to block b; the potential change is paid by b's energy. Returns the heat released (J).</summary>
    private double Transfer(int a, int b, int k, long t)
    {
        _mass[a * M + k] -= t;
        _mass[b * M + k] += t;
        long dpe = PlanetUnits.EnergyUnits(t * PlanetUnits.KgPerMassUnit * (_phiC[b] - _phiC[a]));
        PotentialLedger += dpe;
        _u[b] -= dpe;
        return -dpe * PlanetUnits.JPerEnergyUnit;
    }
}

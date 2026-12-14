using System.Security.Cryptography;

namespace DamageSim3D.Core.Planet;

/// <summary>Crater read from missing solid volume per column (not from "the first half-full block").</summary>
public readonly record struct CraterMeasure(double DepthM, double RadiusM, double VolumeKm3, double RimHeightM, double MaxColumnDepthM)
{
    public double DiameterKm => 2 * RadiusM / 1000;
}

/// <summary>Where the energy is, in joules. <see cref="Total"/> equals the initial energy exactly (in integer units).</summary>
public readonly record struct EnergyBreakdown(
    double ImpactJ, double KineticJ, double ElasticJ, double HeatJ, double NegativeHeatJ, double FarFieldJ,
    double ParcelJ, double ParcelKineticJ, double EscapedJ, double PotentialLedgerJ, double PotentialTrueJ, double TotalJ, double InitialJ)
{
    public double BudgetRatio => ImpactJ > 0 ? (TotalJ - PotentialLedgerJ) / ImpactJ : 0;
}

public sealed partial class PlanetImpactSim
{
    /// <summary>Crater depth is the mean missing depth of the columns within this distance of the centre (m), at every resolution.</summary>
    public const double CentreRadiusM = 1_000;

    /// <summary>Column size for the crater measure (m).</summary>
    public double CraterColumnM => Math.Max(_h[Config.FineLevel], 100);

    /// <summary>
    /// For every column (x, y) near the impact point, adds up the solid natural volume missing against the resting planet
    /// (crust, sediment, mantle, core, and the impactor counted as fill), divided by the column area: a "missing depth".
    /// Depth is the mean over the columns within <see cref="CentreRadiusM"/> of the centre. The azimuthally averaged profile
    /// gives the radius (where it falls below 10 % of the deepest value),
    /// volume (positive missing inside that radius) and rim height (most negative value outside it).
    /// </summary>
    public CraterMeasure MeasureCrater(double extentM = 30_000)
    {
        double s = CraterColumnM;
        int nc = (int)Math.Ceiling(2 * extentM / s);
        var col = new double[nc * nc];
        for (int n = 0; n < _count; n++)
        {
            if (!IsLeaf(n)) continue;
            Centre(n, out double cx, out double cy, out double cz);
            double h = _h[_level[n]];
            if (Math.Abs(cx - ImpX) - 0.5 * h > extentM || Math.Abs(cy - ImpY) - 0.5 * h > extentM) continue;
            if (Math.Abs(cz - ImpZ) - 0.5 * h > 40_000) continue;
            double miss = 0;
            for (int k = 0; k < M; k++)
            {
                if (!PlanetMaterials.Props[k].Solid) continue;
                long d = _rest[n * M + k] - _mass[n * M + k];
                if (d != 0) miss += d * PlanetUnits.KgPerMassUnit / PlanetMaterials.Props[k].Density;
            }
            if (miss == 0) continue;
            // Spread over the columns the block covers (or the one holding its centre).
            double x0 = cx - 0.5 * h - (ImpX - extentM), y0 = cy - 0.5 * h - (ImpY - extentM);
            int i0 = (int)Math.Floor(x0 / s), j0 = (int)Math.Floor(y0 / s);
            int span = Math.Max(1, (int)Math.Round(h / s));
            if (h < s)
            {
                i0 = (int)Math.Floor((cx - (ImpX - extentM)) / s); j0 = (int)Math.Floor((cy - (ImpY - extentM)) / s);
                span = 1;
            }
            double share = miss / ((double)span * span);
            int a0 = Math.Max(0, -i0), a1 = Math.Min(span, nc - i0), b0 = Math.Max(0, -j0), b1 = Math.Min(span, nc - j0);
            for (int b = b0; b < b1; b++)
                for (int a = a0; a < a1; a++)
                    col[(j0 + b) * nc + i0 + a] += share;
        }
        // Columns → depth (m); azimuthal profile in rings of one column width.
        int rings = nc / 2;
        var sum = new double[rings];
        var cnt = new int[rings];
        double maxCol = 0, centreSum = 0;
        int centreCnt = 0;
        for (int j = 0; j < nc; j++)
            for (int i = 0; i < nc; i++)
            {
                double depth = col[j * nc + i] / (s * s);
                maxCol = Math.Max(maxCol, depth);
                double x = (i + 0.5) * s - extentM, y = (j + 0.5) * s - extentM;
                double rr = Math.Sqrt(x * x + y * y);
                if (rr <= CentreRadiusM) { centreSum += depth; centreCnt++; }
                int ri = (int)(rr / s);
                if (ri >= rings) continue;
                sum[ri] += depth; cnt[ri]++;
            }
        var prof = new double[rings];
        double maxProf = 0;
        for (int i = 0; i < rings; i++)
        {
            prof[i] = cnt[i] > 0 ? sum[i] / cnt[i] : 0;
            maxProf = Math.Max(maxProf, prof[i]);
        }
        if (maxProf <= 1) return new CraterMeasure(0, 0, 0, 0, maxCol);
        int edge = 0;
        int peak = Array.IndexOf(prof, maxProf);
        for (int i = peak; i < rings; i++) { if (prof[i] < 0.1 * maxProf) break; edge = i; }
        double radius = (edge + 1) * s;
        double vol = 0;
        for (int j = 0; j < nc; j++)
            for (int i = 0; i < nc; i++)
            {
                double x = (i + 0.5) * s - extentM, y = (j + 0.5) * s - extentM;
                if (Math.Sqrt(x * x + y * y) > radius) continue;
                vol += Math.Max(0, col[j * nc + i]);
            }
        double rim = 0;
        for (int i = edge + 1; i < rings; i++) rim = Math.Max(rim, -prof[i]);
        return new CraterMeasure(centreCnt > 0 ? centreSum / centreCnt : prof[0], radius, vol / 1e9, rim, maxCol);
    }

    /// <summary>Splits the exact energy total into kinetic, elastic, heat, far field, parcels, escaped and the potential ledger.</summary>
    public EnergyBreakdown MeasureEnergy()
    {
        double ke = 0, el = 0, heat = 0, neg = 0, far = 0, peTrue = 0;
        Int128 sumU = 0;
        for (int n = 0; n < _count; n++)
        {
            if (!IsLeaf(n)) continue;
            sumU += _u[n];
            long dmt = TotalMass(n) - TotalRest(n);
            if (dmt != 0) peTrue += dmt * PlanetUnits.KgPerMassUnit * _phiC[n];
            if (_u[n] == 0 && IsPristine(n)) continue;
            if (!_zone[n]) { far += _u[n] * PlanetUnits.JPerEnergyUnit; continue; }
            var c = Derive(n);
            ke += c.Ke; el += c.El - _elRest[n];
            if (c.Eth >= 0) heat += c.Eth; else neg += c.Eth;
        }
        double pj = 0, pke = 0;
        foreach (var p in FlyingParcels())
        {
            pj += p.Energy * PlanetUnits.JPerEnergyUnit;
            double mkg = p.Mass * PlanetUnits.KgPerMassUnit;
            pke += 0.5 * mkg * (p.Vx * p.Vx + p.Vy * p.Vy + p.Vz * p.Vz);
            peTrue += mkg * Planet.PhiRel(Math.Sqrt(p.X * p.X + p.Y * p.Y + p.Z * p.Z)); // at launch height (closed-form flight)
        }
        Int128 total = sumU + PotentialLedger + EscapedEnergy;
        foreach (var (p, _) in _flying.UnorderedItems) total += p.Energy;
        return new EnergyBreakdown(ImpactEnergyJ, ke, el, heat, neg, far, pj, pke, EscapedEnergy * PlanetUnits.JPerEnergyUnit,
            (double)PotentialLedger * PlanetUnits.JPerEnergyUnit, peTrue, (double)total * PlanetUnits.JPerEnergyUnit,
            (double)InitialEnergy * PlanetUnits.JPerEnergyUnit);
    }

    /// <summary>Serialises the full state (tree, blocks, parcels, ledgers) for bit-for-bit determinism checks.</summary>
    public byte[] ToDeterministicBytes()
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write(Time); w.Write(Steps); w.Write(_count);
        for (int n = 0; n < _count; n++)
        {
            w.Write(_used[n]);
            if (!_used[n]) continue;
            w.Write(_level[n]); w.Write(_ix[n]); w.Write(_iy[n]); w.Write(_iz[n]); w.Write(_child[n]); w.Write(_awake[n]);
            for (int k = 0; k < M; k++) { w.Write(_mass[n * M + k]); w.Write(_rest[n * M + k]); }
            w.Write(_px[n]); w.Write(_py[n]); w.Write(_pz[n]); w.Write(_u[n]);
        }
        var flying = FlyingParcels();
        w.Write(flying.Count);
        foreach (var p in flying)
        {
            w.Write(p.Id); w.Write(p.X); w.Write(p.Y); w.Write(p.Z); w.Write(p.Vx); w.Write(p.Vy); w.Write(p.Vz); w.Write(p.Energy); w.Write(p.LandTime);
            foreach (long c in p.Comp) w.Write(c);
        }
        w.Write((long)(PotentialLedger >> 64)); w.Write((ulong)(PotentialLedger & ulong.MaxValue));
        w.Write(EscapedEnergy);
        foreach (long e in EscapedMass) w.Write(e);
        w.Flush();
        return ms.ToArray();
    }

    public string StateHash() => Convert.ToHexString(SHA256.HashData(ToDeterministicBytes()))[..16];
}

public sealed partial class PlanetImpactSim
{
    /// <summary>Fastest block speed in the dynamic zone (m/s).</summary>
    public double MaxLeafSpeed()
    {
        double best = 0;
        for (int n = 0; n < _count; n++)
        {
            if (!IsLeaf(n) || !_zone[n]) continue;
            long mt = TotalMass(n);
            if (mt <= 0) continue;
            double m = mt * PlanetUnits.KgPerMassUnit;
            best = Math.Max(best, Math.Sqrt(_px[n] * _px[n] + _py[n] * _py[n] + _pz[n] * _pz[n]) / m);
        }
        return best;
    }
}

public sealed partial class PlanetImpactSim
{
    /// <summary>Diagnostics: the blocks with the most negative heat (energy below kinetic + elastic), worst first.</summary>
    public IEnumerable<string> NegativeHeatReport(int top = 10)
    {
        var rows = new List<(double Eth, int N)>();
        double total = 0;
        for (int n = 0; n < _count; n++)
        {
            if (!IsLeaf(n) || !_zone[n]) continue;
            var c = Derive(n);
            if (c.Eth < 0) { rows.Add((c.Eth, n)); total += c.Eth; }
        }
        rows.Sort((a, b) => a.Eth.CompareTo(b.Eth));
        yield return $"negative heat: {rows.Count} blocks, total {total:E2} J ({total / ImpactEnergyJ:P2} of impact)";
        foreach (var (eth, n) in rows.Take(top))
        {
            var c = Derive(n);
            Centre(n, out double x, out double y, out double z);
            double alt = Math.Sqrt(x * x + y * y + z * z) - Planet.R;
            string comp = string.Join(" ", Enumerable.Range(0, M).Where(k => _mass[n * M + k] > 0).Select(k => $"{PlanetMaterials.Name(k)}:{(double)_mass[n * M + k] / Math.Max(1, TotalMass(n)):P0}"));
            yield return $"  {(_awake[n] ? "awake" : "ASLEEP")} L{_level[n]} alt {alt:F0} m off-axis {Math.Sqrt(x * x + y * y):F0} m: Eth {eth:E2} J, El-ElRest {c.El - _elRest[n]:E2}, KE {c.Ke:E2}, u {_u[n] * PlanetUnits.JPerEnergyUnit:E2}, " +
                         $"phi {c.Phi:F3} fill {c.Fill:F3} P {c.P:E2} Pr {c.Pr:E2} rest/mass {(double)TotalRest(n) / Math.Max(1, TotalMass(n)):F3} [{comp}]";
        }
    }
}

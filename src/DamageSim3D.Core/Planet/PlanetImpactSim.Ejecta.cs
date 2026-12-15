namespace DamageSim3D.Core.Planet;

/// <summary>
/// A ballistic ejecta parcel: whole-unit masses and energy taken out of one block. Its flight is a closed-form Kepler arc
/// under the planet's point-mass gravity, worked out once at launch; nothing is integrated per step.
/// </summary>
public sealed class EjectaParcel
{
    public long Id;
    /// <summary>Launch point (the launching block's lowest point) and velocity.</summary>
    public double X, Y, Z, Vx, Vy, Vz;
    /// <summary>Landing point (same radius as the launch point) and landing velocity.</summary>
    public double LX, LY, LZ, LVx, LVy, LVz;
    public readonly long[] Comp = new long[PlanetMaterials.Count];
    public long Mass;
    /// <summary>Energy units carried: the block energy taken plus m·Φ̃ at the launch block centre.</summary>
    public long Energy;
    public double LaunchTime, LandTime, MaxAltitude;
}

public sealed partial class PlanetImpactSim
{
    private readonly PriorityQueue<EjectaParcel, (double, long)> _flying = new();
    private long _nextParcelId;
    public int FlyingCount => _flying.Count;
    /// <summary>Surface distance (m) and mass (t) of every landed parcel, in landing order.</summary>
    public readonly List<(double RangeM, long Mass)> Landings = [];

    /// <summary>
    /// Turns blocks into parcels: above sea level (no resting mass) or low natural fill, and moving outward (radially) faster
    /// than the launch speed. Incoming material (the impactor) moves inward and is never launched or counted as escaping.
    /// The parcel starts at the block's lowest point.
    /// </summary>
    private void LaunchEjecta()
    {
        var cfg = Config;
        for (int i = 0; i < _nAwake; i++)
        {
            int n = _awakeList[i];
            if (!IsLeaf(n) || !_zone[n]) continue;
            long mt = TotalMass(n);
            if (mt <= 0) continue;
            double mkg = mt * PlanetUnits.KgPerMassUnit;
            Centre(n, out double cx, out double cy, out double cz);
            double r = Math.Sqrt(cx * cx + cy * cy + cz * cz);
            double vr = (_px[n] * cx + _py[n] * cy + _pz[n] * cz) / (r * mkg);
            if (vr <= cfg.LaunchSpeed) continue;
            bool sky = _void[n] >= 0.999 * Cube(_h[_level[n]]);
            if (!sky)
            {
                var mix = Mix(_mass.AsSpan(n * M, M));
                if (mix.NaturalVolume / Cube(_h[_level[n]]) >= cfg.LaunchFill) continue;
            }
            if (_flying.Count >= cfg.MaxParcels) { Stats.LaunchSkippedCap++; continue; }
            LaunchBlock(n);
        }
    }

    /// <summary>Empties a block into one parcel. Exact: masses move whole; energy splits into what the empty block must keep and the rest.</summary>
    internal EjectaParcel? LaunchBlock(int n)
    {
        double hh = 0.5 * _h[_level[n]];
        Centre(n, out double cx, out double cy, out double cz);
        var p = new EjectaParcel { Id = _nextParcelId++, LaunchTime = Time };
        // Lowest point of the block: the point of the cube closest to the planet centre.
        p.X = Math.Clamp(0, cx - hh, cx + hh); p.Y = Math.Clamp(0, cy - hh, cy + hh); p.Z = Math.Clamp(0, cz - hh, cz + hh);
        long mt = 0;
        for (int k = 0; k < M; k++) { p.Comp[k] = _mass[n * M + k]; mt += p.Comp[k]; _mass[n * M + k] = 0; }
        p.Mass = mt;
        double mkg = mt * PlanetUnits.KgPerMassUnit;
        p.Vx = _px[n] / mkg; p.Vy = _py[n] / mkg; p.Vz = _pz[n] / mkg;
        _px[n] = _py[n] = _pz[n] = 0;
        // An empty block has no elastic energy, so with no heat its energy must be −E_el,rest.
        long keep = PlanetUnits.EnergyUnits(-_elRest[n]);
        long pe = PlanetUnits.EnergyUnits(mkg * _phiC[n]);
        p.Energy = _u[n] - keep + pe;
        _u[n] = keep;
        PotentialLedger -= pe;
        _touched[n] = true;
        Stats.Launched++;
        Stats.LaunchedMassKg += mkg;
        if (!Plan(p))
        {
            // Unbound and moving outward: it escapes now.
            for (int k = 0; k < M; k++) EscapedMass[k] += p.Comp[k];
            EscapedEnergy += p.Energy;
            Stats.Escaped++;
            Stats.EscapedMassKg += mkg;
            return null;
        }
        _flying.Enqueue(p, (p.LandTime, p.Id));
        Stats.Flying = _flying.Count;
        Stats.PeakFlying = Math.Max(Stats.PeakFlying, _flying.Count);
        return p;
    }

    /// <summary>
    /// Closed-form Kepler arc from the launch point back to the same radius: landing time, point and velocity, and the
    /// highest altitude. Returns false when the parcel is unbound (it escapes; only called for outward-moving parcels).
    /// </summary>
    internal bool Plan(EjectaParcel p) => PlanArc(p, Planet.GM, Planet.R);

    /// <summary>
    /// The closed-form arc for point-mass gravity <paramref name="gm"/>: fills the landing time, point, velocity and the
    /// highest altitude above <paramref name="seaLevelR"/>. False when unbound.
    /// </summary>
    public static bool PlanArc(EjectaParcel p, double gm, double seaLevelR)
    {
        double r0 = Math.Sqrt(p.X * p.X + p.Y * p.Y + p.Z * p.Z);
        double v2 = p.Vx * p.Vx + p.Vy * p.Vy + p.Vz * p.Vz;
        double eps = 0.5 * v2 - gm / r0;
        if (eps >= 0) return false;
        // Angular momentum h = r × v.
        double hx = p.Y * p.Vz - p.Z * p.Vy, hy = p.Z * p.Vx - p.X * p.Vz, hz = p.X * p.Vy - p.Y * p.Vx;
        double h2 = hx * hx + hy * hy + hz * hz, hmag = Math.Sqrt(h2);
        double a = -gm / (2 * eps);
        double e = Math.Sqrt(Math.Max(0, 1 + 2 * eps * h2 / (gm * gm)));
        double pSemi = h2 / gm;
        // True anomaly at launch (ascending, 0..π) and eccentric anomaly.
        double cosT = e > 1e-12 ? Math.Clamp((pSemi / r0 - 1) / e, -1, 1) : 1;
        double th0 = Math.Acos(cosT);
        double cosE = e > 1e-12 ? Math.Clamp((1 - r0 / a) / e, -1, 1) : 1;
        double e0 = Math.Acos(cosE);
        double meanMotion = Math.Sqrt(gm / (a * a * a));
        double tof = (2 * Math.PI - 2 * e0 + 2 * e * Math.Sin(e0)) / meanMotion;
        double sweep = 2 * (Math.PI - th0);
        p.LandTime = p.LaunchTime + tof;
        p.MaxAltitude = a * (1 + e) - seaLevelR;
        // Landing point: the launch radius vector rotated by the swept angle about the orbit normal (Rodrigues).
        double ux = p.X / r0, uy = p.Y / r0, uz = p.Z / r0;
        double vr = (p.Vx * ux + p.Vy * uy + p.Vz * uz);
        if (hmag < 1e-9 * r0 * Math.Sqrt(v2) + 1e-30)
        {
            // Purely radial: straight up and down.
            p.LX = p.X; p.LY = p.Y; p.LZ = p.Z;
            p.LVx = -p.Vx; p.LVy = -p.Vy; p.LVz = -p.Vz;
            return true;
        }
        double kx = hx / hmag, ky = hy / hmag, kz = hz / hmag;
        double cs = Math.Cos(sweep), sn = Math.Sin(sweep);
        // Tangential unit vector t = k × u (direction of motion around the planet).
        double tx = ky * uz - kz * uy, ty = kz * ux - kx * uz, tz = kx * uy - ky * ux;
        double lx = ux * cs + tx * sn, ly = uy * cs + ty * sn, lz = uz * cs + tz * sn;
        p.LX = lx * r0; p.LY = ly * r0; p.LZ = lz * r0;
        // Landing velocity: same speed; radial part reversed, tangential part along the rotated tangent.
        double vt = hmag / r0;
        double tlx = -ux * sn + tx * cs, tly = -uy * sn + ty * cs, tlz = -uz * sn + tz * cs;
        p.LVx = -vr * lx + vt * tlx; p.LVy = -vr * ly + vt * tly; p.LVz = -vr * lz + vt * tlz;
        return true;
    }

    /// <summary>Lands every parcel due by <paramref name="until"/>, in (landing time, id) order: deterministic.</summary>
    private void LandParcels(double until)
    {
        while (_flying.TryPeek(out var p, out var key) && key.Item1 <= until)
        {
            _flying.Dequeue();
            LandParcel(p);
        }
        Stats.Flying = _flying.Count;
    }

    /// <summary>
    /// Deposits a parcel on the surface below its landing point: the first block at least half full, filled only up to its
    /// free room (no compression); the rest goes into the next block up the radial line, and so on. Masses, momentum and
    /// energy are split in whole units, so landing is exact.
    /// </summary>
    private void LandParcel(EjectaParcel p)
    {
        int n = LandingBlock(p.LX, p.LY, p.LZ);
        double r = Math.Sqrt(p.LX * p.LX + p.LY * p.LY + p.LZ * p.LZ);
        double ux = p.LX / r, uy = p.LY / r, uz = p.LZ / r;
        Span<long> part = stackalloc long[M];
        if (p.Mass <= 0) return;
        long massLeft = p.Mass, energyLeft = p.Energy;
        var props = PlanetMaterials.Props;
        double solidM3 = 0;
        for (int k = 0; k < M; k++)
            if (props[k].Solid && p.Comp[k] != 0) solidM3 += p.Comp[k] * PlanetUnits.KgPerMassUnit / props[k].Density;
        for (int hop = 0; massLeft > 0 && n >= 0; hop++)
        {
            double v = Cube(_h[_level[n]]);
            double room = v - BlockNV(n);
            double nvLeft = 0;
            for (int k = 0; k < M; k++) nvLeft += p.Comp[k] * PlanetUnits.KgPerMassUnit / props[k].Density;
            Centre(n, out double cx, out double cy, out double cz);
            double rTop = Math.Sqrt(cx * cx + cy * cy + cz * cz) + 0.5 * _h[_level[n]];
            int next = hop < 64 ? LeafAt(ux * (rTop + 1), uy * (rTop + 1), uz * (rTop + 1)) : -1;
            bool all = next < 0 || next == n || room >= nvLeft;
            double f = all ? 1.0 : Math.Max(0, room) / nvLeft;
            long taken = 0;
            for (int k = 0; k < M; k++)
            {
                part[k] = all ? p.Comp[k] : (long)Math.Floor(p.Comp[k] * f);
                taken += part[k];
            }
            if (taken > 0)
            {
                long e = all ? energyLeft : (long)((Int128)energyLeft * taken / massLeft);
                double mkg = taken * PlanetUnits.KgPerMassUnit;
                for (int k = 0; k < M; k++) { _mass[n * M + k] += part[k]; p.Comp[k] -= part[k]; }
                _px[n] += mkg * p.LVx; _py[n] += mkg * p.LVy; _pz[n] += mkg * p.LVz;
                long pe = PlanetUnits.EnergyUnits(mkg * _phiC[n]);
                PotentialLedger += pe;
                _u[n] += e - pe;
                energyLeft -= e;
                massLeft -= taken;
                _touched[n] = true;
                if (_zone[n] && !GridFrozen && !_awake[n]) { _awake[n] = true; _topoDirty = true; }
            }
            n = next;
        }
        Stats.Landed++;
        Stats.LandedMassKg += p.Mass * PlanetUnits.KgPerMassUnit;
        Stats.LastLandingTime = p.LandTime;
        Landings.Add((SurfaceDistance(p.LX, p.LY, p.LZ), p.Mass));
        _landedSolidM3.Add(solidM3);
        p.Mass = 0;
    }

    /// <summary>Walks down the radial line from 3 km above sea level to the first leaf at least half full of material.</summary>
    private int LandingBlock(double x, double y, double z)
    {
        double r = Math.Sqrt(x * x + y * y + z * z);
        double ux = x / r, uy = y / r, uz = z / r;
        double rr = Planet.R + 3_000;
        int last = -1;
        while (rr > Planet.R - 60_000)
        {
            int n = LeafAt(ux * rr, uy * rr, uz * rr);
            if (n < 0) { rr -= 100; continue; }
            last = n;
            double v = Cube(_h[_level[n]]);
            double fill = (v - _void[n] + NaturalVolumeChange(n)) / v;
            if (fill >= 0.5) return n;
            rr -= 0.5 * _h[_level[n]];
        }
        return last;
    }

    /// <summary>Natural volume (m³) of the block's mass minus that of its resting mass.</summary>
    private double NaturalVolumeChange(int n)
    {
        double dvn = 0;
        for (int k = 0; k < M; k++)
        {
            long d = _mass[n * M + k] - _rest[n * M + k];
            if (d != 0) dvn += d * PlanetUnits.KgPerMassUnit / PlanetMaterials.Props[k].Density;
        }
        return dvn;
    }

    /// <summary>Great-circle distance (m) from the impact point to the point below (x, y, z).</summary>
    public double SurfaceDistance(double x, double y, double z)
    {
        double r = Math.Sqrt(x * x + y * y + z * z);
        double ri = Math.Sqrt(ImpX * ImpX + ImpY * ImpY + ImpZ * ImpZ);
        double cos = Math.Clamp((x * ImpX + y * ImpY + z * ImpZ) / (r * ri), -1, 1);
        return Planet.R * Math.Acos(cos);
    }

    /// <summary>All parcels still flying, in landing order (copy).</summary>
    public IReadOnlyList<EjectaParcel> FlyingParcels()
    {
        var list = _flying.UnorderedItems.Select(x => x.Element).ToList();
        list.Sort((a, b) => a.LandTime != b.LandTime ? a.LandTime.CompareTo(b.LandTime) : a.Id.CompareTo(b.Id));
        return list;
    }
}

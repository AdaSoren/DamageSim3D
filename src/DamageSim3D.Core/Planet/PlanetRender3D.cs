namespace DamageSim3D.Core.Planet;

/// <summary>
/// Headless 3D pictures of a planet-impact run, ray cast on the CPU (no display, no GPU): a perspective cut-away of a
/// square slab of terrain around the crater with one quarter removed, so the bowl and the rock layers on the cut faces
/// both show, plus a whole-Earth view with the impact site marked. Rendering only; the simulation is read, never changed.
/// <para>
/// How the slab is drawn: every 250 m column over the slab is walked top to bottom through the octree leaves, adding up
/// its rock and water thickness (a block within 1 % of its resting masses counts exactly from the layered sphere; a
/// disturbed block counts its solid and water volume fractions × its height). That gives a rock surface and a water
/// surface per column, interpolated bilinearly between columns, so the picture holds the same volumes as the blocks.
/// Rock colour comes from the block at the point (resting blocks: layer by radius; disturbed blocks: their mix of
/// materials). Blocks with very little in them (spray and dust still on the grid) are drawn as thin haze; ejecta
/// parcels in flight are drawn as points at their ballistic positions. Overhangs are not drawn (columns are filled
/// from the bottom).
/// </para>
/// </summary>
public static partial class PlanetRender3D
{
    public sealed class Options
    {
        public int Width = 1440, Height = 960;
        /// <summary>Half the slab edge (m) around the impact point, and how far it reaches below and above sea level.</summary>
        public double HalfWidthM = 15_000, DepthM = 13_000, TopM = 9_000;
        /// <summary>Camera: azimuth (from +x towards +y) and elevation of the eye seen from the target, distance, vertical field of view.</summary>
        public double AzimuthDeg = -42, ElevationDeg = 30, DistanceM = 47_000, FovDeg = 36;
        /// <summary>Target point height relative to sea level (m).</summary>
        public double TargetHeightM = -3_000;
        /// <summary>Remove the quarter x &gt; 0, y &lt; 0 (the one facing the default camera).</summary>
        public bool CutQuarter = true;
        public bool DrawEjecta = true;
        public string Title = "";
        public int Threads = 6;
        /// <summary>Colony markers coloured by damage (null or empty: none, and the picture is exactly as without colonies).</summary>
        public IReadOnlyList<ColonyDamageReport>? Colonies;
    }

    // ------------------------------------------------------------------ colours (linear-ish 0..1)
    private static readonly V[] MatColour =
    [
        new(0.80, 0.58, 0.20),  // core
        new(0.62, 0.27, 0.18),  // mantle
        new(0.52, 0.48, 0.44),  // crust
        new(0.86, 0.75, 0.50),  // sediment
        new(0.12, 0.36, 0.72),  // water
        new(1.00, 0.85, 0.22),  // impactor
    ];
    private static readonly V WaterAbsorb = new(0.12, 0.38, 0.75);
    private static readonly V Dust = new(0.80, 0.68, 0.52), Spray = new(0.75, 0.84, 0.95);

    // ------------------------------------------------------------------ cut-away of the crater region
    /// <summary>Renders the crater cut-away at the sim's current state (call at the freeze and again after <see cref="PlanetImpactSim.Finish"/>).</summary>
    public static PlanetImage.Panel Cutaway(PlanetImpactSim sim, Options o)
    {
        var sc = new Scene(sim, o);
        var img = new V[o.Width * o.Height];
        var depth = new double[o.Width * o.Height];
        Parallel.For(0, o.Height, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, o.Threads) }, py =>
        {
            for (int px = 0; px < o.Width; px++)
            {
                var d = sc.Cam.Ray(px + 0.5, py + 0.5);
                img[py * o.Width + px] = sc.Shade(sc.Cam.Eye, d, py, out double t);
                depth[py * o.Width + px] = t;
            }
        });
        if (o.DrawEjecta) sc.DrawParcels(img, depth);
        var panel = ToPanel(img, o.Width, o.Height);
        // Labels.
        int s = Math.Max(2, o.Width / 640);
        if (o.Title.Length > 0) Text.Draw(panel, 16, 14, o.Title, s, (240, 240, 240));
        Text.Draw(panel, 16, 14 + 11 * s, $"SLAB {2 * o.HalfWidthM / 1000:F0} X {2 * o.HalfWidthM / 1000:F0} KM, {o.DepthM / 1000:F0} KM DEEP, QUARTER CUT AWAY. BLOCKS {sim.Config.BlockSize(sim.Config.MaxLevel):F0} M. TRUE SCALE.", s, (190, 190, 200));
        Legend(panel, s, o.DrawEjecta);
        if (o.Colonies is { Count: > 0 } colonies) panel = DrawColonies(panel, sc, colonies, s);
        return panel;
    }

    private static void Legend(PlanetImage.Panel p, int s, bool ejecta)
    {
        var items = new List<(string, V)>
        {
            ("OCEAN", MatColour[4]), ("SEDIMENT", MatColour[3]), ("CRUST", MatColour[2]), ("MANTLE", MatColour[1]), ("IMPACTOR", MatColour[5]),
        };
        if (ejecta) { items.Add(("EJECTA (ROCK)", Dust)); items.Add(("EJECTA (WATER)", Spray)); }
        int x = 16, y = p.Height - 16 - items.Count * 10 * s;
        foreach (var (name, c) in items)
        {
            var b = ToByte(c);
            for (int j = 0; j < 7 * s; j++)
                for (int i = 0; i < 7 * s; i++) Put(p, x + i, y + j, b);
            Text.Draw(p, x + 10 * s, y, name, s, (230, 230, 230));
            y += 10 * s;
        }
    }

    private sealed class Scene
    {
        public readonly PlanetImpactSim Sim;
        public readonly Options O;
        public readonly Camera Cam;
        private readonly double _x0, _x1, _y0, _y1, _z0, _z1;
        private readonly double _rFloor, _rSea;
        private readonly V _sun;
        // Per-node drawing data (leaves only).
        private readonly bool[] _analytic;
        private readonly float[] _solid, _water;
        private readonly V[] _col;
        // Column heightfields (absolute z of the rock surface and of the water surface) on a square grid over the slab.
        private const double Cs = 250;
        private readonly int _n;
        private readonly double[] _hs, _hw;
        private readonly double _zTop;

        public Scene(PlanetImpactSim sim, Options o)
        {
            Sim = sim; O = o;
            double R = sim.Planet.R;
            _x0 = sim.ImpX - o.HalfWidthM; _x1 = sim.ImpX + o.HalfWidthM;
            _y0 = sim.ImpY - o.HalfWidthM; _y1 = sim.ImpY + o.HalfWidthM;
            _z0 = R - o.DepthM; _z1 = R + o.TopM;
            _rFloor = sim.Planet.SeaFloorR; _rSea = R;
            double az = o.AzimuthDeg * Math.PI / 180, el = o.ElevationDeg * Math.PI / 180;
            var target = new V(sim.ImpX, sim.ImpY, R + o.TargetHeightM);
            var eye = target + o.DistanceM * new V(Math.Cos(el) * Math.Cos(az), Math.Cos(el) * Math.Sin(az), Math.Sin(el));
            Cam = new Camera(eye, target, o.FovDeg, o.Width, o.Height);
            double saz = (o.AzimuthDeg + 15) * Math.PI / 180, sel = 38 * Math.PI / 180;
            _sun = new V(Math.Cos(sel) * Math.Cos(saz), Math.Cos(sel) * Math.Sin(saz), Math.Sin(sel)).Norm();
            var po = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, o.Threads) };

            int n = sim.Count;
            _analytic = new bool[n]; _solid = new float[n]; _water = new float[n]; _col = new V[n];
            Parallel.For(0, n, po, i =>
            {
                if (!sim.IsLeaf(i)) return;
                long tot = 0, rest = 0, diff = 0;
                for (int m = 0; m < PlanetMaterials.Count; m++)
                {
                    long a = sim.MassOf(i, m), b = sim.RestOf(i, m);
                    tot += a; rest += b; diff += Math.Abs(a - b);
                }
                _analytic[i] = diff <= 0.01 * rest && rest > 0 || tot == 0 && rest == 0;
                double vol = Math.Pow(sim.SizeOf(i), 3);
                double s = 0, w = 0;
                var c = new V(0, 0, 0);
                for (int m = 0; m < PlanetMaterials.Count; m++)
                {
                    long a = sim.MassOf(i, m);
                    if (a <= 0) continue;
                    double f = a * PlanetUnits.KgPerMassUnit / PlanetMaterials.Props[m].Density / vol;
                    if (m == (int)PlanetMaterial.Water) { w += f; continue; }
                    s += f; c += f * MatColour[m];
                }
                if (s > 0) c = (1 / s) * c;
                if (s + w > 1) { double k = 1 / (s + w); s *= k; w *= k; }
                _solid[i] = (float)s; _water[i] = (float)w; _col[i] = c;
            });

            // Columns: walk down each vertical line through the leaves, adding up solid and water thickness
            // (exact sphere intersections for resting blocks, fill × length for disturbed ones; haze blocks are left out).
            _n = (int)Math.Round(2 * o.HalfWidthM / Cs) + 1;
            _hs = new double[_n * _n]; _hw = new double[_n * _n];
            Parallel.For(0, _n, po, j =>
            {
                for (int i = 0; i < _n; i++)
                {
                    double x = _x0 + i * Cs, y = _y0 + j * Cs;
                    double xy2 = x * x + y * y;
                    double zf = Math.Sqrt(_rFloor * _rFloor - xy2), zs = Math.Sqrt(_rSea * _rSea - xy2);
                    double S = 0, W = 0, z = _z1;
                    // Nudge off block edges so the vertical line is inside one column of leaves.
                    double xs = x + 0.37, ys = y + 0.41;
                    for (int guard = 0; guard < 100_000 && z > _z0; guard++)
                    {
                        int leaf = sim.LeafAt(xs, ys, z - 1e-3);
                        if (leaf < 0) break;
                        sim.Centre(leaf, out _, out _, out double cz);
                        double zb = Math.Max(cz - 0.5 * sim.SizeOf(leaf), _z0), len = z - zb;
                        if (_analytic[leaf])
                        {
                            double sl = Math.Clamp(zf - zb, 0, len), wl = Math.Clamp(zs - zb, 0, len) - sl;
                            S += sl; W += wl;
                        }
                        else if (Layered(leaf)) { S += _solid[leaf] * len; W += _water[leaf] * len; }
                        z = zb;
                    }
                    _hs[j * _n + i] = _z0 + S;
                    _hw[j * _n + i] = _z0 + S + W;
                }
            });
            _zTop = _hw.Max() + 1;
        }

        // A disturbed block is "layered" (counted in its column) unless it holds very little: then it is drawn as haze.
        private bool Layered(int n) => _solid[n] >= 0.08 || _solid[n] + _water[n] >= 0.2;

        /// <summary>Top of the rock or water at (x, y) inside the slab, and whether that point is drawn (in the slab, not cut away).</summary>
        public bool SurfaceAt(double x, double y, out double z)
        {
            z = Math.Max(Height(_hs, x, y), Height(_hw, x, y));
            return x >= _x0 && x <= _x1 && y >= _y0 && y <= _y1 && !InCut(new V(x, y, z));
        }

        private bool InSlab(V p) => p.X >= _x0 && p.X <= _x1 && p.Y >= _y0 && p.Y <= _y1 && p.Z >= _z0 && p.Z <= _z1;
        private bool InCut(V p) => O.CutQuarter && p.X > Sim.ImpX && p.Y < Sim.ImpY;

        private double Height(double[] f, double x, double y)
        {
            double gx = Math.Clamp((x - _x0) / Cs, 0, _n - 1.000001), gy = Math.Clamp((y - _y0) / Cs, 0, _n - 1.000001);
            int i = (int)gx, j = (int)gy;
            double fx = gx - i, fy = gy - j;
            int k = j * _n + i;
            return (1 - fy) * ((1 - fx) * f[k] + fx * f[k + 1]) + fy * ((1 - fx) * f[k + _n] + fx * f[k + _n + 1]);
        }

        private V SurfaceNormal(double[] f, double x, double y)
        {
            double dx = Height(f, x + Cs, y) - Height(f, x - Cs, y), dy = Height(f, x, y + Cs) - Height(f, x, y - Cs);
            return new V(-dx / (2 * Cs), -dy / (2 * Cs), 1).Norm();
        }

        /// <summary>0 empty, 1 water, 2 solid.</summary>
        private int Classify(V p)
        {
            if (!InSlab(p) || InCut(p)) return 0;
            if (p.Z < Height(_hs, p.X, p.Y)) return 2;
            return p.Z < Height(_hw, p.X, p.Y) ? 1 : 0;
        }

        private double Solid(V p) => Classify(p) == 2 ? 1 : 0;

        /// <summary>Colour of the rock at a point: the nearest block with solid in it at or below the point.</summary>
        private V RockColour(V p)
        {
            for (int k = 0; k < 16; k++, p = p - new V(0, 0, 250))
            {
                int n = Sim.LeafAt(p.X, p.Y, p.Z);
                if (n < 0) break;
                if (_analytic[n])
                {
                    double r = p.Len();
                    if (r < _rFloor) return MatColour[(int)Sim.Planet.MaterialAt(r)];
                }
                else if (_solid[n] > 0.02) return _col[n];
            }
            return MatColour[(int)PlanetMaterial.Sediment];
        }

        /// <summary>
        /// Walks the ray through the slab: the kept pieces between cut planes, fixed steps against the heightfields
        /// (refined by bisection), water absorption, sea-surface glint and haze from thinly filled blocks. Returns the distance
        /// to the first rock point (∞ if none). With <paramref name="shadow"/> only rock counts.
        /// </summary>
        private double March(V o, V d, bool shadow, ref V acc, ref double trans, out V normal)
        {
            normal = new V(0, 0, 1);
            if (!Slab(o, d, out double tA, out double tB, out V boxN)) return double.PositiveInfinity;
            tA = Math.Max(tA, 0);
            // Pieces of [tA, tB] split by the cut planes; each piece starts on the box, a cut plane or nothing.
            Span<double> cuts = stackalloc double[4];
            int nc = 0;
            cuts[nc++] = tA;
            if (O.CutQuarter)
            {
                if (d.X != 0) { double tx = (Sim.ImpX - o.X) / d.X; if (tx > tA && tx < tB) cuts[nc++] = tx; }
                if (d.Y != 0) { double ty = (Sim.ImpY - o.Y) / d.Y; if (ty > tA && ty < tB) cuts[nc++] = ty; }
            }
            cuts[nc++] = tB;
            cuts[..nc].Sort();
            for (int piece = 0; piece + 1 < nc; piece++)
            {
                double ta = cuts[piece], tb = cuts[piece + 1];
                if (tb - ta < 1e-6 || InCut(o + 0.5 * (ta + tb) * d)) continue;
                V entryN;
                if (ta == tA && tA > 0) entryN = boxN;
                else if (O.CutQuarter && Math.Abs(o.X + ta * d.X - Sim.ImpX) < 1e-3) entryN = new V(1, 0, 0);
                else if (O.CutQuarter && Math.Abs(o.Y + ta * d.Y - Sim.ImpY) < 1e-3) entryN = new V(0, -1, 0);
                else entryN = boxN;
                double t = ta + 1e-3;
                int prev = Classify(o + t * d);
                if (prev == 2) { normal = entryN; return t; }
                bool waterEntryFromAbove = false;
                while (t < tb)
                {
                    var p = o + t * d;
                    double step = p.Z > _zTop + 200 ? 200 : 50;
                    double t2 = Math.Min(t + step, tb - 1e-4);
                    if (t2 <= t) break;
                    var q = o + t2 * d;
                    int cls = Classify(q);
                    if (!shadow && cls == 0) Haze(q, t2 - t, ref acc, ref trans);
                    if (cls == 2)
                    {
                        // Refine the rock surface by bisection, then take the water in front of it.
                        double lo = t, hi = t2;
                        for (int k = 0; k < 14; k++)
                        {
                            double mid = 0.5 * (lo + hi);
                            if (Classify(o + mid * d) == 2) hi = mid; else lo = mid;
                        }
                        if (!shadow && prev == 1) Water(hi - t, ref acc, ref trans);
                        var h = o + hi * d;
                        normal = SurfaceNormal(_hs, h.X, h.Y);
                        return hi;
                    }
                    if (!shadow)
                    {
                        if (cls == 1 && prev == 0)
                        {
                            double lo = t, hi = t2;
                            for (int k = 0; k < 10; k++)
                            {
                                double mid = 0.5 * (lo + hi);
                                if (Classify(o + mid * d) == 1) hi = mid; else lo = mid;
                            }
                            var s = o + hi * d;
                            if (Math.Abs(s.Z - Height(_hw, s.X, s.Y)) < 30) waterEntryFromAbove = true;
                            if (waterEntryFromAbove)
                            {
                                var pn = SurfaceNormal(_hw, s.X, s.Y);
                                var refl = d - 2 * V.Dot(d, pn) * pn;
                                double spec = pn.Z > 0.97 ? Math.Pow(Math.Max(0, V.Dot(refl, _sun)), 120) : 0;
                                double fres = Math.Min(0.25, 0.04 + 0.5 * Math.Pow(1 - Math.Abs(V.Dot(d, pn)), 5));
                                acc += trans * (fres * new V(0.45, 0.55, 0.75) + 0.35 * spec * new V(1, 1, 0.95));
                                trans *= 1 - fres;
                            }
                            Water(t2 - hi, ref acc, ref trans);
                        }
                        else if (cls == 1) Water(t2 - t, ref acc, ref trans);
                        if (trans < 0.01) return double.PositiveInfinity;
                    }
                    prev = cls;
                    t = t2;
                }
            }
            return double.PositiveInfinity;
        }

        private static void Water(double len, ref V acc, ref double trans)
        {
            if (len <= 0) return;
            double a = 1 - Math.Exp(-len / 5_000.0);
            acc += trans * a * WaterAbsorb;
            trans *= 1 - a;
        }

        /// <summary>Thin haze from barely filled blocks above the surface (spray and dust still on the grid).</summary>
        private bool Haze(V q, double len, ref V acc, ref double trans)
        {
            if (!InSlab(q) || InCut(q)) return false;
            int n = Sim.LeafAt(q.X, q.Y, q.Z);
            if (n < 0 || _analytic[n] || Layered(n)) return false;
            double sd = _solid[n] / 900.0, sw = _water[n] / 2_500.0;
            if (sd + sw <= 0) return false;
            double a = 1 - Math.Exp(-(sd + sw) * len);
            var hc = (sd * Dust + sw * Spray) * (1 / (sd + sw));
            acc += trans * a * 0.8 * hc;
            trans *= 1 - a;
            return true;
        }

        public V Shade(V eye, V d, int py, out double tHit)
        {
            var acc = new V(0, 0, 0);
            double trans = 1;
            tHit = March(eye, d, false, ref acc, ref trans, out V nrm);
            V bg = Background(py);
            if (double.IsPositiveInfinity(tHit)) return acc + trans * bg;
            var p = eye + tHit * d;
            var baseC = RockColour(p - 2.0 * nrm);
            if (V.Dot(nrm, d) > 0) nrm = -1 * nrm;
            // Sun shadow (rock only).
            var a2 = new V(0, 0, 0); double t2 = 1;
            bool lit = V.Dot(nrm, _sun) > 0 && double.IsPositiveInfinity(March(p + 30 * nrm, _sun, true, ref a2, ref t2, out _));
            // Ambient occlusion: how much rock sits around the point on the open side.
            double occ = 0; int cnt = 0;
            V tu = Math.Abs(nrm.Z) < 0.9 ? V.Cross(nrm, new V(0, 0, 1)).Norm() : V.Cross(nrm, new V(1, 0, 0)).Norm();
            V tv = V.Cross(nrm, tu);
            foreach (double r in (ReadOnlySpan<double>)[300, 800, 1_600])
                for (int k = 0; k < 6; k++)
                {
                    double ang = k * Math.PI / 3 + r;
                    var q = p + r * (0.7 * nrm + 0.7 * (Math.Cos(ang) * tu + Math.Sin(ang) * tv));
                    occ += Solid(q); cnt++;
                }
            double ao = 1 - 0.8 * occ / cnt;
            double diff = lit ? Math.Max(0, V.Dot(nrm, _sun)) : 0;
            double sky = 0.5 + 0.5 * nrm.Z;
            var c = baseC * (0.32 * ao * (0.6 + 0.4 * sky) + 0.9 * diff);
            // Faint distance fade toward the background.
            double fog = Math.Clamp((tHit - O.DistanceM * 0.6) / (O.DistanceM * 2.5), 0, 0.35);
            c = (1 - fog) * c + fog * bg;
            return acc + trans * c;
        }

        private V Background(int py)
        {
            double f = (double)py / O.Height;
            return (1 - f) * new V(0.02, 0.03, 0.07) + f * new V(0.10, 0.12, 0.18);
        }

        /// <summary>
        /// Ejecta parcels in flight, drawn as soft points (depth-tested against the rock) at their positions at the sim time
        /// (uniform gravity from the launch point: good over the ~20 s shown). Each point is jittered within half a finest
        /// block, since a parcel stands for a whole block of material and the launch points otherwise sit on the block lattice.
        /// </summary>
        public void DrawParcels(V[] img, double[] depth)
        {
            var parcels = Sim.FlyingParcels();
            if (parcels.Count == 0) return;
            int w = O.Width, h = O.Height;
            var add = new V[w * h];
            var cover = new double[w * h];
            double gm = Sim.Planet.GM, jit = 0.5 * Sim.Config.BlockSize(Sim.Config.MaxLevel);
            foreach (var pc in parcels)
            {
                double tau = Sim.Time - pc.LaunchTime;
                var r0 = new V(pc.X, pc.Y, pc.Z);
                double rl = r0.Len();
                var g = (-gm / (rl * rl)) * r0.Norm();
                ulong hsh = (ulong)pc.Id * 0x9E3779B97F4A7C15UL;
                double J(int k) => (((hsh >> (k * 16)) & 0xFFFF) / 65535.0 * 2 - 1) * jit;
                var pos = r0 + tau * new V(pc.Vx, pc.Vy, pc.Vz) + 0.5 * tau * tau * g + new V(J(0), J(1), J(2));
                if (InCut(pos) && pos.Z < _zTop) continue;
                if (!Cam.Project(pos, out double sx, out double sy, out double dist)) continue;
                long water = pc.Comp[(int)PlanetMaterial.Water];
                double wf = pc.Mass > 0 ? (double)water / pc.Mass : 0;
                var col = wf * Spray + (1 - wf) * Dust;
                int ix = (int)Math.Floor(sx), iy = (int)Math.Floor(sy);
                for (int dy = -1; dy <= 1; dy++)
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int x = ix + dx, y = iy + dy;
                        if (x < 0 || y < 0 || x >= w || y >= h) continue;
                        int i = y * w + x;
                        if (dist > depth[i]) continue;
                        double ddx = x + 0.5 - sx, ddy = y + 0.5 - sy;
                        double wgt = Math.Exp(-(ddx * ddx + ddy * ddy) / 0.7) * 0.06;
                        add[i] += wgt * col; cover[i] += wgt;
                    }
            }
            for (int i = 0; i < img.Length; i++)
            {
                if (cover[i] <= 0) continue;
                double a = 1 - Math.Exp(-cover[i]);
                var c = (1 / cover[i]) * add[i];
                img[i] = (1 - a) * img[i] + a * c;
            }
        }

        private bool Slab(V o, V d, out double tA, out double tB, out V n)
        {
            tA = double.NegativeInfinity; tB = double.PositiveInfinity; n = new V(0, 0, 1);
            if (!Axis(o.X, d.X, _x0, _x1, ref tA, ref tB, ref n, new V(1, 0, 0))) return false;
            if (!Axis(o.Y, d.Y, _y0, _y1, ref tA, ref tB, ref n, new V(0, 1, 0))) return false;
            if (!Axis(o.Z, d.Z, _z0, _z1, ref tA, ref tB, ref n, new V(0, 0, 1))) return false;
            return tB > Math.Max(tA, 0);
        }

        private static bool Axis(double o, double d, double lo, double hi, ref double tA, ref double tB, ref V n, V e)
        {
            if (Math.Abs(d) < 1e-15) return o >= lo && o <= hi;
            double t0 = (lo - o) / d, t1 = (hi - o) / d;
            V en = d > 0 ? -1 * e : e;
            if (t0 > t1) (t0, t1) = (t1, t0);
            if (t0 > tA) { tA = t0; n = en; }
            if (t1 < tB) tB = t1;
            return tA <= tB;
        }
    }

    // ------------------------------------------------------------------ whole Earth
    /// <summary>
    /// The whole Earth with the octant facing the camera cut away to show the layers (the impact point, on the +z axis, sits
    /// on the top corner of the cut); the impact site is ringed, with a second ring where 90 % of the landed ejecta mass came down.
    /// </summary>
    public static PlanetImage.Panel Earth(PlanetImpactSim sim, int width = 1400, int height = 1100, int threads = 6)
        => Earth(sim, width, height, threads, null);

    /// <summary>
    /// <see cref="Earth(PlanetImpactSim, int, int, int)"/> with colony markers coloured by damage on the globe and a regional map
    /// of the colonies around the impact point (null or empty: exactly the plain picture).
    /// </summary>
    public static PlanetImage.Panel Earth(PlanetImpactSim sim, int width, int height, int threads, IReadOnlyList<ColonyDamageReport>? colonies)
    {
        var pl = sim.Planet;
        double R = pl.R;
        double az = -45 * Math.PI / 180, el = 32 * Math.PI / 180;
        var dir = new V(Math.Cos(el) * Math.Cos(az), Math.Cos(el) * Math.Sin(az), Math.Sin(el));
        var cam = new Camera(4.2 * R * dir, new V(0, 0, -0.05 * R), 34, width, height);
        var sun = new V(0.75, -0.25, 0.62).Norm();
        var img = new V[width * height];
        V Layer(double r)
        {
            if (r < pl.Layers[0].OuterR) return MatColour[0];
            if (r < pl.Layers[1].OuterR) return 0.82 * MatColour[1];
            if (r < pl.Layers[2].OuterR) return MatColour[1];
            if (r < pl.Layers[3].OuterR) return MatColour[2];
            if (r < pl.Layers[4].OuterR) return MatColour[3];
            return MatColour[4];
        }
        bool Cut(V p) => p.X > 0 && p.Y < 0 && p.Z > 0;
        Parallel.For(0, height, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, threads) }, py =>
        {
            for (int px = 0; px < width; px++)
            {
                var d = cam.Ray(px + 0.5, py + 0.5);
                var o = cam.Eye;
                double f = (double)py / height;
                var bg = (1 - f) * new V(0.01, 0.01, 0.03) + f * new V(0.03, 0.04, 0.08);
                double bq = V.Dot(o, d), c = V.Dot(o, o) - R * R, disc = bq * bq - c;
                // Thin atmosphere glow at the limb.
                double closest = Math.Sqrt(Math.Max(0, V.Dot(o, o) - bq * bq));
                if (closest > R && closest < 1.06 * R) bg += (1 - (closest - R) / (0.06 * R)) * 0.35 * new V(0.25, 0.45, 0.9);
                if (disc <= 0) { img[py * width + px] = bg; continue; }
                double sq = Math.Sqrt(disc), t0 = -bq - sq, t1 = -bq + sq;
                double hit = double.NaN; V n = default;
                if (!Cut(o + t0 * d)) { hit = t0; n = (o + t0 * d).Norm(); }
                else
                {
                    // Inside the removed octant: the first cut plane that leads out of it.
                    double best = double.PositiveInfinity;
                    foreach (var (t, nn) in new[] { (-o.X / d.X, new V(1, 0, 0)), (-o.Y / d.Y, new V(0, -1, 0)), (-o.Z / d.Z, new V(0, 0, 1)) })
                    {
                        if (!(t > t0 && t < t1 && t < best)) continue;
                        var q = o + (t + 1) * d;
                        if (!Cut(q)) { best = t; n = nn; }
                    }
                    if (!double.IsPositiveInfinity(best)) hit = best;
                }
                if (double.IsNaN(hit)) { img[py * width + px] = bg; continue; }
                var p = o + hit * d;
                double r = p.Len();
                bool surface = Math.Abs(r - R) < 1_000;
                var baseC = surface ? 0.9 * MatColour[4] : Layer(r);
                double diff = Math.Max(0, V.Dot(n, sun));
                var col = baseC * (0.18 + 0.9 * diff);
                if (surface)
                {
                    var refl = d - 2 * V.Dot(d, n) * n;
                    col += 0.45 * Math.Pow(Math.Max(0, V.Dot(refl, sun)), 40) * new V(1, 1, 1);
                    // Limb brightening (atmosphere).
                    double rim = 1 - Math.Abs(V.Dot(n, d));
                    col += 0.25 * Math.Pow(rim, 3) * new V(0.4, 0.6, 1.0);
                }
                img[py * width + px] = col;
            }
        });
        var panel = ToPanel(img, width, height);
        int s = Math.Max(2, width / 640);
        // Impact site marker and ejecta landing ring (mass-weighted 90th percentile of landing distance).
        var imp = new V(sim.ImpX, sim.ImpY, sim.ImpZ);
        if (cam.Project(imp, out double ix, out double iy, out _))
        {
            Ring(panel, ix, iy, 9 * s, (255, 60, 50), 2);
            for (int k = 4 * s; k < 16 * s; k++)
            {
                Put(panel, (int)ix + 9 * s + k, (int)iy, (255, 60, 50)); Put(panel, (int)ix - 9 * s - k, (int)iy, (255, 60, 50));
                Put(panel, (int)ix, (int)iy + 9 * s + k, (255, 60, 50)); Put(panel, (int)ix, (int)iy - 9 * s - k, (255, 60, 50));
            }
            var c90 = Landing90(sim);
            if (c90 > 0)
            {
                // Small circle on the sphere at great-circle distance c90 around the impact point.
                double ang = c90 / R;
                (int, int)? prev = null;
                for (int k = 0; k <= 180; k++)
                {
                    double phi = k * 2 * Math.PI / 180;
                    var q = R * new V(Math.Sin(ang) * Math.Cos(phi), Math.Sin(ang) * Math.Sin(phi), Math.Cos(ang));
                    if (cam.Project(q, out double qx, out double qy, out _))
                    {
                        if (prev is var (px0, py0)) Line(panel, px0, py0, (int)qx, (int)qy, (255, 220, 90));
                        prev = ((int)qx, (int)qy);
                    }
                }
            }
            Text.Draw(panel, (int)ix + 26 * s, (int)iy - 22 * s, "IMPACT SITE", s, (255, 120, 100));
            Text.Draw(panel, (int)ix + 26 * s, (int)iy - 12 * s, $"CRATER {sim.FinalCrater.DiameterKm:F0} KM ACROSS (TOO SMALL TO SEE HERE)", s, (230, 230, 230));
            if (c90 > 0) Text.Draw(panel, (int)ix + 26 * s, (int)iy - 2 * s, $"YELLOW RING: 90 PCT OF LANDED EJECTA WITHIN {c90 / 1000:F0} KM", s, (255, 220, 90));
        }
        Text.Draw(panel, 16, 14, "WHOLE EARTH, ONE OCTANT CUT AWAY: OCEAN, CRUST, MANTLE, CORE (LAYERED MODEL)", s, (240, 240, 240));
        Text.Draw(panel, 16, 14 + 11 * s, "OCEAN 4 KM, CRUST AND SEDIMENT 7.5 KM: THINNER THAN A PIXEL AT THIS SCALE", s, (190, 190, 200));
        if (colonies is { Count: > 0 }) panel = DrawColoniesOnEarth(panel, sim, cam, colonies, s);
        return panel;
    }

    /// <summary>Mass-weighted 90th percentile of landing distance (m), 0 if nothing landed.</summary>
    public static double Landing90(PlanetImpactSim sim)
    {
        if (sim.Landings.Count == 0) return 0;
        var l = sim.Landings.OrderBy(x => x.RangeM).ToList();
        double total = l.Sum(x => (double)x.Mass), acc = 0;
        foreach (var (r, m) in l) { acc += m; if (acc >= 0.9 * total) return r; }
        return l[^1].RangeM;
    }

    // ------------------------------------------------------------------ helpers
    private static PlanetImage.Panel ToPanel(V[] img, int w, int h)
    {
        var p = new PlanetImage.Panel(w, h);
        for (int i = 0; i < img.Length; i++)
        {
            var b = ToByte(img[i]);
            p.Rgb[3 * i] = b.R; p.Rgb[3 * i + 1] = b.G; p.Rgb[3 * i + 2] = b.B;
        }
        return p;
    }

    private static (byte R, byte G, byte B) ToByte(V c)
    {
        static byte F(double x) => (byte)Math.Clamp(Math.Round(255 * Math.Pow(Math.Clamp(x, 0, 1), 1 / 1.15)), 0, 255);
        return (F(c.X), F(c.Y), F(c.Z));
    }

    private static void Put(PlanetImage.Panel p, int x, int y, (byte R, byte G, byte B) c)
    {
        if (x < 0 || y < 0 || x >= p.Width || y >= p.Height) return;
        int i = (y * p.Width + x) * 3;
        p.Rgb[i] = c.R; p.Rgb[i + 1] = c.G; p.Rgb[i + 2] = c.B;
    }

    private static void Ring(PlanetImage.Panel p, double cx, double cy, double r, (byte, byte, byte) c, int thick)
    {
        for (int k = 0; k < 720; k++)
        {
            double a = k * Math.PI / 360;
            for (int t = 0; t < thick; t++) Put(p, (int)(cx + (r + t) * Math.Cos(a)), (int)(cy + (r + t) * Math.Sin(a)), c);
        }
    }

    private static void Line(PlanetImage.Panel p, int x0, int y0, int x1, int y1, (byte, byte, byte) c)
    {
        int n = Math.Max(Math.Abs(x1 - x0), Math.Abs(y1 - y0)) + 1;
        for (int i = 0; i <= n; i++) Put(p, x0 + (x1 - x0) * i / n, y0 + (y1 - y0) * i / n, c);
    }

    private readonly record struct V(double X, double Y, double Z)
    {
        public static V operator +(V a, V b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
        public static V operator -(V a, V b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
        public static V operator *(double s, V a) => new(s * a.X, s * a.Y, s * a.Z);
        public static V operator *(V a, double s) => new(s * a.X, s * a.Y, s * a.Z);
        public static double Dot(V a, V b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
        public static V Cross(V a, V b) => new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
        public double Len() => Math.Sqrt(X * X + Y * Y + Z * Z);
        public V Norm() { double l = Len(); return l > 0 ? (1 / l) * this : this; }
    }

    private sealed class Camera
    {
        public readonly V Eye, F, Rt, Up;
        private readonly double _th, _aspect;
        private readonly int _w, _h;

        public Camera(V eye, V target, double fovDeg, int w, int h)
        {
            Eye = eye; _w = w; _h = h;
            F = (target - eye).Norm();
            var worldUp = new V(0, 0, 1);
            Rt = V.Cross(F, worldUp).Norm();
            Up = V.Cross(Rt, F);
            _th = Math.Tan(0.5 * fovDeg * Math.PI / 180);
            _aspect = (double)w / h;
        }

        public V Ray(double px, double py)
        {
            double sx = (2 * px / _w - 1) * _th * _aspect, sy = (1 - 2 * py / _h) * _th;
            return (F + sx * Rt + sy * Up).Norm();
        }

        public bool Project(V p, out double x, out double y, out double dist)
        {
            var q = p - Eye;
            double z = V.Dot(q, F);
            x = y = 0; dist = q.Len();
            if (z <= 0) return false;
            x = (V.Dot(q, Rt) / z / (_th * _aspect) + 1) * 0.5 * _w;
            y = (1 - V.Dot(q, Up) / z / _th) * 0.5 * _h;
            return x >= -2 && y >= -2 && x < _w + 2 && y < _h + 2;
        }
    }

    // ------------------------------------------------------------------ tiny 5×7 bitmap font for labels
    private static class Text
    {
        private static readonly Dictionary<char, string[]> G = new()
        {
            ['A'] = [".###.", "#...#", "#...#", "#####", "#...#", "#...#", "#...#"],
            ['B'] = ["####.", "#...#", "#...#", "####.", "#...#", "#...#", "####."],
            ['C'] = [".###.", "#...#", "#....", "#....", "#....", "#...#", ".###."],
            ['D'] = ["####.", "#...#", "#...#", "#...#", "#...#", "#...#", "####."],
            ['E'] = ["#####", "#....", "#....", "####.", "#....", "#....", "#####"],
            ['F'] = ["#####", "#....", "#....", "####.", "#....", "#....", "#...."],
            ['G'] = [".###.", "#...#", "#....", "#.###", "#...#", "#...#", ".####"],
            ['H'] = ["#...#", "#...#", "#...#", "#####", "#...#", "#...#", "#...#"],
            ['I'] = [".###.", "..#..", "..#..", "..#..", "..#..", "..#..", ".###."],
            ['J'] = ["..###", "...#.", "...#.", "...#.", "...#.", "#..#.", ".##.."],
            ['K'] = ["#...#", "#..#.", "#.#..", "##...", "#.#..", "#..#.", "#...#"],
            ['L'] = ["#....", "#....", "#....", "#....", "#....", "#....", "#####"],
            ['M'] = ["#...#", "##.##", "#.#.#", "#.#.#", "#...#", "#...#", "#...#"],
            ['N'] = ["#...#", "#...#", "##..#", "#.#.#", "#..##", "#...#", "#...#"],
            ['O'] = [".###.", "#...#", "#...#", "#...#", "#...#", "#...#", ".###."],
            ['P'] = ["####.", "#...#", "#...#", "####.", "#....", "#....", "#...."],
            ['Q'] = [".###.", "#...#", "#...#", "#...#", "#.#.#", "#..#.", ".##.#"],
            ['R'] = ["####.", "#...#", "#...#", "####.", "#.#..", "#..#.", "#...#"],
            ['S'] = [".####", "#....", "#....", ".###.", "....#", "....#", "####."],
            ['T'] = ["#####", "..#..", "..#..", "..#..", "..#..", "..#..", "..#.."],
            ['U'] = ["#...#", "#...#", "#...#", "#...#", "#...#", "#...#", ".###."],
            ['V'] = ["#...#", "#...#", "#...#", "#...#", "#...#", ".#.#.", "..#.."],
            ['W'] = ["#...#", "#...#", "#...#", "#.#.#", "#.#.#", "#.#.#", ".#.#."],
            ['X'] = ["#...#", "#...#", ".#.#.", "..#..", ".#.#.", "#...#", "#...#"],
            ['Y'] = ["#...#", "#...#", ".#.#.", "..#..", "..#..", "..#..", "..#.."],
            ['Z'] = ["#####", "....#", "...#.", "..#..", ".#...", "#....", "#####"],
            ['0'] = [".###.", "#...#", "#..##", "#.#.#", "##..#", "#...#", ".###."],
            ['1'] = ["..#..", ".##..", "..#..", "..#..", "..#..", "..#..", ".###."],
            ['2'] = [".###.", "#...#", "....#", "...#.", "..#..", ".#...", "#####"],
            ['3'] = ["#####", "...#.", "..#..", "...#.", "....#", "#...#", ".###."],
            ['4'] = ["...#.", "..##.", ".#.#.", "#..#.", "#####", "...#.", "...#."],
            ['5'] = ["#####", "#....", "####.", "....#", "....#", "#...#", ".###."],
            ['6'] = ["..##.", ".#...", "#....", "####.", "#...#", "#...#", ".###."],
            ['7'] = ["#####", "....#", "...#.", "..#..", ".#...", ".#...", ".#..."],
            ['8'] = [".###.", "#...#", "#...#", ".###.", "#...#", "#...#", ".###."],
            ['9'] = [".###.", "#...#", "#...#", ".####", "....#", "...#.", ".##.."],
            ['.'] = [".....", ".....", ".....", ".....", ".....", ".##..", ".##.."],
            [','] = [".....", ".....", ".....", ".....", ".##..", "..#..", ".#..."],
            ['-'] = [".....", ".....", ".....", "#####", ".....", ".....", "....."],
            ['='] = [".....", ".....", "#####", ".....", "#####", ".....", "....."],
            [';'] = [".....", ".##..", ".##..", ".....", ".##..", "..#..", ".#..."],
            [':'] = [".....", ".##..", ".##..", ".....", ".##..", ".##..", "....."],
            ['('] = ["...#.", "..#..", ".#...", ".#...", ".#...", "..#..", "...#."],
            [')'] = [".#...", "..#..", "...#.", "...#.", "...#.", "..#..", ".#..."],
            ['/'] = [".....", "....#", "...#.", "..#..", ".#...", "#....", "....."],
        };

        public static void Draw(PlanetImage.Panel p, int x, int y, string s, int scale, (byte, byte, byte) c, bool shadow = true)
        {
            foreach (var (dx, dy, col) in new[] { (1, 1, ((byte)0, (byte)0, (byte)0)), (0, 0, c) })
            {
                if (!shadow && dx == 1) continue;
                int cx = x + dx * Math.Max(1, scale / 2);
                foreach (char ch0 in s)
                {
                    char ch = char.ToUpperInvariant(ch0);
                    if (G.TryGetValue(ch, out var g))
                        for (int r = 0; r < 7; r++)
                            for (int k = 0; k < 5; k++)
                                if (g[r][k] == '#')
                                    for (int a = 0; a < scale; a++)
                                        for (int b = 0; b < scale; b++)
                                            Put(p, cx + k * scale + b, y + dy * Math.Max(1, scale / 2) + r * scale + a, col);
                    cx += 6 * scale;
                }
            }
        }
    }
}

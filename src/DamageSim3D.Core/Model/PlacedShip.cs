using System.Numerics;
using DamageSim3D.Core.Geometry;

namespace DamageSim3D.Core.Model;

/// <summary>
/// One hull station of a placed ship (<see cref="ShipSpec.Stations"/>), in the caller's frame (+X nose, +Y port, +Z up, metres).
/// At <see cref="X"/> the hull section spans Y from <see cref="YStarboard"/> to <see cref="YPort"/> and Z from −<see cref="ZHalf"/>
/// to +<see cref="ZHalf"/>; the engine's octagon section is scaled to that box. Between stations the hull is linear in X.
/// </summary>
/// <param name="X">Position along the ship, metres (stations ascending, aft to fore).</param>
/// <param name="YStarboard">Starboard edge of the section, metres (usually negative).</param>
/// <param name="YPort">Port edge of the section, metres (at least <paramref name="YStarboard"/>).</param>
/// <param name="ZHalf">Half-height of the section, metres (the section is centred on Z 0).</param>
public sealed record HullStationSpec(float X, float YStarboard, float YPort, float ZHalf)
{
    /// <summary>
    /// An end station (first or last) whose width (<see cref="YPort"/> − <see cref="YStarboard"/>) and height (2 × <see cref="ZHalf"/>)
    /// are both under this many metres (1 cm), and not negative, is a point (a pointed nose or stern).
    /// </summary>
    public const float PointTolerance = 0.01f;

    /// <summary>True when the station is within <see cref="PointTolerance"/> of a point (whether it may be one depends on it being an end).</summary>
    public bool IsPoint
    {
        get
        {
            float w = YPort - YStarboard, h = 2f * ZHalf;
            return w >= 0f && h >= 0f && w < PointTolerance && h < PointTolerance;
        }
    }
}

/// <summary>A hull cross-section: the octagon's box, Y from <c>YCentre − HalfY</c> (starboard) to <c>YCentre + HalfY</c> (port).</summary>
/// <param name="YCentre">Centre of the section in Y (0 for a symmetric hull).</param>
/// <param name="HalfY">Half-width of the section.</param>
/// <param name="ZCentre">Centre of the section in Z.</param>
/// <param name="HalfZ">Half-height of the section.</param>
public readonly record struct HullSection(float YCentre, float HalfY, float ZCentre, float HalfZ)
{
    /// <summary>Starboard edge (Y).</summary>
    public float YStarboard => YCentre - HalfY;

    /// <summary>Port edge (Y).</summary>
    public float YPort => YCentre + HalfY;

    /// <summary>Area of the octagon section, m².</summary>
    public float Area => ShipLayout3DBuilder.UnitProfileArea * HalfY * HalfZ;
}

/// <summary>Form of a module solid (<see cref="SolidSpec"/>); the same forms as Pulsar4X's <c>ZoneSolid3D</c>.</summary>
public enum SolidShape
{
    /// <summary><c>Length</c> × <c>Width</c> × <c>Height</c>, flat top and bottom; with <see cref="SolidSpec.Elliptic"/> the ellipse inscribed in its plan.</summary>
    Box,
    /// <summary>Along <see cref="SolidSpec.Axis"/>, an elliptic section <c>Width</c> × <c>Height</c>, flat ends.</summary>
    Cylinder,
    /// <summary>An ellipsoid with axes <c>Length</c>, <c>Width</c> and <c>Height</c>.</summary>
    Sphere,
    /// <summary>Turned about <see cref="SolidSpec.Axis"/>: at each <see cref="SolidSpec.Profile"/> station an elliptic section w·Width × w·Height.</summary>
    Bell,
}

/// <summary>
/// One solid of a placed component (<see cref="ComponentSpec.Solids"/>), ship frame (+X nose, +Y port, +Z up, metres). The
/// fields are Pulsar4X's <c>ZoneSolid3D</c> (contract 1.6.0). A component's solids together are its hitbox and its volume.
/// </summary>
/// <param name="Shape">The form.</param>
/// <param name="Centre">Centre of the whole solid (not of its span).</param>
/// <param name="Axis">The solid's length direction (aft to fore of the part), in the plan (normalised; must not be zero).</param>
/// <param name="Length">Size along <paramref name="Axis"/>, metres.</param>
/// <param name="Width">Size across, in the plan, metres.</param>
/// <param name="Height">Size along Z, metres.</param>
public sealed record SolidSpec(SolidShape Shape, Vector3 Centre, Vector2 Axis, float Length, float Width, float Height)
{
    /// <summary>Box only: the section is the ellipse inscribed in the plan (<c>Length</c> × <c>Width</c>), standing <c>Height</c> tall.</summary>
    public bool Elliptic { get; init; }

    /// <summary>Length of the hollow (same form, full <c>Height</c>, centred) along the axis, metres; 0 = solid.</summary>
    public float HollowLength { get; init; }

    /// <summary>Width of the hollow across, metres; 0 = solid.</summary>
    public float HollowWidth { get; init; }

    /// <summary>
    /// Bell only: the outline (t, w), t 0 = exhaust lip (aft) .. 1 = inlet (fore), w the share of Width / Height there, straight
    /// between stations. Null: a cone from w 1 at the lip to w 0 at the inlet.
    /// </summary>
    public IReadOnlyList<Vector2>? Profile { get; init; }

    /// <summary>
    /// Material of this solid by key (<see cref="ShipSpec.Materials"/>, then the materials database); null: the component's
    /// material (a structure solid) or contents (a <see cref="IsContents"/> block). Phase 7: a contents block's own material.
    /// </summary>
    public string? MaterialKey { get; init; }

    /// <summary>Phase 7: where along <see cref="Axis"/> this block starts, 0 (aft end of the solid) .. 1 (fore end).</summary>
    public float SpanFrom { get; init; }

    /// <summary>Phase 7: where along <see cref="Axis"/> this block ends (see <see cref="SpanFrom"/>); 1 unless split.</summary>
    public float SpanTo { get; init; } = 1;

    /// <summary>
    /// Phase 7: this solid is a contents block (a store's goods: fuel, oxidiser, cargo) rather than structure. Each contents block
    /// has its own material, mass, breach and loss (<see cref="ContentsBlock"/>). Not in <c>ZoneSolid3D</c>; the wrapper sets it
    /// from <c>ModuleVolume3D.Contents</c>.
    /// </summary>
    public bool IsContents { get; init; }

    /// <summary>
    /// Phase 7, contents blocks only: the block's contents mass, kg (e.g. 2 t of cargo in a 1000 m³ hold). Null: full at the
    /// material's density (<see cref="ContentsFill"/> 1). Must be finite and ≥ 0; a mass over the full-at-density mass is
    /// clamped to it (a warning goes to the material log). Do not set it together with <see cref="ContentsFill"/>.
    /// </summary>
    public float? ContentsMassKg { get; init; }

    /// <summary>
    /// Phase 7, contents blocks only: the share of the block that is filled, 0..1 (mass = fill × the full-at-density mass).
    /// Null: full (1). Over 1 or negative is an error. Do not set it together with <see cref="ContentsMassKg"/>.
    /// </summary>
    public float? ContentsFill { get; init; }

    /// <summary>Volume of the solid's span less its hollow, m³.</summary>
    public float VolumeM3 => (float)SolidGeometry.Volume(this);

    /// <summary>Axis-aligned bounds of the solid's span.</summary>
    public Aabb Bounds => SolidGeometry.Bounds(this);

    /// <summary>True when <paramref name="p"/> is inside the solid's span and not in its hollow.</summary>
    public bool Contains(Vector3 p) => SolidGeometry.Contains(this, p);
}

/// <summary>
/// Phase 7: one contents block of a module (a <see cref="SolidSpec"/> with <see cref="SolidSpec.IsContents"/>): its own material,
/// mass, breach and loss. <see cref="Index"/> is the block's index over the whole ship (<see cref="ShipModel.ContentsBlocks"/>).
/// </summary>
/// <param name="Index">Ship-wide block index (into <see cref="Ballistics.ShipDamageState.ContentsKg"/>).</param>
/// <param name="ModuleIndex">The module the block belongs to.</param>
/// <param name="SolidIndex">Index of the block's solid in the component's <see cref="ComponentSpec.Solids"/>.</param>
/// <param name="MaterialKey">The block's material key (its solid's, else the component's <see cref="ComponentSpec.ContentsKey"/>), or null.</param>
/// <param name="Material">The resolved material, or null (none given).</param>
/// <param name="VolumeM3">The block's volume, m³.</param>
/// <param name="MassKg">
/// The block's mass, kg: the solid's <see cref="SolidSpec.ContentsMassKg"/> (at most the full mass), else
/// <see cref="SolidSpec.ContentsFill"/> × the full mass, else the full mass. The full mass is volume × the material's density,
/// else the component's mass by volume share.
/// </param>
public sealed record ContentsBlock(int Index, int ModuleIndex, int SolidIndex, string? MaterialKey, MaterialSpec? Material, float VolumeM3, float MassKg)
{
    /// <summary>The block's solid.</summary>
    public SolidSpec Solid { get; init; } = null!;
}

/// <summary>Geometry of <see cref="SolidSpec"/>: volume, bounds, containment and ray intervals (exact for every form).</summary>
public static class SolidGeometry
{
    private const double Eps = 1e-12;

    private static (Vector3 A, Vector3 B) Frame(SolidSpec s)
    {
        var a2 = s.Axis.LengthSquared() > 0 ? Vector2.Normalize(s.Axis) : Vector2.UnitX;
        var a = new Vector3(a2.X, a2.Y, 0f);
        var b = new Vector3(-a2.Y, a2.X, 0f);
        return (a, b);
    }

    /// <summary>The bell's profile (validated, or the default cone).</summary>
    public static IReadOnlyList<Vector2> ProfileOf(SolidSpec s) =>
        s.Profile is { Count: >= 2 } p ? p : new[] { new Vector2(0f, 1f), new Vector2(1f, 0f) };

    private static (double Lo, double Hi) Span(SolidSpec s)
    {
        double l2 = s.Length * 0.5;
        return (-l2 + s.SpanFrom * (double)s.Length, -l2 + s.SpanTo * (double)s.Length);
    }

    /// <summary>Volume of the solid's span less its hollow, m³.</summary>
    public static double Volume(SolidSpec s)
    {
        var (lo, hi) = Span(s);
        double v = PartVolume(s, s.Length, s.Width, lo, hi);
        if (HasHollow(s))
        {
            double hl2 = s.HollowLength * 0.5;
            double hlo = Math.Max(lo, -hl2), hhi = Math.Min(hi, hl2);
            if (hhi > hlo) v -= PartVolume(s, s.HollowLength, s.HollowWidth, hlo, hhi);
        }
        return Math.Max(0, v);
    }

    private static bool HasHollow(SolidSpec s) => s.HollowLength > 0 && s.HollowWidth > 0;

    /// <summary>Volume of the form (length <paramref name="len"/>, width <paramref name="wid"/>, the solid's height) between axial positions u0..u1.</summary>
    private static double PartVolume(SolidSpec s, double len, double wid, double u0, double u1)
    {
        double l2 = len * 0.5, h = s.Height;
        u0 = Math.Max(u0, -l2); u1 = Math.Min(u1, l2);
        if (u1 <= u0) return 0;
        switch (s.Shape)
        {
            case SolidShape.Box when !s.Elliptic:
                return wid * h * (u1 - u0);
            case SolidShape.Box:
            {
                // Plan chord width wid·√(1 − s²), s = u / l2.
                static double F(double x) => 0.5 * (x * Math.Sqrt(Math.Max(0, 1 - x * x)) + Math.Asin(Math.Clamp(x, -1, 1)));
                return wid * h * l2 * (F(u1 / l2) - F(u0 / l2));
            }
            case SolidShape.Cylinder:
                return Math.PI / 4 * wid * h * (u1 - u0);
            case SolidShape.Sphere:
            {
                static double G(double x) => x - x * x * x / 3;
                return Math.PI / 4 * wid * h * l2 * (G(u1 / l2) - G(u0 / l2));
            }
            default:
            {
                var prof = ProfileOf(s);
                double t0 = (u0 + l2) / len, t1 = (u1 + l2) / len, sum = 0;
                for (int i = 0; i < prof.Count - 1; i++)
                {
                    double a = Math.Max(t0, prof[i].X), b = Math.Min(t1, prof[i + 1].X);
                    if (b <= a) continue;
                    double wa = WAt(prof, i, a), wb = WAt(prof, i, b);
                    sum += (b - a) * (wa * wa + wa * wb + wb * wb) / 3;
                }
                return Math.PI / 4 * wid * h * len * sum;
            }
        }
    }

    private static double WAt(IReadOnlyList<Vector2> p, int i, double t)
    {
        double dt = p[i + 1].X - p[i].X;
        double f = dt > Eps ? (t - p[i].X) / dt : 0;
        return p[i].Y + (p[i + 1].Y - p[i].Y) * f;
    }

    /// <summary>Axis-aligned bounds of the solid's span (the local box of the span, rotated).</summary>
    public static Aabb Bounds(SolidSpec s)
    {
        var (a, b) = Frame(s);
        var (lo, hi) = Span(s);
        float w2 = s.Width * 0.5f, h2 = s.Height * 0.5f;
        if (s.Shape == SolidShape.Bell) { float m = 0f; foreach (var q in ProfileOf(s)) m = MathF.Max(m, q.Y); w2 *= m; h2 *= m; }
        var box = Aabb.Empty;
        foreach (float u in new[] { (float)lo, (float)hi })
        foreach (float v in new[] { -w2, w2 })
        foreach (float w in new[] { -h2, h2 })
            box = box.Union(s.Centre + a * u + b * v + Vector3.UnitZ * w);
        return box;
    }

    /// <summary>True when <paramref name="p"/> is inside the span and outside the hollow.</summary>
    public static bool Contains(SolidSpec s, Vector3 p)
    {
        var (a, b) = Frame(s);
        var d = p - s.Centre;
        double u = Vector3.Dot(d, a), v = Vector3.Dot(d, b), w = d.Z;
        var (lo, hi) = Span(s);
        if (u < lo - 1e-6 || u > hi + 1e-6) return false;
        if (!InForm(s, s.Length, s.Width, u, v, w)) return false;
        return !(HasHollow(s) && InForm(s, s.HollowLength, s.HollowWidth, u, v, w) && Math.Abs(u) < s.HollowLength * 0.5);
    }

    private static bool InForm(SolidSpec s, double len, double wid, double u, double v, double w)
    {
        double l2 = len * 0.5, w2 = wid * 0.5, h2 = s.Height * 0.5;
        const double tol = 1 + 1e-6;
        if (Math.Abs(u) > l2 * tol) return false;
        double su = u / l2, sv = v / w2, sw = w / h2;
        return s.Shape switch
        {
            SolidShape.Box when !s.Elliptic => Math.Abs(sv) <= tol && Math.Abs(sw) <= tol,
            SolidShape.Box => su * su + sv * sv <= tol && Math.Abs(sw) <= tol,
            SolidShape.Cylinder => sv * sv + sw * sw <= tol,
            SolidShape.Sphere => su * su + sv * sv + sw * sw <= tol,
            _ => BellInside(ProfileOf(s), (u + l2) / len, sv, sw),
        };
    }

    private static bool BellInside(IReadOnlyList<Vector2> p, double t, double sv, double sw)
    {
        for (int i = 0; i < p.Count - 1; i++)
        {
            if (t < p[i].X - 1e-9 || t > p[i + 1].X + 1e-9) continue;
            double r = WAt(p, i, Math.Clamp(t, p[i].X, p[i + 1].X));
            return sv * sv + sw * sw <= r * r * (1 + 1e-6);
        }
        return false;
    }

    /// <summary>
    /// Ray intervals inside the solid (span less hollow), as ray parameters, appended to <paramref name="result"/> sorted and
    /// clipped to [<paramref name="tMin"/>, <paramref name="tMax"/>]. <paramref name="dir"/> need not be normalised.
    /// </summary>
    public static void Intervals(SolidSpec s, Vector3 origin, Vector3 dir, float tMin, float tMax, List<(float T0, float T1)> result)
    {
        var (a, b) = Frame(s);
        var d0 = origin - s.Centre;
        var o = (U: (double)Vector3.Dot(d0, a), V: (double)Vector3.Dot(d0, b), W: (double)d0.Z);
        var d = (U: (double)Vector3.Dot(dir, a), V: (double)Vector3.Dot(dir, b), W: (double)dir.Z);
        var (lo, hi) = Span(s);
        var outer = new List<(double, double)>(2);
        FormIntervals(s, s.Length, s.Width, lo, hi, o, d, tMin, tMax, outer);
        if (outer.Count == 0) return;
        if (HasHollow(s))
        {
            var inner = new List<(double, double)>(2);
            FormIntervals(s, s.HollowLength, s.HollowWidth, Math.Max(lo, -s.HollowLength * 0.5), Math.Min(hi, s.HollowLength * 0.5), o, d, tMin, tMax, inner);
            outer = Subtract(outer, inner);
        }
        foreach (var (t0, t1) in outer) if (t1 > t0) result.Add(((float)t0, (float)t1));
    }

    private static void FormIntervals(SolidSpec s, double len, double wid, double uLo, double uHi,
        (double U, double V, double W) o, (double U, double V, double W) d, double tMin, double tMax, List<(double, double)> res)
    {
        double l2 = len * 0.5, w2 = wid * 0.5, h2 = s.Height * 0.5;
        uLo = Math.Max(uLo, -l2); uHi = Math.Min(uHi, l2);
        if (uHi <= uLo) return;
        double ta = tMin, tb = tMax;
        if (!Slab(o.U, d.U, uLo, uHi, ref ta, ref tb)) return;
        double pv = d.V / w2, qv = o.V / w2, pw = d.W / h2, qw = o.W / h2;
        switch (s.Shape)
        {
            case SolidShape.Box when !s.Elliptic:
                if (Slab(o.V, d.V, -w2, w2, ref ta, ref tb) && Slab(o.W, d.W, -h2, h2, ref ta, ref tb)) res.Add((ta, tb));
                return;
            case SolidShape.Box:
            {
                if (!Slab(o.W, d.W, -h2, h2, ref ta, ref tb)) return;
                double pu = d.U / l2, qu = o.U / l2;
                Quad(pu * pu + pv * pv, 2 * (pu * qu + pv * qv), qu * qu + qv * qv - 1, ta, tb, res);
                return;
            }
            case SolidShape.Cylinder:
                Quad(pv * pv + pw * pw, 2 * (pv * qv + pw * qw), qv * qv + qw * qw - 1, ta, tb, res);
                return;
            case SolidShape.Sphere:
            {
                double pu = d.U / l2, qu = o.U / l2;
                Quad(pu * pu + pv * pv + pw * pw, 2 * (pu * qu + pv * qv + pw * qw), qu * qu + qv * qv + qw * qw - 1, ta, tb, res);
                return;
            }
            default:
            {
                var prof = ProfileOf(s);
                var parts = new List<(double, double)>(4);
                for (int i = 0; i < prof.Count - 1; i++)
                {
                    double ui0 = -l2 + prof[i].X * len, ui1 = -l2 + prof[i + 1].X * len;
                    if (ui1 - ui0 <= Eps) continue;
                    double sa = ta, sb = tb;
                    if (!Slab(o.U, d.U, Math.Max(ui0, uLo), Math.Min(ui1, uHi), ref sa, ref sb)) continue;
                    double k = (prof[i + 1].Y - prof[i].Y) / (ui1 - ui0);
                    double r0 = prof[i].Y + k * (o.U - ui0), r1 = k * d.U;
                    Quad(pv * pv + pw * pw - r1 * r1, 2 * (pv * qv + pw * qw - r0 * r1), qv * qv + qw * qw - r0 * r0, sa, sb, parts);
                }
                res.AddRange(Merge(parts));
                return;
            }
        }
    }

    /// <summary>Clips [ta, tb] to the ray's part with lo ≤ o + d·t ≤ hi.</summary>
    private static bool Slab(double o, double d, double lo, double hi, ref double ta, ref double tb)
    {
        if (Math.Abs(d) < Eps)
        {
            if (o < lo || o > hi) return false;
            return ta <= tb;
        }
        double t1 = (lo - o) / d, t2 = (hi - o) / d;
        if (t1 > t2) (t1, t2) = (t2, t1);
        ta = Math.Max(ta, t1); tb = Math.Min(tb, t2);
        return ta <= tb;
    }

    /// <summary>The parts of [ta, tb] where A t² + B t + C ≤ 0.</summary>
    private static void Quad(double A, double B, double C, double ta, double tb, List<(double, double)> res)
    {
        if (tb < ta) return;
        if (Math.Abs(A) < 1e-14)
        {
            if (Math.Abs(B) < 1e-14) { if (C <= 0) res.Add((ta, tb)); return; }
            double r = -C / B;
            if (B > 0) { if (Math.Min(tb, r) > ta) res.Add((ta, Math.Min(tb, r))); }
            else if (tb > Math.Max(ta, r)) res.Add((Math.Max(ta, r), tb));
            return;
        }
        double disc = B * B - 4 * A * C;
        if (A > 0)
        {
            if (disc < 0) return;
            double sq = Math.Sqrt(disc), r1 = (-B - sq) / (2 * A), r2 = (-B + sq) / (2 * A);
            double a = Math.Max(ta, r1), b = Math.Min(tb, r2);
            if (b > a) res.Add((a, b));
        }
        else
        {
            if (disc < 0) { res.Add((ta, tb)); return; }
            double sq = Math.Sqrt(disc), r1 = (-B + sq) / (2 * A), r2 = (-B - sq) / (2 * A);
            if (r1 > r2) (r1, r2) = (r2, r1);
            if (Math.Min(tb, r1) > ta) res.Add((ta, Math.Min(tb, r1)));
            if (tb > Math.Max(ta, r2)) res.Add((Math.Max(ta, r2), tb));
        }
    }

    /// <summary>Sorted union of intervals (touching ones join).</summary>
    public static List<(double, double)> Merge(List<(double, double)> parts)
    {
        var res = new List<(double, double)>(parts.Count);
        if (parts.Count == 0) return res;
        parts.Sort((x, y) => x.Item1.CompareTo(y.Item1));
        var cur = parts[0];
        for (int i = 1; i < parts.Count; i++)
        {
            if (parts[i].Item1 <= cur.Item2 + 1e-7) cur.Item2 = Math.Max(cur.Item2, parts[i].Item2);
            else { res.Add(cur); cur = parts[i]; }
        }
        res.Add(cur);
        return res;
    }

    private static List<(double, double)> Subtract(List<(double, double)> a, List<(double, double)> b)
    {
        if (b.Count == 0) return a;
        b = Merge(b);
        var res = new List<(double, double)>();
        foreach (var (s0, s1) in a)
        {
            double cur = s0;
            foreach (var (h0, h1) in b)
            {
                if (h1 <= cur || h0 >= s1) continue;
                if (h0 > cur) res.Add((cur, h0));
                cur = Math.Max(cur, h1);
            }
            if (s1 > cur) res.Add((cur, s1));
        }
        return res;
    }

    /// <summary>Checks one solid; throws <see cref="ArgumentException"/> naming <paramref name="where"/> and the broken rule.</summary>
    /// <summary>
    /// Distance from <paramref name="p"/> to the solid (its span less its hollow), m: 0 inside. <paramref name="closest"/> is the
    /// solid's nearest point (<paramref name="p"/> itself when inside). Exact for every form: piecewise-constant sections (Box,
    /// Cylinder) are solved in closed form; for the others (elliptic Box, Sphere, Bell) the distance over the axis is minimised
    /// numerically (sampled, then golden-section refined to about 1e-6 of the length), with the section distance exact
    /// (rectangle, or ellipse by bisection).
    /// </summary>
    public static double Distance(SolidSpec s, Vector3 p, out Vector3 closest)
    {
        var (a, b) = Frame(s);
        var d = p - s.Centre;
        double pu = Vector3.Dot(d, a), pv = Vector3.Dot(d, b), pw = d.Z;
        var (lo, hi) = Span(s);
        double best = double.MaxValue, bu = lo, bv = 0, bw = 0;
        void Eval(double u)
        {
            u = Math.Clamp(u, lo, hi);
            var (dv, dw, d2) = SectionClosest(s, u, pv, pw);
            double du = pu - u, f = du * du + d2;
            if (f < best) { best = f; bu = u; bv = dv; bw = dw; }
        }
        double hl2 = HasHollow(s) ? s.HollowLength * 0.5 : 0;
        bool constant = s.Shape == SolidShape.Cylinder || (s.Shape == SolidShape.Box && !s.Elliptic);
        if (constant)
        {
            // The section only changes at the hollow's ends: the nearest u of each piece.
            Eval(pu);
            if (hl2 > 0)
            {
                const double e = 1e-7;
                foreach (double u in new[] { Math.Clamp(pu, -hl2 + e, hl2 - e), Math.Min(pu, -hl2 - e), Math.Max(pu, hl2 + e) })
                    if (u >= lo && u <= hi) Eval(u);
            }
        }
        else
        {
            var knots = new List<double>(48) { lo, hi, pu };
            const int N = 32;
            for (int i = 1; i < N; i++) knots.Add(lo + (hi - lo) * i / N);
            if (hl2 > 0) { knots.Add(-hl2 - 1e-7); knots.Add(-hl2 + 1e-7); knots.Add(hl2 - 1e-7); knots.Add(hl2 + 1e-7); }
            if (s.Shape == SolidShape.Bell)
            {
                foreach (var q in ProfileOf(s)) knots.Add(-s.Length * 0.5 + q.X * s.Length);
                if (hl2 > 0) foreach (var q in ProfileOf(s)) knots.Add(-hl2 + q.X * s.HollowLength);
            }
            knots.RemoveAll(u => u < lo || u > hi);
            knots.Sort();
            int bi = 0;
            for (int i = 0; i < knots.Count; i++)
            {
                double before = best;
                Eval(knots[i]);
                if (best < before) bi = i;
            }
            // Golden-section refine on each side of the best sample.
            foreach (var (x0, x1) in new[] { (knots[Math.Max(0, bi - 1)], knots[bi]), (knots[bi], knots[Math.Min(knots.Count - 1, bi + 1)]) })
            {
                double l = x0, r = x1;
                if (r - l <= 0) continue;
                const double g = 0.6180339887498949;
                double c1 = r - g * (r - l), c2 = l + g * (r - l);
                double f1 = F(c1), f2 = F(c2);
                for (int it = 0; it < 48 && r - l > 1e-7 * Math.Max(1, s.Length); it++)
                {
                    if (f1 <= f2) { r = c2; c2 = c1; f2 = f1; c1 = r - g * (r - l); f1 = F(c1); }
                    else { l = c1; c1 = c2; f1 = f2; c2 = l + g * (r - l); f2 = F(c2); }
                }
            }
            double F(double u)
            {
                u = Math.Clamp(u, lo, hi);
                var (dv, dw, d2) = SectionClosest(s, u, pv, pw);
                double f = (pu - u) * (pu - u) + d2;
                if (f < best) { best = f; bu = u; bv = dv; bw = dw; }
                return f;
            }
        }
        if (best <= 0) { closest = p; return 0; }
        closest = s.Centre + a * (float)bu + b * (float)bv + Vector3.UnitZ * (float)bw;
        return Math.Sqrt(best);
    }

    /// <summary>Distance from <paramref name="p"/> to the solid, m (0 inside); see <see cref="Distance(SolidSpec, Vector3, out Vector3)"/>.</summary>
    public static double Distance(SolidSpec s, Vector3 p) => Distance(s, p, out _);

    /// <summary>
    /// The section of the solid (span less hollow) at axial position <paramref name="u"/> in the (v, w) plane: the point of it nearest
    /// to (<paramref name="qv"/>, <paramref name="qw"/>) and the squared distance.
    /// </summary>
    private static (double V, double W, double D2) SectionClosest(SolidSpec s, double u, double qv, double qw)
    {
        var (rect, A, B) = SectionOf(s, s.Length, s.Width, u);
        bool hollow = HasHollow(s) && Math.Abs(u) < s.HollowLength * 0.5;
        double ha = 0, hb = 0;
        if (hollow) (_, ha, hb) = SectionOf(s, s.HollowLength, s.HollowWidth, u);
        if (rect)
        {
            // Rectangle |v| <= A, |w| <= B, less the full-height strip |v| < ha: two strips (or one rectangle).
            double cw = Math.Clamp(qw, -B, B);
            double cv;
            if (!hollow || ha <= 0) cv = Math.Clamp(qv, -A, A);
            else
            {
                double av = Math.Abs(qv), sg = qv < 0 ? -1 : 1;
                cv = sg * Math.Clamp(av, Math.Min(ha, A), A);
            }
            return (cv, cw, (qv - cv) * (qv - cv) + (qw - cw) * (qw - cw));
        }
        // Ellipse (A, B), less the hollow ellipse (ha, hb).
        bool inOuter = A > 0 && B > 0 && (qv / A) * (qv / A) + (qw / B) * (qw / B) <= 1;
        if (inOuter)
        {
            bool inHollow = hollow && ha > 0 && hb > 0 && (qv / ha) * (qv / ha) + (qw / hb) * (qw / hb) < 1;
            if (!inHollow) return (qv, qw, 0);
            var (hv, hw) = EllipseClosest(ha, hb, qv, qw);
            return (hv, hw, (qv - hv) * (qv - hv) + (qw - hw) * (qw - hw));
        }
        var (ov, ow) = EllipseClosest(A, B, qv, qw);
        return (ov, ow, (qv - ov) * (qv - ov) + (qw - ow) * (qw - ow));
    }

    /// <summary>The form's section at u: a rectangle (half-sizes) or an ellipse (semi-axes) in (v, w); zero size outside the form.</summary>
    private static (bool Rect, double A, double B) SectionOf(SolidSpec s, double len, double wid, double u)
    {
        double l2 = len * 0.5, w2 = wid * 0.5, h2 = s.Height * 0.5;
        if (Math.Abs(u) > l2) return (true, 0, 0);
        double su = u / l2;
        switch (s.Shape)
        {
            case SolidShape.Box when !s.Elliptic: return (true, w2, h2);
            case SolidShape.Box: return (true, w2 * Math.Sqrt(Math.Max(0, 1 - su * su)), h2);
            case SolidShape.Cylinder: return (false, w2, h2);
            case SolidShape.Sphere: { double k = Math.Sqrt(Math.Max(0, 1 - su * su)); return (false, w2 * k, h2 * k); }
            default:
            {
                var prof = ProfileOf(s);
                double t = Math.Clamp((u + l2) / len, 0, 1), r = 0;
                for (int i = 0; i < prof.Count - 1; i++)
                    if (t >= prof[i].X && t <= prof[i + 1].X) { r = WAt(prof, i, t); break; }
                return (false, w2 * r, h2 * r);
            }
        }
    }

    /// <summary>Nearest point on the boundary of the ellipse (v/e0)² + (w/e1)² = 1 to (y0, y1), from inside or outside (bisection).</summary>
    private static (double, double) EllipseClosest(double e0, double e1, double y0, double y1)
    {
        double s0 = y0 < 0 ? -1 : 1, s1 = y1 < 0 ? -1 : 1;
        y0 = Math.Abs(y0); y1 = Math.Abs(y1);
        if (e0 <= Eps && e1 <= Eps) return (0, 0);
        if (e1 <= Eps) return (s0 * Math.Min(y0, e0), 0);
        if (e0 <= Eps) return (0, s1 * Math.Min(y1, e1));
        bool swap = e1 > e0;
        if (swap) { (e0, e1) = (e1, e0); (y0, y1) = (y1, y0); }
        double x0, x1;
        if (y1 > 0)
        {
            if (y0 > 0)
            {
                double z0 = y0 / e0, z1 = y1 / e1, r0 = (e0 / e1) * (e0 / e1);
                double g = z0 * z0 + z1 * z1 - 1;
                if (Math.Abs(g) < 1e-14) { x0 = y0; x1 = y1; }
                else
                {
                    // Eberly: root of (r0·z0/(s + r0))² + (z1/(s + 1))² − 1, s in [z1 − 1, √((r0 z0)² + z1²) − 1].
                    double n0 = r0 * z0, sLo = z1 - 1, sHi = g < 0 ? 0 : Math.Sqrt(n0 * n0 + z1 * z1) - 1, sm = 0;
                    for (int i = 0; i < 100; i++)
                    {
                        sm = 0.5 * (sLo + sHi);
                        if (sm == sLo || sm == sHi) break;
                        double a = n0 / (sm + r0), c = z1 / (sm + 1), f = a * a + c * c - 1;
                        if (f > 0) sLo = sm; else if (f < 0) sHi = sm; else break;
                    }
                    x0 = r0 * y0 / (sm + r0); x1 = y1 / (sm + 1);
                }
            }
            else { x0 = 0; x1 = e1; }
        }
        else
        {
            double numer = e0 * y0, denom = e0 * e0 - e1 * e1;
            if (numer < denom) { double xd = numer / denom; x0 = e0 * xd; x1 = e1 * Math.Sqrt(Math.Max(0, 1 - xd * xd)); }
            else { x0 = e0; x1 = 0; }
        }
        if (swap) (x0, x1) = (x1, x0);
        return (s0 * x0, s1 * x1);
    }

    public static void Validate(SolidSpec s, string where)
    {
        static bool F(float x) => float.IsFinite(x);
        if (s == null) throw new ArgumentException($"{where}: solid is null.");
        if (!F(s.Centre.X) || !F(s.Centre.Y) || !F(s.Centre.Z)) throw new ArgumentException($"{where}: Centre must be finite.");
        if (!F(s.Axis.X) || !F(s.Axis.Y) || s.Axis.LengthSquared() < 1e-12f) throw new ArgumentException($"{where}: Axis must be a non-zero vector in the plan.");
        if (!(s.Length > 0) || !(s.Width > 0) || !(s.Height > 0) || !F(s.Length) || !F(s.Width) || !F(s.Height))
            throw new ArgumentException($"{where}: Length, Width and Height must be positive (got {s.Length} x {s.Width} x {s.Height}).");
        if (s.HollowLength < 0 || s.HollowWidth < 0 || (s.HollowLength > 0) != (s.HollowWidth > 0))
            throw new ArgumentException($"{where}: HollowLength and HollowWidth must both be 0 or both positive.");
        if (s.HollowLength >= s.Length || s.HollowWidth >= s.Width && s.HollowWidth > 0)
            throw new ArgumentException($"{where}: the hollow ({s.HollowLength} x {s.HollowWidth}) must be smaller than the solid ({s.Length} x {s.Width}).");
        if (!(s.SpanFrom >= 0) || !(s.SpanTo <= 1) || !(s.SpanFrom < s.SpanTo))
            throw new ArgumentException($"{where}: SpanFrom and SpanTo must satisfy 0 <= SpanFrom < SpanTo <= 1 (got {s.SpanFrom}..{s.SpanTo}).");
        if (s.Elliptic && s.Shape != SolidShape.Box) throw new ArgumentException($"{where}: Elliptic is for a Box only.");
        if ((s.ContentsMassKg != null || s.ContentsFill != null) && !s.IsContents)
            throw new ArgumentException($"{where}: ContentsMassKg and ContentsFill are for a contents block (IsContents) only.");
        if (s.ContentsMassKg != null && s.ContentsFill != null)
            throw new ArgumentException($"{where}: set ContentsMassKg or ContentsFill, not both.");
        if (s.ContentsMassKg is { } cm && !(cm >= 0f && F(cm)))
            throw new ArgumentException($"{where}: ContentsMassKg must be finite and >= 0 (got {cm}).");
        if (s.ContentsFill is { } cf && !(cf >= 0f && cf <= 1f))
            throw new ArgumentException($"{where}: ContentsFill must be 0..1 (got {cf}).");
        if (s.Profile != null)
        {
            if (s.Shape != SolidShape.Bell) throw new ArgumentException($"{where}: Profile is for a Bell only.");
            var p = s.Profile;
            if (p.Count < 2) throw new ArgumentException($"{where}: a Bell profile needs at least 2 points.");
            if (MathF.Abs(p[0].X) > 1e-6f || MathF.Abs(p[^1].X - 1f) > 1e-6f) throw new ArgumentException($"{where}: a Bell profile runs from t 0 to t 1.");
            for (int i = 0; i < p.Count; i++)
            {
                if (!F(p[i].X) || !F(p[i].Y) || p[i].Y < 0) throw new ArgumentException($"{where}: Bell profile point {i} must be finite with w >= 0.");
                if (i > 0 && !(p[i].X > p[i - 1].X)) throw new ArgumentException($"{where}: Bell profile t must be strictly ascending (point {i}).");
            }
        }
    }
}

/// <summary>Hull from <see cref="ShipSpec.Stations"/>: validation, section, volume.</summary>
internal static class StationHull
{
    public static void Validate(ShipSpec spec)
    {
        var st = spec.Stations!;
        if (st.Count < 2) throw new ArgumentException($"Ship '{spec.Id}': Stations needs at least 2 stations (got {st.Count}).", nameof(spec));
        for (int i = 0; i < st.Count; i++)
        {
            var s = st[i] ?? throw new ArgumentException($"Ship '{spec.Id}': station {i} is null.", nameof(spec));
            if (!float.IsFinite(s.X) || !float.IsFinite(s.YStarboard) || !float.IsFinite(s.YPort) || !float.IsFinite(s.ZHalf))
                throw new ArgumentException($"Ship '{spec.Id}': station {i} has a value that is not finite.", nameof(spec));
            if (i > 0 && !(s.X > st[i - 1].X))
                throw new ArgumentException($"Ship '{spec.Id}': station X must be strictly ascending, aft to fore (station {i} at {s.X} after {st[i - 1].X}).", nameof(spec));
            bool point = s.IsPoint;
            bool box = s.YPort > s.YStarboard && s.ZHalf > 0f;
            bool end = i == 0 || i == st.Count - 1;
            if (!box && !(point && end))
                throw new ArgumentException($"Ship '{spec.Id}': station {i} at X {s.X} needs YPort > YStarboard and ZHalf > 0 " +
                                            "(only the first and last station may be a point: width YPort − YStarboard and height 2·ZHalf both under " +
                                            $"{HullStationSpec.PointTolerance} m and not negative).", nameof(spec));
        }
    }

    public static HullSection Section(IReadOnlyList<HullStationSpec> st, float x)
    {
        if (x <= st[0].X) return Of(At(st, 0));
        if (x >= st[^1].X) return Of(At(st, st.Count - 1));
        int i = 0;
        while (i < st.Count - 2 && x > st[i + 1].X) i++;
        var a = At(st, i); var b = At(st, i + 1);
        float t = (x - a.X) / (b.X - a.X);
        float ys = a.YStarboard + (b.YStarboard - a.YStarboard) * t, yp = a.YPort + (b.YPort - a.YPort) * t, zh = a.ZHalf + (b.ZHalf - a.ZHalf) * t;
        return new HullSection((ys + yp) * 0.5f, (yp - ys) * 0.5f, 0f, zh);
    }

    /// <summary>Station i, with an end within <see cref="HullStationSpec.PointTolerance"/> of a point made an exact point (at its centre).</summary>
    private static HullStationSpec At(IReadOnlyList<HullStationSpec> st, int i)
    {
        var s = st[i];
        if ((i != 0 && i != st.Count - 1) || !s.IsPoint || (s.YPort == s.YStarboard && s.ZHalf == 0f)) return s;
        float yc = (s.YStarboard + s.YPort) * 0.5f;
        return s with { YStarboard = yc, YPort = yc, ZHalf = 0f };
    }

    private static HullSection Of(HullStationSpec s) => new((s.YStarboard + s.YPort) * 0.5f, (s.YPort - s.YStarboard) * 0.5f, 0f, s.ZHalf);

    /// <summary>Exact volume between x0 and x1 (the section area is quadratic between stations: Simpson per piece).</summary>
    public static double Volume(IReadOnlyList<HullStationSpec> st, float x0, float x1)
    {
        x0 = MathF.Max(x0, st[0].X); x1 = MathF.Min(x1, st[^1].X);
        if (x1 <= x0) return 0;
        var cuts = new List<float> { x0 };
        foreach (var s in st) if (s.X > x0 && s.X < x1) cuts.Add(s.X);
        cuts.Add(x1);
        double v = 0;
        for (int i = 0; i < cuts.Count - 1; i++)
        {
            float a = cuts[i], b = cuts[i + 1];
            v += (b - a) / 6.0 * (Section(st, a).Area + 4.0 * Section(st, 0.5f * (a + b)).Area + Section(st, b).Area);
        }
        return v;
    }
}

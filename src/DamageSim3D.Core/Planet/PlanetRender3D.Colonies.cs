using System.Globalization;

namespace DamageSim3D.Core.Planet;

/// <summary>
/// Colony markers for the 3D pictures: numbered pins coloured by damage in the cut-away, numbered dots on the globe and a
/// regional map beside it, and a key (one row per colony) in a strip under the picture. Only drawn when colonies are given;
/// the picture is then larger than without (the strip and, for the Earth, the map panel are added).
/// </summary>
public static partial class PlanetRender3D
{
    private static readonly (string Label, ColonyDamageLevel Level)[] LevelKey =
    [
        ("INTACT", ColonyDamageLevel.Intact), ("LIGHT DAMAGE", ColonyDamageLevel.Light),
        ("HEAVY DAMAGE", ColonyDamageLevel.Heavy), ("DESTROYED", ColonyDamageLevel.Destroyed),
    ];

    private static readonly (byte, byte, byte) PanelBg = (10, 12, 20);

    private static (byte, byte, byte) Colour(ColonyDamageLevel l) => ColonyDamageModel.LevelColour(l);

    private static string Upper(string s) => s.ToUpperInvariant();

    private static string Km(double m) => (m / 1000).ToString(m < 10_000 ? "F1" : "F0", CultureInfo.InvariantCulture);

    private static string Pct(double f) => (100 * f).ToString(f < 0.1 && f > 0 ? "F1" : "F0", CultureInfo.InvariantCulture);

    private static void Disc(PlanetImage.Panel p, double cx, double cy, double r, (byte, byte, byte) fill, int outline)
    {
        int x0 = (int)Math.Floor(cx - r - outline), x1 = (int)Math.Ceiling(cx + r + outline);
        int y0 = (int)Math.Floor(cy - r - outline), y1 = (int)Math.Ceiling(cy + r + outline);
        for (int y = y0; y <= y1; y++)
            for (int x = x0; x <= x1; x++)
            {
                double d = Math.Sqrt((x + 0.5 - cx) * (x + 0.5 - cx) + (y + 0.5 - cy) * (y + 0.5 - cy));
                if (d <= r) Put(p, x, y, fill);
                else if (d <= r + outline) Put(p, x, y, (0, 0, 0));
            }
    }

    private static void ThickLine(PlanetImage.Panel p, double x0, double y0, double x1, double y1, int thick, (byte, byte, byte) c)
    {
        for (int a = -thick / 2; a <= thick / 2; a++)
            for (int b = -thick / 2; b <= thick / 2; b++)
                Line(p, (int)x0 + a, (int)y0 + b, (int)x1 + a, (int)y1 + b, c);
    }

    /// <summary>A copy of <paramref name="src"/> at the top left of a larger panel filled with the panel background.</summary>
    private static PlanetImage.Panel Extend(PlanetImage.Panel src, int addRight, int addBottom)
    {
        var p = new PlanetImage.Panel(src.Width + addRight, src.Height + addBottom);
        for (int i = 0; i < p.Width * p.Height; i++) { p.Rgb[3 * i] = PanelBg.Item1; p.Rgb[3 * i + 1] = PanelBg.Item2; p.Rgb[3 * i + 2] = PanelBg.Item3; }
        for (int y = 0; y < src.Height; y++) Array.Copy(src.Rgb, y * src.Width * 3, p.Rgb, y * p.Width * 3, src.Width * 3);
        return p;
    }

    /// <summary>A label with a coloured disc holding the colony's number.</summary>
    private static void NumberDisc(PlanetImage.Panel p, double cx, double cy, int number, ColonyDamageLevel level, int s)
    {
        string t = number.ToString(CultureInfo.InvariantCulture);
        double r = (t.Length > 1 ? 8 : 6.5) * s;
        Disc(p, cx, cy, r, Colour(level), Math.Max(2, s));
        var ink = level == ColonyDamageLevel.Destroyed ? ((byte)255, (byte)255, (byte)255) : ((byte)0, (byte)0, (byte)0);
        DrawPlain(p, (int)Math.Round(cx - (t.Length * 6 - 1) * s / 2.0), (int)Math.Round(cy - 3.5 * s), t, s, ink);
    }

    /// <summary>Text without the drop shadow (for numbers inside discs).</summary>
    private static void DrawPlain(PlanetImage.Panel p, int x, int y, string s, int scale, (byte, byte, byte) c) => Text.Draw(p, x, y, s, scale, c, shadow: false);

    /// <summary>Height (px) of the key for <paramref name="rows"/> colonies.</summary>
    private static int KeyHeight(int rows, int s) => (rows + 2) * 11 * s + 14 * s;

    /// <summary>
    /// The key: the colour classes, a header and one aligned row per colony (number, name, distance, structures destroyed,
    /// people killed, main cause). <paramref name="inView"/> marks colonies not drawn in the picture.
    /// </summary>
    private static void ColonyKey(PlanetImage.Panel p, IReadOnlyList<ColonyDamageReport> reports, int s, int x, int y, Func<int, bool>? inView)
    {
        int line = 11 * s;
        int kx = x;
        int cy = y + 6 * s;
        Text.Draw(p, kx, cy, "COLONIES:", s, (220, 220, 230));
        kx += 11 * 6 * s;
        foreach (var (label, level) in LevelKey)
        {
            Disc(p, kx + 3.5 * s, cy + 3.5 * s, 4 * s, Colour(level), Math.Max(1, s / 2));
            Text.Draw(p, kx + 11 * s, cy, label, s, (235, 235, 235));
            kx += label.Length * 6 * s + 26 * s;
        }
        cy += line;
        int nameW = Math.Max(6, reports.Max(r => r.Name.Length));
        string Row(string no, string name, string km, string dest, string kill, string cas, string cause) =>
            $"{no,3} {name.PadRight(nameW)} {km,7} {dest,10} {kill,8} {cas,11} {cause}";
        Text.Draw(p, x, cy, Row("NO.", "NAME", "KM", "DESTROYED", "KILLED", "CASUALTIES", "MAIN CAUSE"), s, (170, 175, 190));
        cy += line;
        for (int i = 0; i < reports.Count; i++)
        {
            var r = reports[i];
            string cause = r.MainCause == DamageMechanism.None ? "-" : Upper(r.MainCause.ToString());
            string off = inView != null && !inView(i) ? "  (NOT IN VIEW)" : "";
            NumberDisc(p, x + 8 * s, cy + 3.5 * s, i + 1, r.Level, s);
            Text.Draw(p, x, cy, Row("", Upper(r.Name), Km(r.DistanceM), Pct(r.StructuresDestroyedFraction) + " PCT",
                Pct(r.CasualtyFraction) + " PCT", r.Casualties.ToString("N0", CultureInfo.InvariantCulture), cause + off), s, (235, 235, 235));
            cy += line;
        }
    }

    /// <summary>Pins in the cut-away: a footprint ring on the surface, a mast and a numbered head with the colony's name.</summary>
    private static PlanetImage.Panel DrawColonies(PlanetImage.Panel src, Scene sc, IReadOnlyList<ColonyDamageReport> reports, int s)
    {
        var sim = sc.Sim;
        double R = sim.Planet.R;
        var drawn = new bool[reports.Count];
        var p = Extend(src, 0, KeyHeight(reports.Count, s));
        // Farthest from the eye first, so nearer heads sit on top.
        var order = Enumerable.Range(0, reports.Count).OrderByDescending(i => DistanceToEye(sc, reports[i], R)).ThenBy(i => i).ToList();
        foreach (int i in order)
        {
            var r = reports[i];
            var (x, y, _) = ColonyGeometry.ToSimFrame(r.DistanceM, r.Exposure.BearingDeg, R);
            if (!sc.SurfaceAt(x, y, out double z)) continue;
            var col = Colour(r.Level);
            double foot = Math.Max(150, r.FootprintRadiusM);
            (double X, double Y)? prev = null;
            for (int k = 0; k <= 72; k++)
            {
                double a = k * 2 * Math.PI / 72, fx = x + foot * Math.Cos(a), fy = y + foot * Math.Sin(a);
                sc.SurfaceAt(fx, fy, out double fz);
                if (sc.Cam.Project(new V(fx, fy, fz + 20), out double qx, out double qy, out _))
                {
                    if (prev is var (px, py)) ThickLine(p, px, py, qx, qy, Math.Max(2, s), col);
                    prev = (qx, qy);
                }
                else prev = null;
            }
            const double mast = 2_500;
            if (!sc.Cam.Project(new V(x, y, z), out double bx, out double by, out _)) continue;
            if (!sc.Cam.Project(new V(x, y, z + mast), out double tx, out double ty, out _)) continue;
            ThickLine(p, bx, by, tx, ty, Math.Max(3, s + 1), (20, 20, 20));
            ThickLine(p, bx, by, tx, ty, Math.Max(1, s - 1), (240, 240, 240));
            NumberDisc(p, tx, ty, i + 1, r.Level, s);
            Text.Draw(p, (int)tx + 12 * s, (int)ty - 3 * s, Upper(r.Name), s, (255, 255, 255));
            drawn[i] = true;
        }
        ColonyKey(p, reports, s, 16, src.Height + 2 * s, i => drawn[i]);
        return p;
    }

    private static double DistanceToEye(Scene sc, ColonyDamageReport r, double R)
    {
        var (x, y, z) = ColonyGeometry.ToSimFrame(r.DistanceM, r.Exposure.BearingDeg, R);
        return (new V(x, y, z) - sc.Cam.Eye).Len();
    }

    /// <summary>Numbered dots on the globe (where clear of the impact marker), a regional map to the right and the key below.</summary>
    private static PlanetImage.Panel DrawColoniesOnEarth(PlanetImage.Panel src, PlanetImpactSim sim, Camera cam, IReadOnlyList<ColonyDamageReport> reports, int s)
    {
        double R = sim.Planet.R;
        int side = src.Height * 3 / 4;
        var p = Extend(src, side, KeyHeight(reports.Count, s));
        cam.Project(new V(sim.ImpX, sim.ImpY, sim.ImpZ), out double ix, out double iy, out _);
        for (int i = reports.Count - 1; i >= 0; i--)
        {
            var r = reports[i];
            var (x, y, z) = ColonyGeometry.ToSimFrame(r.DistanceM, r.Exposure.BearingDeg, R);
            var q = new V(x, y, z);
            if (V.Dot(q, cam.Eye - q) <= 0) continue; // far side of the globe
            if (!cam.Project(q, out double qx, out double qy, out _)) continue;
            if (Math.Sqrt((qx - ix) * (qx - ix) + (qy - iy) * (qy - iy)) < 12 * s) continue; // under the impact marker: see the map
            NumberDisc(p, qx, qy, i + 1, r.Level, s);
        }
        RegionalMap(p, sim, reports, s, src.Width, 0, side, src.Height);
        ColonyKey(p, reports, s, 16, src.Height + 2 * s, null);
        return p;
    }

    /// <summary>
    /// A north-up map of the colonies around the impact point in the box (x0, y0, size × height), distances on a log scale
    /// (1 km to beyond the farthest colony), with rings for the crater, the 6 psi blast (wall-bearing buildings destroyed),
    /// third-degree burns and shattered windows.
    /// </summary>
    private static void RegionalMap(PlanetImage.Panel p, PlanetImpactSim sim, IReadOnlyList<ColonyDamageReport> reports, int s, int x0, int y0, int size, int height)
    {
        var ctx = sim.ColonyContext();
        var radii = ctx.Effects.Radii();
        int ly = y0 + 14;
        Text.Draw(p, x0 + 8 * s, ly, "COLONIES AROUND THE IMPACT POINT", s, (235, 235, 240));
        ly += 11 * s;
        Text.Draw(p, x0 + 8 * s, ly, "NORTH UP, DISTANCE ON A LOG SCALE", s, (170, 175, 190));
        ly += 14 * s;
        var rings = new List<(double D, string Label, (byte, byte, byte) C)>
        {
            (ctx.CraterRadiusM, "CRATER", (255, 255, 255)),
            (radii.MediumStructuresDestroyedM, "6 PSI: BUILDINGS COLLAPSE", (110, 190, 255)),
            (radii.ThirdDegreeBurnsM, "THIRD-DEGREE BURNS", (255, 110, 200)),
            (radii.WindowsShatterM, "1 PSI: WINDOWS BREAK", (170, 160, 255)),
        };
        double dMin = 1_000, dMax = Math.Max(10_000, reports.Max(r => r.DistanceM) * 1.6);
        foreach (var (d, label, c) in rings)
        {
            if (!(d > 0) || d > dMax) continue;
            for (int k = 0; k < 7 * s; k++) for (int t = 0; t < Math.Max(2, s); t++) Put(p, x0 + 8 * s + k, ly + 3 * s + t, c);
            Text.Draw(p, x0 + 18 * s, ly, $"{label} ({Km(d)} KM)", s, c);
            ly += 10 * s;
        }
        double top = ly + 6 * s;
        double rad = Math.Min(size, y0 + height - top) / 2.0 - 10 * s;
        double cx = x0 + size / 2.0, cy = top + Math.Min(size, y0 + height - top) / 2.0;
        double Map(double d) => rad * Math.Log(1 + d / dMin) / Math.Log(1 + dMax / dMin);
        void Circle(double d, (byte, byte, byte) c, bool dashed, int thick)
        {
            double rr = Map(d);
            for (int k = 0; k < 1440; k++)
            {
                if (dashed && (k / 24) % 2 == 1) continue;
                double a = k * Math.PI / 720;
                for (int t = 0; t < thick; t++) Put(p, (int)(cx + (rr + t) * Math.Cos(a)), (int)(cy + (rr + t) * Math.Sin(a)), c);
            }
        }
        foreach (double km in new[] { 10.0, 100, 1_000, 10_000 })
        {
            if (km * 1000 > dMax) break;
            Circle(km * 1000, (80, 85, 100), true, 1);
            // Labels due south of the impact point, just inside their ring.
            string label = $"{km:N0} KM";
            Text.Draw(p, (int)cx - label.Length * 3 * s, (int)(cy + Map(km * 1000)) - 10 * s, label, s, (130, 135, 150));
        }
        foreach (var (d, _, c) in rings)
            if (d > 0 && d <= dMax) Circle(d, c, false, Math.Max(2, s));
        Text.Draw(p, (int)cx - 3 * s, (int)(cy - rad) - 12 * s, "N", s, (200, 200, 210));
        Disc(p, cx, cy, 3 * s, (255, 60, 50), 1);
        for (int i = reports.Count - 1; i >= 0; i--)
        {
            var r = reports[i];
            double b = r.Exposure.BearingDeg * Math.PI / 180, rr = Map(r.DistanceM);
            NumberDisc(p, cx + rr * Math.Sin(b), cy - rr * Math.Cos(b), i + 1, r.Level, s);
        }
    }
}

using System.Numerics;
using DamageSim3D.Core.Ballistics;
using DamageSim3D.Core.Model;
using ImGuiNET;

namespace DamageSim3D.Viewer;

public sealed class XRayOptions
{
    public bool ThicknessColours = true;
    public bool ShowBulkheads = true;
    public bool ShowCallouts = true;
    public bool ShowHullWire = true;
    public bool ShowAimPreview = true;
    public float HullAlpha = 0.10f;
    public float ModuleAlpha = 0.55f;
}

/// <summary>
/// X-ray hit-camera render of the ship and hit-cam replays, drawn with painter-sorted triangles into an ImGui draw
/// list (no GPU pipeline needed: SDL's 2D renderer draws ImGui's geometry).
/// </summary>
public sealed class XRayRenderer
{
    private readonly struct DrawTri(Vector2 a, Vector2 b, Vector2 c, float depth, uint col)
    {
        public readonly Vector2 A = a, B = b, C = c;
        public readonly float Depth = depth;
        public readonly uint Col = col;
    }

    private readonly List<DrawTri> _tris = new(4096);
    private ShipModel? _edgeShip;
    private readonly List<(Vector3, Vector3)> _featureEdges = new();

    public static uint Rgba(float r, float g, float b, float a) =>
        ((uint)(Math.Clamp(a, 0, 1) * 255) << 24) | ((uint)(Math.Clamp(b, 0, 1) * 255) << 16) |
        ((uint)(Math.Clamp(g, 0, 1) * 255) << 8) | (uint)(Math.Clamp(r, 0, 1) * 255);

    public static Vector3 CategoryColour(ComponentCategory c) => c switch
    {
        ComponentCategory.Reactor => new(0.30f, 0.80f, 1.00f),
        ComponentCategory.Engine => new(0.62f, 0.48f, 1.00f),
        ComponentCategory.FuelTank => new(0.25f, 0.80f, 0.35f),
        ComponentCategory.Magazine => new(0.95f, 0.30f, 0.80f),
        ComponentCategory.Bridge => new(0.30f, 0.55f, 1.00f),
        ComponentCategory.Sensor => new(0.45f, 0.92f, 0.90f),
        ComponentCategory.Weapon => new(0.82f, 0.82f, 0.82f),
        ComponentCategory.Cargo => new(0.62f, 0.45f, 0.28f),
        _ => new(0.50f, 0.55f, 0.62f),
    };

    /// <summary>Intact → category colour; damaged → yellow → orange → red with remaining HP; destroyed → dark red.</summary>
    public static Vector3 DamageColour(ComponentCategory c, float healthFrac, bool destroyed)
    {
        if (destroyed) return new Vector3(0.28f, 0.04f, 0.04f);
        if (healthFrac >= 0.999f) return CategoryColour(c);
        var yellow = new Vector3(1f, 0.9f, 0.1f);
        var orange = new Vector3(1f, 0.55f, 0.05f);
        var red = new Vector3(0.9f, 0.12f, 0.08f);
        return healthFrac > 0.5f ? Vector3.Lerp(orange, yellow, (healthFrac - 0.5f) * 2f) : Vector3.Lerp(red, orange, healthFrac * 2f);
    }

    private static Vector3 ThicknessColour(float rhaMm)
    {
        float t = Math.Clamp(rhaMm / 80f, 0f, 1f);
        // blue (thin) → green → yellow → red (thick)
        if (t < 0.33f) return Vector3.Lerp(new(0.2f, 0.4f, 1f), new(0.2f, 0.9f, 0.4f), t / 0.33f);
        if (t < 0.66f) return Vector3.Lerp(new(0.2f, 0.9f, 0.4f), new(1f, 0.9f, 0.2f), (t - 0.33f) / 0.33f);
        return Vector3.Lerp(new(1f, 0.9f, 0.2f), new(1f, 0.25f, 0.15f), (t - 0.66f) / 0.34f);
    }

    private void EnsureEdges(ShipModel ship)
    {
        if (ReferenceEquals(_edgeShip, ship)) return;
        _edgeShip = ship;
        _featureEdges.Clear();
        var faces = new Dictionary<(int, int), List<Vector3>>();
        var hullPlates = ship.Plates.Where(p => p.Kind == PlateKind.Hull).ToList();
        for (int i = 0; i < ship.HullIndices.Count; i++)
        {
            var (a, b, c) = ship.HullIndices[i];
            foreach (var (u, v) in new[] { (a, b), (b, c), (c, a) })
            {
                var key = u < v ? (u, v) : (v, u);
                if (!faces.TryGetValue(key, out var l)) faces[key] = l = new List<Vector3>();
                l.Add(hullPlates[i].Normal);
            }
        }
        foreach (var (key, normals) in faces)
            if (normals.Count != 2 || Vector3.Dot(normals[0], normals[1]) < 0.999f)
                _featureEdges.Add((ship.HullVertices[key.Item1], ship.HullVertices[key.Item2]));
    }

    public void Draw(ImDrawListPtr dl, OrbitCamera cam, ShipModel ship, ShipDamageState state, IReadOnlyList<HitReplay3D> replays,
        float playTime, float flashWindow, XRayOptions opt, ShotRequest? aimPreview)
    {
        EnsureEdges(ship);
        _tris.Clear();
        var eye = cam.Eye;

        // ---- displayed module HP at the current playback time (hits still in the future are not shown yet) ----
        int nm = ship.Modules.Count;
        Span<float> hp = nm <= 512 ? stackalloc float[nm] : new float[nm];
        Span<float> flash = nm <= 512 ? stackalloc float[nm] : new float[nm];
        for (int i = 0; i < nm; i++) { hp[i] = state.Hp[i]; flash[i] = 0f; }
        foreach (var r in replays)
        {
            for (int k = r.ModuleHits.Count - 1; k >= 0; k--)
            {
                var h = r.ModuleHits[k];
                if (h.Time > playTime) hp[h.ModuleIndex] = MathF.Max(hp[h.ModuleIndex], h.HpBefore);
                else if (playTime - h.Time < flashWindow) flash[h.ModuleIndex] = MathF.Max(flash[h.ModuleIndex], 1f - (playTime - h.Time) / flashWindow);
            }
        }

        // ---- hull plates ----
        foreach (var p in ship.Plates)
        {
            if (p.Kind == PlateKind.Bulkhead && !opt.ShowBulkheads) continue;
            if (!cam.Project(p.A, out var a, out float da) || !cam.Project(p.B, out var b, out float db) || !cam.Project(p.C, out var c, out float dc)) continue;
            bool front = Vector3.Dot(p.Normal, eye - p.Centroid) > 0f;
            Vector3 col = p.Kind == PlateKind.Bulkhead ? new Vector3(0.75f, 0.75f, 0.8f)
                : opt.ThicknessColours ? ThicknessColour(p.RhaThicknessMm) : new Vector3(0.55f, 0.65f, 0.78f);
            float alpha = p.Kind == PlateKind.Bulkhead ? opt.HullAlpha * 0.6f : front || p.Kind == PlateKind.Bulkhead ? opt.HullAlpha : opt.HullAlpha * 0.5f;
            if (p.Kind == PlateKind.Hull && state.PlateHits[p.Index] > 0) { col = Vector3.Lerp(col, new Vector3(1f, 0.3f, 0.1f), 0.5f); alpha = MathF.Max(alpha, 0.25f); }
            // simple lambert so facets read as 3D
            float shade = 0.65f + 0.35f * MathF.Abs(Vector3.Dot(p.Normal, Vector3.Normalize(new Vector3(0.3f, 0.4f, 0.85f))));
            _tris.Add(new DrawTri(a, b, c, (da + db + dc) / 3f, Rgba(col.X * shade, col.Y * shade, col.Z * shade, alpha)));
        }

        // ---- modules (camera-facing faces only) ----
        Span<Vector3> corners = stackalloc Vector3[8];
        Span<Vector2> sc = stackalloc Vector2[8];
        Span<float> sd = stackalloc float[8];
        for (int i = 0; i < nm; i++)
        {
            var m = ship.Modules[i];
            var bx = m.Box;
            bool ok = true;
            for (int k = 0; k < 8; k++)
            {
                corners[k] = new Vector3((k & 1) == 0 ? bx.Min.X : bx.Max.X, (k & 2) == 0 ? bx.Min.Y : bx.Max.Y, (k & 4) == 0 ? bx.Min.Z : bx.Max.Z);
                ok &= cam.Project(corners[k], out sc[k], out sd[k]);
            }
            if (!ok) continue;
            float frac = state.MaxHp[i] > 0 ? Math.Clamp(hp[i] / state.MaxHp[i], 0f, 1f) : 0f;
            var col = DamageColour(m.Category, frac, hp[i] <= 0f);
            if (flash[i] > 0f) col = Vector3.Lerp(col, new Vector3(1f, 1f, 0.75f), flash[i]);
            float alpha = hp[i] <= 0f ? 0.8f : opt.ModuleAlpha + (frac < 0.999f ? 0.15f : 0f);
            AddFace(corners, sc, sd, 0, 2, 6, 4, -Vector3.UnitX, eye, col, alpha);
            AddFace(corners, sc, sd, 1, 5, 7, 3, Vector3.UnitX, eye, col, alpha);
            AddFace(corners, sc, sd, 0, 4, 5, 1, -Vector3.UnitY, eye, col, alpha);
            AddFace(corners, sc, sd, 2, 3, 7, 6, Vector3.UnitY, eye, col, alpha);
            AddFace(corners, sc, sd, 0, 1, 3, 2, -Vector3.UnitZ, eye, col, alpha);
            AddFace(corners, sc, sd, 4, 6, 7, 5, Vector3.UnitZ, eye, col, alpha);
        }

        _tris.Sort((x, y) => y.Depth.CompareTo(x.Depth));
        foreach (var t in _tris) dl.AddTriangleFilled(t.A, t.B, t.C, t.Col);

        // ---- wireframes ----
        if (opt.ShowHullWire)
        {
            uint wc = Rgba(0.75f, 0.85f, 1f, 0.35f);
            foreach (var (a3, b3) in _featureEdges) Line(dl, cam, a3, b3, wc, 1f);
        }
        for (int i = 0; i < nm; i++)
        {
            var bx = ship.Modules[i].Box;
            var cc = DamageColour(ship.Modules[i].Category, state.MaxHp[i] > 0 ? hp[i] / state.MaxHp[i] : 0f, hp[i] <= 0f);
            uint ec = Rgba(cc.X, cc.Y, cc.Z, 0.9f);
            for (int k = 0; k < 8; k++)
                corners[k] = new Vector3((k & 1) == 0 ? bx.Min.X : bx.Max.X, (k & 2) == 0 ? bx.Min.Y : bx.Max.Y, (k & 4) == 0 ? bx.Min.Z : bx.Max.Z);
            ReadOnlySpan<(int, int)> edges = [(0, 1), (2, 3), (4, 5), (6, 7), (0, 2), (1, 3), (4, 6), (5, 7), (0, 4), (1, 5), (2, 6), (3, 7)];
            foreach (var (u, v) in edges) Line(dl, cam, corners[u], corners[v], ec, 1f);
        }

        // ---- aim preview ----
        if (opt.ShowAimPreview && aimPreview != null)
        {
            var dir = aimPreview.Direction;
            var from = aimPreview.AimPoint - dir * (ship.BoundingRadius + 15f);
            Line(dl, cam, from, aimPreview.AimPoint, Rgba(1f, 0.3f, 0.3f, 0.35f), 1.5f);
            if (cam.Project(aimPreview.AimPoint, out var ap, out _))
            {
                dl.AddCircle(ap, 7f, Rgba(1f, 0.3f, 0.3f, 0.9f), 16, 1.5f);
                dl.AddLine(ap - new Vector2(11, 0), ap + new Vector2(11, 0), Rgba(1f, 0.3f, 0.3f, 0.9f));
                dl.AddLine(ap - new Vector2(0, 11), ap + new Vector2(0, 11), Rgba(1f, 0.3f, 0.3f, 0.9f));
            }
        }

        // ---- replay ----
        _labels.Clear();
        foreach (var r in replays) DrawReplay(dl, cam, r, playTime, opt);
    }

    private void AddFace(ReadOnlySpan<Vector3> corners, ReadOnlySpan<Vector2> sc, ReadOnlySpan<float> sd, int i0, int i1, int i2, int i3,
        Vector3 n, Vector3 eye, Vector3 col, float alpha)
    {
        var fc = (corners[i0] + corners[i2]) * 0.5f;
        if (Vector3.Dot(n, eye - fc) <= 0f) return;
        float sh = 0.6f + 0.4f * MathF.Abs(Vector3.Dot(n, Vector3.Normalize(new Vector3(0.3f, 0.4f, 0.85f))));
        uint c = Rgba(col.X * sh, col.Y * sh, col.Z * sh, alpha);
        float d = (sd[i0] + sd[i1] + sd[i2] + sd[i3]) * 0.25f;
        _tris.Add(new DrawTri(sc[i0], sc[i1], sc[i2], d, c));
        _tris.Add(new DrawTri(sc[i0], sc[i2], sc[i3], d, c));
    }

    private static void Line(ImDrawListPtr dl, OrbitCamera cam, Vector3 a, Vector3 b, uint col, float w)
    {
        if (cam.Project(a, out var sa, out _) && cam.Project(b, out var sb, out _)) dl.AddLine(sa, sb, col, w);
    }

    private static (uint Col, float Width) SegmentStyle(SegmentKind k) => k switch
    {
        SegmentKind.Shell => (Rgba(1f, 0.95f, 0.6f, 1f), 3f),
        SegmentKind.Ricochet => (Rgba(0.3f, 0.95f, 1f, 1f), 2.5f),
        SegmentKind.Spall => (Rgba(1f, 0.6f, 0.15f, 0.9f), 1.4f),
        SegmentKind.BurstFragment => (Rgba(1f, 0.3f, 0.1f, 0.85f), 1.3f),
        SegmentKind.HeatJet => (Rgba(0.6f, 0.85f, 1f, 1f), 4f),
        SegmentKind.HeshSpall => (Rgba(1f, 0.45f, 0.6f, 0.9f), 1.4f),
        SegmentKind.HeFragment => (Rgba(1f, 0.8f, 0.3f, 0.7f), 1.2f),
        SegmentKind.DebrisCloud => (Rgba(0.85f, 0.5f, 1f, 0.85f), 1.3f),
        _ => (Rgba(1f, 0.15f, 0.05f, 0.9f), 2f),
    };

    private readonly List<Vector2> _labels = new();

    private void DrawReplay(ImDrawListPtr dl, OrbitCamera cam, HitReplay3D r, float t, XRayOptions opt)
    {
        foreach (var s in r.Segments)
        {
            if (s.T0 > t) continue;
            float f = s.T1 > s.T0 ? Math.Clamp((t - s.T0) / (s.T1 - s.T0), 0f, 1f) : 1f;
            var end = Vector3.Lerp(s.Start, s.End, f);
            var (col, w) = SegmentStyle(s.Kind);
            Line(dl, cam, s.Start, end, col, w);
            if (f < 1f && cam.Project(end, out var hp, out _))
                dl.AddCircleFilled(hp, s.Kind is SegmentKind.Shell or SegmentKind.Ricochet ? 4f : 2f, Rgba(1f, 1f, 0.9f, 1f));
        }
        float dur = MathF.Max(r.Duration, 1e-4f);
        foreach (var e in r.Events)
        {
            if (e.Time > t || !cam.Project(e.Position, out var p, out _)) continue;
            float age = (t - e.Time) / dur;
            if (age < 0.12f)
            {
                float k = age / 0.12f;
                float rad = e.Kind is EventKind.AmmoDetonation or EventKind.ApheBurst or EventKind.HeBlast ? 10f + 40f * k : 6f + 18f * k;
                dl.AddCircleFilled(p, rad, Rgba(1f, 0.85f, 0.4f, 0.7f * (1f - k)), 24);
            }
            dl.AddCircleFilled(p, 3f, EventColour(e));
            if (opt.ShowCallouts)
            {
                string label = Callout(e);
                if (label.Length > 0)
                {
                    var tp = p + new Vector2(8, -16);
                    // Stack callouts that would land on top of each other.
                    for (int guard = 0; guard < 12 && _labels.Exists(l => MathF.Abs(l.Y - tp.Y) < 14f && MathF.Abs(l.X - tp.X) < 120f); guard++) tp.Y += 15f;
                    _labels.Add(tp);
                    dl.AddText(tp + new Vector2(1, 1), Rgba(0, 0, 0, 0.9f), label);
                    dl.AddText(tp, EventColour(e), label);
                }
            }
        }
    }

    private static uint EventColour(ReplayEvent e) => e.Kind switch
    {
        EventKind.Perforation or EventKind.Exit => Rgba(0.4f, 1f, 0.4f, 1f),
        EventKind.Ricochet => Rgba(0.3f, 0.95f, 1f, 1f),
        EventKind.NonPenetration or EventKind.Shatter => Rgba(1f, 0.35f, 0.3f, 1f),
        EventKind.AmmoDetonation or EventKind.ReactorBreach => Rgba(1f, 0.2f, 0.1f, 1f),
        EventKind.FuelFire => Rgba(1f, 0.55f, 0.1f, 1f),
        EventKind.DebrisCloud => Rgba(0.85f, 0.5f, 1f, 1f),
        _ => Rgba(1f, 0.9f, 0.5f, 1f),
    };

    public static string Callout(ReplayEvent e) => e.Kind switch
    {
        EventKind.Perforation => $"PEN {e.EffectiveMm:F0}mm @{e.AngleDeg:F0}°",
        EventKind.Exit => "EXIT",
        EventKind.Ricochet => $"RICOCHET @{e.AngleDeg:F0}°",
        EventKind.NonPenetration => $"NO PEN {e.EffectiveMm:F0} > {e.PenetrationMm:F0}mm",
        EventKind.Shatter => "SHATTERED",
        EventKind.FuseArmed => "FUSE ARMED",
        EventKind.ApheBurst => "APHE BURST",
        EventKind.HeatJet => $"JET {e.PenetrationMm:F0}mm",
        EventKind.HeshSpall => e.Penetrated ? "HESH SCAB SPALL" : "HESH DEFEATED",
        EventKind.HeBlast => e.Penetrated ? "HE BREACH" : "HE BLAST",
        EventKind.AmmoDetonation => "AMMO RACK DETONATION!",
        EventKind.FuelFire => "FIRE",
        EventKind.FuelLeak => "FUEL LEAK",
        EventKind.ReactorBreach => "REACTOR BREACH",
        EventKind.ShellStopped => "STOPPED",
        EventKind.DebrisCloud => $"DEBRIS CLOUD {e.VelocityBefore / 1000f:F1} km/s",
        EventKind.PlateFractured => "PLATE CRACKED",
        _ => "",
    };
}

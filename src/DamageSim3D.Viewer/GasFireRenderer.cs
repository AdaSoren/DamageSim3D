using System.Numerics;
using DamageSim3D.Core.GasFire;
using ImGuiNET;

namespace DamageSim3D.Viewer;

public sealed class GasFireViewOptions
{
    public bool ShowGasCells = true;
    public bool ShowFire = true;
    public bool ShowPlumes = true;
    public bool ShowCoarseVents = true;
    public bool ShowPressureLabels = true;
    /// <summary>Also draw quiet fine cells (pressure ~ambient, no flow); off keeps the view readable.</summary>
    public bool ShowQuietCells;
    public float CellAlpha = 0.35f;
}

/// <summary>
/// Draws the adaptive gas / fire state into the X-ray view: fine cells as translucent, depth-sorted discs (blue = low
/// pressure, cyan = cabin pressure, white = over-pressure, brightness = flow speed), burning cells orange/yellow, fuel
/// spray green-yellow, vent plumes as cones of discs, slow coarse leaks as line fans, and pressure labels per block.
/// The round discs are display-only smoothing of the cubic blocks.
/// </summary>
public sealed class GasFireRenderer
{
    private readonly struct Disc(Vector2 p, float r, float depth, uint col, bool glow)
    {
        public readonly Vector2 P = p;
        public readonly float R = r, Depth = depth;
        public readonly uint Col = col;
        public readonly bool Glow = glow;
    }

    private readonly List<Disc> _discs = new(8192);

    private static float PixelRadius(OrbitCamera cam, Vector3 at, float worldRadius, Vector2 sp)
    {
        if (!cam.Project(at + cam.Right * worldRadius, out var e, out _)) return 2f;
        return MathF.Max(1.5f, Vector2.Distance(e, sp));
    }

    private static Vector3 PressureColour(double p, double p0)
    {
        float t = (float)Math.Clamp(p / Math.Max(p0, 1), 0, 2);
        var low = new Vector3(0.15f, 0.25f, 0.9f);
        var amb = new Vector3(0.2f, 0.85f, 1f);
        var high = new Vector3(1f, 1f, 1f);
        return t < 1f ? Vector3.Lerp(low, amb, t) : Vector3.Lerp(amb, high, t - 1f);
    }

    public void Draw(ImDrawListPtr dl, OrbitCamera cam, GasFireSim gas, GasFireViewOptions opt)
    {
        _discs.Clear();
        var cfg = gas.Config;
        float h = cfg.CellSize;
        double p0 = cfg.CabinPressure;

        // ---- fine cells
        foreach (var b in gas.Blocks)
        {
            var p = b.Patch;
            if (p == null) continue;
            double vc = b.CellGasVolume;
            foreach (ref readonly var c in p.CellSpan)
            {
                bool burning = c.Burning || c.Kernel > 0f;
                bool hot = c.T > 450;
                double pc = GasUnits.ToKg(c.Gas) * GasUnits.R * c.T / vc;
                bool interesting = burning || hot || c.Speed > 2f || Math.Abs(pc - b.InitialPressure) > 0.03 * p0 || c.Fuel > 0;
                if (!opt.ShowQuietCells && !interesting) continue;
                if (!cam.Project(c.Center, out var sp, out float depth)) continue;
                float r = PixelRadius(cam, c.Center, h * 0.55f, sp);
                if (burning && opt.ShowFire)
                {
                    float k = Math.Clamp(c.BurnRate / (float)cfg.MaxCellBurnRate, 0.2f, 1f);
                    var col = Vector3.Lerp(new Vector3(1f, 0.35f, 0.05f), new Vector3(1f, 0.92f, 0.35f), k);
                    _discs.Add(new Disc(sp, r * 1.1f, depth, XRayRenderer.Rgba(col.X, col.Y, col.Z, 0.55f + 0.35f * k), true));
                }
                else if (hot && opt.ShowFire)
                {
                    float k = (float)Math.Clamp((c.T - 450) / 1200, 0, 1);
                    _discs.Add(new Disc(sp, r, depth, XRayRenderer.Rgba(0.9f, 0.2f + 0.3f * k, 0.05f, 0.18f + 0.35f * k), false));
                }
                else if (opt.ShowGasCells)
                {
                    var col = PressureColour(pc, p0);
                    float sp01 = Math.Clamp(c.Speed / 100f, 0f, 1f);
                    col = Vector3.Lerp(col, Vector3.One, sp01 * 0.5f);
                    float a = opt.CellAlpha * (0.35f + 0.65f * MathF.Max(sp01, (float)Math.Clamp(Math.Abs(pc / p0 - 1) * 4, 0, 1)));
                    if (c.Fuel > GasUnits.ToUnits(0.005)) col = Vector3.Lerp(col, new Vector3(0.7f, 0.9f, 0.2f), 0.6f);
                    _discs.Add(new Disc(sp, r, depth, XRayRenderer.Rgba(col.X, col.Y, col.Z, a), false));
                }
            }
        }

        // ---- plumes
        if (opt.ShowPlumes)
        {
            foreach (var hole in gas.Holes)
            {
                var pl = hole.Plume;
                if (pl == null) continue;
                long peak = 1;
                for (int r = 0; r < pl.RayDirs.Length; r++)
                for (int s = 0; s < pl.Slices; s++) peak = Math.Max(peak, pl.CellGas(r, s) + pl.CellFuel(r, s));
                for (int r = 0; r < pl.RayDirs.Length; r++)
                for (int s = 0; s < pl.Slices; s++)
                {
                    long g = pl.CellGas(r, s), f = pl.CellFuel(r, s);
                    if (g + f == 0) continue;
                    var pos = pl.CellPosition(r, s);
                    if (!cam.Project(pos, out var sp, out float depth)) continue;
                    float rad = PixelRadius(cam, pos, pl.CellRadius(s) + h * 0.25f, sp);
                    float m = MathF.Sqrt((float)(g + f) / peak);
                    var col = f > g ? new Vector3(0.85f, 0.95f, 0.3f) : pl.IntoVacuum ? new Vector3(0.75f, 0.95f, 1f) : new Vector3(0.5f, 0.9f, 1f);
                    if (pl.CellTemperature(r, s) > 600) col = Vector3.Lerp(col, new Vector3(1f, 0.5f, 0.15f), 0.6f);
                    _discs.Add(new Disc(sp, rad, depth, XRayRenderer.Rgba(col.X, col.Y, col.Z, 0.12f + 0.45f * m * (1f - 0.06f * s)), false));
                }
            }
        }

        _discs.Sort((a, b) => b.Depth.CompareTo(a.Depth));
        foreach (var d in _discs)
        {
            if (d.Glow) dl.AddCircleFilled(d.P, d.R * 1.8f, d.Col & 0x30FFFFFFu, 10);
            dl.AddCircleFilled(d.P, d.R, d.Col, 8);
        }

        // ---- slow (coarse) leaks: a fan of lines out of the hole
        if (opt.ShowCoarseVents)
        {
            foreach (var hole in gas.Holes)
            {
                if (hole.Plume != null || !hole.Active) continue;
                double flow = Math.Abs(hole.MassFlow) + hole.FuelFlow;
                if (flow < 0.005) continue;
                var axis = hole.Normal * (hole.MassFlow >= 0 ? 1f : -1f);
                float len = Math.Clamp(0.4f + 0.5f * MathF.Log10(1f + (float)flow * 20f), 0.3f, 2.5f);
                var helper = MathF.Abs(axis.Z) < 0.9f ? Vector3.UnitZ : Vector3.UnitX;
                var u = Vector3.Normalize(Vector3.Cross(axis, helper));
                var w = Vector3.Cross(axis, u);
                uint col = hole.FuelFlow > Math.Abs(hole.MassFlow) ? XRayRenderer.Rgba(0.85f, 0.95f, 0.3f, 0.6f) : XRayRenderer.Rgba(0.6f, 0.9f, 1f, 0.6f);
                for (int k = 0; k < 6; k++)
                {
                    float phi = k * MathF.PI / 3f;
                    var d = Vector3.Normalize(axis + (u * MathF.Cos(phi) + w * MathF.Sin(phi)) * 0.35f);
                    if (cam.Project(hole.Position, out var a, out _) && cam.Project(hole.Position + d * len, out var bpt, out _))
                        dl.AddLine(a, bpt, col, 1.2f);
                }
            }
        }

        // ---- pressure labels on touched blocks
        if (opt.ShowPressureLabels)
        {
            foreach (var b in gas.Blocks)
            {
                if (Math.Abs(b.Pressure - b.InitialPressure) < 500 && b.Patch == null) continue;
                var c = b.Box.Center;
                if (b.Kind == BlockKind.Space) c = new Vector3(c.X, 0f, gas.Ship.Bounds.Max.Z + 0.6f);
                if (!cam.Project(c, out var sp, out _)) continue;
                var pc = PressureColour(b.Pressure, p0);
                string label = $"{b.Name}: {b.Pressure / 1000:F0} kPa";
                dl.AddText(sp + new Vector2(1, 1), XRayRenderer.Rgba(0, 0, 0, 0.9f), label);
                dl.AddText(sp, XRayRenderer.Rgba(pc.X, pc.Y, pc.Z, 1f), label);
            }
        }
    }
}

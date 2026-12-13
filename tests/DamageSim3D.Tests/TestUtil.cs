using System.Numerics;
using DamageSim3D.Core.Ballistics;
using DamageSim3D.Core.Model;

namespace DamageSim3D.Tests;

internal static class TestUtil
{
    private static readonly Dictionary<string, ShipModel> Cache = new();

    public static ShipModel Ship(string id)
    {
        lock (Cache)
        {
            if (!Cache.TryGetValue(id, out var m))
            {
                var spec = ShipPresets.All.First(s => s.Id == id);
                Cache[id] = m = ShipLayout3DBuilder.Build(spec);
            }
            return m;
        }
    }

    public static IEnumerable<object[]> PresetIds() => ShipPresets.All.Select(s => new object[] { s.Id });

    public static HitReplay3D Fire(ShipModel ship, ProjectileSpec p, float az, float el, Vector3 aim, ulong seed = 1, ShipDamageState? state = null)
    {
        state ??= new ShipDamageState(ship);
        return new BallisticSolver3D().Fire(ship, state, new ShotRequest(p, az, el, aim, seed));
    }

    /// <summary>Half-beam of the full-width hull section.</summary>
    public static float HalfBeam(ShipModel s) => s.Spec.BeamM * 0.5f;

    /// <summary>Ray-parity point-in-mesh test against the hull triangles.</summary>
    public static bool InsideHull(ShipModel ship, Vector3 p)
    {
        var dir = Vector3.Normalize(new Vector3(0.1234f, 0.4567f, 0.8811f));
        int crossings = 0;
        foreach (var (a, b, c) in ship.HullIndices)
        {
            if (RayTri(p, dir, ship.HullVertices[a], ship.HullVertices[b], ship.HullVertices[c])) crossings++;
        }
        return (crossings & 1) == 1;
    }

    private static bool RayTri(Vector3 o, Vector3 d, Vector3 a, Vector3 b, Vector3 c)
    {
        var e1 = b - a; var e2 = c - a;
        var p = Vector3.Cross(d, e2);
        float det = Vector3.Dot(e1, p);
        if (MathF.Abs(det) < 1e-12f) return false;
        float inv = 1f / det;
        var s = o - a;
        float u = Vector3.Dot(s, p) * inv;
        if (u < 0 || u > 1) return false;
        var q = Vector3.Cross(s, e1);
        float v = Vector3.Dot(d, q) * inv;
        if (v < 0 || u + v > 1) return false;
        return Vector3.Dot(e2, q) * inv > 1e-6f;
    }
}

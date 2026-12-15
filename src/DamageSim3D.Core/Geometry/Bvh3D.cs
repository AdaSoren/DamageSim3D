using System.Numerics;
using DamageSim3D.Core.Model;

namespace DamageSim3D.Core.Geometry;

public enum HitKind : byte
{
    Plate,
    Module,
}

/// <summary>One ray intersection. For plates TExit == T; for modules [T, TExit] is the path inside the box.</summary>
public readonly record struct RayHit(float T, float TExit, HitKind Kind, int Index);

/// <summary>
/// Bounding volume hierarchy over hull/bulkhead triangles and module boxes. Flat node array, median split on the
/// widest centroid axis, small leaves. Queries allocate nothing (caller passes the result list).
/// </summary>
public sealed class Bvh3D
{
    private struct Node
    {
        public Vector3 Min, Max;
        public int Start;   // leaf: first primitive; inner: left child (right = Start + 1 is NOT assumed; see Right)
        public int Right;   // inner: right child index; leaf: -1
        public int Count;   // leaf: primitive count; inner: 0
    }

    private readonly Node[] _nodes;
    private readonly int[] _primKind;  // 0 plate, 1 module
    private readonly int[] _primIndex;
    private readonly Vector3[] _triA, _triE1, _triE2;
    private readonly Aabb[] _boxes;
    private readonly int _nodeCount;
    // Placed modules (with solids): exact ray intervals instead of the box; null when there are none.
    private Module?[]? _solidModules;
    [ThreadStatic] private static List<(float, float)>? _intervals;

    public int NodeCount => _nodeCount;
    public int PrimitiveCount => _primKind.Length;
    public int Depth { get; }

    private Bvh3D(Node[] nodes, int nodeCount, int[] kind, int[] index, Vector3[] a, Vector3[] e1, Vector3[] e2, Aabb[] boxes, int depth)
    {
        _nodes = nodes; _nodeCount = nodeCount; _primKind = kind; _primIndex = index;
        _triA = a; _triE1 = e1; _triE2 = e2; _boxes = boxes; Depth = depth;
    }

    public static Bvh3D Build(IReadOnlyList<Plate> plates, IReadOnlyList<Module> modules)
    {
        int n = plates.Count + modules.Count;
        var bounds = new Aabb[n];
        var centroids = new Vector3[n];
        var kind = new int[n];
        var index = new int[n];
        var triA = new Vector3[plates.Count];
        var triE1 = new Vector3[plates.Count];
        var triE2 = new Vector3[plates.Count];
        var boxes = new Aabb[modules.Count];
        for (int i = 0; i < plates.Count; i++)
        {
            var p = plates[i];
            triA[i] = p.A; triE1[i] = p.B - p.A; triE2[i] = p.C - p.A;
            var b = p.Bounds;
            // Pad flat boxes so axis-aligned triangles still have volume for the slab test.
            bounds[i] = new Aabb(b.Min - new Vector3(1e-4f), b.Max + new Vector3(1e-4f));
            centroids[i] = p.Centroid; kind[i] = 0; index[i] = i;
        }
        for (int j = 0; j < modules.Count; j++)
        {
            int i = plates.Count + j;
            boxes[j] = modules[j].Box;
            bounds[i] = modules[j].Box; centroids[i] = modules[j].Box.Center; kind[i] = 1; index[i] = j;
        }

        var order = new int[n];
        for (int i = 0; i < n; i++) order[i] = i;
        var nodes = new Node[Math.Max(1, 2 * n)];
        int count = 0, maxDepth = 0;
        BuildRec(0, n, 0);

        var k2 = new int[n];
        var i2 = new int[n];
        for (int i = 0; i < n; i++) { k2[i] = kind[order[i]]; i2[i] = index[order[i]]; }
        var bvh = new Bvh3D(nodes, count, k2, i2, triA, triE1, triE2, boxes, maxDepth);
        if (modules.Any(m => m.Solids is { Count: > 0 }))
            bvh._solidModules = modules.Select(m => m.Solids is { Count: > 0 } ? m : null).ToArray();
        return bvh;

        int BuildRec(int start, int end, int depth)
        {
            maxDepth = Math.Max(maxDepth, depth);
            int me = count++;
            var bb = Aabb.Empty;
            var cb = Aabb.Empty;
            for (int i = start; i < end; i++) { bb = bb.Union(bounds[order[i]]); cb = cb.Union(centroids[order[i]]); }
            nodes[me].Min = bb.Min; nodes[me].Max = bb.Max;
            int cnt = end - start;
            if (cnt <= 4)
            {
                nodes[me].Start = start; nodes[me].Count = cnt; nodes[me].Right = -1;
                return me;
            }
            var ext = cb.Size;
            int axis = ext.X >= ext.Y && ext.X >= ext.Z ? 0 : ext.Y >= ext.Z ? 1 : 2;
            // Stable sort by centroid on the axis (ties broken by primitive id → deterministic).
            Array.Sort(order, start, cnt, Comparer<int>.Create((a, b) =>
            {
                float ca = Comp(centroids[a], axis), cbv = Comp(centroids[b], axis);
                int c = ca.CompareTo(cbv);
                return c != 0 ? c : a.CompareTo(b);
            }));
            int mid = start + cnt / 2;
            int left = BuildRec(start, mid, depth + 1);
            int right = BuildRec(mid, end, depth + 1);
            nodes[me].Start = left; nodes[me].Right = right; nodes[me].Count = 0;
            return me;
        }
    }

    private static float Comp(Vector3 v, int axis) => axis == 0 ? v.X : axis == 1 ? v.Y : v.Z;

    private static bool NodeHit(in Node n, Vector3 o, Vector3 inv, float tMax, out float tNear)
    {
        var t1 = (n.Min - o) * inv;
        var t2 = (n.Max - o) * inv;
        var mn = Vector3.Min(t1, t2);
        var mx = Vector3.Max(t1, t2);
        tNear = MathF.Max(MathF.Max(mn.X, mn.Y), MathF.Max(mn.Z, 0f));
        float tFar = MathF.Min(MathF.Min(mx.X, mx.Y), MathF.Min(mx.Z, tMax));
        return tNear <= tFar;
    }

    /// <summary>Möller–Trumbore, double-sided.</summary>
    private bool TriHit(int tri, Vector3 o, Vector3 d, float tMin, float tMax, out float t)
    {
        t = 0;
        var e1 = _triE1[tri]; var e2 = _triE2[tri];
        var p = Vector3.Cross(d, e2);
        float det = Vector3.Dot(e1, p);
        if (MathF.Abs(det) < 1e-12f) return false;
        float inv = 1f / det;
        var s = o - _triA[tri];
        float u = Vector3.Dot(s, p) * inv;
        if (u < 0f || u > 1f) return false;
        var q = Vector3.Cross(s, e1);
        float v = Vector3.Dot(d, q) * inv;
        if (v < 0f || u + v > 1f) return false;
        t = Vector3.Dot(e2, q) * inv;
        return t > tMin && t <= tMax;
    }

    private static Vector3 Inverse(Vector3 d) => new(
        1f / (MathF.Abs(d.X) < 1e-12f ? 1e-12f : d.X),
        1f / (MathF.Abs(d.Y) < 1e-12f ? 1e-12f : d.Y),
        1f / (MathF.Abs(d.Z) < 1e-12f ? 1e-12f : d.Z));

    /// <summary>
    /// Every plate and module crossed by the ray within (tMin, tMax], sorted by entry distance (ties: plates first,
    /// then index). <paramref name="dir"/> must be normalised.
    /// </summary>
    public void RaycastAll(Vector3 origin, Vector3 dir, float tMin, float tMax, List<RayHit> results, bool includeModules = true)
    {
        results.Clear();
        var inv = Inverse(dir);
        Span<int> stack = stackalloc int[64];
        int sp = 0;
        stack[sp++] = 0;
        while (sp > 0)
        {
            ref readonly var node = ref _nodes[stack[--sp]];
            if (!NodeHit(node, origin, inv, tMax, out _)) continue;
            if (node.Count > 0)
            {
                for (int i = node.Start; i < node.Start + node.Count; i++)
                {
                    int idx = _primIndex[i];
                    if (_primKind[i] == 0)
                    {
                        if (TriHit(idx, origin, dir, tMin, tMax, out float t))
                            results.Add(new RayHit(t, t, HitKind.Plate, idx));
                    }
                    else if (includeModules && _boxes[idx].Intersect(origin, inv, tMax, out float te, out float tx) && tx > tMin)
                    {
                        if (_solidModules?[idx] is { } placed)
                        {
                            // A placed module: one hit per stretch of the ray inside its solids (a hollow wall gives two).
                            var iv = _intervals ??= new List<(float, float)>();
                            if (placed.RayIntervals(origin, dir, tMin, tMax, iv))
                                foreach (var (t0, t1) in iv) results.Add(new RayHit(MathF.Max(t0, tMin), t1, HitKind.Module, idx));
                        }
                        else results.Add(new RayHit(MathF.Max(te, tMin), tx, HitKind.Module, idx));
                    }
                }
            }
            else
            {
                if (sp + 2 > stack.Length) throw new InvalidOperationException("BVH too deep");
                stack[sp++] = node.Right;
                stack[sp++] = node.Start;
            }
        }
        if (results.Count > 1) results.Sort(HitComparer.Instance);
    }

    /// <summary>Nearest plate hit (modules ignored), or null.</summary>
    public RayHit? RaycastFirstPlate(Vector3 origin, Vector3 dir, float tMin, float tMax)
    {
        var inv = Inverse(dir);
        Span<int> stack = stackalloc int[64];
        int sp = 0;
        stack[sp++] = 0;
        RayHit? best = null;
        float bestT = tMax;
        while (sp > 0)
        {
            ref readonly var node = ref _nodes[stack[--sp]];
            if (!NodeHit(node, origin, inv, bestT, out _)) continue;
            if (node.Count > 0)
            {
                for (int i = node.Start; i < node.Start + node.Count; i++)
                {
                    if (_primKind[i] != 0) continue;
                    int idx = _primIndex[i];
                    if (TriHit(idx, origin, dir, tMin, bestT, out float t) &&
                        (best == null || t < bestT || (t == bestT && idx < best.Value.Index)))
                    {
                        bestT = t;
                        best = new RayHit(t, t, HitKind.Plate, idx);
                    }
                }
            }
            else
            {
                stack[sp++] = node.Right;
                stack[sp++] = node.Start;
            }
        }
        return best;
    }

    private sealed class HitComparer : IComparer<RayHit>
    {
        public static readonly HitComparer Instance = new();
        public int Compare(RayHit a, RayHit b)
        {
            int c = a.T.CompareTo(b.T);
            if (c != 0) return c;
            c = a.Kind.CompareTo(b.Kind);
            return c != 0 ? c : a.Index.CompareTo(b.Index);
        }
    }
}

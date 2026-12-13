using System.Numerics;

namespace DamageSim3D.Core.Geometry;

/// <summary>Axis-aligned bounding box.</summary>
public readonly record struct Aabb(Vector3 Min, Vector3 Max)
{
    public static readonly Aabb Empty = new(new Vector3(float.MaxValue), new Vector3(float.MinValue));

    public Vector3 Center => (Min + Max) * 0.5f;
    public Vector3 Size => Max - Min;
    public float Volume => IsEmpty ? 0f : Size.X * Size.Y * Size.Z;
    public bool IsEmpty => Min.X > Max.X || Min.Y > Max.Y || Min.Z > Max.Z;

    public Aabb Union(Aabb o) => new(Vector3.Min(Min, o.Min), Vector3.Max(Max, o.Max));
    public Aabb Union(Vector3 p) => new(Vector3.Min(Min, p), Vector3.Max(Max, p));

    public float SurfaceArea
    {
        get
        {
            if (IsEmpty) return 0f;
            var s = Size;
            return 2f * (s.X * s.Y + s.Y * s.Z + s.Z * s.X);
        }
    }

    public bool Contains(Vector3 p) =>
        p.X >= Min.X && p.X <= Max.X && p.Y >= Min.Y && p.Y <= Max.Y && p.Z >= Min.Z && p.Z <= Max.Z;

    /// <summary>Strict interior overlap (touching faces do not count).</summary>
    public bool Overlaps(Aabb o, float eps = 1e-5f) =>
        Min.X < o.Max.X - eps && Max.X > o.Min.X + eps &&
        Min.Y < o.Max.Y - eps && Max.Y > o.Min.Y + eps &&
        Min.Z < o.Max.Z - eps && Max.Z > o.Min.Z + eps;

    public float DistanceTo(Vector3 p)
    {
        var c = Vector3.Clamp(p, Min, Max);
        return Vector3.Distance(c, p);
    }

    /// <summary>Slab test. Returns entry/exit parameters (entry is clamped to 0 when the origin is inside).</summary>
    public bool Intersect(Vector3 origin, Vector3 invDir, float tMax, out float tEnter, out float tExit)
    {
        var t1 = (Min - origin) * invDir;
        var t2 = (Max - origin) * invDir;
        var tmin = Vector3.Min(t1, t2);
        var tmax = Vector3.Max(t1, t2);
        tEnter = MathF.Max(MathF.Max(tmin.X, tmin.Y), MathF.Max(tmin.Z, 0f));
        tExit = MathF.Min(MathF.Min(tmax.X, tmax.Y), MathF.Min(tmax.Z, tMax));
        return tEnter <= tExit;
    }
}

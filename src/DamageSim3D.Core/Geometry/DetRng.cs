namespace DamageSim3D.Core.Geometry;

/// <summary>
/// Small deterministic RNG (SplitMix64). Same seed → same sequence on every platform and runtime, unlike
/// relying on the implementation details of <see cref="System.Random"/>.
/// </summary>
public struct DetRng
{
    private ulong _state;

    public DetRng(ulong seed) => _state = seed ^ 0x9E3779B97F4A7C15UL;

    public ulong NextULong()
    {
        ulong z = _state += 0x9E3779B97F4A7C15UL;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }

    /// <summary>Uniform in [0, 1).</summary>
    public float NextFloat() => (NextULong() >> 40) * (1f / (1UL << 24));

    public float Range(float min, float max) => min + (max - min) * NextFloat();

    public static ulong Mix(ulong a, ulong b)
    {
        var r = new DetRng(a * 0x100000001B3UL + b);
        return r.NextULong();
    }
}

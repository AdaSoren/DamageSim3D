using System.Diagnostics;
using System.Numerics;
using System.Security.Cryptography;
using DamageSim3D.Core.Ballistics;
using DamageSim3D.Core.GasFire;
using DamageSim3D.Core.Model;
using Xunit.Abstractions;

namespace DamageSim3D.Tests;

/// <summary>
/// What the Pulsar wrapper does per kinetic hit on a gunship (docs/gasfire.md, "Cost of a hit"): Fire, then 2 s of gas
/// steps (ds3d.afterHitS), then a snapshot. A 0.5 kg tungsten slug at 15 km/s on the Tynan heavy gunship.
/// </summary>
[Collection(HeavySimCollection.Name)]
public class GunshipGasBenchmarkTests(ITestOutputHelper output)
{
    internal static readonly ProjectileSpec Slug = new("0.5 kg slug, 15 km/s", WarheadType.AP, 30f, 0.5f, 15_000f, 1.35f, ProjectileMaterial.Tungsten);

    internal static ShotRequest Shot(int i) => new(Slug, 60f + 37f * i % 300, (i % 5 - 2) * 8f, new Vector3((i % 7 - 3) * 4f, (i % 3 - 1) * 1.5f, (i % 4 - 1.5f) * 1.2f), (ulong)(1000 + i));

    /// <summary>Hash of everything after a hit and 2 s of gas on a fresh gunship, for <paramref name="hits"/> different hits.</summary>
    internal static string ResultsHash(int hits = 6, GasFireConfig? config = null)
    {
        var ship = TestUtil.Ship("tynan");
        using var sha = SHA256.Create();
        var all = new List<byte>();
        for (int i = 0; i < hits; i++)
        {
            var s = new DamageSession(ship, true, config, 0);
            var r = s.Fire(Shot(i));
            s.Advance(2.0);
            all.AddRange(r.ToDeterministicBytes());
            all.AddRange(s.SaveSnapshot());
        }
        return Convert.ToHexString(SHA256.HashData(all.ToArray()))[..32];
    }

    /// <summary>Taken before the gas speed-ups (commit 8571541): the speed-ups must not change a bit.</summary>
    internal const string ResultsGolden = "50C98E715B0A63973EFE1DD562D12080";

    [Fact]
    public void GasSpeedups_LeaveResultsBitForBit()
    {
        string h = ResultsHash();
        output.WriteLine($"results hash {h}");
        Assert.Equal(ResultsGolden, h);
    }

    [Fact]
    public void ParallelRelax_LeavesResultsBitForBit()
    {
        string h = ResultsHash(config: new GasFireConfig { RelaxParallelism = 4 });
        output.WriteLine($"results hash with 4 relax threads {h}");
        Assert.Equal(ResultsGolden, h);
        // A speed setting, not a tuning value: snapshots taken either way carry the same config fingerprint.
        Assert.Equal(DamageSnapshot.ConfigFingerprint(new GasFireConfig()),
            DamageSnapshot.ConfigFingerprint(new GasFireConfig { RelaxParallelism = 4 }));
    }

    /// <summary>
    /// Timings for the same six hits as <see cref="ResultsHash"/>: every hit is repeated (after warm-up rounds, so the JIT
    /// has settled), each stage's median over the rounds is taken per hit, and the mean over the hits is printed.
    /// </summary>
    [BenchmarkFact]
    public void GunshipKineticHit_Timings()
    {
        var ship = TestUtil.Ship("tynan");
        const int hits = 6, warm = 6, rounds = 15, stages = 8;
        var par = new GasFireConfig { RelaxParallelism = 0 };
        var t = new List<double>[hits, stages];
        for (int h = 0; h < hits; h++) for (int k = 0; k < stages; k++) t[h, k] = new List<double>();
        for (int round = 0; round < warm + rounds; round++)
        for (int h = 0; h < hits; h++)
        {
            var off = new DamageSession(ship, false, null, 0);
            long t0 = Stopwatch.GetTimestamp();
            off.Fire(Shot(h));
            double a = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
            t0 = Stopwatch.GetTimestamp();
            off.SaveSnapshot();
            double so = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;

            var on = new DamageSession(ship, true, null, 0);
            t0 = Stopwatch.GetTimestamp();
            on.Fire(Shot(h));
            double b = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
            t0 = Stopwatch.GetTimestamp();
            int n = on.Advance(2.0);
            double c = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
            t0 = Stopwatch.GetTimestamp();
            var blob = on.SaveSnapshot();
            double d = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
            t0 = Stopwatch.GetTimestamp();
            DamageSession.TryLoadSnapshot(ship, blob, null, out _, out _);
            double e = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
            var onPar = new DamageSession(ship, true, par, 0);
            onPar.Fire(Shot(h));
            t0 = Stopwatch.GetTimestamp();
            onPar.Advance(2.0);
            double f = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
            if (round < warm) continue;
            double[] v = [a, b, c, c * 1000 / Math.Max(n, 1), so, d, e, f];
            for (int k = 0; k < stages; k++) t[h, k].Add(v[k]);
        }
        double M(int k)
        {
            double sum = 0;
            for (int h = 0; h < hits; h++) { var l = t[h, k]; l.Sort(); sum += l[l.Count / 2]; }
            return sum / hits;
        }
        output.WriteLine($"Tynan, {Slug.Name}: {hits} hits x {rounds} rounds after {warm} warm-up rounds; per-hit median, mean over hits");
        output.WriteLine($"  Fire, gas off            {M(0),8:F3} ms");
        output.WriteLine($"  Fire, gas on             {M(1),8:F3} ms");
        output.WriteLine($"  2 s of gas steps (100)   {M(2),8:F3} ms  ({M(3):F1} µs a step)");
        output.WriteLine($"  Resolve (Fire + 2 s)     {M(1) + M(2),8:F3} ms");
        output.WriteLine($"  2 s of gas steps, RelaxParallelism 0 ({Environment.ProcessorCount} processors)  {M(7),8:F3} ms");
        output.WriteLine($"  SaveSnapshot, gas off    {M(4),8:F3} ms");
        output.WriteLine($"  SaveSnapshot, gas on     {M(5),8:F3} ms");
        output.WriteLine($"  TryLoadSnapshot, gas on  {M(6),8:F3} ms");
    }
}

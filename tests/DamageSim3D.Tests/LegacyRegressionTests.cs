using System.Numerics;
using System.Security.Cryptography;
using DamageSim3D.Core.Ballistics;
using DamageSim3D.Core.Geometry;
using DamageSim3D.Core.Model;
using Xunit.Abstractions;

namespace DamageSim3D.Tests;

/// <summary>
/// Golden fingerprint of the classic (below 2.5 km/s) ballistics. The hash was taken from the solver BEFORE the hypervelocity
/// work was added; any change to low-speed results (events, segments, module hits, HP, breaches, RNG sequence) changes it.
/// </summary>
public class LegacyRegressionTests(ITestOutputHelper output)
{
    private const string GoldenSha256 = "9AE56C7A8AD02BBC4674FC0DA5CD3B3E6D3344933D6EBBD8359F7385469469B3";

    internal static string LowSpeedFingerprint()
    {
        var weapons = new List<ProjectileSpec>(WeaponPresets.All.Where(p => p != WeaponPresets.RailgunAp))
        {
            WeaponPresets.RailgunAp with { Name = "Railgun 2.4 km/s", VelocityMs = 2400f },
            WeaponPresets.RailgunAp with { Name = "Railgun 1.8 km/s", VelocityMs = 1800f },
            new("Steel slug 2.45 km/s", WarheadType.AP, 30f, 1.2f, 2450f, 3f),
            new("12.7mm AP", WarheadType.AP, 12.7f, 0.05f, 800f),
            new("20mm AP-T", WarheadType.AP, 20f, 0.12f, 1300f),
        };
        using var sha = SHA256.Create();
        var all = new List<byte>();
        var rng = new DetRng(4242);
        foreach (var spec in ShipPresets.All)
        {
            var ship = ShipLayout3DBuilder.Build(spec);
            var state = new ShipDamageState(ship);
            var solver = new BallisticSolver3D();
            for (int i = 0; i < 120; i++)
            {
                solver.RecordBreaches = (i & 1) == 0;
                var p = weapons[i % weapons.Count];
                var shot = new ShotRequest(p, rng.Range(0, 360), rng.Range(-40, 40),
                    new Vector3(rng.Range(-0.45f, 0.45f) * spec.LengthM, rng.Range(-2, 2), rng.Range(-2, 2)), (ulong)(7000 + i));
                var r = solver.Fire(ship, state, shot);
                all.AddRange(r.ToDeterministicBytes());
                foreach (var b in r.Breaches)
                {
                    all.AddRange(BitConverter.GetBytes((int)b.Kind));
                    all.AddRange(BitConverter.GetBytes(b.Position.X)); all.AddRange(BitConverter.GetBytes(b.Position.Y));
                    all.AddRange(BitConverter.GetBytes(b.Position.Z)); all.AddRange(BitConverter.GetBytes(b.DiameterM));
                    all.AddRange(BitConverter.GetBytes(b.PlateIndex)); all.AddRange(BitConverter.GetBytes(b.ModuleIndex));
                    all.AddRange(BitConverter.GetBytes(b.Time)); all.Add((byte)b.Source);
                }
            }
            foreach (var hp in state.Hp) all.AddRange(BitConverter.GetBytes(hp));
        }
        return Convert.ToHexString(sha.ComputeHash(all.ToArray()));
    }

    [Fact]
    public void LowSpeedBallistics_AreBitIdenticalToPreHypervelocitySolver()
    {
        string h = LowSpeedFingerprint();
        output.WriteLine(h);
        Assert.Equal(GoldenSha256, h);
    }
}

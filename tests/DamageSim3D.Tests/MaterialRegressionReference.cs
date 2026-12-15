using System.Numerics;
using System.Security.Cryptography;
using DamageSim3D.Core.Ballistics;
using DamageSim3D.Core.GasFire;
using DamageSim3D.Core.Geometry;
using DamageSim3D.Core.Model;

namespace DamageSim3D.Tests;

/// <summary>
/// A fixed reference run over everything the built-in materials feed: kinetic and hypervelocity shots on every preset ship,
/// Whipple and three-plate stacks of every <see cref="ArmourMaterial"/>, model fingerprints, and a gas / fire session saved
/// as a snapshot. Its SHA-256 was recorded on main (204923a) BEFORE caller-supplied materials were added, so it proves that
/// ships built only from the built-in presets give byte-identical results (and fingerprints) after the change.
/// <para><paramref name="build"/> and <paramref name="stack"/> let the same run go through the new MaterialSpec path.</para>
/// </summary>
internal static class MaterialRegressionReference
{
    /// <summary>SHA-256 of <see cref="Run"/> on main 204923a, before the materials work.</summary>
    public const string GoldenSha256 = "141315AFA2A273FC861E01B327A23AE1E1075DE76D48A47F42EB1527A4EF40D9";

    public static readonly ArmourMaterial[] AllMaterials =
    {
        ArmourMaterial.Rha, ArmourMaterial.StainlessSteel, ArmourMaterial.Aluminium, ArmourMaterial.Titanium,
        ArmourMaterial.Composite, ArmourMaterial.StructuralSteel,
    };

    public static string Run(Func<ShipSpec, ShipModel>? build = null, Func<IReadOnlyList<TargetPlate>, ShipModel>? stack = null)
    {
        build ??= TestTargets.Build;
        stack ??= s => TestTargets.Stack(s);
        var all = new List<byte>();
        var weapons = new List<ProjectileSpec>(WeaponPresets.All)
        {
            WeaponPresets.RailgunAp with { Name = "Railgun 3 km/s", VelocityMs = 3000f },
            new("Steel slug 4 km/s", WarheadType.AP, 30f, 1.2f, 4000f, 3f),
            new("120mm AP 1.6 km/s", WarheadType.AP, 120f, 20f, 1600f, 4.5f),
        };

        // 1. Ships: classic and hypervelocity shots, breaches on, cumulative damage.
        var rng = new DetRng(9091);
        foreach (var spec in ShipPresets.All)
        {
            var ship = build(spec);
            all.AddRange(BitConverter.GetBytes(DamageSnapshot.ModelFingerprint(ship)));
            var state = new ShipDamageState(ship);
            var solver = new BallisticSolver3D { RecordBreaches = true };
            for (int i = 0; i < 45; i++)
            {
                var p = weapons[i % weapons.Count];
                var shot = new ShotRequest(p, rng.Range(0, 360), rng.Range(-30, 30),
                    new Vector3(rng.Range(-0.4f, 0.4f) * spec.LengthM, rng.Range(-1.5f, 1.5f), rng.Range(-1.5f, 1.5f)), (ulong)(500 + i));
                AddReplay(all, solver.Fire(ship, state, shot));
            }
            foreach (float hp in state.Hp) all.AddRange(BitConverter.GetBytes(hp));
            foreach (int n in state.PlateHits) all.AddRange(BitConverter.GetBytes(n));
        }

        // 2. Plate stacks of every built-in material: Whipple (aluminium spheres) and a three-plate stack (steel rod, railgun slug).
        foreach (var m in AllMaterials)
        {
            var whipple = stack(new[] { new TargetPlate(m, 1.6f, 0f), new TargetPlate(m, 3.2f, 0.1f) });
            var triple = stack(new[] { new TargetPlate(m, 6f, 0f), new TargetPlate(m, 20f, 0.3f), new TargetPlate(m, 40f, 0.8f) });
            all.AddRange(BitConverter.GetBytes(DamageSnapshot.ModelFingerprint(whipple)));
            all.AddRange(BitConverter.GetBytes(DamageSnapshot.ModelFingerprint(triple)));
            foreach (float v in new[] { 3000f, 5000f, 7000f, 9000f })
                foreach (float d in new[] { 0.6f, 1.2f, 2.5f })
                    AddReplay(all, Fire(whipple, Hv.AlSphere(d, v), (ulong)(v + d * 10)));
            foreach (var p in new[] { WeaponPresets.AutocannonAp, WeaponPresets.RailgunAp, weapons[^1], WeaponPresets.Aphe })
                foreach (float az in new[] { 0f, 35f })
                    AddReplay(all, Fire(triple, p, 77, az));
        }

        // 3. Gas / fire: fuel-tank hits on the Xerxes, 2 s of fixed steps, an elapsed-time catch-up, then the snapshot bytes.
        {
            var ship = build(ShipPresets.All.First(s => s.Id == "xerxes"));
            // Oxygen burn factor off: the fire-refine change (docs/fire.md) intentionally alters default fire results; with the three oxygen terms at 0 the old model, and its config fingerprint, are exact.
            var s = new DamageSession(ship, true, new GasFireConfig { OxygenBurnRateExponent = 0, EnrichedFlameTemperatureGain = 0, EnrichedIgnitionDrop = 0 }, 0);
            s.Fire(GasFireBenchmark.FuelTankShot(ship, WeaponPresets.Heat, 42), 0);
            s.Fire(GasFireBenchmark.FuelTankShot(ship, WeaponPresets.Aphe, 7), 0.5);
            s.Advance(2.0);
            s.AdvanceTo(60);
            all.AddRange(s.SaveSnapshot(new SnapshotOptions { IncludeGasEvents = true }));
            all.AddRange(s.Gas!.ToDeterministicBytes());
            foreach (float hp in s.State.Hp) all.AddRange(BitConverter.GetBytes(hp));
        }
        return Convert.ToHexString(SHA256.HashData(all.ToArray()));
    }

    private static HitReplay3D Fire(ShipModel target, ProjectileSpec p, ulong seed, float az = 0f) =>
        new BallisticSolver3D { RecordBreaches = true }.Fire(target, new ShipDamageState(target), new ShotRequest(p, az, 0f, Vector3.Zero, seed));

    private static void AddReplay(List<byte> all, HitReplay3D r)
    {
        all.AddRange(r.ToDeterministicBytes());
        foreach (var b in r.Breaches)
        {
            all.AddRange(BitConverter.GetBytes((int)b.Kind));
            all.AddRange(BitConverter.GetBytes(b.Position.X)); all.AddRange(BitConverter.GetBytes(b.Position.Y));
            all.AddRange(BitConverter.GetBytes(b.Position.Z)); all.AddRange(BitConverter.GetBytes(b.DiameterM));
            all.AddRange(BitConverter.GetBytes(b.PlateIndex)); all.AddRange(BitConverter.GetBytes(b.ModuleIndex));
            all.AddRange(BitConverter.GetBytes(b.Time)); all.Add((byte)b.Source);
        }
        foreach (var c in r.DebrisClouds)
        {
            all.AddRange(BitConverter.GetBytes(c.TargetPlateIndex)); all.Add((byte)c.Outcome);
            all.AddRange(BitConverter.GetBytes(c.RuptureEnergyJ)); all.AddRange(BitConverter.GetBytes(c.FragmentLimitMm));
        }
    }
}

public class MaterialRegressionReferenceTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Fact]
    public void BuiltInPresets_MatchTheReferenceRunRecordedBeforeCallerMaterials()
    {
        string h = MaterialRegressionReference.Run();
        output.WriteLine(h);
        Assert.Equal(MaterialRegressionReference.GoldenSha256, h);
    }
}

using System.Numerics;

namespace DamageSim3D.Core.Model;

/// <summary>One flat square plate of a test stack: material, thickness and depth behind the front face (m).</summary>
public readonly record struct TargetPlate(ArmourMaterial Material, float ThicknessMm, float DepthM);

/// <summary>
/// Test targets made of parallel square plates (no modules), for shield studies such as Whipple bumpers. Plates face +X
/// (the bow), so shoot them with azimuth 0 (from ahead) and aim at the origin. Plate i of the stack is the triangle pair
/// with indices 2i and 2i+1 and is named "Plate i".
/// </summary>
public static class PlateTargets
{
    /// <summary>A stack of plates; plate 0 sits at x = 0, the others at x = -DepthM.</summary>
    public static ShipModel Stack(IReadOnlyList<TargetPlate> stack, float halfSizeM = 1f)
    {
        if (stack.Count == 0) throw new ArgumentException("At least one plate is needed.", nameof(stack));
        var plates = new List<Plate>();
        var verts = new List<Vector3>();
        var idx = new List<(int, int, int)>();
        float h = halfSizeM;
        for (int i = 0; i < stack.Count; i++)
        {
            var tp = stack[i];
            float x = -tp.DepthM;
            var a = new Vector3(x, -h, -h); var b = new Vector3(x, h, -h); var c = new Vector3(x, h, h); var d = new Vector3(x, -h, h);
            int v0 = verts.Count;
            verts.AddRange(new[] { a, b, c, d });
            idx.Add((v0, v0 + 1, v0 + 2));
            idx.Add((v0, v0 + 2, v0 + 3));
            string name = $"Plate {i}";
            plates.Add(new Plate(plates.Count, a, b, c, Vector3.UnitX, PlateKind.Hull, ArmourZone.Bow, tp.Material, tp.ThicknessMm, name));
            plates.Add(new Plate(plates.Count, a, c, d, Vector3.UnitX, PlateKind.Hull, ArmourZone.Bow, tp.Material, tp.ThicknessMm, name));
        }
        float depth = stack.Max(p => p.DepthM);
        var first = stack[0];
        var spec = new ShipSpec("plate-target", "Plate target", $"{stack.Count}-plate test stack",
            MathF.Max(depth, 0.01f), 2f * h, 2f * h, ArmourSpec.FromBelt(first.Material, first.ThicknessMm), Array.Empty<ComponentSpec>());
        return new ShipModel(spec, plates, Array.Empty<Module>(), Array.Empty<float>(), verts, idx);
    }

    /// <summary>Classic Whipple shield: bumper, empty gap of <paramref name="gapM"/>, rear wall.</summary>
    public static ShipModel Whipple(float bumperMm, float gapM, float rearWallMm, ArmourMaterial material = ArmourMaterial.Aluminium,
        float halfSizeM = 1f) =>
        Stack(new[] { new TargetPlate(material, bumperMm, 0f), new TargetPlate(material, rearWallMm, gapM) }, halfSizeM);

    /// <summary>Index (0-based, in stack order) of the stack plate a solver plate index belongs to.</summary>
    public static int StackIndexOf(int plateIndex) => plateIndex / 2;
}

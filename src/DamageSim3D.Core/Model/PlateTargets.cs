using System.Numerics;

namespace DamageSim3D.Core.Model;

/// <summary>
/// One flat square plate of a test stack: material, thickness and depth behind the front face (m). <see cref="Spec"/> holds a
/// caller-supplied material (build with <see cref="Of"/>); then <see cref="Material"/> is only its nearest preset.
/// </summary>
public readonly record struct TargetPlate(ArmourMaterial Material, float ThicknessMm, float DepthM)
{
    /// <summary>Caller-supplied material (null: the built-in <see cref="Material"/>).</summary>
    public MaterialSpec? Spec { get; init; }

    /// <summary>A plate of <paramref name="spec"/> (a built-in preset instance gives exactly the enum form).</summary>
    public static TargetPlate Of(MaterialSpec spec, float thicknessMm, float depthM) =>
        spec.BuiltInPreset is { } p ? new TargetPlate(p, thicknessMm, depthM) : new TargetPlate(spec.NearestPreset, thicknessMm, depthM) { Spec = spec };
}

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
            if (tp.Spec is { } custom)
            {
                plates.Add(ShipLayout3DBuilder.MakePlate(plates.Count, a, b, c, Vector3.UnitX, PlateKind.Hull, ArmourZone.Bow, custom, tp.ThicknessMm, name));
                plates.Add(ShipLayout3DBuilder.MakePlate(plates.Count, a, c, d, Vector3.UnitX, PlateKind.Hull, ArmourZone.Bow, custom, tp.ThicknessMm, name));
                continue;
            }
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

    /// <summary><see cref="Whipple(float, float, float, ArmourMaterial, float)"/> with caller-supplied bumper and rear-wall materials.</summary>
    public static ShipModel Whipple(MaterialSpec bumper, float bumperMm, float gapM, MaterialSpec rearWall, float rearWallMm, float halfSizeM = 1f) =>
        Stack(new[] { TargetPlate.Of(bumper, bumperMm, 0f), TargetPlate.Of(rearWall, rearWallMm, gapM) }, halfSizeM);

    /// <summary>
    /// The plate positions of a layered zone, outermost first: layer 0 at depth 0, layer i at the depth of layer i − 1 plus its
    /// thickness plus the gap before layer i (the same rule <see cref="ShipLayout3DBuilder"/> uses for a layered hull zone).
    /// </summary>
    public static IReadOnlyList<TargetPlate> LayerStack(IReadOnlyList<ArmourLayer> layers)
    {
        var list = new List<TargetPlate>(layers.Count);
        float depth = 0f;
        for (int i = 0; i < layers.Count; i++)
        {
            if (i > 0) depth += layers[i - 1].ThicknessMm / 1000f + MathF.Max(layers[i].GapBeforeM, 0f);
            list.Add(TargetPlate.Of(layers[i].Material, layers[i].ThicknessMm, depth));
        }
        return list;
    }

    /// <summary>A plate-stack target of a layered zone (see <see cref="LayerStack"/>).</summary>
    public static ShipModel Layered(IReadOnlyList<ArmourLayer> layers, float halfSizeM = 1f) => Stack(LayerStack(layers), halfSizeM);

    /// <summary>Index (0-based, in stack order) of the stack plate a solver plate index belongs to.</summary>
    public static int StackIndexOf(int plateIndex) => plateIndex / 2;
}

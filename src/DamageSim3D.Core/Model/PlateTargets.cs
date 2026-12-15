using System.Numerics;

namespace DamageSim3D.Core.Model;

/// <summary>
/// One flat square plate of a test stack: material, thickness and depth behind the front face (m). <see cref="Spec"/> holds a
/// caller-supplied material (build with <see cref="Of"/>; then <see cref="Material"/> is <see cref="ArmourMaterial.Custom"/>);
/// otherwise <see cref="Material"/> is a legacy key resolved through the database the stack is built with.
/// </summary>
public readonly record struct TargetPlate(ArmourMaterial Material, float ThicknessMm, float DepthM)
{
    /// <summary>Caller-supplied material (null: the key of the legacy <see cref="Material"/>).</summary>
    public MaterialSpec? Spec { get; init; }

    /// <summary>A plate of <paramref name="spec"/>.</summary>
    public static TargetPlate Of(MaterialSpec spec, float thicknessMm, float depthM) =>
        new(ArmourMaterial.Custom, thicknessMm, depthM) { Spec = spec ?? throw new ArgumentNullException(nameof(spec)) };
}

/// <summary>
/// Test targets made of parallel square plates (no modules), for shield studies such as Whipple bumpers. Plates face +X
/// (the bow), so shoot them with azimuth 0 (from ahead) and aim at the origin. Plate i of the stack is the triangle pair
/// with indices 2i and 2i+1 and is named "Plate i".
/// </summary>
public static class PlateTargets
{
    /// <summary><see cref="Stack(IReadOnlyList{TargetPlate}, MaterialDatabase, float)"/> with <see cref="MaterialDatabase.Empty"/> (plates of caller specs only).</summary>
    public static ShipModel Stack(IReadOnlyList<TargetPlate> stack, float halfSizeM = 1f) => Stack(stack, MaterialDatabase.Empty, halfSizeM);

    /// <summary>
    /// A stack of plates; plate 0 sits at x = 0, the others at x = -DepthM. Plate materials and the rounds fired at the stack are
    /// resolved through <paramref name="materials"/> (legacy enum plates by their key).
    /// </summary>
    public static ShipModel Stack(IReadOnlyList<TargetPlate> stack, MaterialDatabase materials, float halfSizeM = 1f)
    {
        ArgumentNullException.ThrowIfNull(materials);
        if (stack.Count == 0) throw new ArgumentException("At least one plate is needed.", nameof(stack));
        var resolver = new MaterialResolver(materials, null);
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
            var m = tp.Spec is { } custom ? resolver.Resolve(custom, MaterialRole.Armour, name)
                : resolver.ResolveKey(LegacyMaterialKeys.KeyOf(tp.Material), MaterialRole.Armour, $"{name} (ArmourMaterial.{tp.Material})");
            plates.Add(ShipLayout3DBuilder.MakePlate(plates.Count, a, b, c, Vector3.UnitX, PlateKind.Hull, ArmourZone.Bow, m, tp.ThicknessMm, name));
            plates.Add(ShipLayout3DBuilder.MakePlate(plates.Count, a, c, d, Vector3.UnitX, PlateKind.Hull, ArmourZone.Bow, m, tp.ThicknessMm, name));
        }
        float depth = stack.Max(p => p.DepthM);
        var first = stack[0];
        var spec = new ShipSpec("plate-target", "Plate target", $"{stack.Count}-plate test stack",
            MathF.Max(depth, 0.01f), 2f * h, 2f * h, ArmourSpec.FromBelt(first.Material, first.ThicknessMm), Array.Empty<ComponentSpec>());
        return new ShipModel(spec, plates, Array.Empty<Module>(), Array.Empty<float>(), verts, idx) { Resolver = resolver };
    }

    /// <summary>Classic Whipple shield of a legacy material key (resolved through <paramref name="materials"/>): bumper, empty gap of <paramref name="gapM"/>, rear wall.</summary>
    public static ShipModel Whipple(float bumperMm, float gapM, float rearWallMm, MaterialDatabase materials, ArmourMaterial material = ArmourMaterial.Aluminium,
        float halfSizeM = 1f) =>
        Stack(new[] { new TargetPlate(material, bumperMm, 0f), new TargetPlate(material, rearWallMm, gapM) }, materials, halfSizeM);

    /// <summary>A Whipple shield with caller-supplied bumper and rear-wall materials (resolved through <paramref name="materials"/>, default <see cref="MaterialDatabase.Empty"/>).</summary>
    public static ShipModel Whipple(MaterialSpec bumper, float bumperMm, float gapM, MaterialSpec rearWall, float rearWallMm, float halfSizeM = 1f,
        MaterialDatabase? materials = null) =>
        Stack(new[] { TargetPlate.Of(bumper, bumperMm, 0f), TargetPlate.Of(rearWall, rearWallMm, gapM) }, materials ?? MaterialDatabase.Empty, halfSizeM);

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
    public static ShipModel Layered(IReadOnlyList<ArmourLayer> layers, float halfSizeM = 1f, MaterialDatabase? materials = null) =>
        Stack(LayerStack(layers), materials ?? MaterialDatabase.Empty, halfSizeM);

    /// <summary>Index (0-based, in stack order) of the stack plate a solver plate index belongs to.</summary>
    public static int StackIndexOf(int plateIndex) => plateIndex / 2;
}

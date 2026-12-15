using System.Numerics;
using DamageSim3D.Core.Model;

namespace DamageSim3D.Tests;

/// <summary>
/// The worked Tanker of the integration plan (§9.5) as a placed ship, in Pulsar's frame (+X nose, +Y port, +Z up, origin the
/// layout's origin). Values the plan gives are copied exactly (marked "plan"); every other value is invented to be plausible
/// (listed in the job report). 25 stations, 16 components, 59 solids, D 14.72 m.
/// </summary>
internal static class TankerFixture
{
    public const float D = 14.72f;

    private static readonly MaterialSpec Methane = new("lch4", 422, 3480, 0.19, 91, 0, 0, 0)
    { HeatOfCombustionJKg = 50.0e6, IgnitionTemperatureK = 853, StoichO2PerKg = 3.99, BoilingPointK = 112 };

    private static readonly MaterialSpec Lox = new("lox", 1141, 1700, 0.15, 54, 0, 0, 0) { BoilingPointK = 90, OxidiserFraction = 1 };

    private static readonly MaterialSpec Magnesium = new("magnesium", 1740, 1020, 156, 923, 90e6, 200e6, 35)
    { HeatOfCombustionJKg = 24.7e6, IgnitionTemperatureK = 746 };

    public static IReadOnlyList<HullStationSpec> Stations { get; } = new HullStationSpec[]
    {
        new(-24.94f, -1.20f, 1.20f, 1.20f),   // plan
        new(-24.00f, -2.20f, 2.20f, 2.20f),
        new(-23.00f, -3.20f, 3.20f, 3.20f),
        new(-22.00f, -4.15f, 4.15f, 4.15f),
        new(-20.99f, -5.15f, 5.15f, 5.15f),   // plan
        new(-18.00f, -5.15f, 5.60f, 5.60f),
        new(-15.00f, -5.15f, 6.30f, 6.30f),
        new(-12.00f, -5.15f, 7.10f, 7.10f),
        new(-9.26f, -5.15f, 7.89f, 7.36f),    // plan
        new(-6.90f, -6.70f, 8.90f, 7.36f),
        new(-3.00f, -7.00f, 10.20f, 7.36f),
        new(0.00f, -7.08f, 11.40f, 7.36f),
        new(3.00f, -7.08f, 12.60f, 7.36f),
        new(6.00f, -7.08f, 13.80f, 7.36f),
        new(9.00f, -7.08f, 14.90f, 7.36f),
        new(11.00f, -7.08f, 15.40f, 7.36f),
        new(13.40f, -7.08f, 15.57f, 7.36f),   // plan
        new(16.00f, -6.20f, 15.57f, 7.36f),
        new(18.50f, -5.00f, 15.50f, 7.36f),
        new(21.00f, -3.60f, 15.40f, 7.36f),
        new(24.18f, -1.58f, 15.27f, 7.36f),   // plan
        new(26.00f, -1.20f, 12.00f, 7.36f),
        new(28.00f, -0.80f, 8.00f, 7.36f),
        new(30.00f, -0.40f, 3.50f, 3.50f),
        new(31.26f, 0f, 0f, 0f),              // plan
    };

    public static IReadOnlyList<float> BulkheadX { get; } = new[] { -20.0f, -8.0f, 14.0f, 24.5f };

    private static SolidSpec S(SolidShape shape, float x, float y, float l, float w, float h, float z = 0f) =>
        new(shape, new Vector3(x, y, z), Vector2.UnitX, l, w, h);

    private static SolidSpec Box(float x, float y, float l, float w, float h, float z = 0f) => S(SolidShape.Box, x, y, l, w, h, z);

    /// <summary>The plan's Raptor (Vac) nozzle profile, with the invented middle points 0.4 and 0.7 (they make its 1.9 m³).</summary>
    public static IReadOnlyList<Vector2> RaptorProfile { get; } = new[]
    {
        new Vector2(0f, 1f), new Vector2(0.4f, 0.8f), new Vector2(0.7f, 0.5f), new Vector2(0.85f, 0.30f), new Vector2(1f, 0.55f),
    };

    public static SolidSpec TankWall { get; } = S(SolidShape.Cylinder, 3.03f, 0f, 19.73f, 13.15f, D) with { HollowLength = 18.68f, HollowWidth = 12.10f, MaterialKey = "aluminium" };
    public static SolidSpec TankFuel { get; } = S(SolidShape.Cylinder, 3.03f, 0f, 18.15f, 12.10f, D) with { IsContents = true, MaterialKey = "lch4", SpanFrom = 0f, SpanTo = 0.45f };
    public static SolidSpec TankLox { get; } = S(SolidShape.Cylinder, 3.03f, 0f, 18.15f, 12.10f, D) with { IsContents = true, MaterialKey = "lox", SpanFrom = 0.45f, SpanTo = 1f };
    public static SolidSpec CrewHull { get; } = S(SolidShape.Cylinder, 17.57f, 2.20f, 4.79f, 3.19f, D) with { HollowLength = 4.41f, HollowWidth = 2.81f };
    public static SolidSpec RaptorNozzle { get; } = S(SolidShape.Bell, -25.44f, -0.50f, 0.53f, 0.61f, D) with { Profile = RaptorProfile };
    public static SolidSpec AlcubierreProjector { get; } = S(SolidShape.Sphere, -22.74f, 0f, 0.47f, 0.24f, D);

    private static ComponentSpec C(string id, string name, ComponentCategory cat, float massKg, float volM3, float hp, params SolidSpec[] solids) =>
        new(id, name, cat, massKg, volM3, hp) { Solids = solids };

    public static IReadOnlyList<ComponentSpec> Components { get; } = new[]
    {
        C("raptor-vac", "Raptor (Vac)", ComponentCategory.Engine, 1600, 6, 120,
            RaptorNozzle,
            S(SolidShape.Cylinder, -24.95f, -0.50f, 0.45f, 0.40f, 0.40f),
            Box(-24.45f, -0.50f, 0.55f, 0.50f, 0.60f)) with { BurnableMassKg = 300, BurnableMaterialKey = "magnesium" },
        C("alcubierre", "Alcubierre-White 2k", ComponentCategory.Structure, 4000, 4, 100,
            AlcubierreProjector,
            S(SolidShape.Cylinder, -22.20f, 0f, 0.30f, 1.60f, 1.60f) with { HollowLength = 0.20f, HollowWidth = 1.20f },
            Box(-21.80f, 0f, 0.60f, 0.60f, 0.60f)),
        C("rtg", "RTG", ComponentCategory.Reactor, 2500, 2, 90,
            S(SolidShape.Cylinder, -19.00f, 0f, 1.00f, 0.80f, 0.80f),
            Box(-19.00f, 0.70f, 0.80f, 0.40f, 0.10f), Box(-19.00f, -0.70f, 0.80f, 0.40f, 0.10f), Box(-19.00f, 0f, 0.80f, 0.10f, 1.40f)),
        C("reactor", "Fusion Reactor", ComponentCategory.Reactor, 60000, 40, 300,
            S(SolidShape.Cylinder, -16.50f, 0f, 3.00f, 3.00f, 3.00f),
            Box(-16.50f, 0f, 3.60f, 3.60f, 3.60f) with { HollowLength = 3.10f, HollowWidth = 3.10f },
            Box(-14.40f, 1.00f, 0.60f, 0.60f, 1.00f), Box(-14.40f, -1.00f, 0.60f, 0.60f, 1.00f)),
        C("battery", "Battery Bank", ComponentCategory.Structure, 8000, 12, 80,
            Box(-11.00f, 3.50f, 1.00f, 1.50f, 2.00f), Box(-11.00f, -3.50f, 1.00f, 1.50f, 2.00f),
            Box(-9.80f, 3.50f, 1.00f, 1.50f, 2.00f), Box(-9.80f, -3.50f, 1.00f, 1.50f, 2.00f)),
        C("fuel-tank", "Fuel Tank 3000 m³", ComponentCategory.FuelTank, 2_400_000, 3000, 400,
            TankWall, TankFuel, TankLox) with { ContentsKey = "lch4" },
        C("cargo", "Cargo Hold", ComponentCategory.Cargo, 50000, 400, 150,
            Box(-3.00f, 8.60f, 3.60f, 3.60f, 8.00f), Box(1.00f, 8.60f, 3.60f, 3.60f, 8.00f),
            Box(5.00f, 8.60f, 3.60f, 3.60f, 8.00f), Box(9.00f, 8.60f, 3.60f, 3.60f, 8.00f)),
        C("laser", "Laser Turret", ComponentCategory.Weapon, 6000, 5, 90,
            S(SolidShape.Sphere, 5.00f, 12.00f, 1.60f, 1.60f, 1.60f),
            Box(5.00f, 12.00f, 1.20f, 1.20f, 1.00f, -1.00f),
            S(SolidShape.Cylinder, 6.20f, 12.00f, 1.20f, 0.20f, 0.20f),
            Box(4.00f, 12.00f, 0.60f, 0.80f, 0.80f)),
        C("pd", "Point Defence Turret", ComponentCategory.Weapon, 5000, 4, 80,
            S(SolidShape.Sphere, 9.00f, 12.60f, 1.60f, 1.60f, 1.60f),
            Box(9.00f, 12.60f, 1.20f, 1.20f, 1.00f, -1.00f),
            S(SolidShape.Cylinder, 10.20f, 12.40f, 1.20f, 0.15f, 0.15f),
            S(SolidShape.Cylinder, 10.20f, 12.80f, 1.20f, 0.15f, 0.15f)),
        C("shuttlebay", "Shuttlebay", ComponentCategory.Structure, 30000, 180, 200,
            Box(14.50f, 11.00f, 6.00f, 5.00f, 6.00f) with { HollowLength = 5.40f, HollowWidth = 4.40f },
            Box(14.50f, 13.70f, 4.00f, 0.30f, 4.00f),
            Box(12.00f, 9.20f, 0.50f, 0.50f, 5.00f), Box(17.00f, 9.20f, 0.50f, 0.50f, 5.00f)),
        C("crew", "Crew Quarters 10", ComponentCategory.Structure, 12000, 40, 100,
            CrewHull,
            Box(17.57f, 2.20f, 3.60f, 1.60f, 2.40f)),
        C("life-support", "Life Support", ComponentCategory.Structure, 6000, 16, 80,
            Box(16.50f, -3.50f, 1.60f, 1.20f, 2.00f), Box(18.50f, -3.50f, 1.60f, 1.20f, 2.00f),
            Box(16.50f, -4.80f, 1.60f, 1.20f, 2.00f), Box(18.50f, -4.80f, 1.60f, 1.20f, 2.00f)),
        C("fire-control", "Fire Control", ComponentCategory.Sensor, 1500, 3, 60,
            Box(20.00f, 8.50f, 0.80f, 0.80f, 1.00f), Box(21.00f, 8.50f, 0.80f, 0.80f, 1.00f),
            Box(20.00f, 9.50f, 0.80f, 0.80f, 1.00f), Box(21.00f, 9.50f, 0.80f, 0.80f, 1.00f)),
        C("bridge", "Bridge", ComponentCategory.Bridge, 10000, 30, 150,
            S(SolidShape.Cylinder, 22.50f, 4.00f, 3.00f, 2.60f, 2.60f) with { HollowLength = 2.60f, HollowWidth = 2.20f },
            Box(22.00f, 3.60f, 0.60f, 0.40f, 1.00f), Box(22.80f, 4.40f, 0.60f, 0.40f, 1.00f), Box(23.20f, 3.40f, 0.60f, 0.40f, 1.00f)),
        C("passive-sensor", "Passive Sensor", ComponentCategory.Sensor, 1200, 3, 50,
            Box(25.00f, 6.50f, 0.80f, 0.80f, 1.00f), Box(25.00f, 7.50f, 0.80f, 0.80f, 1.00f),
            Box(26.00f, 6.50f, 0.80f, 0.80f, 1.00f), Box(26.00f, 7.50f, 0.80f, 0.80f, 1.00f)),
        C("active-sensor", "Active Sensor", ComponentCategory.Sensor, 2000, 4, 60,
            S(SolidShape.Sphere, 28.60f, 1.50f, 1.20f, 1.20f, 1.20f),
            Box(27.60f, 1.50f, 0.80f, 0.80f, 0.80f),
            S(SolidShape.Cylinder, 28.00f, 1.50f, 0.40f, 0.20f, 0.20f, 1.00f),
            Box(27.20f, 1.50f, 0.30f, 0.30f, 0.30f)),
    };

    public static ShipSpec Spec => new("tanker", "Tanker", "placed-ship fixture (integration plan §9.5)", 0f, 0f, D,
        ArmourSpec.FromBelt(ArmourMaterial.Aluminium, 20f), Components)
    {
        Stations = Stations,
        BulkheadX = BulkheadX,
        Materials = new Dictionary<string, MaterialSpec> { ["lch4"] = Methane, ["lox"] = Lox, ["magnesium"] = Magnesium },
    };

    private static ShipModel? _model;

    public static ShipModel Model => _model ??= TestTargets.Build(Spec);
}

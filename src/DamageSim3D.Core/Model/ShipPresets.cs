namespace DamageSim3D.Core.Model;

/// <summary>
/// Preset ships modelled on Pulsar4X's Expanse Flashpoint designs
/// (GameData/scenarios/expanse-flashpoint/designs/shipDesigns.json): same component lists and counts, same armour material.
/// Pulsar's armour "Thickness" (stainless 3 for the Xerxes, aluminium 3 for the Tachi, stainless 4 for the Leonidas) is scaled
/// ×15 into a armour-penetration-like belt in mm, then spread over the zones (bow 1.4×, belt 1×, deck 0.7×, keel 0.6×, stern 0.5×).
/// Hull dimensions, masses and volumes are prototype estimates in proportion to each class.
/// </summary>
public static class ShipPresets
{
    private const float PulsarArmourScale = 15f;

    private static float BaseHp(ComponentCategory c) => c switch
    {
        ComponentCategory.Reactor => 60f,
        ComponentCategory.Engine => 70f,
        ComponentCategory.FuelTank => 40f,
        ComponentCategory.Magazine => 45f,
        ComponentCategory.Bridge => 35f,
        ComponentCategory.Sensor => 20f,
        ComponentCategory.Weapon => 40f,
        ComponentCategory.Cargo => 50f,
        _ => 60f,
    };

    /// <summary>Adds <paramref name="count"/> components (ids get -1, -2… when count &gt; 1). Mass in tonnes, volume in m³.</summary>
    private static void Add(List<ComponentSpec> list, string id, string name, ComponentCategory cat, float massT, float volM3, int count = 1)
    {
        float hp = BaseHp(cat) * Math.Clamp(MathF.Cbrt(volM3) / 2f, 0.6f, 2.2f);
        for (int i = 1; i <= count; i++)
        {
            string sid = count > 1 ? $"{id}-{i}" : id;
            string sname = count > 1 ? $"{name} #{i}" : name;
            list.Add(new ComponentSpec(sid, sname, cat, massT * 1000f, volM3, MathF.Round(hp)));
        }
    }

    public static ShipSpec Xerxes()
    {
        var c = new List<ComponentSpec>();
        Add(c, "flashpoint-design-sensor", "Sensor array", ComponentCategory.Sensor, 4f, 12f);
        Add(c, "default-design-beam-fire-control", "Fire control", ComponentCategory.Sensor, 2f, 6f, 2);
        Add(c, "default-design-bridge-well", "Bridge (well)", ComponentCategory.Bridge, 12f, 40f);
        Add(c, "flashpoint-design-torpedo-tube", "Torpedo tube", ComponentCategory.Weapon, 15f, 30f, 2);
        Add(c, "flashpoint-design-autocannon-light", "Light autocannon", ComponentCategory.Weapon, 6f, 10f, 2);
        Add(c, "flashpoint-design-ciws", "CIWS", ComponentCategory.Weapon, 3f, 6f, 2);
        Add(c, "flashpoint-design-magazine", "Magazine", ComponentCategory.Magazine, 60f, 60f);
        Add(c, "default-design-cargo-hold-1t", "Cargo hold", ComponentCategory.Cargo, 2f, 20f);
        Add(c, "default-design-fuel-tank-1500", "Fuel tank (1500)", ComponentCategory.FuelTank, 75f, 90f);
        Add(c, "default-design-crew-quarters-10", "Crew quarters (10)", ComponentCategory.Structure, 6f, 35f, 2);
        Add(c, "default-design-battery-2t", "Battery bank", ComponentCategory.Structure, 10f, 8f);
        Add(c, "flashpoint-design-fusion-reactor-small", "Fusion reactor (small)", ComponentCategory.Reactor, 120f, 50f);
        Add(c, "default-design-raptor", "Raptor drive", ComponentCategory.Engine, 90f, 70f, 2);
        return new ShipSpec("xerxes", "Xerxes-class Destroyer", "MCRN-style destroyer, stainless armour (Pulsar 3)",
            52f, 9.5f, 8.5f, ArmourSpec.FromBelt(ArmourMaterial.StainlessSteel, 3 * PulsarArmourScale), c);
    }

    public static ShipSpec Tachi()
    {
        var c = new List<ComponentSpec>();
        Add(c, "flashpoint-design-sensor", "Sensor array", ComponentCategory.Sensor, 3f, 8f);
        Add(c, "default-design-beam-fire-control", "Fire control", ComponentCategory.Sensor, 1.5f, 4f, 2);
        Add(c, "default-design-bridge-well", "Bridge (well)", ComponentCategory.Bridge, 9f, 25f);
        Add(c, "flashpoint-design-railgun-keel", "Keel railgun", ComponentCategory.Weapon, 40f, 45f);
        Add(c, "flashpoint-design-autocannon-light", "Light autocannon", ComponentCategory.Weapon, 5f, 8f, 2);
        Add(c, "flashpoint-design-torpedo-tube", "Torpedo tube", ComponentCategory.Weapon, 12f, 20f, 2);
        Add(c, "flashpoint-design-ciws", "CIWS", ComponentCategory.Weapon, 2.5f, 5f, 2);
        Add(c, "flashpoint-design-magazine", "Magazine", ComponentCategory.Magazine, 35f, 35f);
        Add(c, "default-design-cargo-hold-1t", "Cargo hold", ComponentCategory.Cargo, 2f, 12f);
        Add(c, "default-design-fuel-tank-1500", "Fuel tank (1500)", ComponentCategory.FuelTank, 60f, 70f);
        Add(c, "default-design-crew-quarters-10", "Crew quarters (10)", ComponentCategory.Structure, 5f, 22f, 3);
        Add(c, "default-design-battery-2t", "Battery bank", ComponentCategory.Structure, 8f, 6f);
        Add(c, "flashpoint-design-fusion-reactor", "Fusion reactor", ComponentCategory.Reactor, 100f, 40f);
        Add(c, "default-design-raptor", "Raptor drive", ComponentCategory.Engine, 70f, 45f, 3);
        return new ShipSpec("tachi", "Tachi-class Corvette", "Fast light corvette / gunship, aluminium armour (Pulsar 3)",
            38f, 7.5f, 6.5f, ArmourSpec.FromBelt(ArmourMaterial.Aluminium, 3 * PulsarArmourScale), c, BulkheadMm: 8f);
    }

    public static ShipSpec Leonidas()
    {
        var c = new List<ComponentSpec>();
        Add(c, "flashpoint-design-sensor", "Sensor array", ComponentCategory.Sensor, 6f, 20f);
        Add(c, "default-design-beam-fire-control", "Fire control", ComponentCategory.Sensor, 2f, 6f, 3);
        Add(c, "default-design-bridge-well", "Bridge (well)", ComponentCategory.Bridge, 20f, 70f);
        Add(c, "flashpoint-design-laser-ir", "IR laser", ComponentCategory.Weapon, 30f, 50f, 2);
        Add(c, "flashpoint-design-torpedo-tube", "Torpedo tube", ComponentCategory.Weapon, 18f, 40f, 2);
        Add(c, "flashpoint-design-pd-mount", "PD mount", ComponentCategory.Weapon, 6f, 10f);
        Add(c, "flashpoint-design-ciws", "CIWS", ComponentCategory.Weapon, 3f, 6f, 2);
        Add(c, "flashpoint-design-magazine", "Magazine", ComponentCategory.Magazine, 110f, 110f);
        Add(c, "default-design-cargo-hold-1t", "Cargo hold", ComponentCategory.Cargo, 3f, 40f);
        Add(c, "default-design-fuel-tank-3000", "Fuel tank (3000)", ComponentCategory.FuelTank, 150f, 180f);
        Add(c, "default-design-crew-quarters-25", "Crew quarters (25)", ComponentCategory.Structure, 14f, 80f, 2);
        Add(c, "default-design-battery-2t", "Battery bank", ComponentCategory.Structure, 10f, 8f);
        Add(c, "flashpoint-design-fusion-reactor", "Fusion reactor", ComponentCategory.Reactor, 220f, 110f);
        Add(c, "default-design-raptor", "Raptor drive", ComponentCategory.Engine, 110f, 90f, 4);
        return new ShipSpec("leonidas", "Leonidas-class Cruiser", "Heavy cruiser, stainless armour (Pulsar 4)",
            80f, 14f, 12f, ArmourSpec.FromBelt(ArmourMaterial.StainlessSteel, 4 * PulsarArmourScale), c, BulkheadMm: 14f);
    }

    public static ShipSpec Tynan()
    {
        var c = new List<ComponentSpec>();
        Add(c, "flashpoint-design-sensor", "Sensor array", ComponentCategory.Sensor, 4f, 12f);
        Add(c, "default-design-beam-fire-control", "Fire control", ComponentCategory.Sensor, 2f, 6f, 2);
        Add(c, "default-design-bridge-system", "Bridge (system)", ComponentCategory.Bridge, 16f, 55f);
        Add(c, "flashpoint-design-autocannon-heavy", "Heavy autocannon", ComponentCategory.Weapon, 9f, 14f, 6);
        Add(c, "flashpoint-design-mirv-launcher", "MIRV launcher", ComponentCategory.Weapon, 20f, 35f, 2);
        Add(c, "flashpoint-design-missile-rack", "Missile rack", ComponentCategory.Weapon, 8f, 15f, 2);
        Add(c, "flashpoint-design-pd-improvised", "Improvised PD", ComponentCategory.Weapon, 4f, 8f, 2);
        Add(c, "flashpoint-design-magazine", "Magazine", ComponentCategory.Magazine, 60f, 60f, 2);
        Add(c, "default-design-cargo-hold-1t", "Cargo hold", ComponentCategory.Cargo, 2f, 20f, 2);
        Add(c, "default-design-fuel-tank-3000", "Fuel tank (3000)", ComponentCategory.FuelTank, 130f, 150f, 2);
        Add(c, "default-design-crew-quarters-25", "Crew quarters (25)", ComponentCategory.Structure, 12f, 60f, 3);
        Add(c, "default-design-battery-2t", "Battery bank", ComponentCategory.Structure, 10f, 8f, 2);
        Add(c, "flashpoint-design-fusion-reactor-small", "Fusion reactor (small)", ComponentCategory.Reactor, 120f, 50f, 2);
        Add(c, "default-design-raptor", "Raptor drive", ComponentCategory.Engine, 80f, 60f, 6);
        return new ShipSpec("tynan", "Tynan-class Heavy Gunship", "Belter heavy gunship, stainless armour (Pulsar 3), composite belt",
            64f, 12f, 10f, new ArmourSpec(
                new(ArmourMaterial.StainlessSteel, 63f), new(ArmourMaterial.Composite, 40f), new(ArmourMaterial.StainlessSteel, 32f),
                new(ArmourMaterial.StainlessSteel, 27f), new(ArmourMaterial.StainlessSteel, 23f)), c, BulkheadMm: 12f);
    }

    public static IReadOnlyList<ShipSpec> All => new[] { Xerxes(), Tachi(), Leonidas(), Tynan() };
}

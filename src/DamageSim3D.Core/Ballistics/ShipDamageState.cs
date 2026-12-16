using DamageSim3D.Core.Model;

namespace DamageSim3D.Core.Ballistics;

public enum ModuleCondition
{
    Intact,
    Damaged,
    Destroyed,
}

/// <summary>Cumulative damage on one ship across shots.</summary>
public sealed class ShipDamageState
{
    public float[] Hp { get; }
    public float[] MaxHp { get; }
    public bool[] OnFire { get; }
    public bool[] Leaking { get; }
    public bool[] Detonated { get; }
    public int[] PlateHits { get; }
    public int ShotsFired { get; set; }

    /// <summary>Phase 7: kg left in each contents block (<see cref="ShipModel.ContentsBlocks"/>); null for a ship without phase 7 state.</summary>
    public float[]? ContentsKg { get; }

    /// <summary>Phase 7: whether each contents block has been breached; null for a ship without phase 7 state.</summary>
    public bool[]? BlockBreached { get; }

    /// <summary>Phase 7: kg of burnable structure left per module (<see cref="Module.BurnableMassKg"/>); null for a ship without phase 7 state.</summary>
    public float[]? BurnableKg { get; }

    /// <summary>Phase 7: whether each module's burnable structure is burning (a metal fire); null for a ship without phase 7 state.</summary>
    public bool[]? MetalFire { get; }

    /// <summary>Phase 7: kg left per burnable material block (<see cref="ShipModel.BurnableBlocks"/>); null when the ship has none.</summary>
    public float[]? BurnableBlockKg { get; }

    /// <summary>Phase 7: whether each burnable material block is burning; null when the ship has none.</summary>
    public bool[]? BurnableBlockFire { get; }

    public ShipDamageState(ShipModel ship)
    {
        if (ship.BurnableBlocks.Count > 0)
        {
            BurnableBlockKg = ship.BurnableBlocks.Select(b => b.MassKg).ToArray();
            BurnableBlockFire = new bool[ship.BurnableBlocks.Count];
        }
        if (ship.HasContentsState)
        {
            ContentsKg = ship.ContentsBlocks.Select(b => b.MassKg).ToArray();
            BlockBreached = new bool[ship.ContentsBlocks.Count];
            BurnableKg = ship.Modules.Select(m => m.BurnableMassKg).ToArray();
            MetalFire = new bool[ship.Modules.Count];
        }
        int n = ship.Modules.Count;
        Hp = new float[n];
        MaxHp = new float[n];
        for (int i = 0; i < n; i++) Hp[i] = MaxHp[i] = ship.Modules[i].MaxHp;
        OnFire = new bool[n];
        Leaking = new bool[n];
        Detonated = new bool[n];
        PlateHits = new int[ship.Plates.Count];
    }

    private ShipDamageState(ShipDamageState o)
    {
        Hp = (float[])o.Hp.Clone();
        MaxHp = (float[])o.MaxHp.Clone();
        OnFire = (bool[])o.OnFire.Clone();
        Leaking = (bool[])o.Leaking.Clone();
        Detonated = (bool[])o.Detonated.Clone();
        PlateHits = (int[])o.PlateHits.Clone();
        ShotsFired = o.ShotsFired;
        ContentsKg = (float[]?)o.ContentsKg?.Clone();
        BlockBreached = (bool[]?)o.BlockBreached?.Clone();
        BurnableKg = (float[]?)o.BurnableKg?.Clone();
        MetalFire = (bool[]?)o.MetalFire?.Clone();
        BurnableBlockKg = (float[]?)o.BurnableBlockKg?.Clone();
        BurnableBlockFire = (bool[]?)o.BurnableBlockFire?.Clone();
    }

    public ShipDamageState Clone() => new(this);

    public ModuleCondition Condition(int module) =>
        Hp[module] <= 0f ? ModuleCondition.Destroyed : Hp[module] < MaxHp[module] ? ModuleCondition.Damaged : ModuleCondition.Intact;

    public float HealthFraction(int module) => MaxHp[module] > 0 ? Math.Clamp(Hp[module] / MaxHp[module], 0f, 1f) : 0f;

    public int CountWhere(ModuleCondition c)
    {
        int n = 0;
        for (int i = 0; i < Hp.Length; i++) if (Condition(i) == c) n++;
        return n;
    }
}

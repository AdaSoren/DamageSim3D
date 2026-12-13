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

    public ShipDamageState(ShipModel ship)
    {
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

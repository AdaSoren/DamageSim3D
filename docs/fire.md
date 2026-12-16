# Fire and oxygen

This page explains how fires in the adaptive gas / fire sim ([gasfire.md](gasfire.md)) respond to oxygen: how the O₂ level sets
how fast and how hot a fire burns, how leaked oxidiser (liquid oxygen, peroxide) gets into a compartment's air, and how burning
structure (a metal fire) burns over time. Every number here is a field of `GasFireConfig` or of the caller's materials. The engine
ships no materials.

## What each space tracks

Every gas block (a hull space, a module interior, and each fine cell of a refined patch) holds three species, in whole 1 µg
units:

* **O₂**: the oxidiser in the air.
* **Inert**: nitrogen plus combustion products.
* **Fuel**: the ship's liquid fuel (one species, blended from the fuel tanks' contents).

The block also holds a temperature. Pressure follows from `p = m·R·T / V`. New in this change, the sim also holds, per module, the
**burnable structure** (metal) that is still to burn, and whether it is burning.

Fuel burns in fine cells only. Each burning cell takes the O₂ it needs (`StoichO2PerFuel` kg per kg of fuel) from its own gas. The
products join the inert gas, and part of the heat warms the cell.

## Oxygen level

The O₂ level of a cell is its O₂ **mass fraction** Y (normal air: `O2MassFraction`, 0.232).

| Effect | Rule | Constants (defaults) |
|---|---|---|
| Lighting and going out | A cell burns only while Y ≥ `MinO2Fraction` and p ≥ `MinBurnPressure`. Below that it starves and goes out. | 0.12; 15 kPa |
| Burn rate | rate = min(`MaxCellBurnRate`, `BurnRateBase` + `BurnRatePerKgFuel`·fuel) × φ, with φ = min(`MaxOxygenBurnFactor`, (Y / 0.232)^n) | n = `OxygenBurnRateExponent` 1; cap 4 |
| Flame temperature cap | `FlameTemperatureCap` + `EnrichedFlameTemperatureGain` × e | 2200 K + 800 K × e |
| Ignition temperature | `IgnitionTemperature` × (1 − `EnrichedIgnitionDrop` × e) | 600 K (or the fuel's own); 0.25 |

Here e = clamp((Y − 0.232) / (1 − 0.232), 0, 1) is the **enrichment**: 0 in normal or leaner air, 1 in pure O₂.

What this means:

* **Normal air** (φ = 1, e = 0) burns as before.
* **Lean air** burns more slowly. Just above the limit, φ is about 0.5, so a fire fades before it goes out instead of
  stopping suddenly. A burning patch then starves as it uses up its O₂.
* **Enriched air** burns up to 4× faster. Less nitrogen soaks up the heat, so the flame gets hotter (up to 3000 K in pure O₂).
  Fuel also lights at a lower temperature.
* **Why linear in Y:** the burning rate of a diffusion flame grows roughly in proportion to the oxygen concentration of the air
  it draws in. One exponent keeps that simple and tunable.

Total pressure counts only through `MinBurnPressure` (and through the amount of O₂ a cell holds), not through φ.

Set `OxygenBurnRateExponent`, `EnrichedFlameTemperatureGain` and `EnrichedIgnitionDrop` to 0 to get the older model back
exactly. Those three values also give the old config fingerprint, so snapshots saved before this change still load with such a
config (`DamageSnapshot.ConfigFingerprint` leaves a newer field out while it holds that value).

## Leaked oxidiser

A placed ship's contents block ([placed-ship.md](placed-ship.md)) can hold an oxidiser. A material is an oxidiser when it gives
`MaterialSpec.OxidiserFraction`, or `fire.oxidiserFraction` in a materials file: the kg of O₂ it releases per kg leaked. Liquid
oxygen is 1; high-test peroxide is about 0.47. Without the field, a material is not an oxidiser and the gas sim ignores its leaks,
as before.

When a hit makes a contents block lose oxidiser (`HitReplay3D.ContentsLost`, its vented plus spilled kg), the gas sim decides
where it goes:

1. **Into the module's space.** The leak enters that space's air: `OxidiserFraction` of it as O₂ and the rest as inert gas. It
   enters at ambient temperature, because it boils off on warm structure. It is spread over the space's fine cells and remainder
   by volume, so a fire already burning there gets the extra O₂ at once and burns faster and hotter.
2. **To vacuum.** If the space is already below `LeakVentBelowPressure` (5 kPa), it is open to space, so the leak goes straight
   overboard. A space that is holed but still holds pressure takes the leak in, and its holes vent it with the rest of its air
   over the next steps ("partly sealed").
3. **Too much for the space.** A leak raises the space to at most `LeakMaxPressure` (3 atm). The rest is taken to boil off
   overboard. A liquid pool that boils over time is not modelled.

The ledger books every leak as injected (`InitialO2` / `InitialInert`), and books the part that goes overboard as vented, so
`CheckConservation()` still balances exactly. The events `OxidiserLeak` and `OxidiserVented` say what happened.

The solver's rule at the hit is unchanged: a gas or cryogen is "vented" and a liquid is "spilled". The gas sim takes both.

## Metal fires

A module with burnable structure (`ComponentSpec.BurnableMassKg`, whose material has a heat of combustion) is lit by the solver
at a hit, as before (`EventKind.MetalFire`). **Nothing burns at the hit.** The hit that lights it sets
`ShipDamageState.MetalFire` and adds one `ContentsLossRecord` with `BlockIndex` −1, the structure's key and 0 kg (the ignition
marker); `ShipDamageState.BurnableKg` is unchanged. All of the structure then burns over elapsed game time.

In c993db1 the solver also burned that hit's HP share of the structure at once, and half of it when the hit
destroyed the module. The gas sim then took the damage state's lower figure as its starting point. So a destroyed magazine
lost half its structure at the hit on every path, and with the gas sim off nothing burned after that.

### With the adaptive gas sim on

* **Where:** in the module's space, using that space's air (its coarse remainder).
* **Rate:** `MetalBurnRate` × burnRateScale × ((1 − s)·φ + s) kg/s. Here s is the module's `SelfOxidisedFraction`, φ is the
  oxygen factor above, and burnRateScale is the material's `fire.burnRateScale` (else 1).
  * φ = 0 when the air is below `MetalMinO2Fraction` (0.08: metals burn in leaner air than hydrocarbons) or below
    `MinBurnPressure`.
  * The self-oxidised share s needs no air, so it burns even in vacuum.
* **Oxygen:** the air-fed part takes `StoichO2PerKg` kg of O₂ per kg of metal from the space. That is the material's value,
  else `MetalStoichO2PerKg` (0.66, magnesium to MgO). This O₂ is bound into solid oxide; the ledger counts it as `BoundO2`.
* **Heat:** `HeatRetainedFraction` of the metal's heat of combustion warms the space's air, up to the flame cap.
* **Damage:** the module takes `FireDamagePerKgFuel` × its fire vulnerability per kg burned, and is flagged `OnFire`.
* **Going out:** the fire goes out when its rate falls to 0 (starved, event `MetalFireOut`) or its metal is used up. A later
  qualifying hit can light it again.
* **Damage state:** `ShipDamageState.BurnableKg` and `MetalFire` follow the sim, so the solver sees what is left.
* **Catch-up:** elapsed-time catch-ups burn metal in their big steps too. The step length is limited to `CatchUpFireAccuracy`
  of the time the metal, or the space's spare O₂, lasts. One call and a chopped gap give bit-identical results.

Ledger: metal `InitialMetal = held + BurnedMetal`; O₂ `InitialO2 = held + vented + burned + BoundO2`.

A gas sim fed records without a damage state (`GasFireSim.ApplyShot(replay)`) lights a module's metal fire from any record
with `BlockIndex` −1. A record with `BurnedKg` > 0 (an older or hand-made one) is still taken off the metal first.

### With the adaptive gas sim off

`DamageSession` without the adaptive model (`adaptive: false`, or `SetAdaptive(false)`) still burns lit structure over elapsed
time, in `AdvanceTo`, `CatchUp`, the timed `Fire(shot, gameTimeS)` and `Advance(seconds)`. It uses
`GasFireSim.BurnMetalWithoutGas(ship, state, config, seconds)`, which a caller with its own loop can also call:

* **Rate:** `MetalBurnRate` × burnRateScale kg/s, the rate in normal air (φ = 1, so the self-oxidised share makes no
  difference).
* **Air:** there is no air to use up, so the fire never starves; it burns until its structure is gone. `MetalFire` then goes
  off.
* **Damage:** none. The gas-off model has no fire damage over time for fuel either.

For example, a destroyed magazine with 18.3 t of magnesium structure, at the default 0.05 kg/s: 5 kg after 100 s and all of
it after about 4.2 days of game time. With the gas sim on, it burns at that rate or slower, as the space's oxygen allows.

## Several burnable materials per module (`ComponentSpec.Burnables`)

`BurnableMassKg` gives a module one burnable structure of one material. A module built from several materials (a polymer
shell and a magnesium frame, one block per material as Pulsar sends them) lists them instead:

```csharp
new ComponentSpec("mag", "Magazine", ComponentCategory.Magazine, massKg, volumeM3, hp)
{
    Burnables = new[] { new BurnableSpec("hdpe", 600f), new BurnableSpec("magnesium", 2000f), new BurnableSpec("glass", 300f) },
};
```

* `BurnableSpec(string? MaterialKey, float MassKg) { Material }`: kg of that material. The key is resolved through the ship's
  table and the database; a `Material` wins over the key. A block burns only when its material has a heat of combustion. The
  glass above has none, so it is kept with 0 kg of fuel.
* Each block is a **fuel species of its own** (`ShipModel.BurnableBlocks`, ship-wide index; `Module.BurnableBlocks`). It
  burns with its own material's numbers, under the same rules as a metal fire:
  * heat of combustion;
  * O₂ demand (`StoichO2PerKg`, else `MetalStoichO2PerKg`);
  * rate scale (`fire.burnRateScale`).

  So the polymer takes about 3.4 kg of O₂ per kg and the magnesium 0.66, and both draw on the same space's air.
* **Ignition:** each block lights by the metal-fire rule: a hit taking `MetalIgnitionHpShare` of the HP, or a hit on a burning
  or destroyed module. A hit on a module where one block already burns also lights the others.
  * Each ignition logs `EventKind.MetalFire` ("<module> <key> burning").
  * It adds a `ContentsLossRecord` with 0 kg and `BlockIndex` = −2 − the block's index
    (`BallisticSolver3D.BurnableBlockRecordIndex`; `BurnableBlockOfRecord` reads it back). −1 stays the single
    `BurnableMassKg` structure, and ≥ 0 are contents blocks.
* **State:** `ShipDamageState.BurnableBlockKg` and `BurnableBlockFire` (null when the ship has no blocks). With the gas sim:
  `GasFireSim.BurnableBlockKg(block)` and `BurnableBlockBurning(block)`. The gas sim's ledger counts all species together
  (`InitialMetal`, `BurnedMetal`, `BoundO2`).
* **Gas sim off:** every lit block burns at `MetalBurnRate` × its rate scale in normal air, as a metal fire does.
* **Rules:**
  * Give `BurnableMassKg` or `Burnables`, not both: the builder throws `ArgumentException`. It also throws for a negative
    or non-finite mass, and for a block with neither key nor material.
  * Every block uses the metal-fire limits (`MetalMinO2Fraction` 0.08, `MetalBurnRate` × scale). A polymer that needs
    richer air or burns faster needs that in its material's `fire.burnRateScale`. Per-material minimum O₂ is not modelled.
  * The module's `SelfOxidisedFraction` applies to every block, as to the single structure.

Snapshots: a ship with burnable blocks adds their kg and lit flags after the module section, and the blocks are in the model
fingerprint. Ships without `Burnables` keep their exact bytes, fingerprints and results (all old tests pass unchanged). A
snapshot taken before blocks were added does not load into the ship with blocks (different fingerprint, refused with a reason).
The wrapper should then rebuild the session from health, as it does when a model changes.

## Snapshots and compatibility

* **Ships without contents or burnable structure:** snapshot and determinism bytes are unchanged. With the three oxygen terms at
  0, their fire results are bit-identical to the older model.
* **Ships with burnable structure:** the gas state adds a metal section (the metal ledger, kg left and lit flag per module).
  Their snapshots from before this change no longer load.
* **Default config:** it has a new fingerprint, because the default physics changed.

## Not modelled

* Leaked fuel (as opposed to oxidiser) entering the gas sim. Tanks are still filled from the config.
* A liquid oxidiser pool that boils off over time.
* Cold boil-off gas cooling a fire.
* A metal fire lighting fuel nearby, or being lit by a gas fire. Only hits light metal.
* With the gas sim off: oxygen, vacuum and fire damage for metal fires (see above).
* Oxygen partial pressure as such: the O₂ mass fraction stands in for it. The sim has one gas constant, so the mass fraction
  and the mole fraction are the same.

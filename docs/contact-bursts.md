# Contact bursts with the warhead's own fragments

A fragmentation warhead that goes off on contact with a roof or a hull is a charge plus its case fragments. Before this
change DamageSim3D had no input for the fragments, and a contact charge (the `HESH` warhead the Pulsar wrapper uses for a
contact `BlastHit`) never opened the plate it sat on. `ProjectileSpec.Fragments` (null by default: every result unchanged)
adds both.

Code: `WarheadFragmentsSpec` in `src/DamageSim3D.Core/Ballistics/ProjectileSpec.cs`; `HeshImpact`, `HeBlast` and
`WarheadFragments` in `BallisticSolver3D.cs`. Tests: `tests/DamageSim3D.Tests/ContactBurstTests.cs`.

## The problem, reproduced

`ContactBurstTests.Reproduce_ContactBurstOnARoof_BeforeAndAfter` builds a warehouse the way a wrapper would: a placed hull
30 m × 20 m × 10 m with 3 mm structural-steel walls and roof (`ShipSpec.Stations`), and one hold (`ComponentSpec.Solids`,
a box of goods 3 m high on the floor, 110 HP: the wrapper's cargo HP). A 10 kg charge goes off on the roof, straight above
the goods, translated as the wrapper translates a `BlastHit`:

| shot | before | after (with `Fragments` = 1,000 × 5 g at 1.8 km/s) |
|---|---|---|
| contact `BlastHit` → HESH, 10 kg | scab spall only, **0 module hits, hold 110 → 110 HP (100 %)** | roof breached, 6 module hits, hold 110 → 0 HP (destroyed) |
| `BlastHit` at standoff 0 → HE, 10 kg | roof breached, hold destroyed | roof breached, hold destroyed |
| HESH, 1 kg, on a 30 mm roof | | roof holds (1 kg breaches 10.5 mm), every 5 g fragment (≈ 13 mm) stopped: hold 100 % |

**Why the hold was untouched.**

1. A HESH charge only scabs the inner face of the plate: 16–64 scab fragments in a 45° cone with a fixed range of 5 m.
   It never opens the plate, even when the charge is far stronger than the plate. On a 3 mm roof a 10 kg charge
   (which breaches 33 mm as HE) was treated as if the roof held.
2. Its blast stays outside (`ExternalBlast`, half the charge). That blast only damages weapon and sensor mounts; nothing
   inside the hull feels it.
3. The warhead's own case fragments had no input. The wrapper's notes say so ("the burst's own fragment spec is not used:
   DamageSim3D throws its own").

So anything more than 5 m below the struck plate got nothing. The hits Pulsar saw were scab segments and plate hits, not
module damage. A plain HE burst breaches thin plates and was not affected.

## The fix: `ProjectileSpec.Fragments`

```csharp
var contact = new ProjectileSpec("HESH (10 kg)", WarheadType.HESH, calibreMm, massKg, 300f, ExplosiveKg: 10f, HeshPenetrationMm: rating)
{
    Fragments = new WarheadFragmentsSpec(count: 1000, massKg: 0.005f, speedMs: 1800f),
};
```

`WarheadFragmentsSpec(int count, float massKg, float speedMs)`: all three > 0 and finite, otherwise
`ArgumentOutOfRangeException`. `PenetrationMm(speed)` gives one fragment's penetration, and `KineticEnergyJ` the total.

With `Fragments` set, an HE or HESH contact burst:

- **Breaches the plate** when `HeBlastPenetrationMm` (10.5 √kg TNT mm RHA) ≥ the plate's RHA thickness, struck from outside.
  HESH then takes the HE path: the verdict is `HeBreach`, and a hull `BreachRecord` is added when breaches are recorded.
  The scab is not thrown, because the plate is gone.
- **Blast inside:** the same internal overpressure as an HE breach (radius 0.8 + 1.4 ∛kg m, peak 20 + 45 ∛kg HP, a quarter
  behind a plate), from 0.3 m inside the hole.
- **Fragments:** the caller's fragments replace the solver's own pattern. They are thrown evenly in all directions.
  - Those heading outward leave, drawn as short `HeFragment` segments.
  - Those heading in go through the hole. If the plate held, each must perforate it (RHA / cos θ) with its own penetration;
    the rest are stopped.
  - Inside they fly until stopped, up to the ship's diameter (no fixed 3–5 m range). They damage every module they cross
    with the existing fragment rule, 1 + 0.25 × KE (kJ) HP, and lose penetration in modules and bulkheads.
  - At most 64 rays (`WarheadFragmentsSpec.MaxTraced`) are traced; each carries count / 64 of the fragment mass for damage.
- **Unchanged:** the external blast on exposed mounts, and the HESH scab when the plate holds.
- **Fragment penetration** is De Marre for a steel sphere of the fragment's mass:
  P = 100 v^1.4283 m^0.7143 / (K^1.4283 d^1.0714), d in dm, K = `FragmentDeMarreK` = 2400 ("verify": a compact steel chunk;
  real fragments are irregular and penetrate somewhat less). 10 g at 1.5 km/s gives about 16 mm.

Without `Fragments` nothing changes: no new random draws, and the same fingerprint (`ProjectileSpec.Fingerprint` adds the
fragments only when set). Every golden and regression test still passes.

## For the wrapper

Pass Pulsar's fragment spec for a fragmentation warhead's `BlastHit` (its count, mass and speed) as `Fragments` on the
round. Pulsar can then stop sending the same fragments as separate merged `KineticHit`s, or keep them for fragments that
arrive from a stand-off burst.

## Internal detonations

An explosive detonation **inside** the hull at a module, for example a magazine cook-off, a scuttling charge, or a warhead
that got inside. Before this there was only a `BlastHit` fused on the outer hull. It goes through the same session,
replay, gas / fire and snapshot paths as a shot.

```csharp
var det = new InternalDetonationSpec(moduleIndex: mag, explosiveKg: 651f, seed: 42)
{
    Fragments = new WarheadFragmentsSpec(300, 0.02f, 1400f),   // optional
    // Point = new Vector3(...),        // default: the module's bounding-box centre
    // DestroysModule = false,          // default true (a cook-off)
    // BlastRadiusM = 30f,              // default 5 × ∛kg
    // BlastPeakDamage = 300f,          // default 20 + 45 × ∛kg HP
};
HitReplay3D r = session.Detonate(det, gameTimeS);           // or session.Detonate(det), or new BallisticSolver3D().Detonate(ship, state, det)
```

`InternalDetonationSpec(int moduleIndex, float explosiveKg, ulong seed = 1)`:

| property | meaning | valid values (else `ArgumentOutOfRangeException`) |
|---|---|---|
| `ModuleIndex` | the module it goes off in | 0 .. modules − 1 (checked when resolved) |
| `ExplosiveKg` | charge, kg of TNT | finite, > 0 |
| `Seed` | seed of the blast and fragment directions | |
| `Fragments` | optional case fragments (`WarheadFragmentsSpec`) | |
| `Point` | burst point (ship coordinates) | default: module box centre |
| `DestroysModule` | the module itself is destroyed | default true |
| `BlastRadiusM`, `BlastPeakDamage` | blast reach and damage at the burst point | finite, > 0 / ≥ 0; defaults below |

What it does (`BallisticSolver3D.Detonate`):

1. **The module** is destroyed (`DestroysModule`), with the usual hazards: a magazine may chain, a tank leaks and burns,
   burnable structure lights, and contents are lost.
2. **Blast:** damage falls as (1 − d/r)² from `BlastPeakDamage` at the burst point to 0 at `BlastRadiusM`, and is a quarter
   behind a plate. Distances use the modules' exact solids. The default reach is
   `InternalDetonationSpec.DefaultBlastRadiusPerCubeRootKg` × ∛kg = 5 ∛kg m. It was chosen so the damage matches Pulsar's
   own cook-off rule (destroyed within 2.5 m × ∛kg, damaged within 5 m × ∛kg; "verify").
3. **Structure:** 48 blast rays (`BallisticSolver3D.InternalBlastRays`) find the nearest plate in each direction within the
   reach. A plate at distance d is breached when 10.5 √W_eff mm RHA ≥ its RHA / cos θ, with W_eff = W min(1, (0.5 ∛W / d)³).
   That is the same Hopkinson cut the wrapper uses for a stand-off burst. Each plate is counted once. A breach is
   logged (`Perforation` event, a `BreachRecord` for the gas sim) and so is a plate that holds (`NonPenetration`).
4. **Fragments:** with `Fragments`, up to 64 rays fly from the burst point until stopped. Dense modules (a magazine) absorb
   them.
5. **Replay:** verdict `ShotVerdict.InternalDetonation`, first event `EventKind.InternalDetonation`, detonation segments
   for the blast rays, `ShipDamageState.ShotsFired` + 1. The replay goes into the session's recent hits, the gas sim gets
   its breaches, and the snapshot holds the result like any hit's.

Example (Xerxes, the 651 kg TNT of Pulsar's cook-off test, in its magazine; `InternalDetonationTests`):

| | modules destroyed / damaged (of 19) | plates breached | breach records |
|---|---|---|---|
| inside the magazine, default reach (32 m) | 16 / 3 | 18 (bulkheads and hull) | 45 |
| the same charge as an HE `BlastHit` on the outer hull above it (wrapper translation) | 16 / 1 | the hull, then 90 fragments of 27 kg | 153 |
| Pulsar's distance rule (2.5 ∛kg = 21.7 m) | 19 / 0 | | |
| 0.5 kg in the cargo hold, `DestroysModule = false` | 0 / 5 | 0 | 5 |
| 5 kg in the hold / with 800 × 10 g fragments | 5 / 4 → 7 / 3 | 0 | 0 |

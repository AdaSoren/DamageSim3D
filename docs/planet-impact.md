# Whole-planet asteroid impact

`src/DamageSim3D.Core/Planet/` simulates an asteroid hitting an ocean on a full 3D Earth, using the same idea as the gas
and fire model: big blocks that split into small ones where something is happening and merge back when it calms down,
with exact integer ledgers. It is pure C#, has no UI dependencies and is deterministic.

The main design goal was **speed**: the whole impact has to resolve in about a minute of real time on a laptop at
6 threads. It does, at every resolution offered:

| preset | finest block | real time (6 threads) | crater stops growing at | transient crater (depth / radius / volume) | after settle |
|---|---|---|---|---|---|
| coarse | 1 km | **2–4 s** | 20 s | 1.34 km / 3.0 km / 22 km³ | 0.97 km / 4.0 km / 23 km³ |
| medium (default) | 500 m | **9–16 s** | 20 s | 2.24 km / 4.5 km / 54 km³ | 1.40 km / 5.0 km / 50 km³ |
| fine | 250 m | **45–52 s** | 19 s | 2.21 km / 4.25 km / 45 km³ | 1.32 km / 5.25 km / 47 km³ |

Ranges are from repeated runs on a busy laptop (other jobs running). The full benchmark, with block counts by level and the
crater over time, is in [planet-benchmark.txt](planet-benchmark.txt).

![Medium preset cross-section](planet-impact-medium.png)

*Medium preset, cross-section through the impact point, 40 km wide. Top: when the crater stopped growing (t = 20 s). Bottom:
after the late ejecta landed and the settle ran. Blue = water, tan = sediment, light brown = crust, red-brown = mantle,
yellow = impactor. Darker colours mean a block is only part full. Thin lines are block edges, so the octree levels show
(500 m around the crater, then 1 km and 2 km). Dotted lines mark the original sea level and sea floor. The bar is 5 km.
Pictures for the other presets: [coarse](planet-impact-coarse.png), [fine](planet-impact-fine.png).*

## How to run

- **One run:** `/usr/bin/dotnet run --project src/DamageSim3D.Viewer -c Release -- --planet --preset medium`. Prints progress,
  then real time, block counts by level, ejecta, crater, energy and ledger lines and a markdown table row.
- **All presets** one after another, then a table: `--planet --all`. Add `--history` for the crater over time.
- **Picture:** `--planet-screenshot out.png [--preset X]` writes the two-panel cross-section (with `--all`, one file per
  preset, named `out-<preset>.png`).
- **3D pictures:** `--planet-screenshot3d out.png [--preset X] [--width N]` writes `out-cutaway.png`, `out-settled.png`
  and `out-earth.png` (see [3D view](#3d-view)).
- **Determinism check:** `--planet --determinism [--steps 250]` runs the same short run at 1 and at 6 threads and compares
  hashes of the complete state.
- **Options:** `--threads N` (capped at 6), `--angle 45` (degrees from horizontal), `--slope 12` (settle slope),
  `--simtime S`, `--print S`, and `--set Field=Value` for any `PlanetConfig` field (repeatable).
- **Colonies:** `--colonies sample` (eight demo colonies from inside the crater to 2,500 km away) or
  `--colonies file.json` assesses colonies after the run, prints a table per colony and, with `--planet-screenshot3d`, marks
  them on the settled cut-away and the whole-Earth view (see [Colonies](#colonies)).
- **Test:** the medium preset runs as an opt-in test with `DAMAGESIM_BENCH=1 /usr/bin/dotnet test -c Release`. It is
  skipped by default.

## 3D view

![Cut-away at the end of excavation](planet-3d-cutaway.png)

![Cut-away after settling](planet-3d-settled.png)

![Whole Earth with the impact site](planet-3d-earth.png)

Made with

    /usr/bin/dotnet run --project src/DamageSim3D.Viewer -c Release -- --planet --preset medium --planet-screenshot3d docs/planet-3d.png

which runs the medium preset as usual (same results; rendering is outside the timed part) and writes three 1440 px PNGs:

- `planet-3d-cutaway.png`: the crater region when the crater stopped growing (t = 20 s), a 30 × 30 km slab 13 km deep with
  the quarter facing the camera removed, so you see the bowl and, on the two cut faces, ocean, sediment, crust and
  mantle. The ~280,000 ejecta parcels still in flight are drawn as points (tan for rock, pale blue for water) at their
  ballistic positions at that moment.
- `planet-3d-settled.png`: the same view after the late landings and the settle. No parcels are left in flight.
- `planet-3d-earth.png`: the whole Earth with one octant cut away to show the layers, and the impact site ringed. The
  crater is far too small to see at this scale; the caption gives its size and how far 90 % of the landed ejecta went.

How it renders: `PlanetRender3D` in the core library is a CPU ray caster (no display, no GPU; about 3 s at 6 threads).
The viewer's SDL window is a 2D ImGui renderer and cannot draw this offscreen, so the pictures do not use it.
Every 250 m column over the slab is walked down through the octree leaves, adding up its rock and water thickness.
A block within 1 % of its resting masses counts exactly from the layered sphere; a disturbed block counts its volume
fractions × its height. The result is a rock surface and a water surface, interpolated between columns, that hold the
same volumes as the blocks. Rays step against those surfaces. Rock is lit by a sun with shadows, plus ambient light
with ambient occlusion. Water absorbs light along the path (translucent, with a little surface reflection). Barely
filled blocks (spray and dust still on the grid) show as haze. Rock colour comes from the block at the point: resting
blocks use the layer at that radius, disturbed blocks their mix of materials. That is why a few disturbed blocks show
as squares of blended colour on the cut faces.

Limits of the picture: columns are filled from the bottom, so overhangs and airborne slabs of the grid are not drawn
as such; their volume is added to their column. Parcel positions use uniform gravity from the launch point, which is
accurate over the 20 s shown. Each point is jittered within half a finest block, because parcels leave from block
corners and otherwise sit on the 500 m lattice.

## Model

### The planet

- **Layers**, from the centre: core (to 3,480 km), lower and upper mantle, 7 km of oceanic crust, 500 m of sediment and a
  4 km ocean. The lower-mantle density is chosen so the total is the Earth's mass (5.972e24 kg).
- **At rest:** gravity, potential and hydrostatic pressure are tabulated against radius (5 m steps over the top 150 km).
- **Block masses** come from the exact cube ∩ shell volumes, split between children with whole-tonne rounding, so the
  resting planet is in balance block by block.

### The octree

- **Domain:** a cube of 32 × 32 × 32 blocks of 512 km (16,384 km across) around the Earth.
- **Levels:** each split halves the edge: level 9 = 1 km, level 10 = 500 m, level 11 = 250 m. Neighbours never differ by
  more than one level (2:1 balance).
- **Splitting:** a block splits when its speed, its pressure change, its fill or its mix of materials passes a threshold
  for the next level down. The finest level is allowed within 8 km of the impact point; further out, the allowed block size
  grows with distance (⅛ of the extra distance). So the crater is fine, the shock region around it is medium (1–8 km) and the
  rest of the planet stays in 512 km blocks.
- **Merging:** when all eight children are below a third of their thresholds, and balance allows.
- **Sleeping:** a block that is slow (< 2 cm/s), has a steady pressure and is within 5 MPa of its resting pressure stops
  being processed until a neighbour changes it. A still but compressed block must not sleep (it would stay compressed for
  ever).
- **Dynamic zone:** blocks more than 60 km from the impact point never move. They act as the absorbing far field and always
  show their resting state.

### What a block holds

- **Mass** of each material (core, mantle, crust, sediment, water, impactor) in whole tonnes.
- **Momentum** (three numbers).
- **Energy** in whole kJ, measured from the resting state. It includes kinetic, elastic and thermal energy. Thermal
  energy is whatever is left after the other two.

### Equation of state

- **Cold pressure:** a Tait curve around the resting state, p = P_rest + (P_rest + K/n)(φⁿ − 1), with no tension.
  K and n come from the mix of materials (rock K = 10–300 GPa, water 2.2 GPa).
- **Compression φ:** relative to rest. Material arriving in a block first fills that block's resting empty space (the sky,
  or the empty part of a surface block) without compressing anything. Only the excess compresses.
- **Heat:** adds Grüneisen pressure, Γ·E_thermal / V.

### Flow between blocks

- **Faces:** each face between two blocks gets an acoustic Riemann solution, giving a contact speed and a contact pressure.
- **Gravity:** applied in a well-balanced way through the resting pressure at the face, so the resting planet does not move.
  Blocks above the sea surface (no resting mass) feel gravity directly.
- **Mass:** moves donor-cell in whole tonnes. No block gives away more than 80 % of its mass in one step.
- **Momentum:** carried by the moving mass, plus pressure forces.
- **Energy:** the donor's share of energy, plus pressure work p·u. Each tonne that moves exchanges m·ΔΦ (its change in
  potential) between the potential ledger and the receiving block.
- **Rock strength:** for slow (< 30 m/s), solid-dominated blocks, cohesion (1 MPa) plus friction 0.1 × the lithostatic load
  (resting pressure less the pore-water pressure). This resists pressure differences between blocks and stops slow
  motion. Friction uses the resting load, not the shock overpressure; otherwise a compressed zone holds itself up.
- **Energy clamp:** a block's kinetic plus elastic energy may not exceed its energy by more than the shortfall it already
  had at the start of the step. So motion can never make energy, but a block compressed beyond what it paid for can still
  re-expand.
- **Time step:** CFL 0.4 on block size ÷ (speed + sound speed), at most 0.1 s. The early 17 km/s phase takes about 12 ms
  steps; rock sound speed (4–6 km/s) then sets about 30 ms (500 m) or 20 ms (250 m).

### The impactor

- 1.5e12 kg in a 500 m-radius sphere at 17.01 km/s (½mv² = 2.17e20 J).
- It starts just above the sea surface in finest-level blocks, spread by volume and moving straight down. `ImpactAngleDeg`
  tilts it for oblique impacts.

### Ejecta

- **Launch:** a block becomes a ballistic parcel when it is moving outward (radially) faster than 300 m/s and is above the
  sea surface or less than 30 % full. All its mass, momentum and energy go into the parcel, in whole units.
  - The parcel starts at the block's **lowest point**, not its centre.
  - Incoming material (the impactor) moves inward, so it is never launched and never counted as escaping, although
    17 km/s is above escape speed.
- **Flight:** closed-form Kepler arcs under the planet's point-mass gravity. At launch, the landing time, landing point and
  landing velocity (back at the launch radius) are worked out once; nothing is integrated per step. Parcels wait in a queue
  ordered by (landing time, id).
- **Escape:** an outward parcel with positive orbital energy escapes at launch and goes into the escaped ledger.
- **Landing:** each parcel lands on the first block at least half full below the landing point, filling only that block's
  free room. The rest goes into the next block up the radial line, and so on. Landing never compresses the surface block.

### "The crater has stopped changing"

- **Measuring:** every simulated second, the crater is measured from the **missing solid mass per column** (crust, sediment,
  mantle, core; the impactor counts as fill), not from "the first half-full block".
  - **Depth:** the mean missing depth of the columns within 1 km of the centre.
  - **Radius:** where the averaged profile falls below 10 % of its deepest value.
  - **Volume:** the missing volume inside that radius.
- **Stopping:** the run stops when, after at least 5 s and with a crater of at least 0.5 km³, the missing volume and the
  depth each grew by less than 3 % over the last 4 s. A shrinking crater (wall collapse has begun) also counts as stopped,
  because the hydro is not trusted with the collapse (see below).

### Freeze and settle (the cheap end of the run)

1. **Freeze:** all block motion stops. Its kinetic energy (about 2 % of the impact) becomes heat. This is exact, because
   block energy already includes it.
2. **Late landings:** every parcel still in flight lands, in landing-time order (closed form, so this is instant).
3. **Settle:** this stands in for the crater collapse (the modification stage) instead of simulating it.
   - **Columns:** finest-level columns within 8 km of the impact point are relaxed until no neighbouring solid surfaces
     differ by more than tan(12°) × the column width.
   - **Moves:** rock moves in whole tonnes from the top of the higher column onto the surface of the lower one. Water
     displaced by arriving rock moves up its column.
   - **Energy:** every move pays m·ΔΦ into the receiving block as heat, so both ledgers stay exact.
   - **Cost:** it converges in 5–100 sweeps and takes well under a second.
   - **The slope:** 12° is an effective angle that represents the strong weakening of rock during large-crater collapse.
     It is the main control on the final depth (see sensitivity below).

## Ledgers and guards

- **Mass** (whole tonnes, per material):
  - `initial = Σ blocks + Σ parcels in flight + escaped`
- **Energy** (whole kJ, relative to the resting planet):
  - `initial = Σ block energy + potential ledger + Σ parcels + escaped`
  - The initial energy is the impactor's kinetic energy plus its potential energy above sea level.
- **Exact:** every transfer moves whole units between two containers, so both ledgers balance exactly.
  `PlanetImpactSim.CheckLedgers()` returns an empty string when they do. It is checked every 200 steps (a drift stops the
  run) and at the end of every run. Drift has been **0** in every run.
- **Guards** (each stops the run with a clear message):
  - **Energy budget:** "non-potential" energy (everything but the potential ledger) above 2 × the impact energy. This is the
    check that would have caught the Pulsar4X gravity leak. Here it stays at 0.91–1.001: potential energy goes up (raised
    rim, ejecta blanket), never down.
  - **Energy split:** blocks holding more than 50 % of the impact energy as "negative heat" (kinetic + elastic above their
    energy). The total can be exact while the split is wrong, and the budget ratio cannot see that. With the clamp turned off,
    this guard trips at t = 4 s.
  - **Memory** above 5 GB, **wall clock** above 900 s, simulated time above 300 s, or a collapsed time step.
- **Determinism:** fixed chunking for the parallel passes, reductions summed in chunk order, serial regrids in node
  order, and a (time, id) landing order. The complete state hash is identical at 1 and 6 threads (checked at 40 steps in
  the tests and 250 steps from the CLI).

## What made it fast

Profiled per phase (topology, derive, faces, gather, ejecta, regrid, checks), then fixed the real hot spots:

- **An equation-of-state bug from the earlier attempt:** a sky block holding a trace of water counted as compressed solid,
  so it had a 46 km/s sound speed and limited every step to 7 ms. Fixing it (material first fills resting empty space) made
  runs 6 × faster.
- **Closed-form ejecta:** the earlier per-step leapfrog over ~150,000 parcels was half the run time. Now each parcel costs
  one Kepler solution and one queue operation.
- **Neighbour lists** are invalidated only for blocks next to a split or merge, not for the whole tree. Split, merge and
  sleep decisions run in parallel and are applied serially in node order.
- **Face lists** are rebuilt when the tree changes, and otherwise at most every 2nd step when blocks wake or sleep.
  Newly woken blocks already exchange with their awake neighbours meanwhile. Measured cost: about 1 % in crater depth and
  volume; every 3rd step cost 5–8 %, so 2 is the default (`TopologyLag`).
- **The run stops when the crater stops growing** (about 20 s of simulated time), and the collapse is settled cheaply.
- **A bug fixed on the way:** a helper that grew work arrays did not keep their contents. When the awake list outgrew its
  capacity, earlier entries were lost, and moving blocks silently skipped steps (seen as kinetic-energy dips).

The fine preset spends its time on faces (≈30 %), gather (≈20 %), topology (≈15 %), derive (≈12 %), regrid (≈5 %),
ejecta (≈5 %) and the end of the run (≈8 %).

## Results

### Crater over time (medium preset)

| sim time (s) | real time (s) | depth (m) | radius (km) | volume (km³) | grid KE / impact |
|---|---|---|---|---|---|
| 2 | 0.3 | 793 | 2.5 | 6.3 | 9.0 % |
| 5 | 1.7 | 1810 | 3.0 | 23.6 | 6.8 % |
| 10 | 4.4 | 2181 | 4.0 | 43.9 | 4.1 % |
| 13 | 8.0 | 2195 | 4.0 | 48.0 | 3.1 % |
| 16 | 10.6 | 2227 | 4.5 | 53.0 | 2.3 % |
| 20 | 15.4 | 2238 | 4.5 | 54.0 | 1.6 % |

The depth is nearly final by 10 s; the crater keeps widening slowly until about 16 s.

### Where the energy goes (medium)

- **When the crater stopped growing:**
  - 75 % is in ejecta still in flight (vapour, melt and water spray, with their heat)
  - 14 % is heat in the blocks, 8 % potential energy (raised material), 1.6 % grid kinetic energy
  - 0.65 % has escaped
- **After the late landings and the settle:** 73 % heat in the dynamic zone, 18.5 % landed outside the 60 km zone, 7 %
  potential energy.
- **Escaping mass:** about 6e9 kg (0.4 % of the impactor mass).
- **Launched ejecta:** 1.3e14 kg in about 300,000 parcels, mostly ocean water.

### Sensitivity (medium preset)

- **Settle slope:** 6° → 0.89 km deep, 6.0 km radius; 12° (default) → 1.40 km, 5.0 km; 20° → 1.91 km, 4.5 km;
  30° → 2.21 km (almost unchanged from the transient crater).
- **Oblique impact at 45°:** a smaller crater, 1.08 km deep, 4.0 km radius, 22 km³ (0.87 km deep after the settle).
  20 % of the impact energy escapes, mostly impactor material leaving downrange. Same real time (11 s). The crater is still
  measured around the impact point; the downrange offset is not tracked.

### Resolution

- **Medium and fine agree** on the transient depth (2.24 vs 2.21 km) and radius (4.5 vs 4.25 km). Volumes differ by about
  17 % (54 vs 45 km³).
- **Coarse (1 km)** resolves the 1 km impactor with a single block and gives a crater about half as deep. Use it for quick
  looks only.
- **A 125 m level is not offered:** it would need about 8 × the blocks of the fine preset (≈9 GB), over the memory limit.

## Assumptions and limits

- **First-order hydro on cubes.** Donor-cell flow is diffusive. At 250 m the transient crater floor is ragged, with
  finger-like streaks where rock meets vapour (visible in the fine picture). The column-averaged crater measures smooth
  this out.
- **Energy split error at fine resolution.** In strong compressions a block's elastic energy can exceed the work it
  received. This is a known weakness of simple Godunov schemes. The total stays exact, and the clamp stops it from turning
  into motion. It is reported as "energy split error":
  - 0.3 % of the impact energy (coarse), 0.5 % (medium), up to 12 % (fine, in a compressed zone a few km under the crater
    floor).
- **No crater collapse in the hydro.** Left running, the nearly strengthless walls flow back in and overshoot into a central
  mound (numbers in the comparison below). So the run stops when the crater stops growing, and the collapse is the slope relaxation above. The
  final depth depends mainly on its slope angle.
- **The ocean cavity is frozen open.** In reality it refills within minutes and sends out a tsunami; neither is modelled
  after the freeze. The crater measures count solid material only, so water does not affect them.
- **Simple materials.** One Tait/Grüneisen law per material. There is no vaporisation, melting or phase change, and
  no porosity beyond "partly full block". Strength is cohesion plus friction on the lithostatic load, a crude stand-in for
  damage mechanics.
- **Ejecta physics:**
  - Ejecta fly without air drag. Each parcel lands at its launch radius.
  - Water that lands is mixed into the block it lands in.
  - A parcel that lands outside the 60 km dynamic zone heats that block but does not move it.
- **Gravity** inside the dynamic zone uses the resting planet's field (no self-gravity of moved mass). That is fine for a
  crater 10 km across.
- **Water in the breccia.** After the settle, thin water-bearing layers stay trapped under the slumped rock
  (water-saturated breccia).

## Colonies

![Colonies near the crater, after settling](planet-colonies-3d.png)

![Colonies around the impact point](planet-colonies-earth.png)

*Medium preset with the eight sample colonies (`--colonies sample --planet-screenshot3d`). Top: the settled cut-away with a
pin per colony in view (footprint ring on the surface, numbered head). Bottom: numbered dots on the globe (those under the
impact marker are left out) and, on the right, a north-up map of all colonies on a log distance scale with rings for the
crater, 6 psi airblast, third-degree burns and 1 psi. The key under each picture lists every colony. Colours: green intact,
yellow light damage, orange heavy damage, red destroyed.*

A planet run can assess colonies after the impact. Colonies never change the simulation: with no colonies (the default)
nothing is evaluated and the run is bit for bit the same as before. With colonies, `Finish()` fills
`PlanetImpactSim.ColonyReports`, one report per colony.

Code: `src/DamageSim3D.Core/Planet/Colonies/` (`ColonyModel.cs`, `ImpactEffects.cs`, `ColonyDamage.cs`) and
`PlanetImpactSim.Colonies.cs`. The 3D markers are in `PlanetRender3D.Colonies.cs`.

### Using it

```csharp
var cfg = PlanetConfig.Preset("medium");
cfg.Colonies = ColonyPresets.Sample();               // or your own List<ColonySite>
cfg.ImpactLatitudeDeg = 0; cfg.ImpactLongitudeDeg = 0;
var sim = new PlanetImpactSim(cfg);
while (sim.Step()) { }
sim.Finish();
foreach (var r in sim.ColonyReports) Console.WriteLine($"{r.Name}: {r.CasualtyFraction:P1} killed, cause {r.MainCause}");
```

- `sim.EvaluateColonies(list)` assesses any other list against the same run.
- `ColonyDamageModel.Evaluate(ColonyImpactContext.ClosedForm(impactor), list)` assesses colonies without a simulation, using
  Collins crater scaling and the Collins ejecta law.
- `new ImpactEffects(impactor).Radii()` gives the airblast, thermal, seismic and ejecta radii of an impactor on their own.
- **Heading and air burst** (optional, null by default = results unchanged): `ImpactorSpec.ComesFromDeg` is the compass
  direction the impactor comes FROM, clockwise from north (a body from the NW is 315), and orients the pattern downrange;
  `ImpactorSpec.AirBurst` (`AirBurstSpec.WithFraction(heightM, share)` or `WithEnergy(heightM, joules)`) releases part or
  all of the energy in the air (Collins eqs. 54–58 blast, a point-source fireball), the rest makes a smaller crater. Planet
  runs: `PlanetConfig.ImpactComesFromDeg`, `PlanetConfig.AirBurst`. See [Impactor heading and air bursts](impactor-heading-airburst.md).
- **Elongated impactors** (optional, null by default = results unchanged): `ImpactorSpec.Penetrator` (`PenetratorSpec`, or
  `ImpactorSpec.Rod(mass, length, diameter, speed, angle)`) makes a nose-first rod dig in (Tate / hydrodynamic penetration)
  and release its energy deeper: bigger crater, stronger shaking, less blast. See
  [Elongated impactors](impactor-heading-airburst.md#elongated-impactors-rods).
- **Validity floor:** `ImpactEffects.Validity` / `ColonyImpactContext.Validity` / `ColonyDamageReport.ModelValid` are false
  for impactors below 1 km/s, 5 km/s (fireball) or 1 t TNT (all options). The numbers are still worked out; branch on the
  flag and use a simpler model below it. See [Validity floor](impactor-heading-airburst.md#validity-floor-slow-and-light-impactors).
- Viewer: `--planet --colonies sample|file.json`. JSON format (either full colonies or a preset placed by distance and bearing):

```json
{ "impactLatitudeDeg": 0, "impactLongitudeDeg": 0,
  "colonies": [
    { "name": "Harbour", "preset": "colony", "distanceKm": 40, "bearingDeg": 330 },
    { "name": "Camp", "latitudeDeg": 1.2, "longitudeDeg": 0.4, "footprintRadiusM": 300, "population": 900,
      "structures": [ { "kind": "habitat", "count": 8, "hardness": "Light", "occupancy": 1 },
                      { "kind": "mine", "count": 1, "hardness": "Heavy", "burialDepthM": 200 } ] } ] }
```

Presets: `outpost` (2,000 people, 400 m footprint, light modules and a 270 m deep mine), `colony` (250,000 people, 2 km,
including buried shelters 20 m down) and `large` (5 million people, 8 km, towers, shelters 30 m down and a hardened command
bunker 100 m down).

### Data model and the Pulsar4X colony

The model mirrors what Pulsar4X knows about a colony, without referencing Pulsar4X. A Pulsar4X colony's installations are laid
out by `ColonyLayoutBuilder` into one `ColonyLot` per installed design; `ColonyStructure` is one lot.

| DamageSim3D | Pulsar4X source | notes |
|---|---|---|
| `ColonySite.Name` | the colony entity's `NameDB` | |
| `ColonySite.Population` | sum of `ColonyInfoDB.Population` (species → count) | species are not told apart |
| `ColonySite.LatitudeDeg`, `LongitudeDeg` | none | Pulsar4X colonies have no position on their body; the wrapper has to choose one |
| `ColonySite.FootprintRadiusM` | `ColonyLayout.LengthM × WidthM` | radius of the same area: √(L·W/π) |
| `ColonySite.OutdoorFraction` | none | share of people outdoors; default 5 % |
| `ColonyStructure.Kind` | `ColonyLot.Kind` (the shape's `ShapeSite.Kind`, else `FacilityFootprints.KindOf`) | "habitat", "mine", "industry", "power", ... |
| `ColonyStructure.Count` | `ColonyLot.Count` | installations of the design |
| `ColonyStructure.HeightM` | `FacilityFootprint.HeightM` (`ShapeSite.HeightM`) | information only |
| `ColonyStructure.FootprintM2` | `FacilityFootprint.AreaM2` | information only |
| `ColonyStructure.UnitMassKg` | `ComponentDesign.MassPerUnit` (`ColonyLotView.UnitMassKg`) | information only |
| `ColonyStructure.BurialDepthM` | `FacilityElevation`: pieces and cuts below Y = 0 | a zone rise's `Base` × the site height; the base mod's mine shaft goes to −6 × 45 m = −270 m, which the presets use |
| `ColonyStructure.Hardness` | none | to be chosen from the kind or from the zone materials (`ColonyZoneView.Materials`): steel and concrete → Heavy |
| `ColonyStructure.Occupancy` | none | share of the people inside; for example from the habitats' population support |
| `ColonyStructure.BlastStrengthPa` | none | optional override of the class's blast strength |

Pulsar4X fields that are ignored: `OperationalCount` (damaged or switched-off installations count like working ones), the
lot positions inside the layout and the side cut (structures are spread evenly over the footprint), the zones, their
materials and mass shares, the ground under the colony (`ColonySceneBuilder` regolith and rock), the hex map
(`ColonyHexMapDB`), stockpiles (`ComponentStockpile`, `OrdinanceStockpile`, `FighterStockpile`), workforce, life support,
bonuses and the body's own gravity and air (the formulas use the Earth's).

### How the damage is worked out

Everything uses the run's own impactor (`ImpactorMassKg`, `ImpactorRadiusM`, `ImpactSpeed`, `ImpactAngleDeg`, and the optional
`ImpactComesFromDeg` and `AirBurst` described in [Impactor heading and air bursts](impactor-heading-airburst.md); the density is
mass over volume, 2,865 kg/m³ for the reference asteroid). Entry losses in the air are ignored (Collins' drag formula gives
under 1 % speed loss for a 1 km stony body). Distances are along the surface (great circle) from the impact point. All
constants are in `ImpactEffectConstants`.

1. **Crater and collapsed rim.** Everything inside the simulation's crater (the larger of the transient and the final
   radius: 5.0 km for the medium preset) is destroyed, and the share destroyed falls linearly to 0 across a rim zone out to
   1.25 × that radius (the collapsed rim and overturned flap). Burial does not help. Without a simulation the crater comes
   from Collins scaling on rock: D_tc = 1.161 (ρi/ρt)^⅓ L^0.78 v^0.44 g^−0.22 sin^⅓θ, final D = 1.17 D_tc^1.13 / D_c^0.13
   (D_c = 3.2 km).
2. **Ejecta deposit.** Thickness t = A / r³ (the power law of McGetchin et al. 1973 as used by Collins: A = D_tc⁴ / 112). With
   a simulation, A is fitted to the simulation's own ejecta: V = the solid volume (crust, sediment, mantle, impactor; not
   water) the run landed or has in flight beyond the transient crater radius R, and A = V R / 2π, so the law holds exactly
   that volume outside R. For the medium preset V = 3.8 km³ and A = 2.7e12 m⁴, about 21 × less than Collins' land-target
   value (5.9e13 m⁴): most of what the ocean impact throws out is sea water. Inside R the rim thickness is used. Thick
   deposits stand for roof collapse, burial and the heavy ballistic blocks that fall near the crater. Buried structures need
   (1 + depth / 2 m) times as much.
3. **Airblast.** Collins' surface-burst fit: p = (p_x r_x / 4 r₁)(1 + 3 (r_x / r₁)^1.3) with p_x = 75 kPa, r_x = 290 m and
   r₁ = r / E_kt^⅓ (E in kt of TNT), and the peak wind u = (5p / 7P₀) c₀ / √(1 + 6p / 7P₀). Each hardness class has the
   overpressure that destroys half of it (table below). Buried structures need (1 + depth / 2 m) times as much.
4. **Thermal radiation.** Fireball radius R_f = 0.002 E^⅓, luminous efficiency η = 3e-3, exposure φ = f η E / (2π r²),
   where f is the share of the fireball above the horizon on the curved Earth: h = (1 − cos(r / R_E)) R_E,
   δ = arccos(h / R_f), f = (2/π)(δ − (h/R_f) sin δ). Beyond about 391 km the whole fireball is below the horizon and nothing
   arrives. Thresholds are given for 1 Mt and scale as E_Mt^⅙ (× 6.1 for the reference impact). Ignited structures lose
   80 % (spreading fires and fire storms are not modelled). Anything under 0.3 m of cover is spared.
5. **Seismic shaking.** Magnitude M = 0.67 log₁₀ E − 5.87 (7.76 for the reference impact). Effective magnitude at distance:
   M − 0.0238 r_km below 60 km (eq. 41a), M − 0.0048 r_km − 1.1644 from 60 to 700 km (41b), and M − 1.66 log₁₀ Δ − 6.399
   from 700 km on (41c), where Δ = r / R_E is the epicentral angle in radians (the paper's definition of Δ, used with its
   eqs. 4, 37 and 49; its worked example only works out with radians: a Ries-scale impact in L.A. gives an effective magnitude
   of about 3 at Denver, a Chicxulub-scale one about 4.3 at New York, against 0.1 and 1.4 with degrees). The published fits
   do not join: the effective magnitude drops by 0.28 at 700 km (from M − 4.524 to M − 4.807) and by 0.02 at 60 km. This is
   kept as published; both are drops, so shaking still never grows with distance. The effective magnitude becomes a Modified
   Mercalli intensity through Collins' Table 2 (after Richter 1958), piecewise linear through the middle of each row at the
   mean of its intensities:

   | Richter magnitude | 0–1 | 1–2 | 2–3 | 3–4 | 4–5 | 5–6 | 6–7 | 7–8 | 8–9 | 9+ |
   |---|---|---|---|---|---|---|---|---|---|---|
   | Mercalli (Table 2) | none | I | I–II | III–IV | IV–V | VI–VII | VII–VIII | IX–X | X–XI | XII |
   | point used (magnitude → intensity) | 0.5 → 1 | 1.5 → 1 | 2.5 → 1.5 | 3.5 → 3.5 | 4.5 → 4.5 | 5.5 → 6.5 | 6.5 → 7.5 | 7.5 → 9.5 | 8.5 → 10.5 | 9.5 → 12 |

   The "none" row is given intensity I (the scale here runs 1–12); the curve is clamped at I below and XII above. Each class
   has the intensity that destroys half of it (this project's values). Burial does not help.

Each mechanism gives, per structure class, a share destroyed through a fragility curve: 1 / (1 + (x₅₀ / x)^4.8) for
overpressure, heat and ejecta (about a log-normal with β = 0.35), and 1 / (1 + exp(−(I − I₅₀) / 0.45)) for the Mercalli
intensity. "Damaged" uses a third of the destroying level (2 intensity units lower for shaking; for surface structures the
airblast damage level is at most 6.9 kPa, where windows break).

| class | airblast, half destroyed | heat, half burnt (1 Mt value; × 6.1 here) | ejecta, half destroyed | Mercalli, half destroyed |
|---|---|---|---|---|
| Light (prefab, domes, light frame) | 24 kPa (3.5 psi) | 6.7e5 J/m² (plywood flames) | 0.15 m | 9.8 |
| Medium (wall-bearing, halls) | 41 kPa (6 psi) | 1.3e6 J/m² | 0.5 m | 9.5 |
| Heavy (reinforced concrete, steel frame) | 140 kPa (20 psi) | 2.7e6 J/m² | 1.5 m | 10.5 |
| Hardened (bunkers) | 700 kPa (100 psi) | does not burn | 4 m | 11.3 |

The airblast levels are this project's choices, compared with Collins' Table 4 (air blast damage, after Glasstone & Dolan
1977): glass windows shatter at 6.9 kPa; wood frame buildings lose interior partitions and roofs at 22.9 kPa and almost
completely collapse at 26.8 kPa (Light, 24 kPa, sits between); multistorey wall-bearing buildings crack severely at 38.5 kPa
and collapse at 42.6 kPa (Medium, 41 kPa, sits between); highway truss bridges distort at 100 kPa and collapse at 121 kPa;
multistorey steel-framed office buildings reach extreme frame distortion and incipient collapse at 273 kPa. Heavy (140 kPa)
also stands for reinforced concrete and so is set below the steel-frame row; Table 4 has no row for blast-hardened
structures (Hardened, 700 kPa). None of the levels was changed by the comparison. The heat, ejecta and Mercalli levels,
the fragility spreads, the lethalities, the burial factor and the fire loss are this project's choices, not from the paper.

**Combining.** Each colony is sampled at 19 fixed points spread evenly over its footprint (a sunflower pattern, no random
numbers); structures and people are spread evenly too. At each point the mechanisms act as independent hazards: a structure
survives only if it survives all five. The share of people killed: people inside a structure die with the mechanism's
lethality times the share that mechanism destroys (crater 1.0, ejecta 0.6, airblast 0.5, heat 0.3, shaking 0.2), combined
over mechanisms the same way; people outdoors are treated like a light structure for blast and ejecta, and half of those
with third-degree burns die. People are spread over the structures by `Occupancy` (or by count when no structure has one).

**Outputs** (`ColonyDamageReport`): structures destroyed and damaged (shares, by count), casualties (share and number), the
main cause, a level (intact, light, heavy, destroyed), per structure kind the share destroyed in total and by each mechanism
alone, per mechanism its share of the destroyed structures and of the casualties (the combined totals are split in
proportion to each mechanism's hazard −ln(1 − p)), and what arrives at the colony centre (crater share, ejecta thickness,
overpressure, wind, heat, fireball share above the horizon, effective magnitude, Mercalli intensity, seismic arrival time).
The main cause is the mechanism with the largest share of the casualties (or of the destroyed structures if almost nobody
died). The level is "destroyed" at 90 % of structures or people lost, "heavy" at 25 %, and "light" at 2 % of structures
destroyed, 25 % damaged or 0.1 % of people killed.

### Results for the sample colonies (medium preset)

| colony | km | people | structures destroyed | killed | main cause | overpressure | heat | Mercalli | ejecta |
|---|---|---|---|---|---|---|---|---|---|
| Crater Outpost | 2.5 | 2,000 | 100 % | 100 % | crater | 327 MPa | 717 MJ/m² | 9.7 | 30 m |
| Rim Station | 8 | 2,000 | 97.4 % | 78.7 % | ejecta | 22.7 MPa | 717 MJ/m² | 9.6 | 5.4 m |
| Ridge Mine | 12.5 | 2,000 | 91.4 % | 73.5 % | ejecta | 8.2 MPa | 662 MJ/m² | 9.4 | 1.4 m |
| Harbour | 40 | 250,000 | 92.0 % | 52.4 % | airblast | 605 kPa | 64 MJ/m² | 8.1 | 4 cm |
| New Kiruna | 120 | 250,000 | 81.8 % | 38.9 % | airblast | 61 kPa | 6.3 MJ/m² | 7.0 | 1.6 mm |
| Capital | 300 | 5,000,000 | 0.4 % (89 % damaged) | 0.2 % | airblast | 12 kPa | 0.34 MJ/m² | 5.8 | 0.1 mm |
| Far Plains | 800 | 250,000 | 0 % (2 % damaged) | 0 % | none | 3.1 kPa | 0 | 2.2 | |
| Far Reach | 2,500 | 5,000,000 | 0 % | 0 % | none | 0.85 kPa | 0 | 1.3 | |

Buried structures make the difference near the crater: at Ridge Mine (12.5 km) every surface structure is gone but 90 % of
the 270 m deep mine survives; at Harbour (40 km) 2 % of the shelters 20 m down are lost against 100 % of the surface
buildings. The heat outdoors kills to about 170 km.

### Radii for the reference asteroid (Collins et al. 2005 formulas)

1.5e12 kg, 500 m radius (2,865 kg/m³), 17.01 km/s, 45°: E = 2.17e20 J = 51,865 Mt. These are checked by
`ColonyDamageTests.ImpactEffects_ReferenceAsteroid_MatchCollinsEquations` against values worked out separately from the same
equations (tolerance 1 %):

| quantity | value |
|---|---|
| fireball radius / time of maximum radiation | 12.0 km / 0.71 s |
| fireball entirely below the horizon beyond | 391 km |
| seismic magnitude | 7.76 |
| overpressure at 100 km / 300 km | 87.6 kPa / 12.1 kPa |
| windows break (6.9 kPa) | 437 km |
| light / medium / heavy structures half destroyed by airblast | 199 / 148 / 79 km |
| heat at 100 km | 9.5 MJ/m² |
| clothing ignites / plywood flames | 122 / 145 km |
| third- / second-degree burns | 174 / 209 km |
| Mercalli IX / VII (Table 2) | 21 / 123 km |
| effective magnitude (Mercalli) at 30 / 100 / 300 km | 7.04 (8.6) / 6.11 (7.1) / 5.15 (5.8) |
| effective magnitude (Mercalli) at 700 / 1,000 / 3,000 km | 2.95 (2.4) / 2.69 (1.9) / 1.90 (1.2) |
| transient / final crater on rock (no water) | 10.4 / 14.2 km across |
| ejecta 1 m / 10 cm thick (Collins law, rock target) | 47 / 102 km |

Airblast, heat and shaking depend only on the energy, so they are the same at 45° and 90°. Note the simulated crater is in
the sea floor under 4 km of water; Collins' water-layer formula would slow a 1 km body to 1.5 % of its speed (vertical) or 0.3 % (45°)
before it reaches a 4 km deep floor, which is not what the 3D simulation shows, so the simulated crater is used whenever there is one.

**Checked against the paper.** The formulas were checked against the text of Collins et al. (2005): fireball radius
(eq. 32), time of maximum radiation (33), thermal exposure (34), the fireball share above the horizon (36–37), the E^⅙
scaling of the ignition thresholds and the Table 1 values (39: first-, second- and third-degree burns at 0.13, 0.25 and
0.42 MJ/m², plywood 0.67, clothing 1.0 for 1 Mt), seismic magnitude (40), effective magnitude (41a–c), the seismic arrival
speed (42), the ejecta law (43–47), the airblast and wind (54, 57, 59), the crater scaling (1.161, 1.25, 1.17 D_tc^1.13 /
D_c^0.13), Table 2 (magnitude to Mercalli) and Table 4 (airblast damage). An earlier version of this code used a far-field
constant chosen for continuity at 700 km and a magnitude/Mercalli table one row off from magnitude 4 up; both now follow
the paper (Mercalli VII / IX radii of the reference impact were 331 / 71 km, now 123 / 21 km). This project's own choices,
not from the paper: the damage levels of the structure classes (the airblast levels compared with Table 4 above), the
fragility curves and spreads, the lethalities, the burial factor, the thermal shielding depth, the fire loss, the "damaged"
levels, the rim zone and the colony sampling.

### Cost and determinism

- **Per colony:** about 15–20 µs (19 sample points, five mechanisms, every structure kind). 1,000 colonies take 19 ms in the
  closed-form test and 15 ms against the finished medium run.
- **Per run:** the fit of the ejecta law reads every landed parcel once (about 300,000): about 1.3 ms. The first assessment in
  a process takes about 10 ms more (JIT).
- **Medium preset, 0 against 20 colonies,** three runs each, alternating: 10.90 s and 10.65 s on average (the difference is
  noise), with the same state hash. See [colony-benchmark.txt](colony-benchmark.txt).
- **Deterministic:** no random numbers; fixed sample points; plain double arithmetic in a fixed order. The reports are bit
  for bit the same when evaluated twice, and at 1 and 2 threads (tests).

### What is not modelled

- The colonies stand on land at sea level wherever they are put. The simulated planet is a global ocean, but the water does
  not shield them, and there is **no tsunami** or ocean-impact flooding.
- **Fire storms, spreading and secondary fires** (ignited structures lose a fixed 80 %).
- **Warning, evacuation and sheltering** beyond what the burial depths and the outdoor share say.
- **Knock-on effects:** infrastructure, power, water, food, logistics, medical care, later deaths from injuries.
- **The atmosphere beyond the Collins fits:** entry breakup and air bursts only when the caller gives an `AirBurstSpec`
  (an optional helper, `AtmosphericEntry.Collins`, estimates the burst height); no weather, no blast focusing by terrain.
- **Long-term effects:** climate, dust, ozone, impact winter.
- **Real construction detail:** four hardness classes stand for every building; Pulsar4X zone materials and shapes are not
  used. Ejecta blocks are not tracked one by one near the colony; the thickness law stands for them.
- **Oblique impacts:** without a heading the effects are circular around the impact point. With
  `ImpactorSpec.ComesFromDeg` the ejecta, airblast and heat reach further downrange and less far up-range (an
  area-preserving stretch, this project's choice; see [Impactor heading and air bursts](impactor-heading-airburst.md)). The
  crater stays circular, and the simulated crater is measured around the impact point (the downrange offset is not tracked).

## Comparison with the Pulsar4X version

| | Pulsar4X (2D axisymmetric) | DamageSim3D (3D octree, medium / fine) |
|---|---|---|
| blocks | 578 coarse 400 km blocks + ~350–400 fine down to 195 m | ~120,000 (medium) / ~340,000 (fine) leaves, 512 km down to 500 m / 250 m |
| crater | ≈2 km deep, ≈6 km across, ≈25 km³ missing | transient 2.2 km deep, 8.5–9 km across, 45–54 km³; after settle 1.3–1.4 km deep, 10 km across |
| settled? | no: still moving at 9,300 s of simulated time | crater stops growing at ~20 s simulated; then freeze and settle |
| energy | gravity work reached 3,500 × the impact energy (leak) | exact ledgers; budget ratio ≤ 1.001, so no gravity leak |
| real time | ~30 min per run | 2–4 s (coarse), 9–16 s (medium), 45–52 s (fine) |

- **Same crater scale.** Both models give a seafloor crater about 2 km deep. The 3D one is wider and holds about twice the
  volume at its peak.
- **Same failure, handled differently.** Left running (medium preset, stop disabled), the 3D hydro shows the same late-time
  trouble Pulsar4X had:
  - The crater volume falls from 54 km³ at 20 s to 7 km³ at 60 s.
  - The centre overshoots into a 270 m mound at 70 s, then sloshes.
  - Grid kinetic energy climbs back from 1.2 % of the impact (30 s) to 6 % (140 s).

  The exact ledgers and the budget ratio (which falls, to 0.70) show this is not an energy leak. It is the strengthless
  collapse being unphysical. Here that stage is cut off by the "crater stopped growing" stop, and replaced by the cheap
  settle.

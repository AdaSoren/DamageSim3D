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

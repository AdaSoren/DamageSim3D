# DamageSim3D

A standalone C# prototype of armour-penetration 3D ballistics against Pulsar4X-style ships, with an interactive X-ray
hit-cam viewer.

![X-ray hit-cam](docs/xray-hitcam.png)

An optional **adaptive gas and fire simulation** vents air through breaches, sprays fuel, burns, and merges back once
settled, with exact mass bookkeeping. See [docs/gasfire.md](docs/gasfire.md). Fires respond to the oxygen level, leaked
oxidiser and burning structure (metal fires): see [docs/fire.md](docs/fire.md).

![Venting and fire](docs/gasfire.png)

A headless **whole-planet asteroid impact** mode applies the same split-and-merge block idea to a 3D Earth (core to ocean):
a 1.5e12 kg asteroid at 17 km/s, octree blocks from 512 km down to 250 m, closed-form ballistic ejecta and exact mass and
energy ledgers. The whole impact resolves in about 10 s (500 m blocks) to 50 s (250 m blocks) of real time at 6 threads.
Optional **colonies** (a Pulsar-independent mirror of Pulsar4X colonies) are assessed after the run: per colony, the share
of structures destroyed by kind, casualties and the main cause, from the simulated crater and ejecta plus the Collins et al.
(2005) airblast, thermal and seismic formulas. It costs about 15 µs per colony.
See [docs/planet-impact.md](docs/planet-impact.md#colonies). An impactor can also be given a heading (the direction it comes
from) and an air burst: see [docs/impactor-heading-airburst.md](docs/impactor-heading-airburst.md).

Closed-form **body scenes** (`DamageSim3D.Core.Bodies`, microseconds per call) cover three more cases.
`AsteroidHit` handles kinetic, chemical and nuclear (stand-off, contact, buried) hits on a rubble-pile or monolithic body: the
crater, escaping versus re-accreted ejecta, β, Δv and spin, and integrity against Q*_D. `GroundImpact` gives the crater,
layers, ejecta blanket and profile of a body hitting the ground. `ImpactCrossSection` is a drawable vertical section for
colony impacts. See [docs/body-scenes.md](docs/body-scenes.md).

## Solution layout

| Project | What it is |
|---|---|
| `src/DamageSim3D.Core` | Pure C#, no UI dependencies, deterministic. Ship auto-builder, BVH, ballistic solver and the adaptive gas / fire simulation (`GasFire/`). |
| `src/DamageSim3D.Viewer` | SDL3 + Dear ImGui desktop viewer: 3D X-ray viewport, slow-motion hit-cam, control and breakdown panels. |
| `tests/DamageSim3D.Tests` | xUnit tests: geometry, physics, warheads, determinism, performance. |

## Build, test and run

Use the system .NET 10 SDK (`/usr/bin/dotnet`):

```sh
/usr/bin/dotnet build -c Release
/usr/bin/dotnet test  -c Release
/usr/bin/dotnet run --project src/DamageSim3D.Viewer -c Release
```

Viewer command-line options:

- `--smoke` runs a headless check: every preset against every warhead, printed as a table. It needs no window and exits 0 when all is well.
- `--frames N` quits after N frames.
- `--smoke` also runs the gas / fire simulation for 3 s after a fuel-tank hit, for every preset and warhead, and requires an exact mass ledger.
- `--gasbench` runs the gas / fire benchmark (every preset × weapon, run until settled) and prints a table.
- `--planet [--preset coarse|medium|fine] [--all] [--history] [--determinism]` runs the whole-planet impact headless and prints real time, block counts, crater and ledgers; `--planet-screenshot out.png` also writes a cross-section. `--colonies sample|file.json` adds colonies: a damage table at the end, and coloured markers in the `--planet-screenshot3d` pictures. See [docs/planet-impact.md](docs/planet-impact.md).
- `--screenshot out.bmp` renders the venting + fire demo (an APHE hit on the Xerxes fuel tank), saves the framebuffer and quits. Add `--classic-demo` to get the original APHE hit-cam shot instead.

### Viewer controls

- **Viewport:** left-drag orbits, right-drag (or middle-drag) pans, the wheel zooms, Space plays or pauses. The **Front**, **Side**, **Top**, **Iso** and **Follow-Impact** buttons set the view.
- **Ship:** choose a preset (Xerxes destroyer, Tachi corvette, Leonidas cruiser, Tynan heavy gunship). The panel shows hull dimensions, armour per zone (nominal and RHA-equivalent) and BVH statistics.
- **Weapon / Warhead:** Railgun AP, Autocannon AP, APHE, HEAT, HESH or HE. Calibre, mass, velocity, length, material, filler, fuse sensitivity and delay, HEAT jet and HESH rating can all be edited.
- **Aim & Fire:** set azimuth (0 = from the bow, 90 = from port), elevation, and the aim point (X along the hull, Z vertical, Y lateral). **Fire 1** fires one shot. **Fire 10** fires a salvo scattered by the spread setting. **Random salvo** fires 10 shots from random directions. **Reset Ship** repairs the ship. Damage accumulates until you reset.
- **Gas & Fire (adaptive):**
  - on/off toggle
  - play/pause, step, +1 s, run to settle, sim speed
  - active fine blocks against the cap, step cost, vented and burned mass, fire damage, a live mass-ledger check
  - display toggles and an event list

  See [docs/gasfire.md](docs/gasfire.md).
- **Hit-cam bar:** play/pause, replay, timeline scrubber (in milliseconds of simulated time) and speed. At 1x a shot plays out over about 4 s.
- **Shot Breakdown:**
  - the verdict, the plate that was hit, impact angle, nominal and effective (LOS) thickness, available penetration, and the velocity drop
  - how many of the 9 volumetric rays touched the plate, and whether the hit was on a seam or edge
  - spall and burst fragment counts, and solve time in µs
  - a chronological event table, and the modules hit with HP before and after
  - cumulative ship status: module health bars, fires, leaks and ammo detonations

### Linux native libraries

The SDL3 and cimgui native builds on NuGet for ImGui.NET 1.91.x and SDL3-CS.Native 3.2.20 or later need glibc 2.38. Ubuntu 22.04 has 2.35. So the viewer uses:

- **SDL3-CS 3.3.7** for the managed bindings, from NuGet.
- **`native/linux-x64/libSDL3.so`**: SDL 3.5.0, built for glibc 2.29. It is the same library that Pulsar4X.Client ships for this machine. SDL is zlib-licensed. It is copied next to the executable on Linux.
- **ImGui.NET 1.90.1.1**, whose linux-x64 cimgui needs glibc 2.29.

On other operating systems the project falls back to the `SDL3-CS.Native` NuGet package.

## Core design

### `ShipLayout3DBuilder`

The builder works from a `ShipSpec`: hull length, beam and height; five armour zones (material and mm); and the components (id, name, category, mass, volume, HP). From that it builds:

- **Hull:** 7 octagonal cross-section rings, a pointed bow tip and a transom cap. The bow is sloped and the stern tapered, and the upper and lower belt plates are angled (glacis). The mesh is indexed and watertight: every edge is shared by exactly two triangles, the winding is consistent, and normals point outward. Each triangle carries a zone, material, thickness and name, for example "Broadside port belt".
- **Bulkheads:** four transverse plates (aft, engineering/midship, midship/bow, forward collision), made of structural steel.
- **Modules:** axis-aligned boxes packed into three compartments and three lanes per compartment, with no overlaps.
  - Fore to aft: sensors and fire control, weapons, and the bridge sit forward; magazines, fuel, cargo and crew sit midships; reactors and engines sit aft.
  - Reactors, magazines, the bridge and sensors ride the centre lane. Fuel, cargo, crew, engines and weapons go outboard.
- **BVH:** one hierarchy over the hull triangles, bulkheads and module boxes. It uses median splits and leaves of 4 or fewer primitives. `RaycastAll` returns hits sorted by distance and allocates nothing.

### Placed ship (caller hull, bulkheads and module solids)

Every field here is optional; with all of them null, the ship is built exactly as above. See
[docs/placed-ship.md](docs/placed-ship.md).

- **`ShipSpec.Stations`** (`HullStationSpec(X, YStarboard, YPort, ZHalf)`): the hull, linear between stations and lopsided
  where the outline is.
- **`ShipSpec.BulkheadX`**: transverse bulkheads at the given X. The spaces between them are the compartments.
- **`ComponentSpec.Solids`** (`SolidSpec`: Box, Cylinder, Sphere or Bell, with hollows, profiles and spans): a component
  placed where the caller laid it out. Its hitbox is its exact solids and its volume is theirs; the other components are
  packed around it.
- **Phase 7:**
  - contents blocks (`SolidSpec.IsContents`), each with its own material, breach and loss;
  - contents lost at the hit (`HitReplay3D.ContentsLost`, gas sim on or off);
  - `ComponentSpec.SelfOxidisedFraction`;
  - burnable structure (`ComponentSpec.BurnableMassKg`) as a second fuel (metal fires).
- **Frame:** a placed ship is built in the caller's frame as given (+X nose, +Y port, +Z up, any origin, metres). Hits,
  replays and snapshots report those coordinates.

The presets copy the component lists and armour materials of the Pulsar4X Expanse Flashpoint designs (`GameData/scenarios/expanse-flashpoint/designs/shipDesigns.json`). Pulsar's armour thickness value is scaled by 15 to give a belt in mm. Zone multipliers are bow 1.4, belt 1.0, deck 0.7, keel 0.6 and stern 0.5. Masses, volumes and hull sizes are estimates for the prototype.

### `BallisticSolver3D`

- **Obliquity:** the solver finds the exact impact point, plate normal and angle θ. Effective thickness is `t_eff = t·k_mat / cos θ`, with cos θ clamped at 0.1. Overmatch (calibre ≥ 3× plate thickness) removes the slope bonus and prevents ricochets. Between 1× and 3× calibre the slope bonus is reduced partially.
- **Volumetric shell:** a centre ray plus 8 rim rays (one shell radius out) sample the plate. The shell is resolved against the thickest LOS armour it touches, which catches seams and plate kinks. If the centre ray misses, a rim hit counts as an edge graze.
- **Ricochet:** each round has a window of impact angles (for example 70–80° for steel AP). Within the window the ricochet chance rises linearly and is rolled with a seeded RNG. A ricochet reflects the shell with most of the normal component damped, keeps 60–90% of its speed, and the bounce is traced further (up to 3).
- **Penetration:** De Marre (steel K=2400, tungsten K=1900, aluminium K=3000), capped by a long-rod hydrodynamic limit so railgun slugs stay physical. APHE loses some penetration to its filler.
  - Residual velocity after a plate is `v_r = √(v² − v_bl²)`, where `v_bl` is found by bisecting the penetration curve.
  - Modules absorb penetration in proportion to path length and fill density. Reactors and engines absorb far more than fuel tanks or cargo.
  - Steel AP is normalised by up to 4° after perforating a plate.
  - A non-penetrating hit becomes a shatter above the round's shatter velocity.
- **Spall:** every perforated plate except the exit plate throws a seeded cone of fragments, each with mass, speed and penetration. Thicker plates relative to calibre, and hypervelocity hits, give wider cones. Fragments damage modules, can pass through bulkheads if they have the penetration, and stop at the outer hull.
- **APHE:** the fuse arms when a plate's t_eff is at least the fuse sensitivity. After the fuse delay distance (or when the shell is stopped) the shell bursts. The burst is a spherical fragment cloud (70% uniform, 30% in a forward cone) plus overpressure, which is reduced by plates between the burst and a module. An unarmed APHE that fails to penetrate explodes outside.
- **HEAT:** contact fuse. A narrow jet runs along the impact axis. It consumes plates (t_eff), loses penetration through modules and with stand-off distance, and is followed by a tight 10° spall cone.
- **HESH:** works if the plate's lightly angle-weighted thickness is within the HESH rating. It throws an inner-face scab cone of 45° inward along the plate normal, without perforating the plate.
- **HE:** the blast breaches plates up to `10.5·√TNT` mm RHA, throwing internal fragments plus overpressure. Otherwise the damage stays outside: blast and fragments hit exposed weapon and sensor mounts nearby.
- **Warhead fragments** (optional `ProjectileSpec.Fragments`): a fragmentation warhead's own case fragments. With them an HE or HESH contact burst opens a plate its charge can breach, its blast goes inside, and the fragments fly until stopped. See [docs/contact-bursts.md](docs/contact-bursts.md).
- **Internal detonations:** `DamageSession.Detonate(new InternalDetonationSpec(module, kg))` (or `BallisticSolver3D.Detonate`) resolves a charge going off inside the hull at a module (a magazine cook-off): the module, the blast through the interior (weaker behind plates), the plates it can breach and optional fragments, on the same replay, gas / fire and snapshot paths as a hit. See [docs/contact-bursts.md](docs/contact-bursts.md#internal-detonations).
- **Hazards:**
  - Fuel tanks leak and can catch fire.
  - A magazine can cook off, chance-based on the hit and on accumulated damage. A cook-off is a chained detonation that damages neighbouring modules.
  - A destroyed reactor is reported as a containment breach.
  - Module state goes Intact → Damaged → Destroyed and accumulates across shots in `ShipDamageState`.
- **`HitReplay3D`** records:
  - timestamped segments for the shell, ricochets, spall, burst fragments, the HEAT jet, HESH scab, HE fragments and detonations
  - events with plate name, angle, nominal and effective mm, penetration, a penetrated flag, and velocity before and after
  - module hits with HP before and after, a destroyed flag and the source
  - the volumetric sample count, fragment counts, and solve time in µs

  `ToDeterministicBytes()` serialises everything except the wall-clock time, so the same seed gives byte-identical output.

## Hypervelocity impacts and Whipple shields

Above about 2.5 km/s (normal component) a kinetic round that perforates a plate breaks up, partly or completely, into an
expanding **debris cloud**. The change is blended smoothly up to 3.5 km/s, and results below 2.5 km/s are bit-identical to
the classic solver.

- **Shock model:** shock pressure comes from real Hugoniots. It sets how much of the round shatters or melts, the fragment
  sizes and the cone angle.
- **Next plate:** the cloud spreads over the stand-off and attacks the next plate on its axis. The plate fails if the spread
  load exceeds its rupture energy or if the largest fragment craters through it.
- **Validation:** checked against NASA's Christiansen Whipple shield ballistic limit equations (`WhippleBle`, used only in
  tests). For a 1.6 mm / 10 cm / 3.2 mm aluminium Whipple, the critical diameter is within 1.6% at 7 km/s and within 7% from
  4 to 10 km/s.
- **Solid plate comparison:** the same 4.8 mm of metal as one solid plate stops only spheres a third of that diameter.
- **Replay:** clouds are recorded in `HitReplay3D.DebrisClouds`, with an `EventKind.DebrisCloud` event and
  `SegmentKind.DebrisCloud` tracks. The X-ray viewer draws the tracks in violet.
- **Materials and targets:** aluminium is available as a projectile material. `PlateTargets` builds plate-stack test targets.
- **Switch:** set `BallisticSolver3D.HypervelocityBreakup = false` to turn the model off.

Formulas, constants, the validation table and the limits are in [docs/hypervelocity.md](docs/hypervelocity.md).

## Caller-supplied materials

Armour plates, bulkheads, modules and tank contents can be given a `MaterialSpec`: a material's density, heat capacity,
conductivity, melting point, yield and tensile strength, Brinell hardness, reflectivity and elasticity. These are the same fields,
in the same order, as Pulsar4X's `MaterialProfile`. The engine derives every solver number from them:

- the RHA factor, from a Forrestal penetration law with thermal softening;
- brittleness, shatter, ricochet and spall;
- the Hugoniot and melt pressures;
- fire vulnerability and fuel.

Armour zones can be layered (bumper, gap, main belt).

**DamageSim3D.Core ships no materials.** It has no built-in presets, no embedded materials file and no default database.
Every material comes from the caller: a ship's material table (`ShipSpec.Materials`), specs on zones, layers, modules and
rounds, or a `MaterialDatabase` the caller loads. `MaterialDatabase.Empty` plus the ship's own table is enough to build and run
a ship. The default bulkhead and projectile materials are settings too (`MaterialDatabase.WithDefaultKeys`, or a file's
`"defaults"` object); when one is needed and missing, `MaterialDefaultMissingException` says what to set.

The standalone viewer, the sample ships and the tests use a **sample materials file**,
`src/DamageSim3D.Viewer/Data/materials.json` (copied beside the viewer as `Data/materials.json`). Its numbers are exactly the
tables Core used to carry, so the sample ships give byte-identical results and snapshot fingerprints. The legacy enums
(`ArmourMaterial`, `ProjectileMaterial`) are only keys into it. Where a file has an entry, the entry wins. Materials without one
are derived from their profile, and every such fallback is logged (`ShipModel.MaterialReport`, a log sink, and the viewer's
`--materials-report`). Mods overlay more files per entry and per field (`MaterialDatabase.LoadWithMods(baseFile, folder)`).
`DamageSession.Create(spec, database)` builds and resolves everything. Formulas, constants, a per-kg comparison, the API
changes and the limits are in [docs/materials.md](docs/materials.md) ("Core ships no materials", "Materials file", "Projectile
materials", "Filling a ship from an external builder").

## Adaptive gas and fire

- **Coarse blocks:** one per module interior and one per hull space hold O₂, inert gas, fuel and a temperature. They cost nothing until breached.
- **Refinement:** the solver can record breaches. Each one splits the surrounding volume into 0.25 m fine blocks; the cap is 4000 per ship.
- **Venting:** gas vents through each hole by orifice flow. Strong vents stream out as cones of fine plume blocks, and pressure cascades through bulkhead and module breaches.
- **Fuel:** pressurised tanks spray fuel.
- **Fire:** fire cells burn fuel and O₂. They starve in sealed volumes, are blown out by fast flow, spread, and damage modules over time.
- **Merge back:** settled patches merge back into their coarse block.
- **Exact bookkeeping:** masses are integers, so split, merge and every transfer are exact. `held + vented + burned` always equals the initial mass, and the tests check this.
- **Cost:** a typical hit costs 0.15–1 ms per 20 ms step and settles in 20–55 s of simulated time, which is about 0.2–1.5 s of wall time.
- **No regular tick needed:** `DamageSession.AdvanceTo(gameTimeS)` and `Fire(shot, gameTimeS)` catch a ship up over
  the elapsed game time in one call.
  - **What happens:** fires burn on or out, spread and damage modules, and gas vents.
  - **Long gaps are cheap:** quiet leaks use big coarse steps, steady fires use sampled-rate big steps, and the rest of
    the gap is skipped once nothing can change.
  - **Chop-independent:** one 24 h catch-up is bit-identical to 24 hourly ones.
  - **Cost:** a 1 h or 24 h catch-up of a freshly hit, burning ship costs 0.25–0.55 s; the worst case found, a 7-minute
    smoulder, costs 2.3 s. See [docs/catchup-benchmark.txt](docs/catchup-benchmark.txt).

Details, assumptions and what was skipped are in [docs/gasfire.md](docs/gasfire.md).

## Damage-state snapshots

`DamageSession.SaveSnapshot()` writes the whole damage state as a compact binary snapshot:
- module HP and flags
- per-plate hit counters
- holes
- gas / fire blocks, fine cells and plumes
- the game clock

`DamageSession.TryLoadSnapshot(ship, data, config, out session, out reason)` restores it exactly: a loaded session
continues bit-identically to the original. The snapshot is the source of truth, so no hit log needs to be kept and
replayed.

- **Format:** magic `DS3S`, an integer format version, flags, fingerprints of the ship model and gas config, the game
  time, a checksum, and a deflate-compressed body.
- **Refusals:** newer versions, corrupted data, the wrong ship and the wrong config are refused with a reason; nothing
  throws.
- **Size:** about 2 KB for a ship that was hit and has settled, and 12–130 KB in the middle of a fire. It grows with
  the damaged geometry (distinct holes), not with the number of hits.
- **Recent hits:** `HitReplay3D`s for animation are kept in an optional bounded ring buffer (`RecentHits`, default 16,
  0 = off) that is not part of the snapshot.

Format, contents and versioning are in [docs/snapshots.md](docs/snapshots.md).

## Performance

`PerformanceTests` fires 1000 shots at a Xerxes, mixing all six warheads with random directions and aim points and
accumulating damage. In Release this averages about **50 µs per shot**, including all fragment tracing (around 35 fragments per shot).
The adaptive gas / fire model does not change this when it is off: a best-of-5 × 4000-shot run measured 41.0 µs/shot
against 41.1 µs/shot for the pre-gas build on the same machine.

## Units and axes

Distances are in metres, armour and calibre in mm, mass in kg and speed in m/s. Ship axes are +X bow, +Y port, +Z up, with the origin at the hull centre. A placed ship (`ShipSpec.Stations`) keeps the caller's origin: see [docs/placed-ship.md](docs/placed-ship.md#frame-origin-and-units).

## Licence

DamageSim3D is free software under the GNU Lesser General Public License, version 3 or later. See `COPYING.LESSER` and `COPYING` (the GNU GPL v3, which the LGPL builds on). Bundled SDL is under the zlib licence.

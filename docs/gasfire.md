# Adaptive gas and fire simulation

`src/DamageSim3D.Core/GasFire/` adds a block-based simulation of air, fuel and fire inside the ship. It is pure C#, has no UI
dependencies and is deterministic. It is switched on per ship through `DamageSession(ship, adaptive: true)`, or in the
viewer with the **Adaptive gas/fire sim** checkbox. When it is off, everything behaves exactly as the classic model:
fuel fires are one-shot events from the solver.

![Venting and fire](gasfire.png)

## Model

### Coarse blocks

- **What they are:** one block per module interior, plus one per hull space. There are five hull spaces, separated by the four bulkheads: aft peak, engineering, midship, bow and fore peak.
- **What each block stores:** O₂, inert gas (N₂ and combustion products), liquid fuel and a temperature. Pressure follows from `p = m·R·T / V`.
- **Space volume:** the hull volume (Simpson integral of the octagonal section) minus the module boxes, times a porosity of 0.85.
- **Module volume:** the box volume times a porosity that depends on the category. Crew quarters use 0.8, reactors and engines 0.2, fuel tanks 0.95.
- **Fuel tanks:** filled with fuel up to 90 % of the volume. The ullage is air at 130 kPa, because tanks are lightly pressurised for feed.
- **Untouched blocks cost nothing:** they are plain data. `Step()` is a flag check until something is breached or burning.

### Breaches

- **Recording:** with `BallisticSolver3D.RecordBreaches` on, the solver records every hole in `HitReplay3D.Breaches`. That covers hull perforations, bulkhead perforations by shells or fragments, module wall entries and exits (shell, jet and fragments), blast ruptures and ammunition detonations. Recording does not change the RNG sequence or the classic replay bytes.
- **Holes:** each breach becomes a `Hole` between block A and block B, or vacuum.
  - Hull breaches connect a space to vacuum.
  - Bulkhead breaches connect two neighbouring spaces.
  - Module wall breaches connect a module to its space.
- **Hole size:** shells make holes of 1.2 × calibre; fragments make 2 cm holes; HE breaches make `0.2 + 0.35·∛TNT` m holes.
- **Merging holes:** nearby holes between the same two blocks merge, adding their areas.
- **Destroyed modules:** a destroyed module is opened once by a large hole, `min(2 m², 4 % of the box surface)`.

### Refinement (split)

- **Fine cells:** around each hole, both sides are split into fine cells of 0.25 m on one global grid, so blocks never overlap. The radius is `0.5 + 3·d`, clamped to 0.6–1.75 m, and the nearest cells are taken first.
- **Taking mass:** each new cell takes exactly its volume share of the block's coarse remainder, in integer mass units.
- **Caps:**
  - 4000 active fine blocks in the whole ship, including 600 reserved for vent plumes
  - 1500 cells per block
  - at most 60 % of a block's volume refined

### Venting and flow

- **Orifice flow:** flow through a hole uses the orifice equation (choked or subsonic, Cd = 0.62) between the two block pressures.
- **No overshoot:** each step's mass is limited to 45 % of the mass that would equalise the two blocks. Block pressures are updated after each hole, so several holes between the same blocks cannot overshoot together.
- **Draining:** gas is drained through the fine cells by layered routing, a BFS from the hole mouth.
  - Every cell gives its volume share; the remainder's share enters through the patch's exposed faces.
  - Mass is passed layer by layer towards the hole. Composition and temperature are carried upwind, so a fire near the hole sees the flow.
  - Cells in the mouth (within the hole radius) move at the orifice exit speed.
  - Flows smaller than 5 % of the hole cell's gas per step skip the layering.
- **Receiving:** gas entering a block is spread outwards the same way.
- **Inside a patch:** cells relax pressure, mix turbulently (more strongly next to fire) and conduct heat to each other and to the remainder.
- **Linked compartments:** pressure flows on through any chain of breaches. Idle holes wake up when the pressure across them changes, so a bulkhead hole lets the next space drain after the first one is vented.
- **Liquid fuel:** pressurised tanks push liquid fuel through the wetted fraction of the hole, `Cd 0.3·A·√(2ρΔp)`.

### Vent plumes

- **Shape:** while a hole flows at least 0.3 kg/s, and the leak is not slow (upstream mass ÷ flow < 60 s), the outflow streams through a cone of fine blocks. A cone is 7 or 19 rays × 10 slices, with a 28° half-angle into vacuum and 16° into a space.
- **What it carries:** the plume carries mass, fuel spray, temperature and speed. Its end empties into vacuum (counted as vented) or into the next block. There, fuel spray lands on the fine cells along the cone, or on the first layers past the hole.
- **Retiring:** slow leaks retire the plume and keep leaking at coarse level, drawn as a line fan in the viewer.

### Fire

- **Lighting:** a cell burns when it has fuel, O₂ mass fraction ≥ 0.12, p ≥ 15 kPa and T ≥ 600 K. Ignition kernels hold cells at 1300 K for 1 s.
- **Ignition sources:**
  - The solver's `FuelFire` events light a kernel at the tank's breaches, on both sides of each.
  - Incendiary breaches (bursts, jets, detonations) light fuel already spilled into a space.
- **Burning:**
  - Fuel burns at `min(0.02, 0.002 + 0.5·fuel_kg)` kg/s per cell, using 3.4 kg O₂ per kg fuel.
  - The products are added to the inert gas.
  - 30 % of the 43 MJ/kg heats the gas, capped at 2200 K; the rest is treated as going into structure.
  - Gas cools towards ambient with τ = 3 s (fine cells) and 20 s (coarse remainders).
- **Going out:**
  - **Starved:** O₂ below 0.12 or pressure below 15 kPa. A sealed tank fire uses up its ullage oxygen and goes out.
  - **Blown out:** local speed above 25 m/s, typical blow-off speeds for hydrocarbon diffusion flames. Hole mouths blow out.
  - **Burned out:** no fuel left in the cell.
- **Spreading:** burning cells grow the patch into the neighbouring coarse volume, and heat conducts to fuel-bearing neighbours.
- **Damage:**
  - Each burning or hot cell damages the module it is in, or the module box next to it: 3 HP per kg of fuel burned, plus `0.4 HP/s per (T − 600 K)/1000`.
  - While the sim is on it owns `ShipDamageState.OnFire`, which means "fine cells are burning in or next to this module".

### Merge back

- **When:** a patch folds back into its coarse block when all of these hold:
  - it is at least 0.5 s old
  - nothing is burning and there are no live ignition kernels
  - every cell is within 25 K and 3 % pressure of the remainder
  - no vent plume is attached to the block, unless the block is below 2 kPa
- **Plumes:** retire when the flow is slow, as described above.
- **Settled:** `IsSettled` is true when no fine blocks are active. Slow coarse leaks may still run; they are cheap.

## Conservation and determinism

- **Integer masses:** all masses are `long` units of 1 µg. Every split, merge and transfer moves whole units from one container to another, with clamping, so mass is never created or lost through rounding.
- **The only sinks** are vented (to vacuum) and burned, both kept in `GasFireLedger`:
  - O₂: `initial = held + vented + burned`
  - fuel: `initial = held + vented + burned`
  - inert: `initial + products = held + vented`, where products = burned fuel + burned O₂
  - so in total: `mass_in = held + vented`
- **Checking:** `GasFireSim.CheckConservation()` returns an empty string when every equation balances exactly.
- **Determinism:** the simulation uses no RNG, iterates in a fixed order and uses a fixed `dt` of 20 ms. `ToDeterministicBytes()` serialises the full state; the tests compare it bit for bit.

## Assumptions and simplifications

- **Gas:** one specific gas constant (287 J/kg/K) and γ = 1.4 for every gas.
- **Temperature:** follows mass mixing. Energy is not conserved exactly (only mass is required to be).
- **No gravity or buoyancy:** fire is ventilation-limited by mixing. So fires starve fairly quickly unless a flow feeds them.
- **Fuel volume:** pools and spray in spaces do not take up gas volume. Tanks do: their gas volume shrinks as the liquid fills them.
- **Geometry:**
  - Spaces are approximated as hull sections minus module boxes, using an octagon inside-test.
  - Module walls are impermeable except at holes.
  - There is no flow straight between two modules; it always goes via the space.
- **Ullage:** tank ullage is air, not inert gas, so a fire can briefly burn inside a breached tank before it starves.
- **Fire damage** is applied by the sim directly to `Hp`. It does not trigger cook-offs or open new breaches.

## Skipped

- **Coolant blocks.**
- **Liquid spreading along surfaces:** fuel stays in the cell it lands in until the patch merges.
- **Polygon or iso-surface smoothing:** the viewer draws round discs instead.
- **Fire-driven magazine cook-off.**
- **Hot-gas wall heating of neighbouring blocks.**

## Controls (viewer, left panel → "Gas & Fire (adaptive)")

- **Adaptive gas/fire sim:** turns the model on or off. Either way you start with a fresh atmosphere.
- **Play sim / Pause sim, Step, +1 s, Run to settle, Sim speed:** control simulated time (0.05–10× real time). Gas time is separate from the hit-cam's millisecond slow motion.
- **Readouts:**
  - sim time and steps
  - active fine blocks against the cap (cells and plume)
  - peak fine blocks, patches, vent cones, active holes
  - step cost (last, average, max), with a history plot
  - vented gas and fuel (kg), burning cells, burned fuel
  - fire damage (HP) and the starved and blown-out counts
  - a live mass-ledger check
- **Display toggles:** gas cells, fire, vent cones, slow leaks, pressure labels, quiet cells, cell alpha, and a list of gas/fire events.
- **Colours:** blue = low pressure, cyan = 1 atm, white = high pressure or fast flow, orange/yellow = fire, yellow-green = fuel spray.

## Benchmarks

- **Viewer:** `/usr/bin/dotnet run --project src/DamageSim3D.Viewer -c Release -- --gasbench` prints, for every preset × weapon, a hit at the fuel tank and the smoke-test aim. It steps until settled or until 60 s of simulated time. The latest table is in [gasfire-benchmark.txt](gasfire-benchmark.txt).
- **Test:** the same benchmark runs as an opt-in test with `DAMAGESIM_BENCH=1 /usr/bin/dotnet test -c Release`. It is skipped by default.

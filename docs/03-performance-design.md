# 3. Performance design

The rules are the ones in [02-simulation-rules.md](02-simulation-rules.md), bit for bit. Because each pass
works on non-overlapping pairs, the order of work is free, and everything below follows from that.

There are two fast solvers. They are good at different things:

- **CPU** (`FallingSand.Fast`): skips resting areas, so cost follows *activity*.
- **GPU** (`FallingSand.Fast.Gpu`): brute force, so cost follows *world size*.

## Data: a cell in 16 bits, plus 16 bits of heat

```
15    11 10     6    5    4       0          15        1       0
[  Vy  ] [  Vx  ] [shade] [element]          [  heat  ] [element, top bit]
```

- A settled cell has no speed, so it needs no bit of its own: it is marked by `Vy` = -16, which is not a valid speed. That leaves
  5 bits for the element in the cell. The sixth is the lowest bit of the heat, which is always even.
- The common elements have ids below 32. Where all of them are, the sixth bit is 0, and the CPU kernels run a version that looks at half as many
  entries. Each kernel is written once and compiled for both. The version for high ids must be a method of its own: with both in one loop,
  the JIT compiler stopped inlining, and warm worlds took about 40% longer.
- Solids have no use for `Vx`, so metals keep their charge there and plants their water.
- Heat is a separate array. Where nothing is warmer or colder than its surroundings, the kernels skip the heat calculations.
- `Vy` is on top so that one arithmetic shift extracts it with its sign.
- Rules depend on **properties**, not on element ids. `Traits` turns the shared material definitions into 64-entry tables: density rank,
  speeds, conductivity, melting point and so on. Two byte shuffles look up a property for 16 cells at once, or four where there are high ids.
- Density ranks make "can A displace B" a single integer comparison.
- Rare behaviour (blast, debris, salt, acid, rust, sparks, plants, concrete) lives in `Contacts.cs`, behind one flag that is tested per vector, so that worlds without it pay almost nothing.
  Dust is too common for the flag, so dust on water has a test of its own.
- The price is a limit of 64 ids, of which 43 are in use, and 14 different densities, of which 13 are.
- The CPU grid has a border of boundary cells, so the inner loops never test for edges. It lives in 64-byte
  aligned native memory and is accessed through pointers, which avoids bounds checks and GC involvement.

## CPU

**1. SIMD.** `Vector256<short>` handles 16 pairs at a time. Every branch in the rules becomes a mask. Pairs along a row
are split into left and right vectors with pack/unpack instructions. The noise hash was designed
around 16-bit multiplies so it vectorises too. AVX-512 is not used because the development machine lacks it.

**2. Early out.** Each kernel first tests whether anything in the vector can move or has heat to exchange, and skips if not.

**3. Trapezoid tiling.** The simple way to use threads is a barrier after each of the 6 passes. Instead, up to 4 ticks
(24 passes) are run with only 2 barriers:

```
rows  | band 0      | band 1      |         phase A: each band runs all passes on its own,
pass0 |AAAAAAAAAAAAA|AAAAAAAAAAAAA|                  giving up one row per side whenever a pass
pass1 |AAAAAAAAAAAAB|BAAAAAAAAAAAA|                  has reached across rows
pass2 |AAAAAAAAAAABB|BBAAAAAAAAAAA|         phase B: the wedges left around each border
pass3 |AAAAAAAAAABBB|BBBAAAAAAAAAA|                  are completed, also in parallel
```

A band (32 rows) stays in one core's L2 cache for all 24 passes.

**4. Sleeping chunks.** The world is divided into 64x64 chunks. A chunk is *quiet* once it has gone 7 consecutive ticks with
every grain settled, no slide available, nothing charged, no element with slow reactions (iron, salt, acid, plants) and every cell at the surrounding temperature (7 ticks are certain to include all four diagonal block offsets).
Only non-quiet chunks and their eight neighbours are processed. This is exact, not an approximation: a disturbance
moves at most 3 cells sideways or down per tick, so it cannot cross a neighbour chunk before that chunk is seen to be active.

**5. Threads.** Dedicated workers take bands from a shared counter, which balances fast P-cores against slow E-cores. They
spin briefly between phases, as phases last microseconds, then sleep. Small workloads stay on the calling thread.

**6. Air.** Ten 16-bit fields, 16 air cells per instruction, in three short parallel phases: sources, pressure, speed. Batches of ticks end where
the air moves. Sources are gathered from chunks that are awake only, and the whole step is skipped while the air is still.
The last phase also compares the pressure on opposite sides of 16 air cells at once. Only where the strain could break glass does it look at single cells.
Something that breaks wakes its chunk, in the same batch of ticks.

## GPU

**1. Tiles in group-shared memory.** Running each pass as its own dispatch would read and write video memory 6 times per tick.
Instead, each thread group copies a 64x64 tile to its on-chip memory, runs **2 whole ticks** (12 passes) there, and writes back
the inner 52x52 cells. Errors from the unknown surroundings creep in by 3 cells per tick, so the 6-cell rim is
discarded. That is 1.5x redundant work in exchange for roughly a tenth of the memory traffic.

**2. Two buffers**, swapped after each dispatch, since tiles overlap when reading.

**3. One thread per 2x2 cells** (32x32 threads per group), which fits all three pair shapes.

**4. Air.** Five small shaders (sources, pressure, speed, wind, cracking) run before every fourth tick. The tile shader reads the wind once per dispatch.

**5. Properties** are packed into seven words per element and copied to group-shared memory along with the tile.

**6. Resting tiles.** After loading a tile, the group checks whether anything in it can change. If not, it skips the ticks and only copies the tile.
On worlds that mostly rest this halves the time.

**7. Batching.** Many ticks are recorded into one command list. Cells are read back only when someone asks for them.

## What was left out

- *Not starting resting tiles on the GPU at all*: possible with indirect dispatch, and would also save the copying. The CPU solver already covers that case.
- *Doing the seams between bands as soon as both sides are finished*, instead of after all bands. It was tried and made no reliable difference.
- *`Parallel.For`*: its scheduling overhead is significant for phases this short.
- *Runtime async, `Span` pipelines and similar*: there is no I/O here. Spans are used at the API boundary.

## How correctness is checked

Each fast solver must produce a world identical to the readable solver's, for every cell field, over many scenarios, sizes,
batch lengths and seeds, and for the wind in every air cell. A wrong mask or a race shows up as a mismatch rather than as "looks a bit odd".

# 3. Performance design

The rules are the ones in [02-simulation-rules.md](02-simulation-rules.md), bit for bit. Because each pass
works on non-overlapping pairs, the order of work is free, and everything below follows from that.

There are two fast solvers. They are good at different things:

- **CPU** (`FallingSand.Fast`): skips resting areas, so cost follows *activity*.
- **GPU** (`FallingSand.Fast.Gpu`): brute force, so cost follows *world size*.

## Data: a whole cell in 16 bits

```
15    11 10     6 5   4  3   2       1     0
[  Vy  ] [  Vx  ] [shade] -  settled [element]
```

- 2 bytes per cell instead of 4: half the memory traffic, twice the SIMD lanes. Moving a grain is one 16-bit swap.
- `Vy` is on top so that one arithmetic shift extracts it with its sign.
- Element ids are in density order, so "can A displace B" is a single integer comparison.
- The price is extensibility: four elements, and rules written per lane. That is what the readable solver is for.
- The CPU grid has a border of wall cells, so the inner loops never test for edges. It lives in 64-byte
  aligned native memory and is accessed through pointers, which avoids bounds checks and GC involvement.

## CPU

**1. SIMD.** `Vector256<short>` handles 16 pairs at a time. Every branch in the rules becomes a mask. Pairs along a row
are split into left and right vectors with pack/unpack instructions. The noise hash was designed
around 16-bit multiplies so it vectorises too. AVX-512 is not used because the development machine lacks it.

**2. Early out.** Each kernel first tests whether anything in the vector can move, and skips if not.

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
every grain settled and no slide available (7 ticks are certain to include all four diagonal block offsets).
Only non-quiet chunks and their eight neighbours are processed. This is exact, not an approximation: a disturbance
moves at most 3 cells sideways or down per tick, so it cannot cross a neighbour chunk before that chunk is seen to be active.

**5. Threads.** Dedicated workers take bands from a shared counter, which balances fast P-cores against slow E-cores. They
spin briefly between phases, as phases last microseconds, then sleep. Small workloads stay on the calling thread.

## GPU

**1. Tiles in group-shared memory.** Running each pass as its own dispatch would read and write video memory 6 times per tick.
Instead, each thread group copies a 64x64 tile to its on-chip memory, runs **2 whole ticks** (12 passes) there, and writes back
the inner 52x52 cells. Errors from the unknown surroundings creep in by 3 cells per tick, so the 6-cell rim is
discarded. That is 1.5x redundant work in exchange for roughly a tenth of the memory traffic.

**2. Two buffers**, swapped after each dispatch, since tiles overlap when reading.

**3. One thread per 2x2 cells** (32x32 threads per group), which fits all three pair shapes.

**4. Batching.** Many ticks are recorded into one command list. Cells are read back only when someone asks for them.

## What was left out

- *Skipping resting tiles on the GPU*: possible with indirect dispatch, but the CPU solver already covers that case.
- *`Parallel.For`*: its scheduling overhead is significant for phases this short.
- *Runtime async, `Span` pipelines and similar*: there is no I/O here. Spans are used at the API boundary.

## How correctness is checked

Each fast solver must produce a world identical to the readable solver's, for every cell field, over many scenarios, sizes,
batch lengths and seeds. A wrong mask or a race shows up as a mismatch rather than as "looks a bit odd".

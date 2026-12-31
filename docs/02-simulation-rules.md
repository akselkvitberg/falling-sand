# 2. Simulation rules

This is the specification. Every solver implements exactly these rules, and the tests require their
worlds to be identical, cell for cell.

## The central idea: cells meet in pairs

The usual falling sand loop walks the grid and moves each grain in place. The result then depends on
the walking order, which causes sideways bias and makes parallel versions behave differently.

Here a tick is a fixed list of **passes**. Each pass splits the grid into *non-overlapping* pairs (or
2x2 blocks), and a rule decides what happens when those cells meet. No two pairs in a pass share a
cell, so they can be handled in any order, or all at once, with the same result.

| # | Pass | Groups | Purpose |
|---|---|---|---|
| 0 | Forces | single cells | gravity, drag |
| 1, 2 | Vertical | (y, y+1), y even then odd | falling, sinking, rising, impact |
| 3 | Diagonal | 2x2 blocks, offset varies per tick | sliding, avalanches, water pressure |
| 4, 5 | Horizontal | (x, x+1), x even then odd | rolling, flowing, collisions |

A grain that moved in one vertical pass is at the top of a pair in the next, so it can travel up to
2 cells per tick. The game runs several ticks per frame. Everything outside the world is wall.

## Cell state

| Field | Range | Meaning |
|---|---|---|
| Element | empty, water, sand, wall | listed in order of density |
| Vx, Vy | -15..15 | velocity; positive is right / down |
| Settled | bool | at rest and held by static friction; implies zero velocity |
| Shade | 0..3 | cosmetic, travels with the grain |

"A can displace B" means A can move and B is empty or a lighter movable element.

## Velocity and inertia

- Gravity adds 1 to `Vy` with probability 1/4 per tick, up to a terminal speed (sand 15, water 12).
- Drag removes 1 from `Vx` with probability 1/32 per tick for sand and 1/128 for water.
- A grain moves in a pass if its speed is at least a random roll of 0..15. Speed is therefore
  continuous on average, and streams spread out instead of falling in lockstep.
- Landing on something at rest turns downward speed into sideways speed, in a random direction:
  a half for water, a quarter for sand. Fast water sometimes splashes upward.
- Landing on something still falling just matches its speed, so falling lumps do not scatter in mid-air.
- Water hitting water sideways exchanges velocity, like equal billiard balls, so waves travel.
  Water bounces off walls and sand. Sand stops.

## Density and displacement

- Sand swaps with water below it, at half the chance and with speed limited to 6: it sinks slowly.
- The displaced water is thrown upward with a quarter of the sand's speed, so fast sand splashes.
- Sand pushes sideways through water in the same way, losing speed.

## Friction and angle of repose

- A supported grain slides diagonally only if the cell beside it *and* the one below that are open.
  This stops grains from squeezing through diagonal cracks.
- **Kinetic** (not settled): slides with probability 3/4. **Static** (settled): 1/16. Under water, half of that.
  Slopes hold for a moment, then give way in bursts.
- A hard impact, or being hit by a rolling grain, unsettles a neighbour. This is what spreads avalanches.
- A sliding grain gains sideways speed (at least 2) and rolls on. Contact friction slows it (1 per contact, probability 1/2).
  Rolling is what brings a poured pile below the 45 degrees that the grid alone would give.

## Water levelling and pressure

- Supported water always slides off an edge, at speed 8 or more, and keeps flowing until drag stops it.
- Water with water above it and an opening beside it is pushed out at speed 8, so a hole low in a
  tank produces a jet.

## Bias-free tie-breaking

- Pairs are left/right symmetric: the same pair handles both a right-mover and a left-mover.
- Each tick uses one of the four 2x2 block offsets. Every group of four ticks uses all four, in a varying order.
- Random numbers are a **hash of (x, y, tick, pass, seed)**, not a sequential generator. There is no shared
  state, so every thread and the GPU compute the same number for the same cell. The hash uses only
  16-bit operations per cell, to suit SIMD.

## Known limits

- No true pressure field: water does not rise to equal level in a U-shaped tube.
- Water comes to rest, so a large pool can keep single-cell steps on its surface.
- A solid block of falling sand thins out from below as it falls, because a grain can only
  move into a cell that is already free.

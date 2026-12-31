# 4. Results

Measured 2026-12-31 on an i9-12900H laptop (6 P-cores, 8 E-cores, 20 threads) with an RTX A2000 8GB, .NET 11.0.1, on mains power.
Each figure is the median of 5 runs (3 for the readable solver) from the same starting world.

- **storm**: everything moves. The worst case.
- **beach**: the world rests, except for one falling block of sand. Closer to a real game.

`Mcells/s` counts every cell in the grid, including resting cells that a solver was able to skip.

## Everything moving (storm)

| World | Readable | CPU, 1 thread | CPU, 20 threads | GPU |
|---|--:|--:|--:|--:|
| 512x512 | 13.0 ms | 0.62 ms (21x) | 0.153 ms (85x) | 0.074 ms (176x) |
| 1024x1024 | 54.4 ms | 2.50 ms (22x) | 0.372 ms (146x) | 0.299 ms (182x) |
| 2048x2048 | 218 ms | 10.8 ms (20x) | 1.32 ms (166x) | 0.781 ms (280x) |
| 4096x4096 | not run | 44.0 ms | 5.20 ms | 3.12 ms |

## Mostly at rest (beach)

| World | Readable | CPU, 1 thread | CPU, 20 threads | GPU |
|---|--:|--:|--:|--:|
| 512x512 | 4.1 ms | 0.073 ms (57x) | 0.041 ms (100x) | 0.038 ms (110x) |
| 1024x1024 | 33.6 ms (*) | 0.282 ms (119x) | 0.124 ms (270x) | 0.115 ms (292x) |
| 2048x2048 | 74.3 ms | 0.321 ms (231x) | 0.216 ms (344x) | 0.279 ms (266x) |
| 4096x4096 | not run | 0.480 ms | **0.174 ms** | 1.065 ms |

(*) Probably a slow run: an earlier run gave 16.2 ms, which fits the other sizes better. With that value the
speed-ups in this row would be about half.

## What the numbers say

- **SIMD and the compact format give about 20x on one thread.** Threads add another 4 to 8x.
- **The GPU wins when everything moves**, by 1.2 to 2x over the CPU.
- **The CPU wins on large worlds at rest.** At 4096x4096 it is 6x faster than the GPU, because it skips the
  resting chunks and the GPU does not.
- **For the game, the CPU solver is the default.** Typical worlds are mostly at rest, and it needs no copy from
  video memory for each displayed frame.
- The largest world with everything moving runs 3 ticks within a 60 fps frame on the CPU, and 5 on the GPU, before drawing.

## How reliable they are

- **This laptop throttles.** After about 15 seconds of full load the clock drops by a third, and at times throughput fell to a quarter.
  The benchmark therefore pauses 4 seconds before each measurement. Multithreaded and GPU figures still vary by about 30% between runs
  (the GPU gave 5561 and then 3530 Mcells/s for the 512x512 storm).
- **Core type matters.** One P-core does about 417 Mcells/s and one E-core about 150. Windows decides which one a thread
  gets, so thread counts between 2 and 14 gave inconsistent results, and no scaling table is included.
- Tuning compared bands of 32, 64 and 128 rows and batches of 1 to 8 ticks. 32 rows with 4 ticks was the fastest and the most consistent.

## Correctness

Both fast solvers match the readable solver in every field of every cell: 4 scenarios, 7 world sizes and batch lengths each, 1200 ticks,
plus random edits to a resting world and a test for chunks that only look quiet. To check the tests themselves, four bugs were introduced on purpose
(sleeping too early, not waking neighbours, a missing row between bands, a GPU rim that is too thin). All four are detected.

## Where more speed could come from

1. Skip resting tiles on the GPU with indirect dispatch. It would close the gap on large resting worlds.
2. Smaller work items near the end of a phase, so that nobody waits for an E-core to finish a large one.
3. A `Vector512` version of the kernels, for processors with AVX-512.
4. Draw directly from the GPU buffer, which removes the copy per frame. This needs a DirectX window instead of Raylib.

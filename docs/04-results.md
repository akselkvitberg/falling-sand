# 4. Results

Measured 2026-12-31 on an i9-12900H laptop (6 P-cores, 8 E-cores, 20 threads) with an RTX A2000 8GB, .NET 11.0.1, on mains power.
Each figure is the median of 5 runs (3 for the readable solver) from the same starting world, in milliseconds per tick.

- **storm**: everything moves, everything at the same temperature. The worst case.
- **beach**: the world rests, except for one falling block of sand.
- **volcano**: lava meets water. Steam, rain, stone, wind.
- **forest**: burning oil and wood, with dust.

## Results

| World | Scenario | Readable | CPU, 1 thread | CPU, 20 threads | GPU |
|---|---|--:|--:|--:|--:|
| 1024x1024 | storm | 67.2 | 4.50 (15x) | 0.592 (114x) | **0.295** (228x) |
| | beach | 31.9 | 0.449 (71x) | 0.203 (157x) | **0.138** (231x) |
| | volcano | 24.5 | 0.843 (29x) | 0.169 (145x) | **0.161** (152x) |
| | forest | 22.0 | 0.633 (35x) | 0.187 (117x) | **0.145** (152x) |
| 2048x2048 | storm | 250 | 16.3 (15x) | 2.44 (102x) | **1.28** (195x) |
| | beach | 93.2 | 0.598 (156x) | **0.291** (320x) | 0.485 (192x) |
| | volcano | 157 | 2.21 (71x) | **0.361** (435x) | 0.548 (286x) |
| | forest | 171 | 2.94 (58x) | **0.344** (498x) | 0.474 (361x) |
| 4096x4096 | storm | not run | 71.7 | 8.62 | **5.15** |
| | beach | not run | 0.941 | **0.340** | 1.86 |
| | volcano | not run | 6.91 | **0.952** | 2.00 |
| | forest | not run | 3.16 | **0.634** | 1.75 |

## What the numbers say

- **SIMD and the compact format give about 15x on one thread** when everything moves. Threads add another 7 to 8x.
- **The GPU wins when everything moves**, by 1.7 to 2x over the CPU. **The CPU wins on large worlds that are partly at rest**,
  by up to 5x, because it skips resting chunks. It is the default in the game.
- The CPU's advantage depends on the scene: a world with heat everywhere has no chunks to skip.

## What temperature, air and eight more elements cost

Compared with the version that had only sand, water and walls, at 2048x2048:

| Scenario | Readable | CPU, 1 thread | CPU, 20 threads | GPU |
|---|--:|--:|--:|--:|
| storm | 218 -> 250 | 10.8 -> 16.3 | 1.32 -> 2.44 | 0.781 -> 1.28 |
| beach | 74.3 -> 93.2 | 0.321 -> 0.598 | 0.216 -> 0.291 | 0.279 -> 0.485 |

So the fast solvers take 1.3 to 1.9 times as long, even where nothing is hot. Likely reasons are property lookups in tables in place of
fixed numbers, and twice as much data per cell. This was not profiled.

## Frame time

Four ticks plus copying the picture out, median and 95th percentile. A 60 fps frame lasts 16.7 ms, and drawing comes on top.

| World | storm, CPU | storm, GPU | volcano, CPU | volcano, GPU |
|---|--:|--:|--:|--:|
| 2560x1472 | 8.9 / 11.4 | 9.8 / 14.9 | 1.4 / 3.6 | 7.1 / 29.8 |
| 3200x1792 | 14.7 / 16.7 | 16.0 / 29.0 | 2.0 / 2.8 | 10.4 / 41.5 |
| 3840x2176 | 19.8 / 21.6 | 22.6 / 33.2 | 2.9 / 5.5 | 12.3 / 44.5 |

With everything moving, about 2560x1472 fits in 60 fps. 3840x2176 did fit before heat and air were added. Typical scenes still fit
at 3840x2176 on the CPU solver. The GPU has slow outliers that were not investigated.

## How reliable they are

- **This laptop throttles.** After about 15 seconds of full load the clock drops by a third. The benchmark therefore pauses 4 seconds
  before each measurement. Multithreaded and GPU figures still vary by about 30% between runs.
- **Core type matters.** A P-core is almost three times as fast as an E-core here, and Windows decides which one a thread
  gets. Two threads even measured slower than one, so no scaling table is included.
- The frame times come from a single run each.

## Correctness

Both fast solvers match the readable solver in every field of every cell, and in the wind: 7 scenarios, 7 world sizes and batch lengths each,
1200 ticks, plus random edits, random mixtures of all elements at random temperatures, resting pillars and fading wind. To check the tests themselves,
bugs were introduced on purpose: letting warm chunks sleep, leaving heat behind when a grain slides, running past a move of the air
(CPU and GPU), stopping the wind too early, and a GPU rim that is too thin. All are detected.

## Where more speed could come from

1. Skip resting tiles on the GPU with indirect dispatch. It would close the gap on large resting worlds.
2. A separate kernel path for chunks where nothing is hot.
3. Smaller work items near the end of a phase, so that nobody waits for an E-core to finish a large one.
4. A `Vector512` version of the kernels, for processors with AVX-512.
5. Draw directly from the GPU buffer, which removes the copy per frame. This needs a DirectX window instead of Raylib.

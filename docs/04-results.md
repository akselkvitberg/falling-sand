# 4. Results

Measured 2026-12-31 on an i9-12900H laptop (6 P-cores, 8 E-cores, 20 threads) with an RTX A2000 8GB, .NET 11.0.1, on mains power.
Each figure is the median of 5 runs (3 for the readable solver) from the same starting world, in milliseconds per tick.

- **storm**: everything moves, everything at the same temperature. The worst case.
- **beach**: the world rests, except for one falling block of sand.
- **volcano**: lava meets water. Steam, rain, stone, wind.
- **forest**: burning oil and wood, with dust.
- **demolition**: fuses, TNT and a cannon. Mostly at rest between the explosions.

## Results

| World | Scenario | Readable | CPU, 1 thread | CPU, 20 threads | GPU |
|---|---|--:|--:|--:|--:|
| 1024x1024 | storm | 80.1 | 6.68 (12x) | 0.840 (95x) | **0.354** (226x) |
| | beach | 25.6 | 0.506 (50x) | 0.308 (83x) | **0.160** (160x) |
| | volcano | 27.3 | 0.979 (28x) | 0.231 (119x) | **0.188** (146x) |
| | forest | 24.5 | 0.715 (34x) | 0.259 (94x) | **0.164** (150x) |
| | demolition | 26.9 | 0.741 (36x) | 0.214 (126x) | **0.183** (147x) |
| 2048x2048 | storm | 288 | 21.9 (13x) | 3.16 (91x) | **1.56** (184x) |
| | beach | 102 | 0.604 (169x) | **0.341** (300x) | 0.556 (184x) |
| | volcano | 105 | 2.53 (41x) | **0.504** (208x) | 0.619 (169x) |
| | forest | 99.0 | 1.59 (62x) | **0.481** (206x) | 0.538 (184x) |
| | demolition | 109 | 1.51 (72x) | **0.320** (340x) | 0.586 (185x) |
| 4096x4096 | storm | not run | 82.4 | 12.5 | **6.31** |
| | beach | not run | 1.04 | **0.359** | 2.14 |
| | volcano | not run | 8.68 | **1.26** | 2.29 |
| | forest | not run | 3.60 | **0.840** | 2.00 |
| | demolition | not run | 5.08 | **0.648** | 2.20 |

## What the numbers say

- **SIMD and the compact format give about 13x on one thread** when everything moves. Threads add another 7 to 8x.
- **The GPU wins when everything moves**, by 2 to 2.4x over the CPU. **The CPU wins on large worlds that are partly at rest**,
  by up to 6x, because it skips resting chunks. It is the default in the game.
- The CPU's advantage depends on the scene: a world with heat everywhere has no chunks to skip.

## What features cost

The same scenarios at 2048x2048, as the rules grew. Only sand, water and walls take part in them, so this is the price of being able to do more:

| Version | storm, readable | storm, 1 thread | storm, CPU | storm, GPU | beach, CPU | beach, GPU |
|---|--:|--:|--:|--:|--:|--:|
| 1. Sand, water, walls | 218 | 10.8 | 1.32 | 0.781 | 0.216 | 0.279 |
| 2. Heat, air, 8 more elements | 250 | 16.3 | 2.44 | 1.28 | 0.291 | 0.485 |
| 3. Metals, salt, explosives | 288 | 21.9 | 3.16 | 1.56 | 0.341 | 0.556 |

Step 3 costs 15 to 35%. A likely reason on the CPU is that 32 elements need two shuffles per property where 16 needed one. This was not profiled.

Breakable walls and wood came after these measurements. In alternating runs on one fixed core at 1024x1024, storm went from 5.21 to 5.42 ms on
the CPU solver (+4%). On the GPU, single runs at 2048x2048 differed by 0 to 6%, which is within the noise.
The figures for demolition in the tables are from before it got a house to blow up.

## Frame time

Measured with version 2, so expect somewhat more now. Four ticks plus copying the picture out, median and 95th percentile. A 60 fps frame lasts 16.7 ms, and drawing comes on top.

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

Both fast solvers match the readable solver in every field of every cell, and in the wind: 10 scenarios, 7 world sizes and batch lengths each,
1200 ticks, plus random edits, random mixtures of all elements at random temperatures, resting pillars and fading wind. To check the tests themselves,
bugs were introduced on purpose: letting warm chunks sleep, leaving heat behind when a grain slides, running past a move of the air
(CPU and GPU), stopping the wind too early, a GPU rim that is too thin, blasts that do not push sideways, metal that
solidifies in mid-air, counting settled grains as moving air, and three mistakes in how blasts and debris break things (CPU and GPU). All are detected.

## Where more speed could come from

1. Skip resting tiles on the GPU with indirect dispatch. It would close the gap on large resting worlds.
2. A separate kernel path for chunks where nothing is hot and only common elements occur.
3. Smaller work items near the end of a phase, so that nobody waits for an E-core to finish a large one.
4. A `Vector512` version of the kernels, for processors with AVX-512.
5. Draw directly from the GPU buffer, which removes the copy per frame. This needs a DirectX window instead of Raylib.

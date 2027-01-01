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
| 2048x2048 | storm | 303 | 19.7 (15x) | 3.01 (101x) | **1.59** (191x) |
| | beach | 129 | 0.611 (211x) | 0.316 (407x) | **0.298** (432x) |
| | volcano | 127 | 2.37 (54x) | 0.555 (229x) | **0.487** (261x) |
| | forest | 126 | 1.50 (84x) | **0.35** * (360x) | 0.366 (345x) |
| | demolition | 138 | 1.68 (82x) | **0.30** * (460x) | 0.375 (368x) |
| 4096x4096 | storm | not run | 74.7 | 11.8 | **6.32** |
| | beach | not run | 1.07 | **0.363** | 0.949 |
| | volcano | not run | 9.15 | 1.86 | **1.41** |

\* The benchmark itself gave 0.574 and 0.784. Repeated runs gave 0.34 to 0.35 and 0.30, so those two are listed. See the section on reliability.

## What the numbers say

- **SIMD and the compact format give about 15x on one thread** when everything moves. Threads add another 6 to 7x.
- **The GPU wins when everything moves**, by about 1.9x over the CPU. In calmer worlds of 2048x2048 the two are close.
- These are the numbers of version 4. See below for what version 5 costs on top.
- **The CPU wins on large worlds that mostly rest**, by 2.6x for beach at 4096x4096, because it skips resting chunks altogether.
  It is the default in the game.
## What features cost

The same scenarios at 2048x2048, as the rules grew. Only sand, water and walls take part in them, so this is the price of being able to do more:

| Version | storm, readable | storm, 1 thread | storm, CPU | storm, GPU | beach, CPU | beach, GPU |
|---|--:|--:|--:|--:|--:|--:|
| 1. Sand, water, walls | 218 | 10.8 | 1.32 | 0.781 | 0.216 | 0.279 |
| 2. Heat, air, 8 more elements | 250 | 16.3 | 2.44 | 1.28 | 0.291 | 0.485 |
| 3. Metals, salt, explosives | 288 | 21.9 | 3.16 | 1.56 | 0.341 | 0.556 |
| 3b. The same with breakable solids, measured again | - | 21.5 | 3.49 | 1.65 | 0.348 | 0.567 |
| 4. Electricity, plants, acid, rust, glow | 303 | 19.7 | 3.01 | 1.59 | 0.316 | 0.298 |

Rows 3b and 4 were measured together, with the improved warm-up described below.

Step 3 costs 15 to 35%. A likely reason on the CPU is that 32 elements need two shuffles per property where 16 needed one. On a throwaway copy with one shuffle, storm got 2 to 6% faster, volcano 4 to 11% and beach 8 to 13%. That is the most there is to gain, so it was left alone.

Breakable walls and wood came after these measurements. In alternating runs on one fixed core at 1024x1024, storm went from 5.21 to 5.42 ms on
the CPU solver (+4%). On the GPU, single runs at 2048x2048 differed by 0 to 6%, which is within the noise.

### Version 4: what was won back

- **GPU: tiles at rest are only copied.** Volcano takes 24% less time, demolition 38% and beach 47%.
- **CPU: storm takes 8% less time** on one thread and 14% less on all. The likely reason is the rewritten contact rules, but this was not isolated.
  Demolition takes about 14% more on one thread, and the same on all threads.
- **Volcano takes about 20% more on the CPU** with all threads. This is not the solver: with the old heat numbers it is as fast as before. Lava now stays hot
  about five times longer, so there is more to calculate.
- **Drawing** now needs the heat too, for the glow. Copying out and colouring a 2048x2048 picture takes 0.6 ms on the CPU solver (was 0.4).
  For the GPU solver it is 1.1 ms (was 1.2), after spreading the colouring over all threads.

### Version 5: room for 64 elements

Glass, mud, concrete and gas needed a sixth bit for the element. Old and new code ran in turns at 2048x2048, three rounds each (one thread: 1024x1024, two rounds or more).
None of these worlds contains a new element, so this is the price of the room alone:

| Scenario | CPU, 1 thread | CPU, 20 threads | GPU |
|---|--:|--:|--:|
| storm | +4 to 9% | about +4% | +8% |
| volcano | +6% | about +5% | +7% |
| beach | no difference | +15% (0.17 to 0.20 ms) | too noisy to tell |
| forest | +15% | +13% | too noisy to tell |
| demolition | +20% | +18% (0.29 to 0.34 ms) | too noisy to tell |

Warm worlds pay most, as the heat now shares its 16 bits. One thread sometimes ran forest and demolition another 20% slower for a whole run, which the old code did not.
The reason for that is not known.

### Version 6: fans, air tools and cracking

Old and new code ran in turns. None of these worlds contains a fan. Averages in milliseconds per tick:

| Scenario | 1 thread, 1024x1024 | GPU, 2048x2048 |
|---|--:|--:|
| storm | 5.06 to 5.16 | 1.71 to 1.72 |
| volcano | 1.21 to 1.21 | 0.517 to 0.521 |
| demolition | 1.02 to 1.04 | 0.388 to 0.393 |

That is at most 2%, which is within the noise. With all threads, rounds differed too much from each other to show a difference that small.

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
- **The JIT needs pauses.** It recompiles busy methods in the background, in two rounds, and waits for a quiet moment before each. Until then code can run
  up to ten times slower. The benchmark now warms up in three rounds with pauses. Older figures were measured without this.
- **Core type matters.** A P-core is almost three times as fast as an E-core here, and Windows decides which one a thread
  gets. The same one-thread run took 1.2 or 2.4 ms, depending on that, so compare versions with the program tied to the P-cores.
  Two threads even measured slower than one, so no scaling table is included.
- The frame times come from a single run each.

## Correctness

Both fast solvers match the readable solver in every field of every cell, and in the wind and the air pressure: 14 scenarios, 7 world sizes and batch lengths each,
1200 ticks, plus random edits, random mixtures of all elements at random temperatures, resting pillars, slow reactions in a world at rest, fading wind and pushes to the air that break things at rest. To check the tests themselves,
bugs were introduced on purpose: letting warm chunks sleep, leaving heat behind when a grain slides, running past a move of the air
(CPU and GPU), stopping the wind too early, a GPU rim that is too thin, blasts that do not push sideways, metal that
solidifies in mid-air, counting settled grains as moving air, and three mistakes in how blasts and debris break things (CPU and GPU),
counting the charge of a wire as moving air, solids that push, plants that share water wrongly (GPU) and air that takes too much heat. All are detected.
One more, letting rusting iron sleep, went unnoticed at first. That is why the test for slow reactions was added.

## Where more speed could come from

1. Do not even copy resting tiles on the GPU, with indirect dispatch. It would close the gap on large resting worlds.
2. A separate kernel path for chunks where nothing is hot and only common elements occur.
3. Smaller work items near the end of a phase, so that nobody waits for an E-core to finish a large one.
4. A `Vector512` version of the kernels, for processors with AVX-512.
5. Draw directly from the GPU buffer, which removes the copy per frame. This needs a DirectX window instead of Raylib.

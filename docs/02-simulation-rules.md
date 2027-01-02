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
| - | Air | 4x4 cells, every 4th tick | pressure, wind, cracking |
| 0 | Forces | single cells | heat loss, gravity, wind, burning, melting, boiling |
| 1, 2 | Vertical | (y, y+1), y even then odd | heat exchange, falling, sinking, rising, impact |
| 3 | Diagonal | 2x2 blocks, offset varies per tick | sliding, avalanches, water pressure |
| 4, 5 | Horizontal | (x, x+1), x even then odd | heat exchange, rolling, flowing, collisions |

A grain that moved in one vertical pass is at the top of a pair in the next, so it can travel up to
2 cells per tick. The game runs several ticks per frame. Everything outside the world is solid
and does not conduct heat.

## Cell state

| Field | Range | Meaning |
|---|---|---|
| Element | see below | |
| Vx, Vy | -15..15 | velocity; positive is right / down. Solids never move, so metals keep their charge in `Vx`, and plants their water |
| Settled | bool | at rest and held by static friction; implies zero velocity |
| Shade | 0..1 | cosmetic, travels with the grain |
| Heat | 16 bits | 1/16 degree C in steps of 1/8, relative to the surroundings at 20 degrees; travels with the grain |

"A can displace B" means A can move and B is empty or a lighter movable element.

## Elements

All constants live in one table, `Materials` in `FallingSand.Core`, which every solver reads.

| Element | Kind | Density | Special |
|---|---|--:|---|
| Steam | gas | 1 | rises, carried by wind; condenses to water below 50 degrees |
| Fire | gas | 1 | rises at 900 degrees, lights what it touches, burns out after about 64 ticks |
| Oil | liquid | 800 | floats on water; burns above 200 degrees |
| Water | liquid | 1000 | freezes at 0, boils at 100 |
| Lava | liquid | 1200 | starts at 1200 degrees, flows slowly; becomes stone below 700, on average after 32 ticks |
| Dust | powder | 1400 | falls at speed 3 at most, carried by wind; makes mud with water |
| Sand | powder | 1600 | melts to glass above 950 degrees, which is hotter than any flame |
| Stone | powder | 2600 | heavy: not slowed by water, sinks at up to 13; melts at 750 |
| Salt | powder | 1500 | dissolves in water, melts ice |
| Brine | liquid | 1100 | salt water; never freezes; boils at 105 to steam or salt, half of each |
| Mercury | liquid | 13500 | stone floats on it |
| Ice | solid | - | starts at -40 degrees; melts at 2 |
| Wood | solid | - | burns above 250 degrees; blasts break it into splinters |
| Wall | solid | - | blasts and very high air pressure break it into rubble |
| Rubble | powder | 1600 | lies on sand, sinks in water; falls at speed 9 at most |
| Splinters | powder | 600 | float on everything; burn like wood |
| Iron | solid | - | conducts heat well; rusts; never melts, as nothing here gets hot enough; withstands blasts |
| Rust | powder | 1600 | what iron turns into |
| Copper | solid | 8000 molten | conducts heat best; melts at 1085, solidifies at 900 |
| Lead | solid | 10700 molten | melts at 327, solidifies at 250 |
| Gunpowder | powder | 1500 | explodes above 130 degrees, on average after 4 ticks |
| TNT | solid | - | explodes above 200 degrees, at once |
| Nitroglycerin | liquid | 1600 | explodes above 120 degrees, or when it lands at speed 12 |
| Fuse | solid | - | like wood, but burns faster |
| Acid | liquid | 1100 | eats most things |
| Plant | solid | - | drinks water and grows; burns above 250 degrees |
| Battery | solid | - | charges the metal it touches |
| Switch | solid | - | conducts sparks when closed (shade 1); when open it behaves like the edge of the world |
| Glass | solid | - | blasts and high air pressure break it into sand; melts at 950; acid leaves it alone |
| Molten glass | liquid | 2600 | starts at 1250 degrees; becomes glass below 700, once it lies still |
| Mud | powder | 1500 | dries above 105 degrees to steam or dust, half of each |
| Cement | powder | 1400 | makes wet concrete with water |
| Wet concrete | liquid | 1600 | sets into concrete |
| Concrete | solid | - | blasts break it into rubble, less easily than wall does, and so does extreme air pressure |
| Fan | solid | - | one element for each of four directions; conducts sparks, and blows while it has a charge |
| Gas | gas | 1 | rises and spreads; burns above 150 degrees |
| Clone | solid | - | copies the first movable element that touches it into empty neighbours; indestructible |
| Void | solid | - | swallows movable elements; indestructible |
| Diamond | solid | - | conducts heat; indestructible |
| Insulator | solid | - | conducts neither heat nor sparks; blasts and high air pressure break it into dust |
| P-silicon, N-silicon | solid | - | conduct sparks, but not from N to P |
| Coal, broken coal | solid, powder | 1400 | burn above 300 degrees, for about 512 ticks; coal breaks into broken coal |
| Wax, molten wax | solid, liquid | 800 | melts at 46, hardens at 42, burns above 400 |
| Liquid nitrogen | liquid | 800 | starts at -180 degrees; vanishes above -170 and leaves cold air |
| Thermite | powder | 1600 | turns to lava of 1300 degrees above 250; heat passes through it slowly |
| Titanium | solid | - | conducts sparks; never melts, rusts or breaks |
| Blast | gas | 1 | what explosives turn into: 1300 degrees, becomes fire after about 16 ticks |

"Lava touching water becomes stone" is not a special rule. Water takes the heat, boils, and the lava drops below 700 degrees.

## Velocity and inertia

- Gravity adds 1 to `Vy` with probability 1/4 per tick, up to a terminal speed (sand 15, water 12).
- Gases accelerate upward in the same way.
- Drag moves `Vx` one step toward the wind speed, with probability 1/32 per tick for sand, 1/128 for water and 1/2 for dust.
  For light elements (steam, fire, dust) it acts on `Vy` too, and they also wander sideways at random.
- A grain moves in a pass if its speed is at least a random roll of 0..15. Speed is therefore
  continuous on average, and streams spread out instead of falling in lockstep.
- Landing on something at rest turns downward speed into sideways speed, in a random direction:
  a half for water, a quarter for sand. Fast water sometimes splashes upward.
- Landing on something still falling just matches its speed, so falling lumps do not scatter in mid-air.
- A grain without support falls at speed 2 at once. That is a grain above something it can displace, or above something that falls at speed 2 or more.
  In the second case liquid must be settled: a moving pool is full of small gaps, and would sag instead of spreading out. New cells also start at speed 2. Lumps therefore fall as a whole, instead of hanging in the air and crumbling from below.
  Light elements are exempt, because the wind can hold them up.
- Grains that fall together do not support each other: they neither slide off nor get squeezed out. Sand and water therefore fall straight down, and
  only wind or a speed they already had moves them sideways.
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

## Heat

- Neighbours exchange heat in every vertical and horizontal pass, limited by the poorer conductor of the two. What one cell loses the other gains.
- **Air stores little heat**: an empty cell takes and gives only 1/16 of what any other cell would. The rest is lost, which is how
  convection in air is approximated. Without this rule, air drains lava so fast that it turns to stone within a fraction of a second.
- Every cell also loses a small share to the surroundings: quickly in open air, slowly in dense materials. Fire, lava and ice are exempt.
- Hot empty space swaps heat with cooler empty space above it, which makes plumes.
- A cell above its hot limit, or below its cold limit, changes element, for some elements with a probability per tick. Boiling is
  spread over about 8 ticks, so that water can put a fire out before it is gone.
- Oil and wood above their ignition point heat themselves, up to 900 degrees, and turn into fire now and then.
  That is how fire spreads: there is no "burnable" rule, only heat.

- Molten metal solidifies only while it is not moving up or down. Otherwise drops would freeze in mid-air and hang there.

## Contact

These rules are about particular elements. They apply when cells meet in the vertical and horizontal passes.

- **Salt** above or below water turns both cells into brine, with probability 1/16 per meeting. With ice it is 1/64.
- **Acid** eats what it touches, with a probability per meeting: 1/32 for iron and plants, 1/64 for wood, ice, dust, mud, cement, salt, rust, fuses, gunpowder and TNT,
  1/256 for sand, stone, walls, concrete, rubble, copper, lead and batteries. Each bite warms the acid by 60 degrees, and uses it up with probability 1/8.
  Acid that touches water or brine becomes water with probability 1/64. Switches, glass, liquids and gases are safe.
- **Dust and water** above or below each other become two cells of mud, at once.
- **Cement and water** become two cells of wet concrete, at once. Water therefore only gets as far into a heap of cement as it can seep.
- **Wet concrete sets** with probability 1/8192 per meeting, whatever it meets, but not while it moves up or down.
- **Iron rusts** in water with probability 1/1024 per meeting, and in contact with brine or salt with 1/64. Rust is a powder, so it falls off or covers the iron below.
- **Clone** picks up the first movable element that touches it. From then on it puts a new cell of that, at its usual starting temperature, into an empty neighbour
  with probability 1/16 per meeting. Solids are not picked up, but the game can set them by drawing on the clone. The id is kept in `Vx` and the shade.
- **Void** empties any cell with a movable element that it touches. The heat goes too.
- **Blast** gives whatever movable thing it touches full speed away from it, and sets off explosives.
- **Breaking**: a wall cell that blast touches becomes rubble with probability 3/4 per meeting, and concrete with 1/2. Wood becomes splinters with probability 15/16, and glass becomes sand.
  Rubble and splinters that hit a wall or wood at speed 10 or more break it in the same way. They stop, and the new piece flies on, one step slower.
  Rubble and splinters fall at less than speed 10, so only an explosion can make them break anything. Sand and stone never do.

## Electricity

Sparks are cells of metal with a charge. There are no volts and no closed circuits: a wire works with one end.

1. A battery gives a charge of 8 to any conductor it touches that has none.
2. The charge drops by 1 per tick. Above 4 it is **live**, and gives a charge of 8 to uncharged conductors it touches.
   From 4 down to 1 the metal is spent and cannot be charged. This is what makes sparks run forward and never back.
3. Each live tick heats the metal: iron by 1.5 degrees, lead by 0.5, copper by 0.06. An iron wire therefore works as a heater, and a lead wire as a fuse that melts.
4. N-silicon does not pass its charge to P-silicon. A wire through P and then N is therefore a diode.
5. A live cell that touches something flammable or explosive lights it with probability 1/16 per meeting.

## Plants

A plant cell holds 0 to 15 units of water. It drinks a cell of water, which gives 8 units, with probability 1/16 per meeting. Mud works too, and leaves dust. It passes water on to plant cells above it,
and evens it out sideways. With 4 units or more it grows into an empty neighbour: upward with probability 1/32 per meeting, sideways and downward with 1/256.
One cell of water thus makes two of plant. Plants need neither soil nor light.

## Light

`Shading` decides how a cell looks. Metals, sand, stone, glass, concrete and walls glow from 450 degrees: dark red, then orange, then nearly white. Live metal flashes yellow.
This is only for the eye, but it is tested to look the same from every solver.

## Explosions

There is no explosion radius. An explosion is made of four local rules:

1. Each cell of explosive becomes a cell of blast, which sets off its neighbours.
2. Blast pushes what it touches, as above.
3. **Shock**: a powder or liquid that is blocked at speed 10 or more passes its speed on to the powder or liquid in its way.
   One step is lost with probability 1/8. The shock therefore runs through a heap, and the grains at the surface fly off.
4. **Breaking**, as above. A thrown piece can go through at most six cells, as it slows down from 15 to below 10.

Blast also adds seven times the air pressure of a flame, so dust, smoke and steam are blown away from a distance.
Metals, ice, fuses, plants and the edge of the world do not break. Whatever is cut off from its support stays where it is, because solids never fall.

## Air

The air is a coarse fluid: one air cell per 4x4 grid cells, updated every 4 ticks.

- Pressure is stored in the middle of each air cell and speed at its sides. Outflow lowers the pressure, and pressure differences drive the speed.
- **Heat gives updraft**: warm air cells are pushed up, cold ones down.
- Flames add pressure, so fire pushes air away. Moving grains drag air along.
- An air cell that is at least half full of liquid, powder or solids blocks the air.
- Speeds and pressures decay by 1/32 per step, plus 1, so still air really becomes still.
- All arithmetic is on integers, which is what allows identical results on the CPU and the GPU.

- **Fans** add speed to the air, per cell, as long as they have any charge. Air passes through them. Thicker fans blow harder,
  up to a limit. A fan blows much further through a duct than in the open.
- The tools Air, Vacuum, Wind and Cyclone change pressure and speed directly. Grains feel it from the next time the air moves.

### Cracking

Each time the air has moved, the difference in pressure between two opposite sides of an air cell strains the solids in it. One unit here is 64 of
the internal ones, and the pressure is limited to 127.

| | Breaks at | Into |
|---|--:|---|
| Glass | 30 | sand |
| Wall | 90 | rubble |
| Concrete | 110 | rubble |
| Insulator | 60 | dust |
| Coal | 50 | broken coal |

Each cell under enough strain breaks with probability 1/4 per air step. The piece flies towards the side with less pressure, at speed 8, which is
too slow to break anything else.

In the scenarios, a wall sees at most 58 (`volcano`). Gas burning in a closed room gives about 120, and burning oil 85. Everything else withstands any pressure.

## Known limits

- A thick fan strains the wall right beside it enough to crack it. Copper holds. Iron does too, but the sparks make it red hot, and wood catches fire.
- Strain is measured across one air cell (4 cells), and the air inside a solid has normal pressure. A thicker wall therefore cracks from the surface inward, and
  high pressure on both sides at once cracks it too. Only a wall that fits within one air cell feels the difference between its two sides.

- The wind does not carry heat or its own momentum along, so there are no lasting eddies. Heat rises through its own convection rule.
- Boiling and freezing take no extra energy, and steam takes no more room than the water it came from.
- Fire needs no oxygen.
- A single flame in cold gas goes out before it lights it. A small fire, lava or a stream of sparks does.
- Heat given to the air is mostly lost, so the total is not conserved there.
- Plants cannot die of thirst, and a plant that is cut in two hangs in the air like any solid.
- A heavier powder sinks through a lighter one, even when both are at rest. Stone placed on sand ends up at the bottom.
- Brine is heavier than water and stays below it, so salt at the bottom of a deep pool stops dissolving.

- Only air has a true pressure field: water does not rise to equal level in a U-shaped tube.
- Water comes to rest, so a large pool can keep single-cell steps on its surface.
- A solid block of falling sand thins out from below as it falls, because a grain can only
  move into a cell that is already free.

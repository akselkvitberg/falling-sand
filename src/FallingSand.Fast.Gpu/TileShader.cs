using ComputeSharp;

namespace FallingSand.Fast.Gpu;

/// <summary>One cell, unpacked for the shader. Same meaning as Core.Cell.</summary>
internal struct Grain
{
    public int Element;
    public int Settled;
    public int Shade;
    public int Vx;
    public int Vy;
    public int Heat;

    /// <summary>The first trait word of the element. See <see cref="TraitWords"/>.</summary>
    public uint Traits;
}

/// <summary>
/// The rules, written for one pair at a time as in the readable solver, and run on a 64x64 tile in
/// group-shared memory. Only the inner 52x52 cells are written back: the 6-cell rim goes stale by
/// 3 cells per tick, because its surroundings are unknown, and so allows for two ticks.
/// </summary>
[ThreadGroupSize(TileSize / 2, TileSize / 2, 1)]
[GeneratedComputeShaderDescriptor]
internal readonly partial struct TileShader(
    ReadWriteBuffer<uint> sourceCells, ReadWriteBuffer<uint> sourceHeat,
    ReadWriteBuffer<uint> targetCells, ReadWriteBuffer<uint> targetHeat,
    ReadWriteBuffer<int2> winds, ReadOnlyBuffer<uint> traits,
    int width, int height, int ticks, uint seed, uint firstTick) : IComputeShader
{
    public const int TileSize = 64;
    public const int Rim = 6;
    public const int CoreSize = TileSize - 2 * Rim;
    public const int TicksPerDispatch = Rim / 3;

    private const int Boundary = 15;
    private const uint Movable = 1u << 24, Gas = 2u << 24, Liquid = 4u << 24, Powder = 8u << 24;
    private const uint Heavy = 16u << 24, Light = 32u << 24, Thin = 64u << 24, Reactive = 128u << 24, Fluid = Gas | Liquid, Dense = Liquid | Powder;
    private const int Water = 1, Dust = 5, Fire = 6, Ice = 9, Switch = 15, Salt = 19, Brine = 20, Rust = 26;
    private const int Iron = 27, Blast = 28, Acid = 29, Plant = 30, Battery = 31, FirstInitiator = Iron;
    private const int Mud = 34, Cement = 35, WetConcrete = 36, Concrete = 37;
    private const int Clone = 43, Void = 44, PSilicon = 47, NSilicon = 48;
    private const int FullCharge = 8, SpentCharge = 4, GrowthCost = 4, DrinkSize = 8, MaxWater = 15, AcidHeat = 960;
    private const int MaxHeat = 20800, ShockSpeed = 10, ShockScatter = 2, FallingSpeed = 2, SettledSpeed = -16;
    private const int KeepHeat = -32768, FlameHeat = 14080, ConvectionThreshold = 32, AirCapacityShift = 4;

    /// <summary>Cell in the lower half of each element, heat in the upper half.</summary>
    [GroupShared(TileSize * TileSize)]
    private static readonly uint[] tile = null!;

    [GroupShared(TraitWords.Count)]
    private static readonly uint[] traitTable = null!;

    /// <summary>Not 0 if anything in the tile can change. A tile at rest is only copied.</summary>
    [GroupShared(1)]
    private static readonly int[] awake = null!;

    public void Execute()
    {
        int2 local = ThreadIds.XY % (TileSize / 2) * 2;
        int2 origin = ThreadIds.XY / (TileSize / 2) * CoreSize - Rim;
        int2 world = origin + local;

        if (GroupIds.Index < TraitWords.Count) traitTable[GroupIds.Index] = traits[GroupIds.Index];
        if (GroupIds.Index == 0) awake[0] = 0;
        LoadRow(world, local);
        LoadRow(world + new int2(0, 1), local + new int2(0, 1));

        // The 2x2 cells of a thread lie in the same air cell, and the air does not move during a dispatch.
        int2 wind = 0;
        if (world.X >= 0 && world.X < width && world.Y >= 0 && world.Y < height)
            wind = winds[(world.Y >> 2) * (width >> 2) + (world.X >> 2)];
        Hlsl.GroupMemoryBarrierWithGroupSync();

        if (CanChange(local) || CanChange(local + new int2(1, 0)) || CanChange(local + new int2(0, 1)) || CanChange(local + new int2(1, 1)))
            Hlsl.InterlockedOr(ref awake[0], 1);
        Hlsl.GroupMemoryBarrierWithGroupSync();

        int ticksNeeded = awake[0] != 0 ? ticks : 0;
        for (int i = 0; i < ticksNeeded; i++)
        {
            uint tick = firstTick + (uint)i;

            Forces(world, local, wind, tick);
            Forces(world + new int2(1, 0), local + new int2(1, 0), wind, tick);
            Forces(world + new int2(0, 1), local + new int2(0, 1), wind, tick);
            Forces(world + new int2(1, 1), local + new int2(1, 1), wind, tick);
            Hlsl.GroupMemoryBarrierWithGroupSync();

            Vertical(world, local, tick, 1);
            Vertical(world + new int2(1, 0), local + new int2(1, 0), tick, 1);
            Hlsl.GroupMemoryBarrierWithGroupSync();

            Vertical(world + new int2(0, 1), local + new int2(0, 1), tick, 2);
            Vertical(world + new int2(1, 1), local + new int2(1, 1), tick, 2);
            Hlsl.GroupMemoryBarrierWithGroupSync();

            // Shifting a block one cell left or up gives the same blocks as shifting it right or down.
            uint blockOffset = (tick & 3) ^ (Mix(seed ^ (tick >> 2)) >> 30);
            int2 shift = new int2((int)(blockOffset & 1), (int)(blockOffset >> 1));
            Diagonal(world + shift, local + shift, tick);
            Hlsl.GroupMemoryBarrierWithGroupSync();

            Horizontal(world, local, tick, 4);
            Horizontal(world + new int2(0, 1), local + new int2(0, 1), tick, 4);
            Hlsl.GroupMemoryBarrierWithGroupSync();

            Horizontal(world + new int2(1, 0), local + new int2(1, 0), tick, 5);
            Horizontal(world + new int2(1, 1), local + new int2(1, 1), tick, 5);
            Hlsl.GroupMemoryBarrierWithGroupSync();
        }

        if (local.X >= Rim && local.X < TileSize - Rim && local.Y >= Rim && local.Y < TileSize - Rim)
        {
            StoreRow(world, local);
            StoreRow(world + new int2(0, 1), local + new int2(0, 1));
        }
    }

    /// <summary>
    /// False if the grain stays as it is until something else moves: it is at ambient temperature, carries no charge,
    /// has no slow reactions, and is either solid or settled with no lighter cell below or diagonally below.
    /// </summary>
    private static bool CanChange(int2 at)
    {
        Grain self = Read(at);
        if (self.Heat != 0 || self.Element == Battery || (Trait(self.Element, 6) >> 17 & 1) != 0) return true;
        if (!Is(self, Movable)) return self.Vx != 0;
        if (self.Settled == 0) return true;
        if (at.Y + 1 >= TileSize) return false;
        return CanDisplace(self, Read(at + new int2(0, 1)))
            || (at.X > 0 && CanDisplace(self, Read(at + new int2(-1, 1))))
            || (at.X + 1 < TileSize && CanDisplace(self, Read(at + new int2(1, 1))));
    }

    /// <summary>Loads two neighbouring cells, which share one buffer element. Outside the world is boundary.</summary>
    private void LoadRow(int2 world, int2 local)
    {
        uint cells = Boundary | Boundary << 16, heats = 0;
        if (world.X >= 0 && world.X < width && world.Y >= 0 && world.Y < height)
        {
            int index = (world.Y * width + world.X) / 2;
            cells = sourceCells[index];
            heats = sourceHeat[index];
        }
        tile[local.Y * TileSize + local.X] = (cells & 0xFFFF) | heats << 16;
        tile[local.Y * TileSize + local.X + 1] = cells >> 16 | (heats & 0xFFFF0000);
    }

    private void StoreRow(int2 world, int2 local)
    {
        if (world.X >= width || world.Y >= height) return;
        int index = (world.Y * width + world.X) / 2;
        uint left = tile[local.Y * TileSize + local.X], right = tile[local.Y * TileSize + local.X + 1];
        targetCells[index] = (left & 0xFFFF) | right << 16;
        targetHeat[index] = left >> 16 | (right & 0xFFFF0000);
    }

    private static Grain Read(int2 at)
    {
        int bits = (int)tile[at.Y * TileSize + at.X];
        Grain grain;
        grain.Element = (bits & 31) | (bits >> 16 & 1) << 5;
        grain.Shade = bits >> 5 & 1;
        grain.Vx = bits << 21 >> 27;
        grain.Vy = bits << 16 >> 27;
        grain.Settled = 0;
        if (grain.Vy == SettledSpeed)
        {
            grain.Settled = 1;
            grain.Vy = 0;
        }
        grain.Heat = bits >> 16 & ~1;
        grain.Traits = Trait(grain.Element, 0);
        return grain;
    }

    private static void Write(int2 at, Grain grain)
    {
        int speedY = grain.Settled != 0 ? SettledSpeed : grain.Vy;
        tile[at.Y * TileSize + at.X] = (uint)((grain.Element & 31) | grain.Shade << 5
            | (grain.Vx & 31) << 6 | (speedY & 31) << 11 | (grain.Heat | grain.Element >> 5) << 16);
    }

    private static uint Trait(int element, int word) => traitTable[element * TraitWords.WordsPerElement + word];

    private static bool Is(Grain grain, uint flags) => (grain.Traits & flags) != 0;

    private static int Rank(Grain grain) => (int)(grain.Traits & 15);

    private static int TerminalSpeed(Grain grain) => (int)(grain.Traits >> 4 & 15);

    private static int SinkSpeed(Grain grain) => (int)(grain.Traits >> 8 & 15);

    private static int SlideSpeed(Grain grain) => (int)(grain.Traits >> 12 & 15);

    private static int Conductivity(Grain grain) => (int)(grain.Traits >> 16 & 127);

    private static bool CanDisplace(Grain self, Grain other) => Is(self, Movable) && Rank(other) < Rank(self);

    private static int LowHalf(uint word) => (int)(word << 16) >> 16;

    private static int HighHalf(uint word) => (int)word >> 16;

    private static uint Mix(uint h)
    {
        h ^= h >> 16;
        h *= 0x85EBCA6Bu;
        h ^= h >> 13;
        h *= 0xC2B2AE35u;
        h ^= h >> 16;
        return h;
    }

    /// <summary>Must equal Core.Noise.At(Core.Noise.RowSeed(...), x).</summary>
    private int Noise(int2 world, uint tick, uint pass) => NoiseAt(seed, world, tick, pass);

    internal static int NoiseAt(uint seed, int2 world, uint tick, uint pass)
    {
        uint row = Mix(seed + (uint)world.Y * 0x9E3779B1u + tick * 0x85EBCA6Bu + pass * 0xC2B2AE35u);
        uint h = ((uint)world.X + row) & 0xFFFF;
        h ^= h >> 8;
        h = h * 0x88B5u & 0xFFFF;
        h ^= h >> 7;
        h ^= row >> 16;
        h = h * 0xDB2Du & 0xFFFF;
        h ^= h >> 9;
        return (int)h;
    }

    private static int Approach(int speed, int target) => speed + Hlsl.Sign(target - speed);

    private static void ExchangeHeat(ref Grain a, ref Grain b)
    {
        int difference = a.Heat - b.Heat;
        int flow = Hlsl.Abs(difference) * Hlsl.Min(Conductivity(a), Conductivity(b)) >> 8 & ~1;
        a.Heat -= Hlsl.Sign(difference) * (b.Element == 0 && a.Element != 0 ? flow >> AirCapacityShift & ~1 : flow);
        b.Heat += Hlsl.Sign(difference) * (a.Element == 0 && b.Element != 0 ? flow >> AirCapacityShift & ~1 : flow);
    }

    private void Forces(int2 world, int2 local, int2 wind, uint tick)
    {
        Grain self = Read(local);
        bool active = Is(self, Movable) && self.Settled == 0;
        uint limits = Trait(self.Element, 3);
        bool charged = !Is(self, Movable) && self.Vx != 0;
        if (!active && !charged && self.Heat == 0 && self.Heat < LowHalf(limits) && self.Heat > HighHalf(limits)) return;

        int noise = Noise(world, tick, 0);
        if (self.Heat != 0)
        {
            int loss = ((Hlsl.Abs(self.Heat) * (int)(Trait(self.Element, 2) >> 18) >> 16) + (noise >> 13 & 1)) & ~1;
            if ((noise >> 9 & 15) == 0) loss += 2;
            self.Heat -= Hlsl.Sign(self.Heat) * loss;
        }

        uint rarities = Trait(self.Element, 1);
        if (active)
        {
            if ((noise & 3) == 0)
            {
                if (Is(self, Gas))
                {
                    if (self.Vy > -TerminalSpeed(self)) self.Vy--;
                }
                else if (self.Vy < TerminalSpeed(self)) self.Vy++;
            }
            if ((noise >> 2 & (int)(rarities & 255)) == 0)
            {
                self.Vx = Approach(self.Vx, wind.X);
                if (Is(self, Light)) self.Vy = Approach(self.Vy, wind.Y);
            }
            if (Is(self, Light) && (noise >> 12 & 7) == 0)
                self.Vx = Hlsl.Clamp(self.Vx + ((noise >> 15) != 0 ? 2 : -2), -15, 15);
        }

        if (charged)
        {
            uint word = Trait(self.Element, 6);
            if ((word >> 16 & 1) != 0)
            {
                if (self.Vx > SpentCharge) self.Heat = Hlsl.Min(self.Heat + (int)(word >> 8 & 255), MaxHeat);
                self.Vx--;
            }
        }

        int becomes = -1, newHeat = KeepHeat;
        if (self.Heat >= LowHalf(limits))
        {
            int burnHeat = (int)(rarities >> 8 & 255);
            if (burnHeat > 0 && self.Heat < FlameHeat) self.Heat = Hlsl.Min(self.Heat + burnHeat, FlameHeat);
            if ((noise & (int)(rarities >> 16 & 255)) == 0)
            {
                becomes = (int)(Trait(self.Element, 2) >> ((noise >> 8 & 1) != 0 ? 6 : 0) & 63);
                newHeat = LowHalf(Trait(self.Element, 4));
            }
        }
        else if (self.Heat <= HighHalf(limits) && (noise & (int)(rarities >> 24 & 127)) == 0
            && ((rarities >> 31) == 0 || self.Vy == 0))
        {
            becomes = (int)(Trait(self.Element, 2) >> 12 & 63);
            newHeat = HighHalf(Trait(self.Element, 4));
        }

        if (becomes >= 0)
        {
            self.Element = becomes;
            self.Settled = 0;
            if (newHeat != KeepHeat) self.Heat = newHeat;
            if ((Trait(becomes, 0) & self.Traits & Movable) == 0)
            {
                self.Vx = 0;
                self.Vy = 0;
            }
        }
        Write(local, self);
    }

    private void Vertical(int2 world, int2 local, uint tick, uint pass)
    {
        if (local.Y + 1 >= TileSize) return;
        int2 localBelow = local + new int2(0, 1);
        Grain top = Read(local), bottom = Read(localBelow);
        if (!Is(top, Movable | Reactive) && !Is(bottom, Movable | Reactive) && top.Heat == 0 && bottom.Heat == 0) return;

        int noise = Noise(world, tick, pass);
        int roll = noise & 15;
        int sign = (noise >> 5 & 1) != 0 ? 1 : -1;
        bool swap = false;

        ExchangeHeat(ref top, ref bottom);
        if (top.Element == 0 && bottom.Element == 0 && bottom.Heat - top.Heat > ConvectionThreshold && (noise >> 13 & 1) != 0)
        {
            int heat = top.Heat;
            top.Heat = bottom.Heat;
            bottom.Heat = heat;
        }

        if ((top.Element == Dust && bottom.Element == Water) || (top.Element == Water && bottom.Element == Dust))
        {
            Become(ref top, Mud);
            Become(ref bottom, Mud);
        }
        if (Is(top, Reactive)) Act(ref top, ref bottom, true, 1, noise);
        if (Is(bottom, Reactive)) Act(ref bottom, ref top, true, -1, noise);

        if (CanDisplace(top, bottom))
        {
            top.Settled = 0;
            LoseSupport(ref top);
            swap = top.Vy > 0 && top.Vy >= roll && (Is(bottom, Thin) || Is(top, Heavy) || (noise >> 4 & 1) != 0);
            if (swap && !Is(bottom, Thin))
            {
                bottom.Settled = 0;
                bottom.Vy = -(top.Vy >> 2);
                top.Vy = Hlsl.Min(top.Vy, SinkSpeed(top));
                top.Vx = Approach(top.Vx, 0);
            }
        }
        else
        {
            int speedAbove = top.Vy, speedBelow = bottom.Vy;
            if (speedBelow < 0)
            {
                if (speedAbove < -1) bottom.Vy = Hlsl.Max(speedAbove, speedBelow);
                else if (top.Element == 0) swap = -speedBelow >= roll;
                else if (speedBelow <= -ShockSpeed && Is(top, Dense) && Is(bottom, Dense))
                {
                    top.Vy = speedBelow + ShockLoss(noise);
                    top.Vx = Hlsl.Clamp(top.Vx + sign * ShockScatter, -15, 15);
                    top.Settled = 0;
                    bottom.Vy = 0;
                }
                else
                {
                    bottom.Vy = 0;
                    if (Is(bottom, Gas) && bottom.Vx == 0) bottom.Vx = sign * 3;
                }
            }

            if (Is(top, Movable) && top.Vy >= 0)
            {
                if (speedBelow >= FallingSpeed)
                {
                    if (top.Settled != 0 || !Is(top, Liquid)) LoseSupport(ref top);
                    top.Vy = Hlsl.Min(top.Vy, speedBelow);
                }
                else
                {
                    top.Vy = 0;
                    int limit = (int)(Trait(top.Element, 5) & 15);
                    if (limit > 0 && speedAbove >= limit) top.Heat = FlameHeat;
                    if (!Is(top, Gas)) Land(ref top, ref bottom, speedAbove, noise, sign);
                }
            }
        }

        if (swap)
        {
            Write(local, bottom);
            Write(localBelow, top);
        }
        else
        {
            Write(local, top);
            Write(localBelow, bottom);
        }
    }

    private static void LoseSupport(ref Grain grain)
    {
        if (grain.Vy < 0 || !Is(grain, Dense) || Is(grain, Light)) return;
        grain.Settled = 0;
        grain.Vy = Hlsl.Max(grain.Vy, FallingSpeed);
    }

    private static void Land(ref Grain self, ref Grain below, int impact, int noise, int sign)
    {
        bool isPowder = Is(self, Powder);
        if (impact >= 3)
        {
            self.Vx = Hlsl.Clamp(self.Vx + sign * (isPowder ? impact >> 2 : impact >> 1), -15, 15);
            if (!isPowder && impact >= 8 && (noise >> 9 & 7) == 0) self.Vy = -(impact >> 1);
            if (isPowder && impact >= 6 && below.Element == self.Element) below.Settled = 0;
            return;
        }
        if (isPowder && (noise >> 6 & 1) != 0) self.Vx = Approach(self.Vx, 0);
        if (self.Vx == 0 && (noise >> 7 & 3) == 0) self.Settled = 1;
    }

    private static int ShockLoss(int noise) => (noise >> 10 & 7) == 0 ? 1 : 0;

    /// <summary>What one grain does to a neighbour: the readable solver's ContactRules.</summary>
    private static void Act(ref Grain self, ref Grain other, bool isVertical, int direction, int noise)
    {
        int element = self.Element;
        uint more = Trait(other.Element, 5);
        int hotBecomes = (int)(Trait(other.Element, 2) & 63);

        int speed = isVertical ? self.Vy : self.Vx;
        if (element == Blast || ((Trait(element, 5) >> 18 & 1) != 0 && speed * direction >= ShockSpeed))
        {
            if (element == Blast && hotBecomes == Blast) other.Heat = MaxHeat;
            if ((noise >> 6 & (int)(more >> 8 & 15)) != 0)
            {
                Become(ref other, (int)(more >> 12 & 63));
                Throw(ref other, isVertical, speed - direction);
                Throw(ref self, isVertical, 0);
            }
            if (element == Blast && other.Element != Blast && Is(other, Movable)) Throw(ref other, isVertical, direction * 15);
        }
        else if (element == Salt)
        {
            if (!isVertical) return;
            bool dissolves = other.Element == Water ? (noise >> 10 & 15) == 0 : other.Element == Ice && (noise >> 10 & 63) == 0;
            if (!dissolves) return;
            self.Element = other.Element = Brine;
            self.Settled = other.Settled = 0;
            self.Traits = other.Traits = Trait(Brine, 0);
        }
        else if (element == Acid)
        {
            int rarity = (int)(Trait(other.Element, 6) & 255);
            if (other.Element == Water || other.Element == Brine)
            {
                if (noise >> 10 != 0) return;
                self.Element = Water;
                self.Traits = Trait(Water, 0);
            }
            else if (rarity != 0 && (noise >> 6 & rarity) == 0)
            {
                Become(ref other, 0);
                self.Heat = Hlsl.Min(self.Heat + AcidHeat, MaxHeat);
                if ((noise & 7) == 0) Become(ref self, 0);
            }
        }
        else if (element == Cement)
        {
            if (other.Element != Water) return;
            Become(ref self, WetConcrete);
            Become(ref other, WetConcrete);
        }
        else if (element == WetConcrete)
        {
            if (self.Vy == 0 && noise >> 3 == 0) Become(ref self, Concrete);
        }
        else if (element == Clone) Copy(ref self, ref other, noise);
        else if (element == Void)
        {
            if (!Is(other, Movable)) return;
            Become(ref other, 0);
            other.Shade = 0;
            other.Heat = 0;
        }
        else if (element == Plant) Live(ref self, ref other, isVertical, direction, noise);
        else
        {
            bool isLive = self.Vx > SpentCharge && Conducts(self);
            if ((isLive || element == Battery) && other.Vx == 0 && Conducts(other) && (element != NSilicon || other.Element != PSilicon)) other.Vx = FullCharge;
            else if (isLive && (hotBecomes == Fire || hotBecomes == Blast) && (noise >> 6 & 15) == 0)
                other.Heat = Hlsl.Max(other.Heat, FlameHeat);

            if (element != Iron) return;
            if ((other.Element == Water && noise >> 6 == 0)
                || ((other.Element == Brine || other.Element == Salt) && (noise >> 6 & 63) == 0)) Become(ref self, Rust);
        }
    }

    /// <summary>A fresh clone copies the first thing that moves into it, from then on into all empty space it touches.</summary>
    private static void Copy(ref Grain clone, ref Grain other, int noise)
    {
        int source = (clone.Vx & 31) | clone.Shade << 5;
        if (source == 0)
        {
            if (!Is(other, Movable)) return;
            clone.Vx = other.Element & 31;
            clone.Shade = other.Element >> 5;
        }
        else if (other.Element == 0 && (noise >> 6 & 15) == 0)
        {
            Become(ref other, source);
            other.Shade = noise >> 15;
            other.Heat = ((int)Trait(source, 6) >> 18) * 16;
        }
    }

    /// <summary>Plants drink from water and mud, pass water on to each other, mostly upward, and use it to grow into empty space.</summary>
    private static void Live(ref Grain plant, ref Grain other, bool isVertical, int direction, int noise)
    {
        bool isUp = isVertical && direction < 0;
        if (other.Element == Water || other.Element == Mud)
        {
            if (plant.Vx >= DrinkSize || (noise >> 6 & 15) != 0) return;
            Become(ref other, other.Element == Mud ? Dust : 0);
            plant.Vx += DrinkSize;
        }
        else if (other.Element == Plant)
        {
            bool gives = isUp ? plant.Vx > 0 && other.Vx < MaxWater : !isVertical && plant.Vx > other.Vx + 1;
            if (!gives) return;
            plant.Vx--;
            other.Vx++;
        }
        else if (other.Element == 0 && plant.Vx >= GrowthCost && (noise >> 6 & (isUp ? 31 : 255)) == 0)
        {
            Become(ref other, Plant);
            other.Shade = noise >> 15;
            plant.Vx -= GrowthCost;
        }
    }

    private static bool Conducts(Grain grain) =>
        (Trait(grain.Element, 6) >> 16 & 1) != 0 && (grain.Element != Switch || grain.Shade != 0);

    private static void Throw(ref Grain grain, bool isVertical, int speed)
    {
        if (isVertical) grain.Vy = speed;
        else grain.Vx = speed;
        grain.Settled = 0;
    }

    /// <summary>Another element in the same place, at rest and just as warm.</summary>
    private static void Become(ref Grain grain, int element)
    {
        grain.Element = element;
        grain.Traits = Trait(element, 0);
        grain.Vx = 0;
        grain.Vy = 0;
        grain.Settled = 0;
    }

    private void Diagonal(int2 world, int2 local, uint tick)
    {
        if (local.X + 1 >= TileSize || local.Y + 1 >= TileSize) return;
        int noise = Noise(world, tick, 3);
        int2 right = new int2(1, 0), down = new int2(0, 1);
        SlideOrSqueeze(local, local + down, local + right, local + right + down, 1, noise);
        SlideOrSqueeze(local + right, local + right + down, local, local + down, -1, noise);
    }

    private static void SlideOrSqueeze(int2 selfAt, int2 belowAt, int2 besideAt, int2 targetAt, int direction, int noise)
    {
        Grain self = Read(selfAt);
        if (!Is(self, Powder | Liquid) || self.Vy < 0) return;
        Grain below = Read(belowAt), target = Read(targetAt);
        if ((self.Vy > 0 && below.Vy > 0) || CanDisplace(self, below) || !CanDisplace(self, target)) return;

        if (CanDisplace(self, Read(besideAt)))
        {
            if (Is(self, Powder))
            {
                bool slips = self.Settled != 0 ? (noise & 15) == 0 : (noise & 3) != 0;
                if (!slips || (!Is(target, Thin) && !Is(self, Heavy) && (noise >> 6 & 1) == 0)) return;
            }
            self.Settled = 0;
            self.Vx = direction * Hlsl.Max(Hlsl.Abs(self.Vx), SlideSpeed(self));
            target.Settled = 0;
            Write(selfAt, target);
            Write(targetAt, self);
        }
        else if (Is(self, Liquid) && below.Element == self.Element)
        {
            below.Settled = 0;
            below.Vx = direction * SlideSpeed(self);
            Write(belowAt, below);
        }
    }

    private void Horizontal(int2 world, int2 local, uint tick, uint pass)
    {
        if (local.X + 1 >= TileSize) return;
        int2 localRight = local + new int2(1, 0);
        Grain left = Read(local), right = Read(localRight);
        if (left.Vx == 0 && right.Vx == 0 && left.Heat == 0 && right.Heat == 0
            && left.Element < FirstInitiator && right.Element < FirstInitiator) return;

        ExchangeHeat(ref left, ref right);

        if (Is(left, Reactive) || Is(right, Reactive))
        {
            int roll = Noise(world, tick, pass);
            if (Is(left, Reactive)) Act(ref left, ref right, false, 1, roll);
            if (Is(right, Reactive)) Act(ref right, ref left, false, -1, roll);
        }

        bool swap = false;
        if (left.Element == right.Element && Is(left, Fluid))
        {
            if (left.Vx > right.Vx)
            {
                int speed = left.Vx;
                left.Vx = right.Vx;
                right.Vx = speed;
                if (left.Vx != 0) left.Settled = 0;
                if (right.Vx != 0) right.Settled = 0;
            }
        }
        else if (left.Vx > 0 && CanDisplace(left, right)) swap = Push(ref left, ref right, Noise(world, tick, pass));
        else if (right.Vx < 0 && CanDisplace(right, left)) swap = Push(ref right, ref left, Noise(world, tick, pass));
        else
        {
            bool samePowder = left.Element == right.Element && Is(left, Powder);
            int leftSpeed = left.Vx, rightSpeed = right.Vx;
            if (leftSpeed > 0 && Is(left, Movable))
            {
                if (samePowder && leftSpeed >= 3) right.Settled = 0;
                left.Vx = Is(left, Fluid) ? -leftSpeed : 0;
            }
            if (rightSpeed < 0 && Is(right, Movable))
            {
                if (samePowder && rightSpeed <= -3) left.Settled = 0;
                right.Vx = Is(right, Fluid) ? -rightSpeed : 0;
            }
            if (Is(left, Dense) && Is(right, Dense)) PassShockOn(ref left, ref right, leftSpeed, rightSpeed, Noise(world, tick, pass));
        }

        if (swap)
        {
            Write(local, right);
            Write(localRight, left);
        }
        else
        {
            Write(local, left);
            Write(localRight, right);
        }
    }

    private static void PassShockOn(ref Grain left, ref Grain right, int leftSpeed, int rightSpeed, int noise)
    {
        bool toRight = leftSpeed >= ShockSpeed, toLeft = rightSpeed <= -ShockSpeed;
        if (toRight)
        {
            right.Vx = Hlsl.Max(rightSpeed, leftSpeed - ShockLoss(noise));
            right.Settled = 0;
            if (!toLeft) left.Vx = 0;
        }
        if (toLeft)
        {
            left.Vx = Hlsl.Min(leftSpeed, rightSpeed + ShockLoss(noise));
            left.Settled = 0;
            if (!toRight) right.Vx = 0;
        }
    }

    /// <summary>Returns whether the two trade places.</summary>
    private static bool Push(ref Grain self, ref Grain other, int noise)
    {
        if (Hlsl.Abs(self.Vx) < (noise & 15)) return false;
        if (Is(other, Thin)) return true;
        if (!Is(self, Heavy) && (noise >> 4 & 1) == 0) return false;
        other.Settled = 0;
        self.Vx = Approach(self.Vx, 0);
        return true;
    }
}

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
    private const uint Heavy = 16u << 24, Light = 32u << 24, Thin = 64u << 24, Fluid = Gas | Liquid, Dense = Liquid | Powder;
    private const int Water = 1, Ice = 9, Salt = 19, Brine = 20, Blast = 25;
    private const int MaxHeat = 20800, ShockSpeed = 10, ShockScatter = 2, SettledSpeed = -16;
    private const int KeepHeat = -32768, FlameHeat = 14080, ConvectionThreshold = 32;

    /// <summary>Cell in the lower half of each element, heat in the upper half.</summary>
    [GroupShared(TileSize * TileSize)]
    private static readonly uint[] tile = null!;

    [GroupShared(TraitWords.Count)]
    private static readonly uint[] traitTable = null!;

    public void Execute()
    {
        int2 local = ThreadIds.XY % (TileSize / 2) * 2;
        int2 origin = ThreadIds.XY / (TileSize / 2) * CoreSize - Rim;
        int2 world = origin + local;

        if (GroupIds.Index < TraitWords.Count) traitTable[GroupIds.Index] = traits[GroupIds.Index];
        LoadRow(world, local);
        LoadRow(world + new int2(0, 1), local + new int2(0, 1));

        // The 2x2 cells of a thread lie in the same air cell, and the air does not move during a dispatch.
        int2 wind = 0;
        if (world.X >= 0 && world.X < width && world.Y >= 0 && world.Y < height)
            wind = winds[(world.Y >> 2) * (width >> 2) + (world.X >> 2)];
        Hlsl.GroupMemoryBarrierWithGroupSync();

        for (int i = 0; i < ticks; i++)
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
        grain.Element = bits & 31;
        grain.Shade = bits >> 5 & 1;
        grain.Vx = bits << 21 >> 27;
        grain.Vy = bits << 16 >> 27;
        grain.Settled = 0;
        if (grain.Vy == SettledSpeed)
        {
            grain.Settled = 1;
            grain.Vy = 0;
        }
        grain.Heat = bits >> 16;
        grain.Traits = Trait(grain.Element, 0);
        return grain;
    }

    private static void Write(int2 at, Grain grain)
    {
        int speedY = grain.Settled != 0 ? SettledSpeed : grain.Vy;
        tile[at.Y * TileSize + at.X] = (uint)(grain.Element | grain.Shade << 5
            | (grain.Vx & 31) << 6 | (speedY & 31) << 11 | grain.Heat << 16);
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
    private int Noise(int2 world, uint tick, uint pass)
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

    /// <summary>Heat that flows from a to b.</summary>
    private static int HeatFlow(Grain a, Grain b)
    {
        int difference = a.Heat - b.Heat;
        return Hlsl.Sign(difference) * (Hlsl.Abs(difference) * Hlsl.Min(Conductivity(a), Conductivity(b)) >> 8);
    }

    private void Forces(int2 world, int2 local, int2 wind, uint tick)
    {
        Grain self = Read(local);
        bool active = Is(self, Movable) && self.Settled == 0;
        uint limits = Trait(self.Element, 3);
        if (!active && self.Heat == 0 && self.Heat < LowHalf(limits) && self.Heat > HighHalf(limits)) return;

        int noise = Noise(world, tick, 0);
        if (self.Heat != 0)
        {
            int loss = (Hlsl.Abs(self.Heat) * HighHalf(Trait(self.Element, 2)) >> 16) + ((noise >> 9 & 7) == 0 ? 1 : 0);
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

        int becomes = -1, newHeat = KeepHeat;
        if (self.Heat >= LowHalf(limits))
        {
            int burnHeat = (int)(rarities >> 8 & 255);
            if (burnHeat > 0 && self.Heat < FlameHeat) self.Heat = Hlsl.Min(self.Heat + burnHeat, FlameHeat);
            if ((noise & (int)(rarities >> 16 & 255)) == 0)
            {
                becomes = (int)(Trait(self.Element, 2) >> ((noise >> 8 & 1) != 0 ? 5 : 0) & 31);
                newHeat = LowHalf(Trait(self.Element, 4));
            }
        }
        else if (self.Heat <= HighHalf(limits) && (noise & (int)(rarities >> 24 & 127)) == 0
            && ((rarities >> 31) == 0 || self.Vy == 0))
        {
            becomes = (int)(Trait(self.Element, 2) >> 10 & 31);
            newHeat = HighHalf(Trait(self.Element, 4));
        }

        if (becomes >= 0)
        {
            self.Element = becomes;
            self.Settled = 0;
            if (newHeat != KeepHeat) self.Heat = newHeat;
            if ((Trait(becomes, 0) & Movable) == 0)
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
        if (!Is(top, Movable) && !Is(bottom, Movable) && top.Heat == 0 && bottom.Heat == 0) return;

        int noise = Noise(world, tick, pass);
        int roll = noise & 15;
        int sign = (noise >> 5 & 1) != 0 ? 1 : -1;
        bool swap = false;

        int flow = HeatFlow(top, bottom);
        top.Heat -= flow;
        bottom.Heat += flow;
        if (top.Element == 0 && bottom.Element == 0 && bottom.Heat - top.Heat > ConvectionThreshold && (noise >> 13 & 1) != 0)
        {
            int heat = top.Heat;
            top.Heat = bottom.Heat;
            bottom.Heat = heat;
        }

        if (top.Element == Salt) Dissolve(ref top, ref bottom, noise);
        else if (bottom.Element == Salt) Dissolve(ref bottom, ref top, noise);
        SetOff(top, ref bottom);
        SetOff(bottom, ref top);
        if (Hits(top, top.Vy) && TryBreak(ref bottom, noise))
        {
            bottom.Vy = top.Vy - 1;
            top.Vy = 0;
        }
        if (Hits(bottom, -bottom.Vy) && TryBreak(ref top, noise))
        {
            top.Vy = bottom.Vy + 1;
            bottom.Vy = 0;
        }
        if (IsPushedBy(bottom, top))
        {
            top.Vy = -15;
            top.Settled = 0;
        }
        else if (IsPushedBy(top, bottom))
        {
            bottom.Vy = 15;
            bottom.Settled = 0;
        }

        if (CanDisplace(top, bottom))
        {
            top.Settled = 0;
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
                if (speedBelow > 1) top.Vy = Hlsl.Min(top.Vy, speedBelow);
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
        if (self.Vx == 0 && self.Element != Salt && (noise >> 7 & 3) == 0) self.Settled = 1;
    }

    private static int ShockLoss(int noise) => (noise >> 10 & 7) == 0 ? 1 : 0;

    private static void Dissolve(ref Grain salt, ref Grain water, int noise)
    {
        bool dissolves = water.Element == Water ? (noise >> 10 & 15) == 0 : water.Element == Ice && (noise >> 10 & 63) == 0;
        if (!dissolves) return;
        salt.Element = water.Element = Brine;
        salt.Settled = water.Settled = 0;
        salt.Traits = water.Traits = Trait(Brine, 0);
    }

    /// <summary>Explosives next to a blast become hot enough to explode.</summary>
    private static void SetOff(Grain blast, ref Grain other)
    {
        if (blast.Element == Blast && (Trait(other.Element, 2) & 31) == Blast) other.Heat = MaxHeat;
    }

    /// <summary>Whether a grain can break what it touches: blast always, debris if it is thrown that way.</summary>
    private static bool Hits(Grain grain, int speedTowards) =>
        grain.Element == Blast || (speedTowards >= ShockSpeed && (Trait(grain.Element, 5) >> 17 & 1) != 0);

    private static bool TryBreak(ref Grain solid, int noise)
    {
        uint word = Trait(solid.Element, 5);
        if ((noise >> 6 & (int)(word >> 8 & 15)) == 0) return false;
        solid.Element = (int)(word >> 12 & 31);
        solid.Traits = Trait(solid.Element, 0);
        return true;
    }

    private static bool IsPushedBy(Grain blast, Grain other) =>
        blast.Element == Blast && other.Element != Blast && Is(other, Movable);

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
        if (CanDisplace(self, below) || !CanDisplace(self, target)) return;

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
            && left.Element != Blast && right.Element != Blast) return;

        int flow = HeatFlow(left, right);
        left.Heat -= flow;
        right.Heat += flow;

        SetOff(left, ref right);
        SetOff(right, ref left);
        if (Hits(left, left.Vx) && TryBreak(ref right, Noise(world, tick, pass)))
        {
            right.Vx = left.Vx - 1;
            left.Vx = 0;
        }
        if (Hits(right, -right.Vx) && TryBreak(ref left, Noise(world, tick, pass)))
        {
            left.Vx = right.Vx + 1;
            right.Vx = 0;
        }
        if (IsPushedBy(left, right))
        {
            right.Vx = 15;
            right.Settled = 0;
        }
        else if (IsPushedBy(right, left))
        {
            left.Vx = -15;
            left.Settled = 0;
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
            if (leftSpeed > 0)
            {
                if (samePowder && leftSpeed >= 3) right.Settled = 0;
                left.Vx = Is(left, Fluid) ? -leftSpeed : 0;
            }
            if (rightSpeed < 0)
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

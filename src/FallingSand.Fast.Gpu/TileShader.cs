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
}

/// <summary>
/// The rules, written for one pair at a time as in the readable solver, and run on a 64x64 tile in
/// group-shared memory. Only the inner 52x52 cells are written back: the 6-cell rim goes stale by
/// 3 cells per tick, because its surroundings are unknown, and so allows for two ticks.
/// </summary>
[ThreadGroupSize(TileSize / 2, TileSize / 2, 1)]
[GeneratedComputeShaderDescriptor]
internal readonly partial struct TileShader(
    ReadWriteBuffer<uint> source, ReadWriteBuffer<uint> target,
    int width, int height, int ticks, uint seed, uint firstTick) : IComputeShader
{
    public const int TileSize = 64;
    public const int Rim = 6;
    public const int CoreSize = TileSize - 2 * Rim;
    public const int TicksPerDispatch = Rim / 3;

    private const int Empty = 0, Water = 1, Sand = 2, Wall = 3;

    [GroupShared(TileSize * TileSize)]
    private static readonly uint[] tile = null!;

    public void Execute()
    {
        int2 local = ThreadIds.XY % (TileSize / 2) * 2;
        int2 origin = ThreadIds.XY / (TileSize / 2) * CoreSize - Rim;
        int2 world = origin + local;

        LoadRow(world, local);
        LoadRow(world + new int2(0, 1), local + new int2(0, 1));
        Hlsl.GroupMemoryBarrierWithGroupSync();

        for (int i = 0; i < ticks; i++)
        {
            uint tick = firstTick + (uint)i;

            Forces(world, local, tick);
            Forces(world + new int2(1, 0), local + new int2(1, 0), tick);
            Forces(world + new int2(0, 1), local + new int2(0, 1), tick);
            Forces(world + new int2(1, 1), local + new int2(1, 1), tick);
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

    /// <summary>Loads two neighbouring cells, which share one buffer element. Outside the world is wall.</summary>
    private void LoadRow(int2 world, int2 local)
    {
        uint pair = Wall | Wall << 16;
        if (world.X >= 0 && world.X < width && world.Y >= 0 && world.Y < height)
            pair = source[(world.Y * width + world.X) / 2];
        tile[local.Y * TileSize + local.X] = pair & 0xFFFF;
        tile[local.Y * TileSize + local.X + 1] = pair >> 16;
    }

    private void StoreRow(int2 world, int2 local)
    {
        if (world.X < width && world.Y < height)
            target[(world.Y * width + world.X) / 2] =
                tile[local.Y * TileSize + local.X] | tile[local.Y * TileSize + local.X + 1] << 16;
    }

    private static Grain Read(int2 at)
    {
        int bits = (int)tile[at.Y * TileSize + at.X];
        Grain grain;
        grain.Element = bits & 3;
        grain.Settled = bits >> 2 & 1;
        grain.Shade = bits >> 4 & 3;
        grain.Vx = bits << 21 >> 27;
        grain.Vy = bits << 16 >> 27;
        return grain;
    }

    private static void Write(int2 at, Grain grain)
    {
        tile[at.Y * TileSize + at.X] = (uint)(grain.Element | grain.Settled << 2 | grain.Shade << 4
            | (grain.Vx & 31) << 6 | (grain.Vy & 31) << 11);
    }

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

    private static bool IsMovable(int element) => element == Water || element == Sand;

    private static int Damp(int speed) => speed - Hlsl.Sign(speed);

    private void Forces(int2 world, int2 local, uint tick)
    {
        Grain self = Read(local);
        if (self.Settled != 0 || !IsMovable(self.Element)) return;

        int noise = Noise(world, tick, 0);
        if ((noise & 3) == 0) self.Vy = Hlsl.Min(self.Vy + 1, self.Element == Sand ? 15 : 12);
        if ((noise >> 2 & (self.Element == Sand ? 31 : 127)) == 0) self.Vx = Damp(self.Vx);
        Write(local, self);
    }

    private void Vertical(int2 world, int2 local, uint tick, uint pass)
    {
        if (local.Y + 1 >= TileSize) return;
        int2 localBelow = local + new int2(0, 1);
        Grain top = Read(local), bottom = Read(localBelow);
        if (!IsMovable(top.Element) && !IsMovable(bottom.Element)) return;

        int noise = Noise(world, tick, pass);
        int roll = noise & 15;
        bool swap = false;

        if (IsMovable(top.Element) && bottom.Element < top.Element)
        {
            top.Settled = 0;
            swap = top.Vy > 0 && top.Vy >= roll && (bottom.Element == Empty || (noise >> 4 & 1) != 0);
            if (swap && bottom.Element != Empty)
            {
                bottom.Settled = 0;
                bottom.Vy = -(top.Vy >> 2);
                top.Vy = Hlsl.Min(top.Vy, 6);
                top.Vx = Damp(top.Vx);
            }
        }
        else
        {
            int speedBelow = bottom.Vy;
            if (speedBelow < 0)
            {
                if (top.Element != Empty) bottom.Vy = 0;
                else swap = -speedBelow >= roll;
            }

            if (IsMovable(top.Element) && top.Vy >= 0)
            {
                if (speedBelow > 1) top.Vy = Hlsl.Min(top.Vy, speedBelow);
                else
                {
                    int impact = top.Vy;
                    top.Vy = 0;
                    if (impact >= 3)
                    {
                        int scatter = top.Element == Sand ? impact >> 2 : impact >> 1;
                        top.Vx = Hlsl.Clamp(top.Vx + ((noise >> 5 & 1) != 0 ? scatter : -scatter), -15, 15);
                        if (top.Element == Water && impact >= 8 && (noise >> 9 & 7) == 0) top.Vy = -(impact >> 1);
                        if (top.Element == Sand && impact >= 6 && bottom.Element == Sand) bottom.Settled = 0;
                    }
                    else
                    {
                        if (top.Element == Sand && (noise >> 6 & 1) != 0) top.Vx = Damp(top.Vx);
                        if (top.Vx == 0 && (noise >> 7 & 3) == 0) top.Settled = 1;
                    }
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
        Grain self = Read(selfAt), below = Read(belowAt), target = Read(targetAt);
        if (!IsMovable(self.Element) || self.Vy < 0) return;
        if (below.Element < self.Element || target.Element >= self.Element) return;

        if (Read(besideAt).Element < self.Element)
        {
            if (self.Element == Sand)
            {
                bool slips = self.Settled != 0 ? (noise & 15) == 0 : (noise & 3) != 0;
                if (!slips || (target.Element != Empty && (noise >> 6 & 1) == 0)) return;
            }
            self.Settled = 0;
            self.Vx = direction * Hlsl.Max(Hlsl.Abs(self.Vx), self.Element == Sand ? 2 : 8);
            target.Settled = 0;
            Write(selfAt, target);
            Write(targetAt, self);
        }
        else if (self.Element == Water && below.Element == Water)
        {
            below.Settled = 0;
            below.Vx = direction * 8;
            Write(belowAt, below);
        }
    }

    private void Horizontal(int2 world, int2 local, uint tick, uint pass)
    {
        if (local.X + 1 >= TileSize) return;
        int2 localRight = local + new int2(1, 0);
        Grain left = Read(local), right = Read(localRight);
        if (left.Vx == 0 && right.Vx == 0) return;

        bool swap = false;
        if (left.Element == Water && right.Element == Water)
        {
            if (left.Vx <= right.Vx) return;
            int speed = left.Vx;
            left.Vx = right.Vx;
            right.Vx = speed;
            if (left.Vx != 0) left.Settled = 0;
            if (right.Vx != 0) right.Settled = 0;
        }
        else
        {
            int noise = Noise(world, tick, pass);
            int roll = noise & 15;
            bool wades = (noise >> 4 & 1) != 0;
            bool leftPushes = left.Vx > 0, rightPushes = right.Vx < 0;

            if (leftPushes && right.Element < left.Element)
            {
                swap = left.Vx >= roll && (right.Element == Empty || wades);
                if (swap && right.Element != Empty)
                {
                    right.Settled = 0;
                    left.Vx = Damp(left.Vx);
                }
            }
            else if (rightPushes && left.Element < right.Element)
            {
                swap = -right.Vx >= roll && (left.Element == Empty || wades);
                if (swap && left.Element != Empty)
                {
                    left.Settled = 0;
                    right.Vx = Damp(right.Vx);
                }
            }
            else
            {
                bool bothSand = left.Element == Sand && right.Element == Sand;
                int leftSpeed = left.Vx, rightSpeed = right.Vx;
                if (leftPushes)
                {
                    if (bothSand && leftSpeed >= 3) right.Settled = 0;
                    left.Vx = left.Element == Water ? -leftSpeed : 0;
                }
                if (rightPushes)
                {
                    if (bothSand && rightSpeed <= -3) left.Settled = 0;
                    right.Vx = right.Element == Water ? -rightSpeed : 0;
                }
            }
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
}

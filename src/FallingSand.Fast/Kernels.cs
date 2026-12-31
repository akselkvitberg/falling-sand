using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using FallingSand.Core;
using static System.Runtime.Intrinsics.Vector256;
using V = System.Runtime.Intrinsics.Vector256<short>;

namespace FallingSand.Fast;

/// <summary>
/// The rules, 16 pairs at a time. Each method mirrors a method of the readable solver's Rules class;
/// conditions become masks (all ones for true) and assignments become selects.
/// Every kernel processes one row, or pair of rows, over a range of whole chunks.
/// </summary>
internal static unsafe class Kernels
{
    public const int ChunkSize = 64;
    private const int Lanes = 16;

    // Column of each pair's left cell after two vectors have been split by SplitPairs.
    private static readonly V PairColumns = Create(0, 2, 4, 6, 16, 18, 20, 22, 8, 10, 12, 14, 24, 26, 28, 30);

    /// <summary>Gravity and drag. Sets the activity flag of each chunk that contains an unsettled grain.</summary>
    public static void Forces(ushort* row, int firstChunk, int lastChunk, uint rowSeed, byte* activity)
    {
        for (int chunk = firstChunk; chunk < lastChunk; chunk++)
        {
            V anyActive = V.Zero;
            for (int x = chunk * ChunkSize; x < (chunk + 1) * ChunkSize; x += Lanes)
            {
                V cell = Load((short*)row + x);
                V element = cell & N(PackedCell.ElementMask);
                V active = IsMovable(element) & Same(cell & N(PackedCell.SettledBit), V.Zero);
                if (active == V.Zero) continue;
                anyActive |= active;

                V noise = NoiseAt(rowSeed, Create((short)x) + V.Indices);
                V isSand = Same(element, N(ElementId.Sand));
                V vx = Vx(cell), vy = Vy(cell);

                // Terminal speed: water 12, sand 15.
                V terminal = N(12) + (isSand & N(3));
                V gravity = active & Same(noise & N(3), V.Zero) & LessThan(vy, terminal);
                vy -= gravity;

                V dragMask = ConditionalSelect(isSand, N(31 << 2), N(127 << 2));
                V drag = active & Same(noise & dragMask, V.Zero);
                vx = ConditionalSelect(drag, Damp(vx), vx);

                Rebuild(cell, vx, vy).Store((short*)row + x);
            }
            if (anyActive != V.Zero) activity[chunk] = 1;
        }
    }

    /// <summary>Falling, sinking, rising and landing.</summary>
    public static void Vertical(ushort* topRow, ushort* bottomRow, int firstChunk, int lastChunk, uint rowSeed)
    {
        for (int x = firstChunk * ChunkSize; x < lastChunk * ChunkSize; x += Lanes)
        {
            V top = Load((short*)topRow + x), bottom = Load((short*)bottomRow + x);
            V topElement = top & N(PackedCell.ElementMask), bottomElement = bottom & N(PackedCell.ElementMask);
            V topMovable = IsMovable(topElement);
            V falls = topMovable & LessThan(bottomElement, topElement);
            if ((falls | IsActive(top, topMovable) | IsActive(bottom, IsMovable(bottomElement))) == V.Zero) continue;

            V noise = NoiseAt(rowSeed, Create((short)x) + V.Indices);
            V roll = noise & N(15);
            V topVx = Vx(top), topVy = Vy(top), bottomVy = Vy(bottom);
            V bottomEmpty = Same(bottomElement, V.Zero), topEmpty = Same(topElement, V.Zero);
            V topIsSand = Same(topElement, N(ElementId.Sand));

            // Fall
            V moves = falls & GreaterThan(topVy, V.Zero) & ~GreaterThan(roll, topVy) & (bottomEmpty | HasBit(noise, 4));
            V sinks = moves & ~bottomEmpty;

            // Rise, or bump against whatever is above
            V rising = ~falls & LessThan(bottomVy, V.Zero);
            V rises = rising & topEmpty & ~GreaterThan(roll, -bottomVy);
            V bumps = rising & ~topEmpty;

            // Land
            V meets = ~falls & topMovable & ~LessThan(topVy, V.Zero);
            V follows = meets & GreaterThan(bottomVy, N(1));
            V lands = meets & ~follows;
            V impacts = lands & GreaterThan(topVy, N(2));
            V rests = lands & ~impacts;

            V scatter = ConditionalSelect(topIsSand, topVy >> 2, topVy >> 1);
            V scattered = Min(Max(topVx + ConditionalSelect(HasBit(noise, 5), scatter, -scatter), N(-15)), N(15));
            V splashes = impacts & ~topIsSand & GreaterThan(topVy, N(7)) & Same(noise & N(7 << 9), V.Zero);
            V loosens = impacts & topIsSand & GreaterThan(topVy, N(5)) & Same(bottomElement, topElement);

            V damped = sinks | (rests & topIsSand & HasBit(noise, 6));
            V newTopVx = ConditionalSelect(impacts, scattered, ConditionalSelect(damped, Damp(topVx), topVx));
            V settles = rests & Same(newTopVx, V.Zero) & Same(noise & N(3 << 7), V.Zero);

            V newTopVy = ConditionalSelect(sinks, Min(topVy, N(6)), topVy);
            newTopVy = ConditionalSelect(follows, Min(topVy, bottomVy), newTopVy);
            newTopVy = AndNot(newTopVy, lands);
            newTopVy = ConditionalSelect(splashes, -(topVy >> 1), newTopVy);
            V newBottomVy = ConditionalSelect(sinks, -(topVy >> 2), AndNot(bottomVy, bumps));

            top = Rebuild(AndNot(top, falls & N(PackedCell.SettledBit)), newTopVx, newTopVy)
                | settles & N(PackedCell.SettledBit);
            bottom = AndNot(bottom, (sinks | loosens) & N(PackedCell.SettledBit));
            bottom = bottom & N(~PackedCell.VyMask) | newBottomVy << PackedCell.VyShift;

            V swap = moves | rises;
            ConditionalSelect(swap, bottom, top).Store((short*)topRow + x);
            ConditionalSelect(swap, top, bottom).Store((short*)bottomRow + x);
        }
    }

    /// <summary>
    /// Sliding and pressure, in 2x2 blocks that start <paramref name="offset"/> cells to the left of
    /// the range. Sets the activity flag of chunks where a slide is possible.
    /// </summary>
    public static void Diagonal(
        ushort* topRow, ushort* bottomRow, int firstChunk, int lastChunk, int offset, uint rowSeed, byte* activity)
    {
        // With an offset, one extra step covers the blocks that straddle the right edge of the range.
        int end = lastChunk * ChunkSize - offset;
        for (int x = firstChunk * ChunkSize - offset; x < end; x += 2 * Lanes)
            DiagonalStep(topRow, bottomRow, x, rowSeed, activity + (x + offset) / ChunkSize);
        if (offset != 0)
            DiagonalStep(topRow, bottomRow, end, rowSeed, activity + lastChunk - 1);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void DiagonalStep(ushort* topRow, ushort* bottomRow, int x, uint rowSeed, byte* activity)
    {
        var (topLeft, topRight) = SplitPairs(topRow + x);
        var (bottomLeft, bottomRight) = SplitPairs(bottomRow + x);

        V right = CanLeaveColumn(topLeft, bottomLeft, bottomRight);
        V left = CanLeaveColumn(topRight, bottomRight, bottomLeft);
        if ((right | left) == V.Zero) return;

        V noise = NoiseAt(rowSeed, Create((short)x) + PairColumns);
        V slides = SlideOrSqueeze(ref topLeft, ref bottomLeft, topRight, ref bottomRight, right, N(1), noise)
                 | SlideOrSqueeze(ref topRight, ref bottomRight, topLeft, ref bottomLeft, left, N(-1), noise);
        if (slides == V.Zero) return;

        *activity = 1;
        JoinPairs(topLeft, topRight, topRow + x);
        JoinPairs(bottomLeft, bottomRight, bottomRow + x);
    }

    /// <summary>Supported from below, not moving up, and with a lighter cell diagonally below.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static V CanLeaveColumn(V self, V below, V target)
    {
        V element = self & N(PackedCell.ElementMask);
        return IsMovable(element)
            & ~LessThan(self, V.Zero) // Vy is the topmost field, so its sign is the sign of the lane.
            & ~LessThan(below & N(PackedCell.ElementMask), element)
            & LessThan(target & N(PackedCell.ElementMask), element);
    }

    /// <summary>Returns the lanes where something moved or could have moved.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static V SlideOrSqueeze(ref V self, ref V below, V beside, ref V target, V candidates, V direction, V noise)
    {
        V settledBit = N(PackedCell.SettledBit);
        V element = self & N(PackedCell.ElementMask);
        V isWater = Same(element, N(ElementId.Water));
        V open = candidates & LessThan(beside & N(PackedCell.ElementMask), element);
        V squeezes = candidates & ~open & isWater & Same(below & N(PackedCell.ElementMask), element);

        V isSettled = ~Same(self & settledBit, V.Zero);
        V chance = ConditionalSelect(isSettled, Same(noise & N(15), V.Zero), ~Same(noise & N(3), V.Zero));
        V targetEmpty = Same(target & N(PackedCell.ElementMask), V.Zero);
        V slides = open & (isWater | chance & (targetEmpty | HasBit(noise, 6)));

        V slideSpeed = ConditionalSelect(isWater, N(8), N(2));
        V speed = Max(Abs(Vx(self)), slideSpeed) * direction;
        V moved = WithVx(AndNot(self, settledBit), speed);
        V displaced = AndNot(target, settledBit);
        V squeezed = WithVx(AndNot(below, settledBit), N(8) * direction);

        below = ConditionalSelect(squeezes, squeezed, below);
        self = ConditionalSelect(slides, displaced, self);
        target = ConditionalSelect(slides, moved, target);
        return open | squeezes;
    }

    /// <summary>Rolling, flowing and sideways collisions, for pairs that start <paramref name="offset"/> cells to the left.</summary>
    public static void Horizontal(ushort* row, int firstChunk, int lastChunk, int offset, uint rowSeed)
    {
        // With an offset, one extra step covers the pair that straddles the right edge of the range.
        int end = lastChunk * ChunkSize + (offset != 0 ? 1 : 0);
        for (int x = firstChunk * ChunkSize - offset; x < end; x += 2 * Lanes)
        {
            V a = Load((short*)row + x), b = Load((short*)row + x + Lanes);
            if (((a | b) & N(PackedCell.VxMask)) == V.Zero) continue;

            var (left, right) = SplitPairs(row + x);
            V noise = NoiseAt(rowSeed, Create((short)x) + PairColumns);
            V roll = noise & N(15);
            V leftElement = left & N(PackedCell.ElementMask), rightElement = right & N(PackedCell.ElementMask);
            V leftVx = Vx(left), rightVx = Vx(right);
            V leftWater = Same(leftElement, N(ElementId.Water)), rightWater = Same(rightElement, N(ElementId.Water));
            V bothSand = Same(leftElement, rightElement) & Same(leftElement, N(ElementId.Sand));
            V bothWater = leftWater & rightWater;

            V leftPushes = ~bothWater & GreaterThan(leftVx, V.Zero);
            V rightPushes = ~bothWater & LessThan(rightVx, V.Zero);
            V leftTries = leftPushes & LessThan(rightElement, leftElement);
            V rightTries = rightPushes & LessThan(leftElement, rightElement);

            // Move
            V fluidRoll = HasBit(noise, 4);
            V leftMoves = leftTries & ~GreaterThan(roll, leftVx) & (Same(rightElement, V.Zero) | fluidRoll);
            V rightMoves = rightTries & ~GreaterThan(roll, -rightVx) & (Same(leftElement, V.Zero) | fluidRoll);
            V leftWades = leftMoves & ~Same(rightElement, V.Zero);
            V rightWades = rightMoves & ~Same(leftElement, V.Zero);

            // Get blocked: water bounces, sand stops and may loosen the sand it hit
            V isBlocked = ~(leftTries | rightTries);
            V leftBlocked = leftPushes & isBlocked, rightBlocked = rightPushes & isBlocked;
            V loosensRight = leftBlocked & bothSand & GreaterThan(leftVx, N(2));
            V loosensLeft = rightBlocked & bothSand & LessThan(rightVx, N(-2));

            // Water against water: exchange speeds if approaching, which is the same as sorting them
            V newLeftVx = ConditionalSelect(leftBlocked, -leftVx & leftWater, leftVx);
            V newRightVx = ConditionalSelect(rightBlocked, -rightVx & rightWater, rightVx);
            newLeftVx = ConditionalSelect(leftWades, Damp(leftVx), newLeftVx);
            newRightVx = ConditionalSelect(rightWades, Damp(rightVx), newRightVx);
            newLeftVx = ConditionalSelect(bothWater, Min(leftVx, rightVx), newLeftVx);
            newRightVx = ConditionalSelect(bothWater, Max(leftVx, rightVx), newRightVx);

            V settledBit = N(PackedCell.SettledBit);
            left = WithVx(AndNot(left, (rightWades | loosensLeft | bothWater & ~Same(newLeftVx, V.Zero)) & settledBit), newLeftVx);
            right = WithVx(AndNot(right, (leftWades | loosensRight | bothWater & ~Same(newRightVx, V.Zero)) & settledBit), newRightVx);

            V swap = leftMoves | rightMoves;
            JoinPairs(ConditionalSelect(swap, right, left), ConditionalSelect(swap, left, right), row + x);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static V N(int value) => Create((short)value);

    /// <summary>Lane-wise equality. A plain call to Equals would find object.Equals instead.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static V Same(V a, V b) => Vector256.Equals(a, b);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static V Vx(V cell) => cell << 5 >> 11;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static V Vy(V cell) => cell >> PackedCell.VyShift;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static V WithVx(V cell, V vx) =>
        cell & N(~PackedCell.VxMask) | vx << PackedCell.VxShift & N(PackedCell.VxMask);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static V Rebuild(V cell, V vx, V vy) =>
        cell & N(~(PackedCell.VxMask | PackedCell.VyMask))
        | vx << PackedCell.VxShift & N(PackedCell.VxMask)
        | vy << PackedCell.VyShift;

    /// <summary>Water or sand: element id 1 or 2.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static V IsMovable(V element) => GreaterThan(element, V.Zero) & LessThan(element, N(ElementId.Wall));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static V IsActive(V cell, V movable) => movable & Same(cell & N(PackedCell.SettledBit), V.Zero);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static V HasBit(V value, int bit) => ~Same(value & N(1 << bit), V.Zero);

    /// <summary>One step towards zero. Comparison masks are -1, which does the arithmetic for us.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static V Damp(V speed) => speed + GreaterThan(speed, V.Zero) - LessThan(speed, V.Zero);

    /// <summary>Vector version of <see cref="Noise.At"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static V NoiseAt(uint rowSeed, V x)
    {
        V h = x + N((int)rowSeed);
        h ^= h >>> 8;
        h *= N(Noise.Multiplier1);
        h ^= h >>> 7;
        h ^= N((int)(rowSeed >> 16));
        h *= N(Noise.Multiplier2);
        h ^= h >>> 9;
        return h;
    }

    /// <summary>Splits 32 neighbouring cells into left and right partners, in the order of <see cref="PairColumns"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static (V Left, V Right) SplitPairs(ushort* cells)
    {
        Vector256<int> a = Load((int*)cells), b = Load((int*)(cells + Lanes));
        return (
            Avx2.PackUnsignedSaturate(a & Create(0xFFFF), b & Create(0xFFFF)).AsInt16(),
            Avx2.PackUnsignedSaturate(a >>> 16, b >>> 16).AsInt16());
    }

    /// <summary>The inverse of <see cref="SplitPairs"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void JoinPairs(V left, V right, ushort* cells)
    {
        Avx2.UnpackLow(left, right).Store((short*)cells);
        Avx2.UnpackHigh(left, right).Store((short*)cells + Lanes);
    }
}

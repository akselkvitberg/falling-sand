using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using FallingSand.Core;
using static System.Runtime.Intrinsics.Vector256;
using static FallingSand.Fast.Lanes;
using Flag = FallingSand.Fast.Traits.Flag;
using V = System.Runtime.Intrinsics.Vector256<short>;

namespace FallingSand.Fast;

/// <summary>One row of the world: packed cells, and the heat of each.</summary>
internal readonly unsafe struct Row(short* cells, short* heat)
{
    public readonly short* Cells = cells, Heat = heat;
}

/// <summary>
/// The rules, 16 pairs at a time. Each method mirrors the readable solver's MotionRules and HeatRules;
/// conditions become masks (all ones for true) and assignments become selects.
/// Every kernel processes one row, or pair of rows, over a range of whole chunks.
/// </summary>
internal static unsafe class Kernels
{
    public const int ChunkSize = 64;

    private static readonly Vector256<byte> Ranks = Table(Traits.Rank), Flags = Table(Traits.Flags);
    private static readonly Vector256<byte> TerminalSpeeds = Table(Traits.TerminalSpeed), DragRarities = Table(Traits.DragRarity);
    private static readonly Vector256<byte> SinkSpeeds = Table(Traits.SinkSpeed), SlideSpeeds = Table(Traits.SlideSpeed);
    private static readonly Vector256<byte> Conductivities = Table(Traits.Conductivity), BurnHeats = Table(Traits.BurnHeat);
    private static readonly Vector256<byte> HotBecomes = Table(Traits.HotBecomes), ColdBecomes = Table(Traits.ColdBecomes);
    private static readonly Vector256<byte> HotRarities = Table(Traits.HotRarity), ColdRarities = Table(Traits.ColdRarity);
    private static readonly Vector256<byte> HeatLossLow = LowTable(Traits.HeatLoss), HeatLossHigh = HighTable(Traits.HeatLoss);
    private static readonly Vector256<byte> HotLimitLow = LowTable(Traits.HotLimit), HotLimitHigh = HighTable(Traits.HotLimit);
    private static readonly Vector256<byte> ColdLimitLow = LowTable(Traits.ColdLimit), ColdLimitHigh = HighTable(Traits.ColdLimit);
    private static readonly Vector256<byte> HotNewHeatLow = LowTable(Traits.HotNewHeat), HotNewHeatHigh = HighTable(Traits.HotNewHeat);
    private static readonly Vector256<byte> ColdNewHeatLow = LowTable(Traits.ColdNewHeat), ColdNewHeatHigh = HighTable(Traits.ColdNewHeat);
    private static readonly int FlameHeat = Materials.FlameHeat;

    // Repeats each of four 16-bit values four times.
    private static readonly Vector256<byte> SpreadByFour = Create(
        (byte)0, 1, 0, 1, 0, 1, 0, 1, 2, 3, 2, 3, 2, 3, 2, 3, 4, 5, 4, 5, 4, 5, 4, 5, 6, 7, 6, 7, 6, 7, 6, 7);

    /// <summary>
    /// Heat loss, gravity, wind and phase changes. Sets the activity flag of each chunk that contains an
    /// unsettled grain, a cell that is not at ambient temperature, or one that is due to change.
    /// </summary>
    /// <param name="windX">Wind for this row, one value per 4 cells, or null if the air is still.</param>
    public static void Forces(Row row, int firstChunk, int lastChunk, uint rowSeed, short* windX, short* windY, byte* activity)
    {
        for (int chunk = firstChunk; chunk < lastChunk; chunk++)
        {
            V anyActive = V.Zero;
            for (int x = chunk * ChunkSize; x < (chunk + 1) * ChunkSize; x += Lanes.Count)
            {
                V cell = Load(row.Cells + x), heat = Load(row.Heat + x);
                V element = cell & N(PackedCell.ElementMask);
                V flags = Lookup(Flags, element);
                V active = HasBit(flags, (int)Flag.Movable) & IsZero(cell & N(PackedCell.SettledBit));
                V hotLimit = Lookup(HotLimitLow, HotLimitHigh, element), coldLimit = Lookup(ColdLimitLow, ColdLimitHigh, element);
                V busy = active | heat | ~LessThan(heat, hotLimit) | ~GreaterThan(heat, coldLimit);
                if (busy == V.Zero) continue;
                anyActive |= busy;

                V noise = NoiseAt(rowSeed, Create((short)x) + V.Indices);

                if (heat != V.Zero)
                {
                    V loss = Avx2.MultiplyHigh(Abs(heat), Lookup(HeatLossLow, HeatLossHigh, element));
                    loss -= IsZero(noise & N(7 << 9));
                    heat -= WithSign(loss, heat);
                }

                if (active != V.Zero)
                {
                    V vx = Vx(cell), vy = Vy(cell);
                    V isGas = HasBit(flags, (int)Flag.Gas), isLight = HasBit(flags, (int)Flag.Light);
                    V terminal = Lookup(TerminalSpeeds, element);
                    V gravity = active & IsZero(noise & N(3));
                    vy -= gravity & ~isGas & LessThan(vy, terminal);
                    vy += gravity & isGas & GreaterThan(vy, -terminal);

                    V windXHere = V.Zero, windYHere = V.Zero;
                    if (windX != null)
                    {
                        windXHere = Avx2.Shuffle(Create(*(long*)(windX + x / 4)).AsByte(), SpreadByFour).AsInt16();
                        windYHere = Avx2.Shuffle(Create(*(long*)(windY + x / 4)).AsByte(), SpreadByFour).AsInt16();
                    }
                    V drag = active & IsZero(noise >>> 2 & Lookup(DragRarities, element));
                    vx = ConditionalSelect(drag, Approach(vx, windXHere), vx);
                    vy = ConditionalSelect(drag & isLight, Approach(vy, windYHere), vy);

                    V wanders = active & isLight & IsZero(noise & N(7 << 12));
                    vx += wanders & ConditionalSelect(noise >> 15, N(2), N(-2));
                    cell = Rebuild(cell, Min(Max(vx, N(-15)), N(15)), vy);
                }

                V hot = ~LessThan(heat, hotLimit);
                V cold = ~hot & ~GreaterThan(heat, coldLimit);
                if ((hot | cold) != V.Zero) ChangePhase(ref cell, ref heat, element, hot, cold, noise);

                cell.Store(row.Cells + x);
                heat.Store(row.Heat + x);
            }
            if (anyActive != V.Zero) activity[chunk] = 1;
        }
    }

    private static void ChangePhase(ref V cell, ref V heat, V element, V hot, V cold, V noise)
    {
        V burnHeat = Lookup(BurnHeats, element);
        V burns = hot & LessThan(heat, N(FlameHeat)) & ~IsZero(burnHeat);
        heat = ConditionalSelect(burns, Min(heat + burnHeat, N(FlameHeat)), heat);

        V fromHot = hot & IsZero(noise & Lookup(HotRarities, element));
        V fromCold = cold & IsZero(noise & Lookup(ColdRarities, element));
        V changes = fromHot | fromCold;
        if (changes == V.Zero) return;

        V becomes = ConditionalSelect(fromHot, Lookup(HotBecomes, element), Lookup(ColdBecomes, element));
        V newHeat = ConditionalSelect(fromHot,
            Lookup(HotNewHeatLow, HotNewHeatHigh, element), Lookup(ColdNewHeatLow, ColdNewHeatHigh, element));
        heat = ConditionalSelect(changes & ~Same(newHeat, N(Traits.KeepHeat)), newHeat, heat);

        V keepsSpeed = HasBit(Lookup(Flags, becomes), (int)Flag.Movable);
        V kept = cell & (N(1 << PackedCell.ShadeShift) | keepsSpeed & N(PackedCell.VxMask | PackedCell.VyMask));
        cell = ConditionalSelect(changes, kept | becomes, cell);
    }

    /// <summary>Heat exchange between rows, then falling, sinking, rising and landing.</summary>
    public static void Vertical(Row topRow, Row bottomRow, int firstChunk, int lastChunk, uint rowSeed)
    {
        for (int x = firstChunk * ChunkSize; x < lastChunk * ChunkSize; x += Lanes.Count)
        {
            V top = Load(topRow.Cells + x), bottom = Load(bottomRow.Cells + x);
            V topHeat = Load(topRow.Heat + x), bottomHeat = Load(bottomRow.Heat + x);
            V topElement = top & N(PackedCell.ElementMask), bottomElement = bottom & N(PackedCell.ElementMask);
            V topFlags = Lookup(Flags, topElement), bottomFlags = Lookup(Flags, bottomElement);
            V topRank = Lookup(Ranks, topElement), bottomRank = Lookup(Ranks, bottomElement);
            V topMovable = HasBit(topFlags, (int)Flag.Movable);
            V falls = topMovable & LessThan(bottomRank, topRank);

            bool hasHeat = (topHeat | bottomHeat) != V.Zero;
            bool hasMotion = (falls | IsActive(top, topMovable) | IsActive(bottom, HasBit(bottomFlags, (int)Flag.Movable))) != V.Zero;
            if (!hasHeat && !hasMotion) continue;

            V noise = NoiseAt(rowSeed, Create((short)x) + V.Indices);
            V topEmpty = IsZero(topElement), bottomEmpty = IsZero(bottomElement);
            if (hasHeat)
            {
                ExchangeHeat(ref topHeat, ref bottomHeat, topElement, bottomElement);
                V convects = topEmpty & bottomEmpty & HasBit(noise, 1 << 13)
                    & GreaterThan(bottomHeat - topHeat, N(2 * Heat.UnitsPerDegree));
                (topHeat, bottomHeat) = (ConditionalSelect(convects, bottomHeat, topHeat), ConditionalSelect(convects, topHeat, bottomHeat));
            }
            if (!hasMotion)
            {
                topHeat.Store(topRow.Heat + x);
                bottomHeat.Store(bottomRow.Heat + x);
                continue;
            }

            V roll = noise & N(15);
            V topVx = Vx(top), topVy = Vy(top), bottomVx = Vx(bottom), bottomVy = Vy(bottom);
            V topIsPowder = HasBit(topFlags, (int)Flag.Powder), topIsLiquid = HasBit(topFlags, (int)Flag.Liquid);
            V sign = HasBit(noise, 1 << 5);

            // Fall
            V bottomThin = HasBit(bottomFlags, (int)Flag.Thin);
            V moves = falls & GreaterThan(topVy, V.Zero) & ~GreaterThan(roll, topVy)
                & (bottomThin | HasBit(topFlags, (int)Flag.Heavy) | HasBit(noise, 1 << 4));
            V sinks = moves & ~bottomThin;

            // Rise, follow whatever rises above, or bump against it
            V rising = ~falls & LessThan(bottomVy, V.Zero);
            V trails = rising & LessThan(topVy, N(-1));
            V bumps = rising & ~trails & ~topEmpty;
            V rises = rising & topEmpty & ~GreaterThan(roll, -bottomVy);
            V spreads = bumps & HasBit(bottomFlags, (int)Flag.Gas) & IsZero(bottomVx);

            // Land
            V meets = ~falls & topMovable & ~LessThan(topVy, V.Zero);
            V follows = meets & GreaterThan(bottomVy, N(1));
            V lands = meets & ~follows;
            V impacts = lands & (topIsPowder | topIsLiquid) & GreaterThan(topVy, N(2));
            V rests = lands & (topIsPowder | topIsLiquid) & ~impacts;

            V scatter = ConditionalSelect(topIsPowder, topVy >> 2, topVy >> 1);
            V scattered = Min(Max(topVx + ConditionalSelect(sign, scatter, -scatter), N(-15)), N(15));
            V splashes = impacts & topIsLiquid & GreaterThan(topVy, N(7)) & IsZero(noise & N(7 << 9));
            V loosens = impacts & topIsPowder & GreaterThan(topVy, N(5)) & Same(bottomElement, topElement);

            V damped = sinks | rests & topIsPowder & HasBit(noise, 1 << 6);
            V newTopVx = ConditionalSelect(impacts, scattered, ConditionalSelect(damped, Approach(topVx, V.Zero), topVx));
            V settles = rests & IsZero(newTopVx) & IsZero(noise & N(3 << 7));

            V newTopVy = ConditionalSelect(sinks, Min(topVy, Lookup(SinkSpeeds, topElement)), topVy);
            newTopVy = ConditionalSelect(follows, Min(topVy, bottomVy), newTopVy);
            newTopVy = AndNot(newTopVy, lands);
            newTopVy = ConditionalSelect(splashes, -(topVy >> 1), newTopVy);

            V newBottomVx = ConditionalSelect(spreads, ConditionalSelect(sign, N(3), N(-3)), bottomVx);
            V newBottomVy = ConditionalSelect(sinks, -(topVy >> 2), AndNot(bottomVy, bumps));
            newBottomVy = ConditionalSelect(trails, Max(topVy, bottomVy), newBottomVy);

            V settledBit = N(PackedCell.SettledBit);
            top = Rebuild(AndNot(top, falls & settledBit), newTopVx, newTopVy) | settles & settledBit;
            bottom = Rebuild(AndNot(bottom, (sinks | loosens) & settledBit), newBottomVx, newBottomVy);

            V swap = moves | rises;
            ConditionalSelect(swap, bottom, top).Store(topRow.Cells + x);
            ConditionalSelect(swap, top, bottom).Store(bottomRow.Cells + x);
            if (hasHeat)
            {
                ConditionalSelect(swap, bottomHeat, topHeat).Store(topRow.Heat + x);
                ConditionalSelect(swap, topHeat, bottomHeat).Store(bottomRow.Heat + x);
            }
        }
    }

    /// <summary>
    /// Sliding and pressure, in 2x2 blocks that start <paramref name="offset"/> cells to the left of
    /// the range. Sets the activity flag of chunks where a slide is possible.
    /// </summary>
    public static void Diagonal(
        Row topRow, Row bottomRow, int firstChunk, int lastChunk, int offset, uint rowSeed, byte* activity)
    {
        // With an offset, one extra step covers the blocks that straddle the right edge of the range.
        int end = lastChunk * ChunkSize - offset;
        for (int x = firstChunk * ChunkSize - offset; x < end; x += 2 * Lanes.Count)
            DiagonalStep(topRow, bottomRow, x, rowSeed, activity + (x + offset) / ChunkSize);
        if (offset != 0)
            DiagonalStep(topRow, bottomRow, end, rowSeed, activity + lastChunk - 1);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void DiagonalStep(Row topRow, Row bottomRow, int x, uint rowSeed, byte* activity)
    {
        var (topLeft, topRight) = SplitPairs(topRow.Cells + x);
        var (bottomLeft, bottomRight) = SplitPairs(bottomRow.Cells + x);

        V right = CanLeaveColumn(topLeft, bottomLeft, bottomRight);
        V left = CanLeaveColumn(topRight, bottomRight, bottomLeft);
        if ((right | left) == V.Zero) return;

        V noise = NoiseAt(rowSeed, Create((short)x) + PairColumns);
        V changes = SlideOrSqueeze(ref topLeft, ref bottomLeft, topRight, ref bottomRight, right, N(1), noise, out V slidesRight)
                  | SlideOrSqueeze(ref topRight, ref bottomRight, topLeft, ref bottomLeft, left, N(-1), noise, out V slidesLeft);
        if (changes == V.Zero) return;

        *activity = 1;
        JoinPairs(topLeft, topRight, topRow.Cells + x);
        JoinPairs(bottomLeft, bottomRight, bottomRow.Cells + x);
        if ((slidesRight | slidesLeft) == V.Zero) return;

        var (topLeftHeat, topRightHeat) = SplitPairs(topRow.Heat + x);
        var (bottomLeftHeat, bottomRightHeat) = SplitPairs(bottomRow.Heat + x);
        JoinPairs(
            ConditionalSelect(slidesRight, bottomRightHeat, topLeftHeat),
            ConditionalSelect(slidesLeft, bottomLeftHeat, topRightHeat), topRow.Heat + x);
        JoinPairs(
            ConditionalSelect(slidesLeft, topRightHeat, bottomLeftHeat),
            ConditionalSelect(slidesRight, topLeftHeat, bottomRightHeat), bottomRow.Heat + x);
    }

    /// <summary>A powder or liquid that is supported from below, not moving up, and heavier than the cell diagonally below.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static V CanLeaveColumn(V self, V below, V target)
    {
        V element = self & N(PackedCell.ElementMask);
        V rank = Lookup(Ranks, element);
        return HasBit(Lookup(Flags, element), (int)(Flag.Powder | Flag.Liquid))
            & ~LessThan(self, V.Zero) // Vy is the topmost field, so its sign is the sign of the lane.
            & ~LessThan(Lookup(Ranks, below & N(PackedCell.ElementMask)), rank)
            & LessThan(Lookup(Ranks, target & N(PackedCell.ElementMask)), rank);
    }

    /// <summary>Returns the lanes where something moved or could have moved.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static V SlideOrSqueeze(
        ref V self, ref V below, V beside, ref V target, V candidates, V direction, V noise, out V slides)
    {
        V settledBit = N(PackedCell.SettledBit);
        V element = self & N(PackedCell.ElementMask);
        V flags = Lookup(Flags, element);
        V isLiquid = HasBit(flags, (int)Flag.Liquid);
        V open = candidates & LessThan(Lookup(Ranks, beside & N(PackedCell.ElementMask)), Lookup(Ranks, element));
        V squeezes = candidates & ~open & isLiquid & Same(below & N(PackedCell.ElementMask), element);

        V isSettled = HasBit(self, PackedCell.SettledBit);
        V chance = ConditionalSelect(isSettled, IsZero(noise & N(15)), HasBit(noise, 3));
        V targetThin = HasBit(Lookup(Flags, target & N(PackedCell.ElementMask)), (int)Flag.Thin);
        slides = open & (isLiquid | chance & (targetThin | HasBit(flags, (int)Flag.Heavy) | HasBit(noise, 1 << 6)));

        V slideSpeed = Lookup(SlideSpeeds, element);
        V speed = WithSign(Max(Abs(Vx(self)), slideSpeed), direction);
        V moved = WithVx(AndNot(self, settledBit), speed);
        V displaced = AndNot(target, settledBit);
        V squeezed = WithVx(AndNot(below, settledBit), WithSign(slideSpeed, direction));

        below = ConditionalSelect(squeezes, squeezed, below);
        self = ConditionalSelect(slides, displaced, self);
        target = ConditionalSelect(slides, moved, target);
        return open | squeezes;
    }

    /// <summary>
    /// Heat exchange along the row, then rolling, flowing and sideways collisions, for pairs that start
    /// <paramref name="offset"/> cells to the left.
    /// </summary>
    public static void Horizontal(Row row, int firstChunk, int lastChunk, int offset, uint rowSeed)
    {
        // With an offset, one extra step covers the pair that straddles the right edge of the range.
        int end = lastChunk * ChunkSize + (offset != 0 ? 1 : 0);
        for (int x = firstChunk * ChunkSize - offset; x < end; x += 2 * Lanes.Count)
        {
            bool hasHeat = (Load(row.Heat + x) | Load(row.Heat + x + Lanes.Count)) != V.Zero;
            bool hasMotion = ((Load(row.Cells + x) | Load(row.Cells + x + Lanes.Count)) & N(PackedCell.VxMask)) != V.Zero;
            if (!hasHeat && !hasMotion) continue;

            var (left, right) = SplitPairs(row.Cells + x);
            V leftElement = left & N(PackedCell.ElementMask), rightElement = right & N(PackedCell.ElementMask);
            V swap = V.Zero;
            if (hasMotion)
            {
                swap = MoveSideways(ref left, ref right, leftElement, rightElement, NoiseAt(rowSeed, Create((short)x) + PairColumns));
                JoinPairs(ConditionalSelect(swap, right, left), ConditionalSelect(swap, left, right), row.Cells + x);
            }
            if (hasHeat)
            {
                var (leftHeat, rightHeat) = SplitPairs(row.Heat + x);
                ExchangeHeat(ref leftHeat, ref rightHeat, leftElement, rightElement);
                JoinPairs(ConditionalSelect(swap, rightHeat, leftHeat), ConditionalSelect(swap, leftHeat, rightHeat), row.Heat + x);
            }
        }
    }

    /// <summary>Updates speeds and returns the pairs that must trade places.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static V MoveSideways(ref V left, ref V right, V leftElement, V rightElement, V noise)
    {
        V roll = noise & N(15);
        V leftFlags = Lookup(Flags, leftElement), rightFlags = Lookup(Flags, rightElement);
        V leftRank = Lookup(Ranks, leftElement), rightRank = Lookup(Ranks, rightElement);
        V leftVx = Vx(left), rightVx = Vx(right);
        V leftFluid = HasBit(leftFlags, (int)(Flag.Gas | Flag.Liquid)), rightFluid = HasBit(rightFlags, (int)(Flag.Gas | Flag.Liquid));
        V same = Same(leftElement, rightElement);
        V sameFluid = same & leftFluid, samePowder = same & HasBit(leftFlags, (int)Flag.Powder);

        V leftPushes = ~sameFluid & GreaterThan(leftVx, V.Zero);
        V rightPushes = ~sameFluid & LessThan(rightVx, V.Zero);
        V leftTries = leftPushes & LessThan(rightRank, leftRank);
        V rightTries = rightPushes & LessThan(leftRank, rightRank);

        // Move
        V leftThin = HasBit(leftFlags, (int)Flag.Thin), rightThin = HasBit(rightFlags, (int)Flag.Thin);
        V pushRoll = HasBit(noise, 1 << 4);
        V leftMoves = leftTries & ~GreaterThan(roll, leftVx) & (rightThin | pushRoll | HasBit(leftFlags, (int)Flag.Heavy));
        V rightMoves = rightTries & ~GreaterThan(roll, -rightVx) & (leftThin | pushRoll | HasBit(rightFlags, (int)Flag.Heavy));
        V leftWades = leftMoves & ~rightThin;
        V rightWades = rightMoves & ~leftThin;

        // Get blocked: fluids bounce, powders stop and may loosen their own kind
        V isBlocked = ~(leftTries | rightTries);
        V leftBlocked = leftPushes & isBlocked, rightBlocked = rightPushes & isBlocked;
        V loosensRight = leftBlocked & samePowder & GreaterThan(leftVx, N(2));
        V loosensLeft = rightBlocked & samePowder & LessThan(rightVx, N(-2));

        // A fluid against its own kind: exchange speeds if approaching, which is the same as sorting them
        V newLeftVx = ConditionalSelect(leftBlocked, -leftVx & leftFluid, leftVx);
        V newRightVx = ConditionalSelect(rightBlocked, -rightVx & rightFluid, rightVx);
        newLeftVx = ConditionalSelect(leftWades, Approach(leftVx, V.Zero), newLeftVx);
        newRightVx = ConditionalSelect(rightWades, Approach(rightVx, V.Zero), newRightVx);
        newLeftVx = ConditionalSelect(sameFluid, Min(leftVx, rightVx), newLeftVx);
        newRightVx = ConditionalSelect(sameFluid, Max(leftVx, rightVx), newRightVx);

        V settledBit = N(PackedCell.SettledBit);
        left = WithVx(AndNot(left, (rightWades | loosensLeft | sameFluid & ~IsZero(newLeftVx)) & settledBit), newLeftVx);
        right = WithVx(AndNot(right, (leftWades | loosensRight | sameFluid & ~IsZero(newRightVx)) & settledBit), newRightVx);
        return leftMoves | rightMoves;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ExchangeHeat(ref V a, ref V b, V elementA, V elementB)
    {
        V difference = a - b;
        V conductivity = Min(Lookup(Conductivities, elementA), Lookup(Conductivities, elementB));
        V flow = WithSign(Avx2.MultiplyHigh(Abs(difference), conductivity << 8), difference);
        a -= flow;
        b += flow;
    }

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

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static V IsActive(V cell, V movable) => movable & IsZero(cell & N(PackedCell.SettledBit));
}

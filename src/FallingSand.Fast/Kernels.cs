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

    /// <summary>Same as in the readable solver's MotionRules.</summary>
    private const int ShockSpeed = Material.ShockSpeed, ShockScatter = 2;

    private static readonly Table Ranks = new(Traits.Rank), Flags = new(Traits.Flags), Unstable = new(Traits.Unstable);
    private static readonly Table TerminalSpeeds = new(Traits.TerminalSpeed), DragRarities = new(Traits.DragRarity);
    private static readonly Table SinkSpeeds = new(Traits.SinkSpeed), SlideSpeeds = new(Traits.SlideSpeed);
    private static readonly Table Conductivities = new(Traits.Conductivity), BurnHeats = new(Traits.BurnHeat);
    private static readonly Table IgnitionImpacts = new(Traits.IgnitionImpact);
    private static readonly Table BreaksInto = new(Traits.BreaksInto), Fragilities = new(Traits.Fragility), Debris = new(Traits.IsDebris);
    private static readonly Table HotBecomes = new(Traits.HotBecomes), HotOrBecomes = new(Traits.HotOrBecomes);
    private static readonly Table HotRarities = new(Traits.HotRarity);
    private static readonly Table ColdBecomes = new(Traits.ColdBecomes), ColdRarities = new(Traits.ColdRarity);
    private static readonly Table HeatLossLow = LowTable(Traits.HeatLoss), HeatLossHigh = HighTable(Traits.HeatLoss);
    private static readonly Table HotLimitLow = LowTable(Traits.HotLimit), HotLimitHigh = HighTable(Traits.HotLimit);
    private static readonly Table ColdLimitLow = LowTable(Traits.ColdLimit), ColdLimitHigh = HighTable(Traits.ColdLimit);
    private static readonly Table HotNewHeatLow = LowTable(Traits.HotNewHeat), HotNewHeatHigh = HighTable(Traits.HotNewHeat);
    private static readonly Table ColdNewHeatLow = LowTable(Traits.ColdNewHeat), ColdNewHeatHigh = HighTable(Traits.ColdNewHeat);
    private static readonly int FlameHeat = Materials.FlameHeat;

    private const int Movable = (int)Flag.Movable, Dense = (int)(Flag.Powder | Flag.Liquid), Fluid = (int)(Flag.Gas | Flag.Liquid);

    // Repeats each of four 16-bit values four times.
    private static readonly Vector256<byte> SpreadByFour = Create(
        (byte)0, 1, 0, 1, 0, 1, 0, 1, 2, 3, 2, 3, 2, 3, 2, 3, 4, 5, 4, 5, 4, 5, 4, 5, 6, 7, 6, 7, 6, 7, 6, 7);

    /// <summary>
    /// Heat loss, gravity, wind and phase changes. Sets the activity flag of each chunk that contains an
    /// unsettled grain, a cell that is not at ambient temperature, or one that changes even at that temperature.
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
                var ids = new Ids(Elements(cell));
                V flags = Lookup(Flags, ids);
                V active = HasBit(flags, Movable) & ~IsSettled(cell);
                V mayChange = heat | Lookup(Unstable, ids);
                V busy = active | mayChange;
                if (busy == V.Zero) continue;
                anyActive |= busy;

                V noise = NoiseAt(rowSeed, Create((short)x) + V.Indices);

                if (heat != V.Zero)
                {
                    V loss = Avx2.MultiplyHigh(Abs(heat), Lookup(HeatLossLow, HeatLossHigh, ids));
                    loss -= IsZero(noise & N(7 << 9));
                    heat -= WithSign(loss, heat);
                }

                if (active != V.Zero)
                {
                    V vx = Vx(cell), vy = Vy(cell);
                    V isGas = HasBit(flags, (int)Flag.Gas), isLight = HasBit(flags, (int)Flag.Light);
                    V terminal = Lookup(TerminalSpeeds, ids);
                    V gravity = active & IsZero(noise & N(3));
                    vy -= gravity & ~isGas & LessThan(vy, terminal);
                    vy += gravity & isGas & GreaterThan(vy, -terminal);

                    V windXHere = V.Zero, windYHere = V.Zero;
                    if (windX != null)
                    {
                        windXHere = Avx2.Shuffle(Create(*(long*)(windX + x / 4)).AsByte(), SpreadByFour).AsInt16();
                        windYHere = Avx2.Shuffle(Create(*(long*)(windY + x / 4)).AsByte(), SpreadByFour).AsInt16();
                    }
                    V drag = active & IsZero(noise >>> 2 & Lookup(DragRarities, ids));
                    vx = ConditionalSelect(drag, Approach(vx, windXHere), vx);
                    vy = ConditionalSelect(drag & isLight, Approach(vy, windYHere), vy);

                    V wanders = active & isLight & IsZero(noise & N(7 << 12));
                    vx += wanders & ConditionalSelect(noise >> 15, N(2), N(-2));
                    cell = Rebuild(cell, Min(Max(vx, N(-15)), N(15)), vy);
                }

                if (mayChange != V.Zero) ChangePhase(ref cell, ref heat, ids, noise);

                cell.Store(row.Cells + x);
                heat.Store(row.Heat + x);
            }
            if (anyActive != V.Zero) activity[chunk] = 1;
        }
    }

    private static void ChangePhase(ref V cell, ref V heat, in Ids ids, V noise)
    {
        V hot = ~LessThan(heat, Lookup(HotLimitLow, HotLimitHigh, ids));
        V cold = ~hot & ~GreaterThan(heat, Lookup(ColdLimitLow, ColdLimitHigh, ids));
        if ((hot | cold) == V.Zero) return;

        V burnHeat = Lookup(BurnHeats, ids);
        V burns = hot & LessThan(heat, N(FlameHeat)) & ~IsZero(burnHeat);
        heat = ConditionalSelect(burns, Min(heat + burnHeat, N(FlameHeat)), heat);

        V awake = Unsettle(cell, V.AllBitsSet);
        V coldRarity = Lookup(ColdRarities, ids);
        V isStill = IsZero(awake & N(PackedCell.VyMask));
        V fromHot = hot & IsZero(noise & Lookup(HotRarities, ids));
        V fromCold = cold & IsZero(noise & coldRarity & N(Traits.AtRest - 1)) & (isStill | ~HasBit(coldRarity, Traits.AtRest));
        V changes = fromHot | fromCold;
        if (changes == V.Zero) return;

        V hotBecomes = ConditionalSelect(HasBit(noise, 1 << 8), Lookup(HotOrBecomes, ids), Lookup(HotBecomes, ids));
        V becomes = ConditionalSelect(fromHot, hotBecomes, Lookup(ColdBecomes, ids));
        V newHeat = ConditionalSelect(fromHot,
            Lookup(HotNewHeatLow, HotNewHeatHigh, ids), Lookup(ColdNewHeatLow, ColdNewHeatHigh, ids));
        heat = ConditionalSelect(changes & ~Same(newHeat, N(Traits.KeepHeat)), newHeat, heat);

        V keepsSpeed = HasBit(Lookup(Flags, new Ids(becomes)), Movable);
        V kept = awake & (N(1 << PackedCell.ShadeShift) | keepsSpeed & N(PackedCell.VxMask | PackedCell.VyMask));
        cell = ConditionalSelect(changes, kept | becomes, cell);
    }

    /// <summary>Heat exchange between rows, then contact effects, falling, sinking, rising and landing.</summary>
    public static void Vertical(Row topRow, Row bottomRow, int firstChunk, int lastChunk, uint rowSeed)
    {
        for (int x = firstChunk * ChunkSize; x < lastChunk * ChunkSize; x += Lanes.Count)
        {
            V top = Load(topRow.Cells + x), bottom = Load(bottomRow.Cells + x);
            V topHeat = Load(topRow.Heat + x), bottomHeat = Load(bottomRow.Heat + x);
            V topElement = Elements(top), bottomElement = Elements(bottom);
            Ids topIds = new(topElement), bottomIds = new(bottomElement);
            V topFlags = Lookup(Flags, topIds), bottomFlags = Lookup(Flags, bottomIds);
            V topRank = Lookup(Ranks, topIds), bottomRank = Lookup(Ranks, bottomIds);
            V topMovable = HasBit(topFlags, Movable);
            V falls = topMovable & LessThan(bottomRank, topRank);
            V topSettled = IsSettled(top), bottomSettled = IsSettled(bottom);

            bool hasHeat = (topHeat | bottomHeat) != V.Zero;
            bool hasMotion = (falls | topMovable & ~topSettled | HasBit(bottomFlags, Movable) & ~bottomSettled) != V.Zero;
            if (!hasHeat && !hasMotion) continue;

            V noise = NoiseAt(rowSeed, Create((short)x) + V.Indices);
            V topEmpty = IsZero(topElement);
            if (hasHeat)
            {
                ExchangeHeat(ref topHeat, ref bottomHeat, topIds, bottomIds);
                V convects = topEmpty & IsZero(bottomElement) & HasBit(noise, 1 << 13)
                    & GreaterThan(bottomHeat - topHeat, N(2 * Heat.UnitsPerDegree));
                (topHeat, bottomHeat) = (ConditionalSelect(convects, bottomHeat, topHeat), ConditionalSelect(convects, topHeat, bottomHeat));
            }
            if (!hasMotion)
            {
                topHeat.Store(topRow.Heat + x);
                bottomHeat.Store(bottomRow.Heat + x);
                continue;
            }

            top ^= topSettled & N(PackedCell.Settled);
            bottom ^= bottomSettled & N(PackedCell.Settled);
            if (HasBit(topFlags | bottomFlags, (int)Flag.Reactive) != V.Zero)
            {
                V reacts = TouchVertically(ref top, ref bottom, ref topHeat, ref bottomHeat, topFlags, bottomFlags, noise);
                (topSettled, bottomSettled) = (AndNot(topSettled, reacts), AndNot(bottomSettled, reacts));
                hasHeat = true;
                topElement = Elements(top);
                bottomElement = Elements(bottom);
                (topIds, bottomIds) = (new Ids(topElement), new Ids(bottomElement));
                (topFlags, bottomFlags) = (Lookup(Flags, topIds), Lookup(Flags, bottomIds));
                (topRank, bottomRank) = (Lookup(Ranks, topIds), Lookup(Ranks, bottomIds));
                topMovable = HasBit(topFlags, Movable);
                falls = topMovable & LessThan(bottomRank, topRank);
            }

            V roll = noise & N(15);
            V topVx = Vx(top), topVy = Vy(top), bottomVx = Vx(bottom), bottomVy = Vy(bottom);
            V topIsPowder = HasBit(topFlags, (int)Flag.Powder), topIsLiquid = HasBit(topFlags, (int)Flag.Liquid);
            V topIsDense = topIsPowder | topIsLiquid;
            V sign = HasBit(noise, 1 << 5);

            // Fall
            V bottomThin = HasBit(bottomFlags, (int)Flag.Thin);
            V moves = falls & GreaterThan(topVy, V.Zero) & ~GreaterThan(roll, topVy)
                & (bottomThin | HasBit(topFlags, (int)Flag.Heavy) | HasBit(noise, 1 << 4));
            V sinks = moves & ~bottomThin;

            // Rise, follow whatever rises above, or bump against it and perhaps pass the shock on
            V rising = ~falls & LessThan(bottomVy, V.Zero);
            V trails = rising & LessThan(topVy, N(-1));
            V bumps = rising & ~trails & ~topEmpty;
            V rises = rising & topEmpty & ~GreaterThan(roll, -bottomVy);
            V spreads = bumps & HasBit(bottomFlags, (int)Flag.Gas) & IsZero(bottomVx);
            V shocks = bumps & topIsDense & HasBit(bottomFlags, Dense) & LessThan(bottomVy, N(1 - ShockSpeed));

            // Land
            V meets = ~falls & topMovable & ~LessThan(topVy, V.Zero) & ~shocks;
            V follows = meets & GreaterThan(bottomVy, N(1));
            V lands = meets & ~follows;
            V impacts = lands & topIsDense & GreaterThan(topVy, N(2));
            V rests = lands & topIsDense & ~impacts;

            V scatter = ConditionalSelect(shocks, N(ShockScatter), ConditionalSelect(topIsPowder, topVy >> 2, topVy >> 1));
            V scattered = Min(Max(topVx + ConditionalSelect(sign, scatter, -scatter), N(-15)), N(15));
            V splashes = impacts & topIsLiquid & GreaterThan(topVy, N(7)) & IsZero(noise & N(7 << 9));
            V loosens = impacts & topIsPowder & GreaterThan(topVy, N(5)) & Same(bottomElement, topElement);

            V damped = sinks | rests & topIsPowder & HasBit(noise, 1 << 6);
            V newTopVx = ConditionalSelect(impacts | shocks, scattered, ConditionalSelect(damped, Approach(topVx, V.Zero), topVx));
            V settles = rests & IsZero(newTopVx) & IsZero(noise & N(3 << 7)) & ~Same(topElement, N(ElementId.Salt));

            V newTopVy = ConditionalSelect(sinks, Min(topVy, Lookup(SinkSpeeds, topIds)), topVy);
            newTopVy = ConditionalSelect(follows, Min(topVy, bottomVy), newTopVy);
            newTopVy = AndNot(newTopVy, lands);
            newTopVy = ConditionalSelect(splashes, -(topVy >> 1), newTopVy);
            newTopVy = ConditionalSelect(shocks, bottomVy - LosesShock(noise), newTopVy);

            V newBottomVx = ConditionalSelect(spreads, ConditionalSelect(sign, N(3), N(-3)), bottomVx);
            V newBottomVy = ConditionalSelect(sinks, -(topVy >> 2), AndNot(bottomVy, bumps));
            newBottomVy = ConditionalSelect(trails, Max(topVy, bottomVy), newBottomVy);

            if (impacts != V.Zero)
            {
                V limit = Lookup(IgnitionImpacts, topIds);
                V ignites = impacts & ~IsZero(limit) & ~LessThan(topVy, limit);
                topHeat = ConditionalSelect(ignites, N(FlameHeat), topHeat);
                hasHeat |= ignites != V.Zero;
            }

            topSettled = AndNot(topSettled, falls | shocks) | settles;
            bottomSettled = AndNot(bottomSettled, sinks | loosens);
            top = Rebuild(top, newTopVx, newTopVy) | topSettled & N(PackedCell.Settled);
            bottom = Rebuild(bottom, newBottomVx, newBottomVy) | bottomSettled & N(PackedCell.Settled);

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
    /// The readable solver's ContactRules. Rare, so not worth inlining. The settled marks of the cells must be
    /// cleared already. Returns the lanes where both cells must lose theirs for good.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static V TouchVertically(
        ref V top, ref V bottom, ref V topHeat, ref V bottomHeat, V topFlags, V bottomFlags, V noise)
    {
        V topElement = Elements(top), bottomElement = Elements(bottom);
        V inWater = IsZero(noise & N(15 << 10)), inIce = IsZero(noise & N(63 << 10));
        V bottomDissolves = Same(bottomElement, N(ElementId.Water)) & inWater | Same(bottomElement, N(ElementId.Ice)) & inIce;
        V topDissolves = Same(topElement, N(ElementId.Water)) & inWater | Same(topElement, N(ElementId.Ice)) & inIce;
        V dissolves = Same(topElement, N(ElementId.Salt)) & bottomDissolves | Same(bottomElement, N(ElementId.Salt)) & topDissolves;
        V brine = N(ElementId.Brine), others = N(~PackedCell.ElementMask);
        top = ConditionalSelect(dissolves, top & others | brine, top);
        bottom = ConditionalSelect(dissolves, bottom & others | brine, bottom);

        V topBlasts = Same(topElement, N(ElementId.Blast)), bottomBlasts = Same(bottomElement, N(ElementId.Blast));
        SetOff(topElement, bottomElement, topBlasts, bottomBlasts, ref topHeat, ref bottomHeat);

        Ids topIds = new(topElement), bottomIds = new(bottomElement);
        V topVy = Vy(top), bottomVy = Vy(bottom);
        V bottomBreaks = Hits(topBlasts, topIds, topVy) & Breaks(bottomIds, noise);
        V topBreaks = Hits(bottomBlasts, bottomIds, -bottomVy) & Breaks(topIds, noise);
        top = ConditionalSelect(topBreaks, WithVy(top & others | Lookup(BreaksInto, topIds), bottomVy + V.One), top);
        bottom = ConditionalSelect(bottomBreaks, WithVy(bottom & others | Lookup(BreaksInto, bottomIds), topVy - V.One), bottom);
        top = ConditionalSelect(bottomBreaks, WithVy(top, V.Zero), top);
        bottom = ConditionalSelect(topBreaks, WithVy(bottom, V.Zero), bottom);

        V pushesUp = bottomBlasts & ~topBlasts & (HasBit(topFlags, Movable) | topBreaks);
        V pushesDown = topBlasts & ~bottomBlasts & (HasBit(bottomFlags, Movable) | bottomBreaks);
        top = ConditionalSelect(pushesUp, WithVy(top, N(-Cell.MaxSpeed)), top);
        bottom = ConditionalSelect(pushesDown, WithVy(bottom, N(Cell.MaxSpeed)), bottom);
        return dissolves | pushesUp | pushesDown;
    }

    /// <summary>Lanes that can break what they touch: blast always, debris if it is thrown that way.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static V Hits(V blasts, in Ids ids, V speedTowards) =>
        blasts | ~IsZero(Lookup(Debris, ids)) & GreaterThan(speedTowards, N(ShockSpeed - 1));

    /// <summary>Lanes with something that breaks if it is hit now.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static V Breaks(in Ids ids, V noise) => ~IsZero(noise >>> 6 & Lookup(Fragilities, ids));

    /// <summary>
    /// The sideways part of ContactRules, except for <see cref="SetOff"/>. Rare, so not worth inlining.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void TouchHorizontally(ref V left, ref V right, V leftBlasts, V rightBlasts, V noise)
    {
        V others = N(~PackedCell.ElementMask);
        Ids leftIds = new(Elements(left)), rightIds = new(Elements(right));
        V leftVx = Vx(left), rightVx = Vx(right);
        V rightBreaks = Hits(leftBlasts, leftIds, leftVx) & Breaks(rightIds, noise);
        V leftBreaks = Hits(rightBlasts, rightIds, -rightVx) & Breaks(leftIds, noise);
        left = ConditionalSelect(leftBreaks, WithVx(left & others | Lookup(BreaksInto, leftIds), rightVx + V.One), left);
        right = ConditionalSelect(rightBreaks, WithVx(right & others | Lookup(BreaksInto, rightIds), leftVx - V.One), right);
        left = ConditionalSelect(rightBreaks, WithVx(left, V.Zero), left);
        right = ConditionalSelect(leftBreaks, WithVx(right, V.Zero), right);

        V pushesRight = leftBlasts & ~rightBlasts & (HasBit(Lookup(Flags, rightIds), Movable) | rightBreaks);
        V pushesLeft = rightBlasts & ~leftBlasts & (HasBit(Lookup(Flags, leftIds), Movable) | leftBreaks);
        right = ConditionalSelect(pushesRight, WithVx(Unsettle(right, V.AllBitsSet), N(Cell.MaxSpeed)), right);
        left = ConditionalSelect(pushesLeft, WithVx(Unsettle(left, V.AllBitsSet), N(-Cell.MaxSpeed)), left);
    }

    /// <summary>Explosives next to a blast become hot enough to explode.</summary>
    private static void SetOff(V elementA, V elementB, V aBlasts, V bBlasts, ref V heatA, ref V heatB)
    {
        V blast = N(ElementId.Blast), max = N(Heat.Max);
        heatA = ConditionalSelect(bBlasts & Same(Lookup(HotBecomes, new Ids(elementA)), blast), max, heatA);
        heatB = ConditionalSelect(aBlasts & Same(Lookup(HotBecomes, new Ids(elementB)), blast), max, heatB);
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
        var ids = new Ids(Elements(self));
        V rank = Lookup(Ranks, ids);

        // Vy is the topmost field, so its sign is the sign of the lane. Settled cells have the lowest values of all.
        V isRising = LessThan(self, V.Zero) & ~LessThan(self, N(PackedCell.Settled + (1 << PackedCell.VyShift)));
        return HasBit(Lookup(Flags, ids), Dense)
            & ~isRising
            & ~LessThan(Lookup(Ranks, new Ids(Elements(below))), rank)
            & LessThan(Lookup(Ranks, new Ids(Elements(target))), rank);
    }

    /// <summary>Returns the lanes where something moved or could have moved.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static V SlideOrSqueeze(
        ref V self, ref V below, V beside, ref V target, V candidates, V direction, V noise, out V slides)
    {
        V element = Elements(self);
        var ids = new Ids(element);
        V flags = Lookup(Flags, ids);
        V isLiquid = HasBit(flags, (int)Flag.Liquid);
        V open = candidates & LessThan(Lookup(Ranks, new Ids(Elements(beside))), Lookup(Ranks, ids));
        V squeezes = candidates & ~open & isLiquid & Same(Elements(below), element);

        V chance = ConditionalSelect(IsSettled(self), IsZero(noise & N(15)), HasBit(noise, 3));
        V targetThin = HasBit(Lookup(Flags, new Ids(Elements(target))), (int)Flag.Thin);
        slides = open & (isLiquid | chance & (targetThin | HasBit(flags, (int)Flag.Heavy) | HasBit(noise, 1 << 6)));

        V all = V.AllBitsSet;
        V slideSpeed = Lookup(SlideSpeeds, ids);
        V speed = WithSign(Max(Abs(Vx(self)), slideSpeed), direction);
        V moved = WithVx(Unsettle(self, all), speed);
        V displaced = Unsettle(target, all);
        V squeezed = WithVx(Unsettle(below, all), WithSign(slideSpeed, direction));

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
            V first = Load(row.Cells + x), second = Load(row.Cells + x + Lanes.Count);
            bool hasMotion = ((first | second) & N(PackedCell.VxMask)) != V.Zero;
            bool hasBlast = (Same(Elements(first), N(ElementId.Blast)) | Same(Elements(second), N(ElementId.Blast))) != V.Zero;
            if (!hasHeat && !hasMotion && !hasBlast) continue;

            var (left, right) = SplitPairs(row.Cells + x);
            V leftElement = Elements(left), rightElement = Elements(right);
            Ids leftIds = new(leftElement), rightIds = new(rightElement);
            V leftBlasts = Same(leftElement, N(ElementId.Blast)), rightBlasts = Same(rightElement, N(ElementId.Blast));

            V swap = V.Zero;
            if (hasMotion || hasBlast)
            {
                V noise = NoiseAt(rowSeed, Create((short)x) + PairColumns);
                if (hasBlast || (Lookup(Debris, leftIds) | Lookup(Debris, rightIds)) != V.Zero)
                {
                    TouchHorizontally(ref left, ref right, leftBlasts, rightBlasts, noise);
                    V leftNow = Elements(left), rightNow = Elements(right);
                    swap = MoveSideways(ref left, ref right, leftNow, rightNow, new Ids(leftNow), new Ids(rightNow), noise);
                }
                else swap = MoveSideways(ref left, ref right, leftElement, rightElement, leftIds, rightIds, noise);
                JoinPairs(ConditionalSelect(swap, right, left), ConditionalSelect(swap, left, right), row.Cells + x);
            }
            if (hasHeat || hasBlast)
            {
                var (leftHeat, rightHeat) = SplitPairs(row.Heat + x);
                ExchangeHeat(ref leftHeat, ref rightHeat, leftIds, rightIds);
                if (hasBlast) SetOff(leftElement, rightElement, leftBlasts, rightBlasts, ref leftHeat, ref rightHeat);
                JoinPairs(ConditionalSelect(swap, rightHeat, leftHeat), ConditionalSelect(swap, leftHeat, rightHeat), row.Heat + x);
            }
        }
    }

    /// <summary>Updates speeds and returns the pairs that must trade places.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static V MoveSideways(
        ref V left, ref V right, V leftElement, V rightElement, in Ids leftIds, in Ids rightIds, V noise)
    {
        V roll = noise & N(15);
        V leftFlags = Lookup(Flags, leftIds), rightFlags = Lookup(Flags, rightIds);
        V leftRank = Lookup(Ranks, leftIds), rightRank = Lookup(Ranks, rightIds);
        V leftVx = Vx(left), rightVx = Vx(right);
        V leftFluid = HasBit(leftFlags, Fluid), rightFluid = HasBit(rightFlags, Fluid);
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

        // Fast and dense: the shock goes on into the obstacle
        V bothDense = HasBit(leftFlags, Dense) & HasBit(rightFlags, Dense);
        V shocksRight = leftBlocked & bothDense & GreaterThan(leftVx, N(ShockSpeed - 1));
        V shocksLeft = rightBlocked & bothDense & LessThan(rightVx, N(1 - ShockSpeed));
        V loss = LosesShock(noise);
        newLeftVx = AndNot(newLeftVx, shocksRight);
        newRightVx = AndNot(newRightVx, shocksLeft);
        newRightVx = ConditionalSelect(shocksRight, Max(rightVx, leftVx + loss), newRightVx);
        newLeftVx = ConditionalSelect(shocksLeft, Min(leftVx, rightVx - loss), newLeftVx);

        left = WithVx(Unsettle(left, rightWades | loosensLeft | shocksLeft | sameFluid & ~IsZero(newLeftVx)), newLeftVx);
        right = WithVx(Unsettle(right, leftWades | loosensRight | shocksRight | sameFluid & ~IsZero(newRightVx)), newRightVx);
        return leftMoves | rightMoves;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ExchangeHeat(ref V a, ref V b, in Ids idsA, in Ids idsB)
    {
        V difference = a - b;
        V conductivity = Min(Lookup(Conductivities, idsA), Lookup(Conductivities, idsB));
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
    private static V WithVy(V cell, V vy) => cell & N(~PackedCell.VyMask) | vy << PackedCell.VyShift;

    /// <summary>-1 where a shock loses one step of speed on its way, otherwise 0.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static V LosesShock(V noise) => IsZero(noise & N(7 << 10));
}

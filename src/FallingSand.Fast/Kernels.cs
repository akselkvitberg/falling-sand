using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using FallingSand.Core;
using static System.Runtime.Intrinsics.Vector256;
using static FallingSand.Fast.Lanes;
using Flag = FallingSand.Fast.Traits.Flag;
using V = System.Runtime.Intrinsics.Vector256<short>;

namespace FallingSand.Fast;

/// <summary>One row of the world: packed cells, and the heat of each. See <see cref="PackedCell"/>.</summary>
internal readonly unsafe struct Row(short* cells, short* heat)
{
    public readonly short* Cells = cells, Heat = heat;
}

/// <summary>
/// The rules, 16 pairs at a time. Each method mirrors the readable solver's MotionRules and HeatRules;
/// conditions become masks (all ones for true) and assignments become selects.
/// Every kernel processes one row, or pair of rows, over a range of whole chunks.
/// </summary>
internal static unsafe partial class Kernels
{
    public const int ChunkSize = 64;

    /// <summary>Same as in the readable solver's MotionRules.</summary>
    private const int ShockSpeed = Material.ShockSpeed, ShockScatter = 2;

    private static readonly Table Ranks = new(Traits.Rank), Flags = new(Traits.Flags), Unstable = new(Traits.Unstable);
    private static readonly Table TerminalSpeeds = new(Traits.TerminalSpeed), DragRarities = new(Traits.DragRarity);
    private static readonly Table SinkSpeeds = new(Traits.SinkSpeed), SlideSpeeds = new(Traits.SlideSpeed);
    private static readonly Table Conductivities = new(Traits.Conductivity), BurnHeats = new(Traits.BurnHeat);
    private static readonly Table IgnitionImpacts = new(Traits.IgnitionImpact);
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
                anyActive |= AreNarrow(Load(row.Heat + x))
                    ? ForcesStep<Ids>(row, x, rowSeed, windX, windY)
                    : WideForces(row, x, rowSeed, windX, windY);
            }
            if (anyActive != V.Zero) activity[chunk] = 1;
        }
    }

    // The rare steps with high ids are methods of their own, because the JIT compiler stops inlining when a method gets too much.

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static V WideForces(Row row, int x, uint rowSeed, short* windX, short* windY) => ForcesStep<WideIds>(row, x, rowSeed, windX, windY);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void WideVertical(Row topRow, Row bottomRow, int x, uint rowSeed) => VerticalStep<WideIds>(topRow, bottomRow, x, rowSeed, isTouched: false);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void WideDiagonal(Row topRow, Row bottomRow, int x, uint rowSeed, byte* activity) =>
        DiagonalStep<WideIds>(topRow, bottomRow, x, rowSeed, activity);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void WideHorizontal(Row row, int x, uint rowSeed) =>
        HorizontalStep<WideIds>(row, x, rowSeed, hasHeat: true, hasMotion: true, touches: false);

    /// <summary>Returns the lanes that keep the chunk awake.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static V ForcesStep<T>(Row row, int x, uint rowSeed, short* windX, short* windY) where T : struct, IIds<T>
    {
        V cell = Load(row.Cells + x), heat = Load(row.Heat + x), warmth = T.WarmthOf(heat);
        T ids = T.For(T.ElementsOf(cell, heat));
        V flags = Lookup(Flags, ids);
        V active = HasBit(flags, Movable) & ~IsSettled(cell);
        V mayChange = warmth | Lookup(Unstable, ids);
        V charged = AndNot(HasBit(cell, PackedCell.VxMask), HasBit(flags, Movable));
        V busy = active | mayChange | charged;
        if (busy == V.Zero) return busy;

        V noise = NoiseAt(rowSeed, Create((short)x) + V.Indices);

        if (warmth != V.Zero)
        {
            V loss = Avx2.MultiplyHigh(Abs(warmth), Lookup(HeatLossLow, HeatLossHigh, ids));
            loss = loss + (noise >>> 13 & V.One) & N(~1);
            loss += IsZero(noise & N(15 << 9)) & N(2);
            heat -= WithSign(loss, warmth);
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
            // Only where something moves: clones keep a number in Vx that the limits would change.
            cell = ConditionalSelect(active, Rebuild(cell, Min(Max(vx, N(-15)), N(15)), vy), cell);
        }

        if (charged != V.Zero) FadeCharge(ref cell, ref heat, ids, charged);
        if ((mayChange | charged) != V.Zero) ChangePhase(ref cell, ref heat, ids, noise);

        cell.Store(row.Cells + x);
        heat.Store(row.Heat + x);
        return busy;
    }

    private static void ChangePhase<T>(ref V cell, ref V heat, in T ids, V noise) where T : struct, IIds<T>
    {
        V hot = ~LessThan(heat, Lookup(HotLimitLow, HotLimitHigh, ids));
        V cold = ~hot & ~GreaterThan(T.WarmthOf(heat), Lookup(ColdLimitLow, ColdLimitHigh, ids));
        if ((hot | cold) == V.Zero) return;

        V burnHeat = Lookup(BurnHeats, ids);
        V burns = hot & LessThan(heat, N(FlameHeat)) & ~IsZero(burnHeat);
        heat = ConditionalSelect(burns, Min(heat + burnHeat, N(FlameHeat) | HighBit(heat)), heat);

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
        newHeat = ConditionalSelect(Same(newHeat, N(Traits.KeepHeat)), Warmth(heat), newHeat);
        heat = ConditionalSelect(changes, newHeat | becomes >>> PackedCell.ElementBits, heat);

        V keepsSpeed = HasBit(Lookup(Flags, ids) & Lookup(Flags, new WideIds(becomes)), Movable);
        V kept = awake & (N(1 << PackedCell.ShadeShift) | keepsSpeed & N(PackedCell.VxMask | PackedCell.VyMask));
        cell = ConditionalSelect(changes, kept | becomes & N(PackedCell.ElementMask), cell);
    }

    /// <summary>Heat exchange between rows, then contact effects, falling, sinking, rising and landing.</summary>
    public static void Vertical(Row topRow, Row bottomRow, int firstChunk, int lastChunk, uint rowSeed)
    {
        for (int x = firstChunk * ChunkSize; x < lastChunk * ChunkSize; x += Lanes.Count)
        {
            if (AreNarrow(Load(topRow.Heat + x) | Load(bottomRow.Heat + x))) VerticalStep<Ids>(topRow, bottomRow, x, rowSeed, isTouched: false);
            else WideVertical(topRow, bottomRow, x, rowSeed);
        }
    }

    /// <param name="isTouched">True if heat and contact effects are done, and only motion is left.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void VerticalStep<T>(Row topRow, Row bottomRow, int x, uint rowSeed, bool isTouched) where T : struct, IIds<T>
    {
        V top = Load(topRow.Cells + x), bottom = Load(bottomRow.Cells + x);
        V topHeat = Load(topRow.Heat + x), bottomHeat = Load(bottomRow.Heat + x);
        V topElement = T.ElementsOf(top, topHeat), bottomElement = T.ElementsOf(bottom, bottomHeat);
        T topIds = T.For(topElement), bottomIds = T.For(bottomElement);
        V topFlags = Lookup(Flags, topIds), bottomFlags = Lookup(Flags, bottomIds);
        V topRank = Lookup(Ranks, topIds), bottomRank = Lookup(Ranks, bottomIds);
        V topMovable = HasBit(topFlags, Movable);
        V falls = topMovable & LessThan(bottomRank, topRank);
        // Dust is too common to be reactive, as that would send every vector with some of it through all the contact rules.
        V soaks = Same(topElement ^ bottomElement, N(ElementId.Dust ^ ElementId.Water)) & Same(topElement | bottomElement, N(ElementId.Dust | ElementId.Water));
        bool touches = !isTouched && (HasBit(topFlags | bottomFlags, (int)Flag.Reactive) | soaks) != V.Zero;
        V topSettled = IsSettled(top), bottomSettled = IsSettled(bottom);

        bool hasHeat = (topHeat | bottomHeat) != V.Zero;
        bool hasMotion = (falls | topMovable & ~topSettled | HasBit(bottomFlags, Movable) & ~bottomSettled) != V.Zero;
        if (!hasHeat && !hasMotion && !touches) return;

        V noise = NoiseAt(rowSeed, Create((short)x) + V.Indices);
        V topEmpty = IsZero(topElement);
        if (hasHeat && !isTouched)
        {
            ExchangeHeat(ref topHeat, ref bottomHeat, topIds, bottomIds, topEmpty, IsZero(bottomElement));
            V convects = topEmpty & IsZero(bottomElement) & HasBit(noise, 1 << 13)
                & GreaterThan(bottomHeat - topHeat, N(2 * Heat.UnitsPerDegree));
            (topHeat, bottomHeat) = (ConditionalSelect(convects, bottomHeat, topHeat), ConditionalSelect(convects, topHeat, bottomHeat));
        }
        if (touches)
        {
            TouchVertically(topRow, bottomRow, x, rowSeed, top, bottom, topHeat, bottomHeat, noise);
            return;
        }
        if (!hasMotion)
        {
            topHeat.Store(topRow.Heat + x);
            bottomHeat.Store(bottomRow.Heat + x);
            return;
        }

        top ^= topSettled & N(PackedCell.Settled);
        bottom ^= bottomSettled & N(PackedCell.Settled);
        V roll = noise & N(15);
        V topVx = Vx(top), topVy = Vy(top), bottomVx = Vx(bottom), bottomVy = Vy(bottom);
        V topIsPowder = HasBit(topFlags, (int)Flag.Powder), topIsLiquid = HasBit(topFlags, (int)Flag.Liquid);
        V topIsDense = topIsPowder | topIsLiquid;
        V sign = HasBit(noise, 1 << 5);

        // Lose support, above something that gives way or falls itself
        V losesSupport = topIsDense & ~HasBit(topFlags, (int)Flag.Light) & ~LessThan(topVy, V.Zero)
            & (falls | GreaterThan(bottomVy, N(Material.FallingSpeed - 1)) & (topSettled | ~topIsLiquid));
        topVy = ConditionalSelect(losesSupport, Max(topVy, N(Material.FallingSpeed)), topVy);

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
        V follows = meets & GreaterThan(bottomVy, N(Material.FallingSpeed - 1));
        V lands = meets & ~follows;
        V impacts = lands & topIsDense & GreaterThan(topVy, N(2));
        V rests = lands & topIsDense & ~impacts;

        V scatter = ConditionalSelect(shocks, N(ShockScatter), ConditionalSelect(topIsPowder, topVy >> 2, topVy >> 1));
        V scattered = Min(Max(topVx + ConditionalSelect(sign, scatter, -scatter), N(-15)), N(15));
        V splashes = impacts & topIsLiquid & GreaterThan(topVy, N(7)) & IsZero(noise & N(7 << 9));
        V loosens = impacts & topIsPowder & GreaterThan(topVy, N(5)) & Same(bottomElement, topElement);

        V damped = sinks | rests & topIsPowder & HasBit(noise, 1 << 6);
        V newTopVx = ConditionalSelect(impacts | shocks, scattered, ConditionalSelect(damped, Approach(topVx, V.Zero), topVx));
        V settles = rests & IsZero(newTopVx) & IsZero(noise & N(3 << 7));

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
            topHeat = ConditionalSelect(ignites, N(FlameHeat) | HighBit(topHeat), topHeat);
            hasHeat |= ignites != V.Zero;
        }

        topSettled = AndNot(topSettled, falls | shocks | losesSupport) | settles;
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

    /// <summary>Contact effects, and then motion with whatever the cells have become.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void TouchVertically(Row topRow, Row bottomRow, int x, uint rowSeed, V top, V bottom, V topHeat, V bottomHeat, V noise)
    {
        Touch(ref top, ref bottom, ref topHeat, ref bottomHeat, noise, isVertical: true);
        top.Store(topRow.Cells + x);
        bottom.Store(bottomRow.Cells + x);
        topHeat.Store(topRow.Heat + x);
        bottomHeat.Store(bottomRow.Heat + x);
        VerticalStep<WideIds>(topRow, bottomRow, x, rowSeed, isTouched: true);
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
        V heat = Load(topRow.Heat + x) | Load(topRow.Heat + x + Lanes.Count) | Load(bottomRow.Heat + x) | Load(bottomRow.Heat + x + Lanes.Count);
        if (AreNarrow(heat)) DiagonalStep<Ids>(topRow, bottomRow, x, rowSeed, activity);
        else WideDiagonal(topRow, bottomRow, x, rowSeed, activity);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void DiagonalStep<T>(Row topRow, Row bottomRow, int x, uint rowSeed, byte* activity) where T : struct, IIds<T>
    {
        var (topLeft, topRight) = SplitPairs(topRow.Cells + x);
        var (bottomLeft, bottomRight) = SplitPairs(bottomRow.Cells + x);

        V topLeftHeat = V.Zero, topRightHeat = V.Zero, bottomLeftHeat = V.Zero, bottomRightHeat = V.Zero;
        if (T.IsWide)
        {
            (topLeftHeat, topRightHeat) = SplitPairs(topRow.Heat + x);
            (bottomLeftHeat, bottomRightHeat) = SplitPairs(bottomRow.Heat + x);
        }
        V topLeftElement = T.ElementsOf(topLeft, topLeftHeat), topRightElement = T.ElementsOf(topRight, topRightHeat);
        V bottomLeftElement = T.ElementsOf(bottomLeft, bottomLeftHeat), bottomRightElement = T.ElementsOf(bottomRight, bottomRightHeat);
        T topLeftIds = T.For(topLeftElement), topRightIds = T.For(topRightElement);
        T bottomLeftIds = T.For(bottomLeftElement), bottomRightIds = T.For(bottomRightElement);

        V right = CanLeaveColumn(topLeft, bottomLeft, topLeftIds, bottomLeftIds, bottomRightIds);
        V left = CanLeaveColumn(topRight, bottomRight, topRightIds, bottomRightIds, bottomLeftIds);
        if ((right | left) == V.Zero) return;

        V noise = NoiseAt(rowSeed, Create((short)x) + PairColumns);
        // No lane has both, so the elements from the start are still right for the second call.
        V changes = SlideOrSqueeze(ref topLeft, ref bottomLeft, ref bottomRight, topLeftIds, topRightIds, bottomRightIds,
                        Same(topLeftElement, bottomLeftElement), right, N(1), noise, out V slidesRight)
                  | SlideOrSqueeze(ref topRight, ref bottomRight, ref bottomLeft, topRightIds, topLeftIds, bottomLeftIds,
                        Same(topRightElement, bottomRightElement), left, N(-1), noise, out V slidesLeft);
        if (changes == V.Zero) return;

        *activity = 1;
        JoinPairs(topLeft, topRight, topRow.Cells + x);
        JoinPairs(bottomLeft, bottomRight, bottomRow.Cells + x);
        if ((slidesRight | slidesLeft) == V.Zero) return;

        if (!T.IsWide)
        {
            (topLeftHeat, topRightHeat) = SplitPairs(topRow.Heat + x);
            (bottomLeftHeat, bottomRightHeat) = SplitPairs(bottomRow.Heat + x);
        }
        JoinPairs(
            ConditionalSelect(slidesRight, bottomRightHeat, topLeftHeat),
            ConditionalSelect(slidesLeft, bottomLeftHeat, topRightHeat), topRow.Heat + x);
        JoinPairs(
            ConditionalSelect(slidesLeft, topRightHeat, bottomLeftHeat),
            ConditionalSelect(slidesRight, topLeftHeat, bottomRightHeat), bottomRow.Heat + x);
    }

    /// <summary>A powder or liquid that is supported from below, not moving up, and heavier than the cell diagonally below.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static V CanLeaveColumn<T>(V self, V belowCell, in T ids, in T below, in T target) where T : struct, IIds<T>
    {
        V rank = Lookup(Ranks, ids);

        // Vy is the topmost field, so its sign is the sign of the lane. Settled cells have the lowest values of all.
        V isRising = LessThan(self, V.Zero) & ~LessThan(self, N(PackedCell.Settled + (1 << PackedCell.VyShift)));
        V atRest = N((1 << PackedCell.VyShift) - 1);
        V fallTogether = GreaterThan(self, atRest) & GreaterThan(belowCell, atRest);
        return HasBit(Lookup(Flags, ids), Dense)
            & ~isRising
            & ~fallTogether
            & ~LessThan(Lookup(Ranks, below), rank)
            & LessThan(Lookup(Ranks, target), rank);
    }

    /// <summary>Returns the lanes where something moved or could have moved.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static V SlideOrSqueeze<T>(
        ref V self, ref V below, ref V target, in T ids, in T besideIds, in T targetIds,
        V belowIsSame, V candidates, V direction, V noise, out V slides) where T : struct, IIds<T>
    {
        V flags = Lookup(Flags, ids);
        V isLiquid = HasBit(flags, (int)Flag.Liquid);
        V open = candidates & LessThan(Lookup(Ranks, besideIds), Lookup(Ranks, ids));
        V squeezes = candidates & ~open & isLiquid & belowIsSame;

        V chance = ConditionalSelect(IsSettled(self), IsZero(noise & N(15)), HasBit(noise, 3));
        V targetThin = HasBit(Lookup(Flags, targetIds), (int)Flag.Thin);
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
            V anyHeat = Load(row.Heat + x) | Load(row.Heat + x + Lanes.Count);
            if (!AreNarrow(anyHeat))
            {
                WideHorizontal(row, x, rowSeed);
                continue;
            }
            bool hasHeat = anyHeat != V.Zero;
            V first = Load(row.Cells + x), second = Load(row.Cells + x + Lanes.Count);
            bool hasMotion = ((first | second) & N(PackedCell.VxMask)) != V.Zero;
            V initiators = GreaterThan(Max(Ids.ElementsOf(first, V.Zero), Ids.ElementsOf(second, V.Zero)), N(ElementId.FirstInitiator - 1));
            bool touches = initiators != V.Zero;
            if (hasHeat || hasMotion || touches) HorizontalStep<Ids>(row, x, rowSeed, hasHeat, hasMotion, touches);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void HorizontalStep<T>(Row row, int x, uint rowSeed, bool hasHeat, bool hasMotion, bool touches) where T : struct, IIds<T>
    {
        var (left, right) = SplitPairs(row.Cells + x);
        V leftHeat = V.Zero, rightHeat = V.Zero;
        if (hasHeat) (leftHeat, rightHeat) = SplitPairs(row.Heat + x);
        V leftElement = T.ElementsOf(left, leftHeat), rightElement = T.ElementsOf(right, rightHeat);
        T leftIds = T.For(leftElement), rightIds = T.For(rightElement);
        V leftFlags = Lookup(Flags, leftIds), rightFlags = Lookup(Flags, rightIds);
        touches |= hasMotion && HasBit(leftFlags | rightFlags, (int)Flag.Reactive) != V.Zero;

        if (hasHeat) ExchangeHeat(ref leftHeat, ref rightHeat, leftIds, rightIds, IsZero(leftElement), IsZero(rightElement));

        V swap = V.Zero;
        if (hasMotion || touches)
        {
            V noise = NoiseAt(rowSeed, Create((short)x) + PairColumns);
            if (touches)
            {
                TouchSideways(row, x, left, right, leftHeat, rightHeat, noise);
                return;
            }
            swap = MoveSideways(ref left, ref right, leftElement, rightElement, leftIds, rightIds, leftFlags, rightFlags, noise);
            JoinPairs(ConditionalSelect(swap, right, left), ConditionalSelect(swap, left, right), row.Cells + x);
        }
        if (hasHeat)
            JoinPairs(ConditionalSelect(swap, rightHeat, leftHeat), ConditionalSelect(swap, leftHeat, rightHeat), row.Heat + x);
    }

    /// <summary>Contact effects, and then motion with whatever the cells have become.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void TouchSideways(Row row, int x, V left, V right, V leftHeat, V rightHeat, V noise)
    {
        Touch(ref left, ref right, ref leftHeat, ref rightHeat, noise, isVertical: false);
        V leftElement = Elements(left, leftHeat), rightElement = Elements(right, rightHeat);
        WideIds leftIds = new(leftElement), rightIds = new(rightElement);
        V swap = MoveSideways(ref left, ref right, leftElement, rightElement, leftIds, rightIds, Lookup(Flags, leftIds), Lookup(Flags, rightIds), noise);
        JoinPairs(ConditionalSelect(swap, right, left), ConditionalSelect(swap, left, right), row.Cells + x);
        JoinPairs(ConditionalSelect(swap, rightHeat, leftHeat), ConditionalSelect(swap, leftHeat, rightHeat), row.Heat + x);
    }

    /// <summary>Updates speeds and returns the pairs that must trade places.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static V MoveSideways<T>(
        ref V left, ref V right, V leftElement, V rightElement, in T leftIds, in T rightIds, V leftFlags, V rightFlags, V noise) where T : struct, IIds<T>
    {
        V roll = noise & N(15);
        V leftRank = Lookup(Ranks, leftIds), rightRank = Lookup(Ranks, rightIds);
        V leftVx = Vx(left), rightVx = Vx(right);
        V leftFluid = HasBit(leftFlags, Fluid), rightFluid = HasBit(rightFlags, Fluid);
        V same = Same(leftElement, rightElement);
        V sameFluid = same & leftFluid, samePowder = same & HasBit(leftFlags, (int)Flag.Powder);

        V leftPushes = ~sameFluid & HasBit(leftFlags, Movable) & GreaterThan(leftVx, V.Zero);
        V rightPushes = ~sameFluid & HasBit(rightFlags, Movable) & LessThan(rightVx, V.Zero);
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
    private static void ExchangeHeat<T>(ref V a, ref V b, in T idsA, in T idsB, V aEmpty, V bEmpty) where T : struct, IIds<T>
    {
        // Every flow is even, so the lowest bits stay as they are.
        V difference = T.WarmthOf(a) - T.WarmthOf(b);
        V conductivity = Min(Lookup(Conductivities, idsA), Lookup(Conductivities, idsB));
        V flow = Warmth(Avx2.MultiplyHigh(Abs(difference), conductivity << 8)), flowWithAir = Warmth(flow >> Heat.AirCapacityShift);
        a -= WithSign(ConditionalSelect(AndNot(bEmpty, aEmpty), flowWithAir, flow), difference);
        b += WithSign(ConditionalSelect(AndNot(aEmpty, bEmpty), flowWithAir, flow), difference);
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

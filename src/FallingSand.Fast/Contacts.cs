using System.Runtime.CompilerServices;
using FallingSand.Core;
using static System.Runtime.Intrinsics.Vector256;
using static FallingSand.Fast.Lanes;
using Flag = FallingSand.Fast.Traits.Flag;
using V = System.Runtime.Intrinsics.Vector256<short>;

namespace FallingSand.Fast;

/// <summary>
/// The readable solver's ContactRules. They run only for vectors that contain an element with
/// <see cref="Flag.Reactive"/>, so clarity matters more here than the last bit of speed.
/// </summary>
internal static unsafe partial class Kernels
{
    /// <summary>Same as in the readable solver's ContactRules.</summary>
    private const int GrowthCost = 4, DrinkSize = 8, MaxWater = 15, AcidHeat = 60 * Heat.UnitsPerDegree;

    private const int ShadeBit = 1 << PackedCell.ShadeShift;

    private static readonly Table BreaksInto = new(Traits.BreaksInto), Fragilities = new(Traits.Fragility), Debris = new(Traits.IsDebris);
    private static readonly Table AcidRarities = new(Traits.AcidRarity);
    private static readonly Table InitialHeatLow = LowTable(Traits.InitialHeat), InitialHeatHigh = HighTable(Traits.InitialHeat);
    private static readonly Table Conductors = new(Traits.IsConductor), Resistances = new(Traits.Resistance);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Touch(ref V topOrLeft, ref V bottomOrRight, ref V topOrLeftHeat, ref V bottomOrRightHeat, V noise, bool isVertical)
    {
        if (isVertical) Soak(ref topOrLeft, ref bottomOrRight, ref topOrLeftHeat, ref bottomOrRightHeat);
        Act(ref topOrLeft, ref bottomOrRight, ref topOrLeftHeat, ref bottomOrRightHeat, isVertical, 1, noise);
        Act(ref bottomOrRight, ref topOrLeft, ref bottomOrRightHeat, ref topOrLeftHeat, isVertical, -1, noise);
    }

    /// <summary>Dust and water become two cells of mud.</summary>
    private static void Soak(ref V top, ref V bottom, ref V topHeat, ref V bottomHeat)
    {
        V topElement = Elements(top, topHeat), bottomElement = Elements(bottom, bottomHeat);
        V soaks = Same(topElement, N(ElementId.Dust)) & Same(bottomElement, N(ElementId.Water))
            | Same(topElement, N(ElementId.Water)) & Same(bottomElement, N(ElementId.Dust));
        Become(ref top, ref topHeat, soaks, N(ElementId.Mud));
        Become(ref bottom, ref bottomHeat, soaks, N(ElementId.Mud));
    }

    /// <summary>
    /// What one cell of each pair does to the other. No element has two effects on the same neighbour, except iron,
    /// which passes on its spark before it rusts. The blocks can therefore all work with the elements from the start.
    /// </summary>
    private static void Act(ref V self, ref V other, ref V selfHeat, ref V otherHeat, bool isVertical, int direction, V noise)
    {
        V me = Elements(self, selfHeat), you = Elements(other, otherHeat);
        WideIds myIds = new(me), yourIds = new(you);
        if (HasBit(Lookup(Flags, myIds), (int)Flag.Reactive) == V.Zero) return;

        V becomes = Lookup(HotBecomes, yourIds);
        V isLit = Same(becomes, N(ElementId.Blast));

        V blasts = Same(me, N(ElementId.Blast)), debris = ~IsZero(Lookup(Debris, myIds));
        if ((blasts | debris) != V.Zero)
        {
            otherHeat = ConditionalSelect(blasts & isLit, N(Heat.Max) | HighBit(otherHeat), otherHeat);

            V awake = Unsettle(self, V.AllBitsSet);
            V speed = isVertical ? Vy(awake) : Vx(awake);
            V hits = blasts | debris & GreaterThan(direction > 0 ? speed : -speed, N(ShockSpeed - 1));
            V breaks = hits & ~IsZero(noise >>> 6 & Lookup(Fragilities, yourIds));
            Become(ref other, ref otherHeat, breaks, Lookup(BreaksInto, yourIds));
            other = ConditionalSelect(breaks, WithSpeed(other, speed - N(direction), isVertical), other);
            self = ConditionalSelect(breaks, WithSpeed(awake, V.Zero, isVertical), self);

            V throws = blasts & ~Same(you, N(ElementId.Blast)) & (HasBit(Lookup(Flags, yourIds), Movable) | breaks);
            V thrown = WithSpeed(Unsettle(other, V.AllBitsSet), N(direction * Cell.MaxSpeed), isVertical);
            other = ConditionalSelect(throws, thrown, other);
        }

        V salt = Same(me, N(ElementId.Salt));
        if (isVertical && salt != V.Zero)
        {
            V dissolves = salt & (Same(you, N(ElementId.Water)) & IsZero(noise & N(15 << 10))
                | Same(you, N(ElementId.Ice)) & IsZero(noise & N(63 << 10)));
            V brine = N(ElementId.Brine), rest = N(~PackedCell.ElementMask);
            self = ConditionalSelect(dissolves, Unsettle(self, V.AllBitsSet) & rest | brine, self);
            other = ConditionalSelect(dissolves, Unsettle(other, V.AllBitsSet) & rest | brine, other);
        }

        V isLive = Conducts(self, me, myIds) & GreaterThan(Vx(self), N(Charge.Spent));
        V sends = isLive | Same(me, N(ElementId.Battery));
        if (sends != V.Zero)
        {
            V takes = sends & Conducts(other, you, yourIds) & IsZero(other & N(PackedCell.VxMask))
                & ~(Same(me, N(ElementId.NSilicon)) & Same(you, N(ElementId.PSilicon)));
            other = ConditionalSelect(takes, WithVx(other, N(Charge.Full)), other);
            V ignites = isLive & (isLit | Same(becomes, N(ElementId.Fire))) & IsZero(noise & N(15 << 6));
            otherHeat = ConditionalSelect(ignites, Max(otherHeat, N(FlameHeat) | HighBit(otherHeat)), otherHeat);
        }

        V iron = Same(me, N(ElementId.Iron));
        if (iron != V.Zero)
        {
            V rusts = iron & (Same(you, N(ElementId.Water)) & IsZero(noise >>> 6)
                | (Same(you, N(ElementId.Brine)) | Same(you, N(ElementId.Salt))) & IsZero(noise & N(63 << 6)));
            Become(ref self, ref selfHeat, rusts, N(ElementId.Rust));
        }

        V acid = Same(me, N(ElementId.Acid));
        if (acid != V.Zero)
        {
            V rarity = Lookup(AcidRarities, yourIds);
            V eats = acid & ~IsZero(rarity) & IsZero(noise >>> 6 & rarity);
            Become(ref other, ref otherHeat, eats, V.Zero);
            selfHeat = ConditionalSelect(eats, Min(selfHeat + N(AcidHeat), N(Heat.Max)), selfHeat);
            Become(ref self, ref selfHeat, eats & IsZero(noise & N(7)), V.Zero);

            V thins = acid & (Same(you, N(ElementId.Water)) | Same(you, N(ElementId.Brine))) & IsZero(noise >>> 10);
            self = ConditionalSelect(thins, self & N(~PackedCell.ElementMask) | N(ElementId.Water), self);
        }

        V mixes = Same(me, N(ElementId.Cement)) & Same(you, N(ElementId.Water));
        Become(ref self, ref selfHeat, mixes, N(ElementId.WetConcrete));
        Become(ref other, ref otherHeat, mixes, N(ElementId.WetConcrete));
        V sets = Same(me, N(ElementId.WetConcrete)) & IsZero(Unsettle(self, V.AllBitsSet) & N(PackedCell.VyMask)) & IsZero(noise >>> 3);
        Become(ref self, ref selfHeat, sets, N(ElementId.Concrete));

        V swallows = Same(me, N(ElementId.Void)) & HasBit(Lookup(Flags, yourIds), Movable);
        other = ConditionalSelect(swallows, V.Zero, other);
        otherHeat = ConditionalSelect(swallows, V.Zero, otherHeat);

        V clone = Same(me, N(ElementId.Clone));
        if (clone != V.Zero) Copy(ref self, ref other, ref otherHeat, clone, you, yourIds, noise);

        V plant = Same(me, N(ElementId.Plant));
        if (plant != V.Zero) Live(ref self, ref other, ref otherHeat, plant, you, isVertical, direction, noise);
    }

    /// <summary>A fresh clone copies the first thing that moves into it, from then on into all empty space it touches.</summary>
    private static void Copy(ref V self, ref V other, ref V otherHeat, V clone, V you, in WideIds yourIds, V noise)
    {
        // The id is stored with its lower five bits as Vx and the sixth as the shade, which is bit 5 in a cell as well.
        V source = self >>> PackedCell.VxShift & N(PackedCell.ElementMask) | self & N(ShadeBit);
        V isFresh = IsZero(source);
        V learns = clone & isFresh & HasBit(Lookup(Flags, yourIds), Movable);
        V learned = N(ElementId.Clone & PackedCell.ElementMask) | (you & N(PackedCell.ElementMask)) << PackedCell.VxShift | you & N(ShadeBit);
        self = ConditionalSelect(learns, learned, self);

        V copies = clone & ~isFresh & IsZero(you) & IsZero(noise & N(15 << 6));
        V copy = noise >>> 15 << PackedCell.ShadeShift | source & N(PackedCell.ElementMask);
        V copyHeat = Lookup(InitialHeatLow, InitialHeatHigh, new WideIds(source)) | source >>> PackedCell.ElementBits;
        other = ConditionalSelect(copies, copy, other);
        otherHeat = ConditionalSelect(copies, copyHeat, otherHeat);
    }

    /// <summary>Plants drink from water and mud, pass water on to each other, mostly upward, and use it to grow into empty space.</summary>
    private static void Live(ref V self, ref V other, ref V otherHeat, V plant, V you, bool isVertical, int direction, V noise)
    {
        bool isUp = isVertical && direction < 0;
        V myWater = Vx(self), yourWater = Vx(other);

        V isMud = Same(you, N(ElementId.Mud));
        V drinks = plant & (isMud | Same(you, N(ElementId.Water))) & LessThan(myWater, N(DrinkSize)) & IsZero(noise & N(15 << 6));
        V gives = plant & Same(you, N(ElementId.Plant));
        if (isUp) gives &= GreaterThan(myWater, V.Zero) & LessThan(yourWater, N(MaxWater));
        else if (!isVertical) gives &= GreaterThan(myWater, yourWater + V.One);
        else gives = V.Zero;
        V grows = plant & IsZero(you) & GreaterThan(myWater, N(GrowthCost - 1)) & IsZero(noise & N((isUp ? 31 : 255) << 6));

        // Masks are -1, so adding one subtracts 1.
        self = ConditionalSelect(plant, WithVx(self, myWater + (drinks & N(DrinkSize)) + gives - (grows & N(GrowthCost))), self);
        other = ConditionalSelect(gives, WithVx(other, yourWater + V.One), other);
        Become(ref other, ref otherHeat, drinks, isMud & N(ElementId.Dust));
        V shoot = noise >>> 15 << PackedCell.ShadeShift | N(ElementId.Plant);
        other = ConditionalSelect(grows, shoot, other);
    }

    /// <summary>A spark fades and warms the metal it is in.</summary>
    private static void FadeCharge<T>(ref V cell, ref V heat, in T ids, V charged) where T : struct, IIds<T>
    {
        V fades = charged & ~IsZero(Lookup(Conductors, ids));
        V charge = Vx(cell);
        V warms = fades & GreaterThan(charge, N(Charge.Spent));
        heat = ConditionalSelect(warms, Min(heat + Lookup(Resistances, ids), N(Heat.Max) | HighBit(heat)), heat);
        cell = ConditionalSelect(fades, WithVx(cell, charge - V.One), cell);
    }

    private static V Conducts(V cell, V element, in WideIds ids) =>
        ~IsZero(Lookup(Conductors, ids)) & (~Same(element, N(ElementId.Switch)) | HasBit(cell, ShadeBit));

    /// <summary>Another element in the same place, at rest and just as warm.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Become(ref V cell, ref V heat, V where, V element)
    {
        cell = ConditionalSelect(where, cell & N(ShadeBit) | element & N(PackedCell.ElementMask), cell);
        heat = ConditionalSelect(where, Warmth(heat) | element >>> PackedCell.ElementBits, heat);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static V WithSpeed(V cell, V speed, bool isVertical) => isVertical ? WithVy(cell, speed) : WithVx(cell, speed);
}

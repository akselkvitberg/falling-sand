using FallingSand.Core;

namespace FallingSand.Game;

/// <summary>What undo goes back to: the whole world, and where it came from.</summary>
public sealed record Moment(SavedWorld World, string Scenario, string? File);

/// <summary>The moments before each change the user made, and those that undo has left behind.</summary>
public sealed class History(int maxMoments = 100, long maxCells = 40_000_000)
{
    private readonly List<Moment> _past = [], _future = [];

    public void Add(Moment beforeChange)
    {
        _future.Clear();
        _past.Add(beforeChange);

        // The latest one always stays, however large it is.
        while (_past.Count > maxMoments || _past.Count > 1 && _past.Sum(m => (long)m.World.Cells.Length) > maxCells) _past.RemoveAt(0);
    }

    /// <summary>Returns the moment to go back to, or null if there is none.</summary>
    public Moment? Undo(Func<Moment> now) => Move(_past, _future, now);

    public Moment? Redo(Func<Moment> now) => Move(_future, _past, now);

    private static Moment? Move(List<Moment> from, List<Moment> to, Func<Moment> now)
    {
        if (from.Count == 0) return null;
        Moment target = from[^1];
        from.RemoveAt(from.Count - 1);
        to.Add(now());
        return target;
    }
}

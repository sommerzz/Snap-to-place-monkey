namespace SnapToPlaceMonkey;

/// <summary>
/// Expanding-ring spatial search that finds the closest valid placement pixel around (x0, y0)
/// within the map screen bounds. Yields periodically so searches never freeze the game.
/// </summary>
internal sealed class PlacementSearch
{
    private readonly int _x0;
    private readonly int _y0;
    private readonly int _left;
    private readonly int _right;
    private readonly int _bottom;
    private readonly int _top;
    private readonly Func<int, int, bool> _valid;

    private readonly List<(int X, int Y, int Step)> _hits = new();
    private long _bestDistSq = long.MaxValue;

    public (int X, int Y)? Target { get; private set; }

    public PlacementSearch(int x0, int y0, int left, int right, int bottom, int top, Func<int, int, bool> valid)
    {
        _x0 = x0;
        _y0 = y0;
        _left = left;
        _right = right;
        _bottom = bottom;
        _top = top;
        _valid = valid;
    }

    private static long Square(int n) => (long)n * n;

    private bool Probe(int dx, int dy, int step)
    {
        int x = _x0 + dx;
        int y = _y0 + dy;
        if (x < _left || x > _right || y < _bottom || y > _top)
            return false;

        long distSq = Square(dx) + Square(dy);
        if (distSq >= _bestDistSq)
            return false;

        if (!_valid(x, y))
            return false;

        _bestDistSq = distSq;
        Target = (x, y);
        _hits.Add((x, y, step));
        return true;
    }

    /// <summary>
    /// Runs a coarse expanding-square search (step = 8px), then optionally refines around
    /// the best hit down to 1px accuracy. Yields a probe counter so callers can budget per-frame time.
    /// </summary>
    public IEnumerable<int> Run(bool exact)
    {
        int probes = 0;

        // 1. Check origin first
        if (Probe(0, 0, 1))
        {
            yield return ++probes;
            yield break;
        }
        yield return ++probes;

        int maxRadius = Math.Max(
            Math.Max(Math.Abs(_x0 - _left), Math.Abs(_right - _x0)),
            Math.Max(Math.Abs(_y0 - _bottom), Math.Abs(_top - _y0))
        );

        const int coarseStep = 8;
        int maxCoarseRadius = maxRadius;

        // 2. Expanding coarse rings
        for (int r = coarseStep; r <= maxCoarseRadius; r += coarseStep)
        {
            if (Target.HasValue && Square(r - coarseStep) >= _bestDistSq)
                break;

            for (int d = -r; d <= r; d += coarseStep)
            {
                Probe(d, -r, coarseStep);
                if ((++probes & 31) == 0) yield return probes;

                Probe(d, r, coarseStep);
                if ((++probes & 31) == 0) yield return probes;
            }

            for (int d = -r + coarseStep; d <= r - coarseStep; d += coarseStep)
            {
                Probe(-r, d, coarseStep);
                if ((++probes & 31) == 0) yield return probes;

                Probe(r, d, coarseStep);
                if ((++probes & 31) == 0) yield return probes;
            }

            // Once we find a coarse hit, bound the remaining coarse rings tightly
            if (Target.HasValue)
            {
                int bound = (int)Math.Ceiling(Math.Sqrt(_bestDistSq)) + coarseStep;
                if (bound < maxCoarseRadius)
                    maxCoarseRadius = bound;
            }
        }

        if (!exact || !Target.HasValue)
        {
            yield return probes;
            yield break;
        }

        // 3. Exact 1px refinement around the coarse hit(s) + ring boundary
        var best = Target.Value;
        int refineRadius = coarseStep;
        int minX = Math.Max(_left, best.X - refineRadius);
        int maxX = Math.Min(_right, best.X + refineRadius);
        int minY = Math.Max(_bottom, best.Y - refineRadius);
        int maxY = Math.Min(_top, best.Y + refineRadius);

        for (int y = minY; y <= maxY; y++)
        {
            for (int x = minX; x <= maxX; x++)
            {
                Probe(x - _x0, y - _y0, 1);
                if ((++probes & 31) == 0) yield return probes;
            }
        }

        // Also refine slightly closer along the ray toward origin in case a tight pocket exists
        int approxR = (int)Math.Ceiling(Math.Sqrt(_bestDistSq));
        if (approxR <= coarseStep * 3)
        {
            for (int r = 1; r < approxR; r++)
            {
                if (Square(r) >= _bestDistSq) break;

                for (int d = -r; d <= r; d++)
                {
                    Probe(d, -r, 1);
                    if ((++probes & 31) == 0) yield return probes;
                    Probe(d, r, 1);
                    if ((++probes & 31) == 0) yield return probes;
                }
                for (int d = -r + 1; d <= r - 1; d++)
                {
                    Probe(-r, d, 1);
                    if ((++probes & 31) == 0) yield return probes;
                    Probe(r, d, 1);
                    if ((++probes & 31) == 0) yield return probes;
                }
            }
        }

        yield return probes;
    }
}

namespace SnapToPlaceMonkey;

/// <summary>
/// Multi-scale expanding-ring spatial search that finds the exact closest valid placement pixel
/// around (x0, y0) within the map screen bounds:
/// - Radius  1..28 px: 1px step (every single pixel checked — never misses tiny 1-2px Banana Farm spots!)
/// - Radius 29..72 px: 2px step
/// - Radius 73..160 px: 4px step
/// - Radius 161+ px: 8px step
/// Followed by 1px exact refinement around the best hit.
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

    private long _bestDistSq = long.MaxValue;
    private int _bestHitStep = 1;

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
        _bestHitStep = step;
        Target = (x, y);
        return true;
    }

    public IEnumerable<int> Run(bool exact)
    {
        int probes = 0;

        // 1. Check exact cursor pixel first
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

        int searchLimit = maxRadius;
        int r = 1;

        // 2. Multi-scale expanding square rings:
        //    1px near cursor (never misses tight 1x1 farm pockets!), then 2px -> 4px -> 8px further out
        while (r <= searchLimit)
        {
            int step = r <= 28 ? 1 : (r <= 72 ? 2 : (r <= 160 ? 4 : 8));

            if (Target.HasValue && Square(Math.Max(0, r - step)) >= _bestDistSq)
                break;

            for (int d = -r; d <= r; d += step)
            {
                Probe(d, -r, step);
                if ((++probes & 31) == 0) yield return probes;

                Probe(d, r, step);
                if ((++probes & 31) == 0) yield return probes;
            }

            for (int d = -r + step; d <= r - step; d += step)
            {
                Probe(-r, d, step);
                if ((++probes & 31) == 0) yield return probes;

                Probe(r, d, step);
                if ((++probes & 31) == 0) yield return probes;
            }

            if (Target.HasValue)
            {
                int bound = (int)Math.Ceiling(Math.Sqrt(_bestDistSq)) + step;
                if (bound < searchLimit)
                    searchLimit = bound;
            }

            r += step;
        }

        // 3. Exact 1px refinement around any coarse hit (step > 1)
        if (!exact || !Target.HasValue || _bestHitStep <= 1)
        {
            yield return probes;
            yield break;
        }

        var best = Target.Value;
        int refineRadius = _bestHitStep + 2;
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

        yield return probes;
    }
}

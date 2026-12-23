namespace SnapToPlaceMonkey;

/// <summary>
/// Guaranteed pixel-accurate + sub-pixel expanding spatial search around (x0, y0):
///
/// Stage 1: Exact 1px rings for radius 0..48px (checks EVERY single pixel near cursor — fast & exact).
/// Stage 2: Sub-pixel (0.5px) pass within 24px if Stage 1 found nothing (catches sub-pixel gaps
///          between tightly snapped Banana Farms that fall strictly between integer screen pixels!).
/// Stage 3: Coarse expanding rings beyond 48px (step 2 -> 4 -> 8) to quickly bound the max distance.
/// Stage 4: When ExactSearch is enabled, sweeps EVERY skipped 1px pixel inside the coarse bound
///          (up to 180px) so a tiny 1x1 gap closer to the cursor is NEVER beaten by a larger spot further away.
/// </summary>
internal sealed class PlacementSearch
{
    private readonly float _x0;
    private readonly float _y0;
    private readonly int _x0Int;
    private readonly int _y0Int;
    private readonly int _left;
    private readonly int _right;
    private readonly int _bottom;
    private readonly int _top;
    private readonly Func<float, float, bool> _valid;
    private readonly bool _allowSubPixel;

    private double _bestDistSq = double.MaxValue;
    private bool _bestFoundInExactPass;

    public (float X, float Y)? Target { get; private set; }

    public PlacementSearch(
        float x0,
        float y0,
        int left,
        int right,
        int bottom,
        int top,
        Func<float, float, bool> valid,
        bool allowSubPixel)
    {
        _x0 = x0;
        _y0 = y0;
        _x0Int = (int)Math.Round(x0);
        _y0Int = (int)Math.Round(y0);
        _left = left;
        _right = right;
        _bottom = bottom;
        _top = top;
        _valid = valid;
        _allowSubPixel = allowSubPixel;
    }

    private static double Square(double n) => n * n;

    private bool ProbeFloat(float x, float y, bool exactPass)
    {
        if (x < _left || x > _right || y < _bottom || y > _top)
            return false;

        double dx = x - _x0;
        double dy = y - _y0;
        double distSq = dx * dx + dy * dy;
        if (distSq >= _bestDistSq)
            return false;

        if (!_valid(x, y))
            return false;

        _bestDistSq = distSq;
        _bestFoundInExactPass = exactPass;
        Target = (x, y);
        return true;
    }

    private bool ProbeInt(int dx, int dy, bool exactPass) =>
        ProbeFloat(_x0Int + dx, _y0Int + dy, exactPass);

    public IEnumerable<int> Run(bool exact)
    {
        int probes = 0;

        // 0. Exact cursor position first
        if (ProbeFloat(_x0, _y0, true))
        {
            yield return ++probes;
            yield break;
        }
        if (ProbeInt(0, 0, true))
        {
            yield return ++probes;
            yield break;
        }
        yield return ++probes;

        int maxRadius = Math.Max(
            Math.Max(Math.Abs(_x0Int - _left), Math.Abs(_right - _x0Int)),
            Math.Max(Math.Abs(_y0Int - _bottom), Math.Abs(_top - _y0Int))
        );

        const int nearExactRadius = 48;
        int stage1Max = Math.Min(nearExactRadius, maxRadius);

        // 1. Exact 1px expanding square rings up to 48px (every single integer pixel checked!)
        for (int r = 1; r <= stage1Max; r++)
        {
            if (Target.HasValue && Square(r - 1) >= _bestDistSq)
                break;

            for (int d = -r; d <= r; d++)
            {
                ProbeInt(d, -r, true);
                if ((++probes & 31) == 0) yield return probes;

                ProbeInt(d, r, true);
                if ((++probes & 31) == 0) yield return probes;
            }

            for (int d = -r + 1; d <= r - 1; d++)
            {
                ProbeInt(-r, d, true);
                if ((++probes & 31) == 0) yield return probes;

                ProbeInt(r, d, true);
                if ((++probes & 31) == 0) yield return probes;
            }
        }

        // If we already found an integer pixel within 20px, return immediately (super snappy!)
        if (Target.HasValue && _bestDistSq <= 20.0 * 20.0)
        {
            yield return probes;
            yield break;
        }

        // 2. Sub-pixel 0.5px pass near cursor (catches ultra-tight <1px gaps between snapped farms!)
        //    Runs if no integer hit was found within 20px (e.g., selling a farm squeezed between two farms)
        if (_allowSubPixel)
        {
            int subMax = Math.Min(32, maxRadius);
            if (Target.HasValue)
                subMax = Math.Min(subMax, (int)Math.Ceiling(Math.Sqrt(_bestDistSq)));

            for (int r = 0; r <= subMax; r++)
            {
                if (Target.HasValue && Square(Math.Max(0, r - 1)) >= _bestDistSq)
                    break;

                for (int d = -r; d <= r; d++)
                {
                    ProbeSubOffsets(_x0Int + d, _y0Int - r, ref probes);
                    if ((probes & 31) == 0) yield return probes;
                    if (r > 0)
                    {
                        ProbeSubOffsets(_x0Int + d, _y0Int + r, ref probes);
                        if ((probes & 31) == 0) yield return probes;
                    }
                }

                for (int d = -r + 1; d <= r - 1; d++)
                {
                    ProbeSubOffsets(_x0Int - r, _y0Int + d, ref probes);
                    if ((probes & 31) == 0) yield return probes;
                    ProbeSubOffsets(_x0Int + r, _y0Int + d, ref probes);
                    if ((probes & 31) == 0) yield return probes;
                }
            }

            // 2B. Quarter-pixel (0.25px) micro-pass within 14px if 0.5px still found nothing
            //     (catches ultra-tight gaps left behind when selling a farm squeezed between two snapped farms!)
            if (!Target.HasValue)
            {
                int microMax = Math.Min(14, maxRadius);
                float[] qOffsets = { 0.25f, 0.75f };
                for (int r = 0; r <= microMax; r++)
                {
                    if (Target.HasValue && Square(Math.Max(0, r - 1)) >= _bestDistSq)
                        break;

                    for (int dy = -r; dy <= r; dy++)
                    {
                        for (int dx = -r; dx <= r; dx++)
                        {
                            if (Math.Abs(dx) != r && Math.Abs(dy) != r) continue;
                            int bx = _x0Int + dx;
                            int by = _y0Int + dy;
                            foreach (float qy in qOffsets)
                            {
                                foreach (float qx in qOffsets)
                                {
                                    ProbeFloat(bx + qx, by + qy, true);
                                    if ((++probes & 31) == 0) yield return probes;
                                }
                            }
                        }
                    }
                }
            }
        }

        // If Stage 1 or Stage 2 found a valid spot within 48px, we're done!
        if (Target.HasValue && _bestDistSq <= Square(nearExactRadius))
        {
            yield return probes;
            yield break;
        }

        // 3. Coarse expanding search beyond 48px to quickly locate an upper-bound hit
        int searchLimit = maxRadius;
        int cr = nearExactRadius + 2;

        while (cr <= searchLimit)
        {
            int step = cr <= 96 ? 2 : (cr <= 192 ? 4 : 8);

            if (Target.HasValue && Square(Math.Max(0, cr - step)) >= _bestDistSq)
                break;

            for (int d = -cr; d <= cr; d += step)
            {
                ProbeInt(d, -cr, false);
                if ((++probes & 31) == 0) yield return probes;

                ProbeInt(d, cr, false);
                if ((++probes & 31) == 0) yield return probes;
            }

            for (int d = -cr + step; d <= cr - step; d += step)
            {
                ProbeInt(-cr, d, false);
                if ((++probes & 31) == 0) yield return probes;

                ProbeInt(cr, d, false);
                if ((++probes & 31) == 0) yield return probes;
            }

            if (Target.HasValue)
            {
                int bound = (int)Math.Ceiling(Math.Sqrt(_bestDistSq)) + step;
                if (bound < searchLimit)
                    searchLimit = bound;
            }

            cr += step;
        }

        if (!exact || !Target.HasValue || _bestFoundInExactPass)
        {
            yield return probes;
            yield break;
        }

        // 4. Guaranteed exact 1px sweep of ALL rings between 49px and min(bestDist, 180px)
        //    so a tight 1x1 gap at e.g. 65px is NEVER missed in favor of an open field at 120px!
        int exactBound = Math.Min(180, (int)Math.Ceiling(Math.Sqrt(_bestDistSq)));
        for (int r = nearExactRadius + 1; r <= exactBound; r++)
        {
            if (Square(r - 1) >= _bestDistSq)
                break;

            for (int d = -r; d <= r; d++)
            {
                ProbeInt(d, -r, true);
                if ((++probes & 31) == 0) yield return probes;

                ProbeInt(d, r, true);
                if ((++probes & 31) == 0) yield return probes;
            }

            for (int d = -r + 1; d <= r - 1; d++)
            {
                ProbeInt(-r, d, true);
                if ((++probes & 31) == 0) yield return probes;

                ProbeInt(r, d, true);
                if ((++probes & 31) == 0) yield return probes;
            }

            int updatedBound = (int)Math.Ceiling(Math.Sqrt(_bestDistSq));
            if (updatedBound < exactBound)
                exactBound = updatedBound;
        }

        // Also refine 1px around the best hit if it was beyond 180px
        if (Target.HasValue && _bestDistSq > Square(180))
        {
            var best = Target.Value;
            int bx = (int)Math.Round(best.X);
            int by = (int)Math.Round(best.Y);
            int minX = Math.Max(_left, bx - 10);
            int maxX = Math.Min(_right, bx + 10);
            int minY = Math.Max(_bottom, by - 10);
            int maxY = Math.Min(_top, by + 10);

            for (int y = minY; y <= maxY; y++)
            {
                for (int x = minX; x <= maxX; x++)
                {
                    ProbeFloat(x, y, true);
                    if ((++probes & 31) == 0) yield return probes;
                }
            }
        }

        yield return probes;
    }

    private void ProbeSubOffsets(int baseX, int baseY, ref int probes)
    {
        ProbeFloat(baseX + 0.5f, baseY, true);
        probes++;
        ProbeFloat(baseX, baseY + 0.5f, true);
        probes++;
        ProbeFloat(baseX + 0.5f, baseY + 0.5f, true);
        probes++;
    }
}

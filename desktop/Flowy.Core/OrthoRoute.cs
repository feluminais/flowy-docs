namespace Flowy.Core;

/// <summary>A box on the canvas for orthogonal routing: its id, rectangle, and optional non-rectangular outline.</summary>
public sealed record OrthoBox(string Id, Rect Rect, double[]? Edge = null);

/// <summary>A directed edge to route between two boxes.</summary>
public sealed record OrthoEdge(string Id, string From, string To);

/// <summary>A routed orthogonal edge: SVG path (<c>M</c>/<c>L</c>/<c>Q</c>), label anchor (<c>X</c>, <c>Y</c>) and simplified vertices.</summary>
public sealed record OrthoPath(string Path, double X, double Y, IReadOnlyList<Pt> Points)
{
    /// <summary>The routed line as the canvas draws any line: its path, label anchor, and arrowheads.</summary>
    public LinePath AsLinePath()
    {
        var ends = Heads.EndsOfPath(Path) ?? throw new InvalidOperationException("an orthogonal route is made of M, L and Q");
        return new LinePath(Path, new Pt(X, Y), ends.End, ends.EndDir) { Start = ends.Start, StartDirection = ends.StartDir };
    }
}

/// <summary>
/// A port of src/core/ortho.ts: graph-wide orthogonal (right-angled) edge router for a view's lone lines.
///
/// Routes the view in four passes: crossing-free port spreading along box sides, obstacle-aware A* on a
/// corridor grid, parallel track separation in shared corridors, and rounded 90-degree corners with
/// labels placed on the longest segment.
/// </summary>
public static class OrthoRoute
{
    /// <summary>Spacing between adjacent ports on the same side of a box.</summary>
    public const double PortPitch = 16;

    /// <summary>Minimum inset from a box corner to the outermost port on that side.</summary>
    public const double PortMargin = 14;

    /// <summary>Clearance around every box when placing corridor grid lines.</summary>
    public const double BoxPad = 16;

    /// <summary>Preferred straight stub length leaving/entering a port before the first turn.</summary>
    public const double Stub = 16;

    /// <summary>Minimum spacing between parallel interior segments in the same corridor.</summary>
    public const double TrackGap = 10;

    /// <summary>Minimum clearance between a shifted interior track and a nearby box border.</summary>
    public const double BoxClearance = 10;

    /// <summary>Corner radius for 90-degree turns (matches smooth-step).</summary>
    public const double CornerRadius = 8;

    private const double HitPad = 4;
    private const double MinStub = 6;
    private const double BendPenalty = 40;
    private const double CrossPenalty = 35;
    private const double OverlapPenalty = 18;
    private const double BoxPenalty = 10000;
    private const int MaxExtraLines = 80;

    private static readonly int[] DirDx = [1, -1, 0, 0];
    private static readonly int[] DirDy = [0, 0, 1, -1];
    private static readonly int[] OppositeDir = [1, 0, 3, 2];

    private static (int X, int Y) OutOf(Side side) => side switch
    {
        Side.Top => (0, -1),
        Side.Bottom => (0, 1),
        Side.Left => (-1, 0),
        _ => (1, 0),
    };

    private static int SideToDir(Side side) => side switch
    {
        Side.Right => 0,
        Side.Left => 1,
        Side.Bottom => 2,
        _ => 3,
    };

    private static int Sign(double x) => x > 0 ? 1 : x < 0 ? -1 : 0;

    private static Pt Rounded(double x, double y) => new(Lanes.Round3(x), Lanes.Round3(y));

    private static string PointText(Pt p) => $"{JsCompat.Number(p.X)} {JsCompat.Number(p.Y)}";

    private static Side Facing(Rect from, Rect to)
    {
        var dx = to.X + to.Width / 2 - (from.X + from.Width / 2);
        var dy = to.Y + to.Height / 2 - (from.Y + from.Height / 2);
        if (Math.Abs(dx) * from.Height > Math.Abs(dy) * from.Width) return dx > 0 ? Side.Right : Side.Left;
        return dy > 0 ? Side.Bottom : Side.Top;
    }

    private sealed class Endpoint(int edgeIdx, bool isFrom, OrthoBox box, OrthoBox other, Side side)
    {
        public int EdgeIdx { get; } = edgeIdx;
        public bool IsFrom { get; } = isFrom;
        public OrthoBox Box { get; } = box;
        public OrthoBox Other { get; } = other;
        public Side Side { get; } = side;
    }

    private sealed class EdgeSpec(int idx, OrthoEdge edge, OrthoBox fromBox, OrthoBox toBox, Side fromSide, Side toSide)
    {
        public int Idx { get; } = idx;
        public OrthoEdge Edge { get; } = edge;
        public OrthoBox FromBox { get; } = fromBox;
        public OrthoBox ToBox { get; } = toBox;
        public Side FromSide { get; } = fromSide;
        public Side ToSide { get; } = toSide;
        public Pt FromPort { get; set; }
        public Pt ToPort { get; set; }
        public Pt FromStub { get; set; }
        public Pt ToStub { get; set; }
    }

    private static List<EdgeSpec> AssignPorts(Dictionary<string, OrthoBox> boxMap, IReadOnlyList<OrthoEdge> edges)
    {
        var specs = new List<EdgeSpec>();
        var groupOrder = new List<string>();
        var groups = new Dictionary<string, List<Endpoint>>(StringComparer.Ordinal);

        for (var i = 0; i < edges.Count; i++)
        {
            var e = edges[i];
            if (e.From == e.To) continue;
            if (!boxMap.TryGetValue(e.From, out var fromBox) || !boxMap.TryGetValue(e.To, out var toBox)) continue;
            var fromSide = Facing(fromBox.Rect, toBox.Rect);
            var toSide = Facing(toBox.Rect, fromBox.Rect);
            var idx = specs.Count;
            specs.Add(new EdgeSpec(idx, e, fromBox, toBox, fromSide, toSide));

            void Add(OrthoBox box, OrthoBox other, Side side, bool isFrom)
            {
                var key = $"{box.Id}\u0001{side}";
                if (!groups.TryGetValue(key, out var list))
                {
                    list = [];
                    groups[key] = list;
                    groupOrder.Add(key);
                }
                list.Add(new Endpoint(idx, isFrom, box, other, side));
            }
            Add(fromBox, toBox, fromSide, true);
            Add(toBox, fromBox, toSide, false);
        }

        foreach (var key in groupOrder)
        {
            var list = groups[key];
            var side = list[0].Side;
            var horizSide = side is Side.Top or Side.Bottom;
            var rect = list[0].Box.Rect;
            var edge = list[0].Box.Edge;
            var sc = rect.Center;
            var (outX, outY) = OutOf(side);

            if (list.Count > 1)
            {
                list.Sort((a, b) =>
                {
                    var oa = a.Other.Rect.Center;
                    var ob = b.Other.Rect.Center;
                    var dxa = oa.X - sc.X;
                    var dya = oa.Y - sc.Y;
                    var dxb = ob.X - sc.X;
                    var dyb = ob.Y - sc.Y;
                    var keyA = horizSide ? dxa / Math.Max(Math.Abs(dya), 1) : dya / Math.Max(Math.Abs(dxa), 1);
                    var keyB = horizSide ? dxb / Math.Max(Math.Abs(dyb), 1) : dyb / Math.Max(Math.Abs(dxb), 1);
                    if (Math.Abs(keyA - keyB) > 1e-9) return keyA < keyB ? -1 : 1;
                    if (horizSide)
                    {
                        if (oa.X != ob.X) return oa.X < ob.X ? -1 : 1;
                        if (oa.Y != ob.Y) return oa.Y < ob.Y ? -1 : 1;
                    }
                    else
                    {
                        if (oa.Y != ob.Y) return oa.Y < ob.Y ? -1 : 1;
                        if (oa.X != ob.X) return oa.X < ob.X ? -1 : 1;
                    }
                    return a.EdgeIdx.CompareTo(b.EdgeIdx);
                });
            }

            var sideLen = horizSide ? rect.Width : rect.Height;
            var usable = Math.Max(0, sideLen - 2 * PortMargin);
            var pitch = list.Count > 1 ? Math.Min(PortPitch, usable / (list.Count - 1)) : 0;

            for (var i = 0; i < list.Count; i++)
            {
                var ep = list[i];
                var offset = (i - (list.Count - 1) / 2.0) * pitch;
                var shifted = horizSide ? new Pt(sc.X + offset, sc.Y) : new Pt(sc.X, sc.Y + offset);
                var p = BoxGeometry.LeaveAt(rect, edge, outX, outY, shifted);
                var rounded = Rounded(p.X, p.Y);
                if (ep.IsFrom) specs[ep.EdgeIdx].FromPort = rounded;
                else specs[ep.EdgeIdx].ToPort = rounded;
            }
        }

        foreach (var s in specs)
        {
            var (fx, fy) = OutOf(s.FromSide);
            var (tx, ty) = OutOf(s.ToSide);
            var opposite = fx + tx == 0 && fy + ty == 0;
            var stubLen = Stub;
            if (opposite)
            {
                var gap = (s.ToPort.X - s.FromPort.X) * fx + (s.ToPort.Y - s.FromPort.Y) * fy;
                if (gap > 0 && gap < 2 * Stub) stubLen = Math.Max(MinStub, gap / 2);
            }
            s.FromStub = Rounded(s.FromPort.X + fx * stubLen, s.FromPort.Y + fy * stubLen);
            s.ToStub = Rounded(s.ToPort.X + tx * stubLen, s.ToPort.Y + ty * stubLen);
        }

        return specs;
    }

    private static double[] BuildAxis(List<double> required, List<double> optional)
    {
        var reqSorted = required.Select(Lanes.Round3).OrderBy(v => v).ToList();
        var reqUnique = new List<double>();
        foreach (var v in reqSorted)
            if (reqUnique.Count == 0 || Math.Abs(v - reqUnique[^1]) > 1e-6) reqUnique.Add(v);

        var optSorted = optional.Select(Lanes.Round3).OrderBy(v => v).ToList();
        var extras = new List<double>();
        var minGap = optSorted.Count > MaxExtraLines ? 6 : 2;
        foreach (var v in optSorted)
        {
            var near = false;
            foreach (var r in reqUnique)
            {
                if (Math.Abs(v - r) < 1) { near = true; break; }
            }
            if (near) continue;
            if (extras.Count > 0 && Math.Abs(v - extras[^1]) < minGap) continue;
            extras.Add(v);
        }

        var merged = new List<double>(reqUnique.Count + extras.Count);
        merged.AddRange(reqUnique);
        merged.AddRange(extras);
        merged.Sort();
        return [.. merged];
    }

    private static int IndexOfCoord(double[] axis, double value)
    {
        int lo = 0, hi = axis.Length - 1;
        while (lo <= hi)
        {
            var mid = (lo + hi) >> 1;
            if (Math.Abs(axis[mid] - value) < 1e-5) return mid;
            if (axis[mid] < value) lo = mid + 1;
            else hi = mid - 1;
        }
        var best = 0;
        var bestDist = double.PositiveInfinity;
        for (var i = 0; i < axis.Length; i++)
        {
            var d = Math.Abs(axis[i] - value);
            if (d < bestDist) { bestDist = d; best = i; }
        }
        return best;
    }

    private readonly record struct HeapItem(double F, double H, int State);

    private sealed class MinHeap
    {
        private readonly List<HeapItem> _items = [];

        public int Size => _items.Count;

        public void Push(HeapItem item)
        {
            _items.Add(item);
            var i = _items.Count - 1;
            while (i > 0)
            {
                var p = (i - 1) >> 1;
                if (Less(_items[i], _items[p]))
                {
                    (_items[i], _items[p]) = (_items[p], _items[i]);
                    i = p;
                }
                else break;
            }
        }

        public HeapItem Pop()
        {
            var top = _items[0];
            var last = _items[^1];
            _items.RemoveAt(_items.Count - 1);
            if (_items.Count > 0)
            {
                _items[0] = last;
                var i = 0;
                var n = _items.Count;
                while (true)
                {
                    var l = (i << 1) + 1;
                    var r = l + 1;
                    var smallest = i;
                    if (l < n && Less(_items[l], _items[smallest])) smallest = l;
                    if (r < n && Less(_items[r], _items[smallest])) smallest = r;
                    if (smallest == i) break;
                    (_items[i], _items[smallest]) = (_items[smallest], _items[i]);
                    i = smallest;
                }
            }
            return top;
        }

        private static bool Less(HeapItem a, HeapItem b)
        {
            if (Math.Abs(a.F - b.F) > 1e-9) return a.F < b.F;
            if (Math.Abs(a.H - b.H) > 1e-9) return a.H < b.H;
            return a.State < b.State;
        }
    }

    private static List<Pt> Simplify(IReadOnlyList<Pt> raw)
    {
        var outList = new List<Pt>(raw.Count);
        foreach (var p in raw)
        {
            if (outList.Count > 0 && Math.Abs(outList[^1].X - p.X) < 1e-5 && Math.Abs(outList[^1].Y - p.Y) < 1e-5) continue;
            outList.Add(p);
        }
        if (outList.Count <= 2) return outList;
        var clean = new List<Pt>(outList.Count) { outList[0] };
        for (var i = 1; i < outList.Count - 1; i++)
        {
            var a = clean[^1];
            var b = outList[i];
            var c = outList[i + 1];
            var sameX = Math.Abs(a.X - b.X) < 1e-5 && Math.Abs(b.X - c.X) < 1e-5;
            var sameY = Math.Abs(a.Y - b.Y) < 1e-5 && Math.Abs(b.Y - c.Y) < 1e-5;
            if (sameX || sameY) continue;
            clean.Add(b);
        }
        clean.Add(outList[^1]);
        return clean;
    }

    private static List<Pt>[] RouteOnGrid(IReadOnlyList<OrthoBox> boxes, List<EdgeSpec> specs)
    {
        var reqX = new List<double>();
        var reqY = new List<double>();
        var optX = new List<double>();
        var optY = new List<double>();

        double minX = double.PositiveInfinity, maxX = double.NegativeInfinity;
        double minY = double.PositiveInfinity, maxY = double.NegativeInfinity;
        var boxXs = new List<double>(boxes.Count * 2);
        var boxYs = new List<double>(boxes.Count * 2);

        foreach (var b in boxes)
        {
            var r = b.Rect;
            minX = Math.Min(minX, r.X);
            maxX = Math.Max(maxX, r.Right);
            minY = Math.Min(minY, r.Y);
            maxY = Math.Max(maxY, r.Bottom);
            optX.Add(r.X - BoxPad);
            optX.Add(r.Right + BoxPad);
            optY.Add(r.Y - BoxPad);
            optY.Add(r.Bottom + BoxPad);
            boxXs.Add(r.X);
            boxXs.Add(r.Right);
            boxYs.Add(r.Y);
            boxYs.Add(r.Bottom);
        }

        boxXs.Sort();
        for (var i = 0; i + 1 < boxXs.Count; i++)
            if (boxXs[i + 1] - boxXs[i] >= 4) optX.Add((boxXs[i] + boxXs[i + 1]) / 2);
        boxYs.Sort();
        for (var i = 0; i + 1 < boxYs.Count; i++)
            if (boxYs[i + 1] - boxYs[i] >= 4) optY.Add((boxYs[i] + boxYs[i + 1]) / 2);

        if (boxes.Count > 0)
        {
            optX.Add(minX - 2 * BoxPad);
            optX.Add(maxX + 2 * BoxPad);
            optY.Add(minY - 2 * BoxPad);
            optY.Add(maxY + 2 * BoxPad);
        }

        foreach (var s in specs)
        {
            reqX.Add(s.FromPort.X); reqX.Add(s.ToPort.X); reqX.Add(s.FromStub.X); reqX.Add(s.ToStub.X);
            reqY.Add(s.FromPort.Y); reqY.Add(s.ToPort.Y); reqY.Add(s.FromStub.Y); reqY.Add(s.ToStub.Y);
        }

        var xs = BuildAxis(reqX, optX);
        var ys = BuildAxis(reqY, optY);
        var w = xs.Length;
        var h = ys.Length;

        var hBoxes = new List<int>[h * w];
        var vBoxes = new List<int>[h * w];
        for (var i = 0; i < h * w; i++) { hBoxes[i] = []; vBoxes[i] = []; }

        for (var bi = 0; bi < boxes.Count; bi++)
        {
            var r = boxes[bi].Rect;
            for (var iy = 0; iy < h; iy++)
            {
                var y = ys[iy];
                if (y <= r.Y - HitPad || y >= r.Bottom + HitPad) continue;
                for (var ix = 0; ix < w - 1; ix++)
                    if (xs[ix + 1] > r.X - HitPad && xs[ix] < r.Right + HitPad) hBoxes[iy * w + ix].Add(bi);
            }
            for (var ix = 0; ix < w; ix++)
            {
                var x = xs[ix];
                if (x <= r.X - HitPad || x >= r.Right + HitPad) continue;
                for (var iy = 0; iy < h - 1; iy++)
                    if (ys[iy + 1] > r.Y - HitPad && ys[iy] < r.Bottom + HitPad) vBoxes[iy * w + ix].Add(bi);
            }
        }

        var boxIndex = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < boxes.Count; i++) boxIndex[boxes[i].Id] = i;

        var hUsed = new int[h * w];
        var vUsed = new int[h * w];
        var hNodeUsed = new int[h * w];
        var vNodeUsed = new int[h * w];

        var order = Enumerable.Range(0, specs.Count).ToList();
        order.Sort((a, b) =>
        {
            var sa = specs[a];
            var sb = specs[b];
            var da = Math.Abs(sa.ToPort.X - sa.FromPort.X) + Math.Abs(sa.ToPort.Y - sa.FromPort.Y);
            var db = Math.Abs(sb.ToPort.X - sb.FromPort.X) + Math.Abs(sb.ToPort.Y - sb.FromPort.Y);
            if (Math.Abs(da - db) > 1e-6) return da < db ? -1 : 1;
            return a.CompareTo(b);
        });

        var totalStates = w * h * 4;
        var dist = new double[totalStates];
        var prev = new int[totalStates];
        var closed = new byte[totalStates];
        var polylines = new List<Pt>[specs.Count];

        foreach (var si in order)
        {
            var s = specs[si];
            var sx = IndexOfCoord(xs, s.FromPort.X);
            var sy = IndexOfCoord(ys, s.FromPort.Y);
            var tx = IndexOfCoord(xs, s.ToPort.X);
            var ty = IndexOfCoord(ys, s.ToPort.Y);
            var startDir = SideToDir(s.FromSide);
            var targetArriveDir = OppositeDir[SideToDir(s.ToSide)];
            var fromBi = boxIndex.GetValueOrDefault(s.FromBox.Id, -1);
            var toBi = boxIndex.GetValueOrDefault(s.ToBox.Id, -1);

            Array.Fill(dist, double.PositiveInfinity);
            Array.Fill(prev, -1);
            Array.Clear(closed);

            var heap = new MinHeap();
            var startState = (sy * w + sx) * 4 + startDir;
            var h0 = Math.Abs(xs[tx] - xs[sx]) + Math.Abs(ys[ty] - ys[sy]);
            dist[startState] = 0;
            heap.Push(new HeapItem(h0, h0, startState));

            var goalState = -1;

            while (heap.Size > 0)
            {
                var cur = heap.Pop();
                var state = cur.State;
                if (closed[state] != 0) continue;
                closed[state] = 1;

                var dir = state & 3;
                var cell = state >> 2;
                var iy = cell / w;
                var ix = cell - iy * w;

                if (ix == tx && iy == ty && dir == targetArriveDir)
                {
                    goalState = state;
                    break;
                }

                var gCur = dist[state];
                var atStart = ix == sx && iy == sy;

                for (var nd = 0; nd < 4; nd++)
                {
                    if (atStart && nd != startDir) continue;
                    if (!atStart && nd == OppositeDir[dir]) continue;

                    var nx = ix + DirDx[nd];
                    var ny = iy + DirDy[nd];
                    if (nx < 0 || nx >= w || ny < 0 || ny >= h) continue;

                    var nState = (ny * w + nx) * 4 + nd;
                    if (closed[nState] != 0) continue;

                    if (nx == tx && ny == ty && nd != targetArriveDir) continue;

                    var isHoriz = nd < 2;
                    var segIdx = isHoriz ? iy * w + Math.Min(ix, nx) : Math.Min(iy, ny) * w + ix;
                    var stepLen = isHoriz ? Math.Abs(xs[nx] - xs[ix]) : Math.Abs(ys[ny] - ys[iy]);
                    var hits = isHoriz ? hBoxes[segIdx] : vBoxes[segIdx];

                    var boxCost = 0.0;
                    if (hits.Count > 0)
                    {
                        var leavingFrom = atStart && nd == startDir;
                        var enteringTo = nx == tx && ny == ty && nd == targetArriveDir;
                        for (var hi = 0; hi < hits.Count; hi++)
                        {
                            var bi = hits[hi];
                            if (bi == fromBi && leavingFrom) continue;
                            if (bi == toBi && enteringTo) continue;
                            boxCost += BoxPenalty + stepLen * 10;
                        }
                    }

                    var bendCost = !atStart && nd != dir ? BendPenalty : 0;
                    var overlapCount = isHoriz ? hUsed[segIdx] : vUsed[segIdx];
                    var overlapCost = overlapCount > 0 ? OverlapPenalty + stepLen * 0.5 : 0;
                    var nCell = ny * w + nx;
                    var crossCost = (isHoriz ? vNodeUsed[nCell] : hNodeUsed[nCell]) > 0 ? CrossPenalty : 0;

                    var ng = gCur + stepLen + bendCost + boxCost + overlapCost + crossCost;
                    if (ng < dist[nState])
                    {
                        dist[nState] = ng;
                        prev[nState] = state;
                        var hh = Math.Abs(xs[tx] - xs[nx]) + Math.Abs(ys[ty] - ys[ny]);
                        heap.Push(new HeapItem(ng + hh, hh, nState));
                    }
                }
            }

            if (goalState == -1)
            {
                polylines[si] = Simplify([s.FromPort, s.FromStub, new Pt(s.FromStub.X, s.ToStub.Y), s.ToStub, s.ToPort]);
                continue;
            }

            var cells = new List<int>();
            var cCur = goalState;
            while (cCur != -1)
            {
                cells.Add(cCur >> 2);
                cCur = prev[cCur];
            }
            cells.Reverse();

            var pts = new List<Pt>(cells.Count);
            for (var i = 0; i < cells.Count; i++)
            {
                var c = cells[i];
                var iy = c / w;
                var ix = c - iy * w;
                pts.Add(new Pt(xs[ix], ys[iy]));
                if (i > 0)
                {
                    var pc = cells[i - 1];
                    var piy = pc / w;
                    var pix = pc - piy * w;
                    if (piy == iy)
                    {
                        hUsed[iy * w + Math.Min(pix, ix)]++;
                        hNodeUsed[c]++;
                        hNodeUsed[pc]++;
                    }
                    else
                    {
                        vUsed[Math.Min(piy, iy) * w + ix]++;
                        vNodeUsed[c]++;
                        vNodeUsed[pc]++;
                    }
                }
            }
            polylines[si] = Simplify(pts);
        }

        return polylines;
    }

    private sealed class InteriorSeg(int edgeIdx, int segIdx, double coord, double span0, double span1, int dirBefore, int dirAfter, double lo, double hi)
    {
        public int EdgeIdx { get; } = edgeIdx;
        public int SegIdx { get; } = segIdx;
        public double Coord { get; set; } = coord;
        public double Span0 { get; } = span0;
        public double Span1 { get; } = span1;
        public int DirBefore { get; } = dirBefore;
        public int DirAfter { get; } = dirAfter;
        public double Lo { get; } = lo;
        public double Hi { get; } = hi;
    }

    private readonly record struct PinnedSeg(double Coord, double Span0, double Span1);

    private static void SeparateTracks(IReadOnlyList<OrthoBox> boxes, List<EdgeSpec> specs, List<Pt>[] polylines, bool horizontal)
    {
        var segs = new List<InteriorSeg>();
        var pinned = new List<PinnedSeg>();

        for (var ei = 0; ei < polylines.Length; ei++)
        {
            var pts = polylines[ei];
            var m = pts.Count - 1;
            if (m < 1) continue;
            var spec = specs[ei];

            for (var k = 0; k < m; k++)
            {
                var a = pts[k];
                var b = pts[k + 1];
                var isHoriz = Math.Abs(a.Y - b.Y) < 1e-5;
                if (isHoriz != horizontal) continue;
                var coord = horizontal ? a.Y : a.X;
                var span0 = horizontal ? Math.Min(a.X, b.X) : Math.Min(a.Y, b.Y);
                var span1 = horizontal ? Math.Max(a.X, b.X) : Math.Max(a.Y, b.Y);
                if (span1 - span0 < 1e-5) continue;

                if (k == 0 || k == m - 1)
                {
                    pinned.Add(new PinnedSeg(coord, span0, span1));
                    continue;
                }

                var prevPt = pts[k - 1];
                var nextPt = pts[k + 2];
                var dirBefore = horizontal ? Sign(prevPt.Y - coord) : Sign(prevPt.X - coord);
                var dirAfter = horizontal ? Sign(nextPt.Y - coord) : Sign(nextPt.X - coord);

                var lo = double.NegativeInfinity;
                var hi = double.PositiveInfinity;
                foreach (var box in boxes)
                {
                    var r = box.Rect;
                    var bSpan0 = horizontal ? r.X : r.Y;
                    var bSpan1 = horizontal ? r.Right : r.Bottom;
                    if (bSpan1 < span0 - 4 || bSpan0 > span1 + 4) continue;
                    var bMin = horizontal ? r.Y : r.X;
                    var bMax = horizontal ? r.Bottom : r.Right;
                    if (bMax <= coord + 1) lo = Math.Max(lo, bMax + BoxClearance);
                    if (bMin >= coord - 1) hi = Math.Min(hi, bMin - BoxClearance);
                }

                if (k == 1)
                {
                    var pCoord = horizontal ? spec.FromPort.Y : spec.FromPort.X;
                    var (ox, oy) = OutOf(spec.FromSide);
                    var o = horizontal ? oy : ox;
                    if (o > 0) lo = Math.Max(lo, pCoord + MinStub);
                    else if (o < 0) hi = Math.Min(hi, pCoord - MinStub);
                }
                if (k == m - 2)
                {
                    var pCoord = horizontal ? spec.ToPort.Y : spec.ToPort.X;
                    var (ox, oy) = OutOf(spec.ToSide);
                    var o = horizontal ? oy : ox;
                    if (o > 0) lo = Math.Max(lo, pCoord + MinStub);
                    else if (o < 0) hi = Math.Min(hi, pCoord - MinStub);
                }

                if (lo > coord) lo = coord;
                if (hi < coord) hi = coord;

                segs.Add(new InteriorSeg(ei, k, coord, span0, span1, dirBefore, dirAfter, lo, hi));
            }
        }

        if (segs.Count == 0) return;

        if (pinned.Count > 0)
        {
            foreach (var s in segs)
            {
                foreach (var p in pinned)
                {
                    if (Math.Abs(s.Coord - p.Coord) < TrackGap && s.Span0 < p.Span1 + TrackGap && p.Span0 < s.Span1 + TrackGap)
                    {
                        var up = p.Coord - TrackGap;
                        var down = p.Coord + TrackGap;
                        var canUp = up >= s.Lo;
                        var canDown = down <= s.Hi;
                        var next = s.Coord;
                        if (canUp && canDown) next = Math.Abs(up - s.Coord) <= Math.Abs(down - s.Coord) ? up : down;
                        else if (canUp) next = up;
                        else if (canDown) next = down;
                        next = Lanes.Round3(next);
                        s.Coord = next;
                        var pts = polylines[s.EdgeIdx];
                        if (horizontal)
                        {
                            pts[s.SegIdx] = pts[s.SegIdx] with { Y = next };
                            pts[s.SegIdx + 1] = pts[s.SegIdx + 1] with { Y = next };
                        }
                        else
                        {
                            pts[s.SegIdx] = pts[s.SegIdx] with { X = next };
                            pts[s.SegIdx + 1] = pts[s.SegIdx + 1] with { X = next };
                        }
                        break;
                    }
                }
            }
        }

        if (segs.Count < 2) return;

        var visited = new byte[segs.Count];
        for (var i = 0; i < segs.Count; i++)
        {
            if (visited[i] != 0) continue;
            var comp = new List<int>();
            var queue = new Queue<int>();
            queue.Enqueue(i);
            visited[i] = 1;
            while (queue.Count > 0)
            {
                var u = queue.Dequeue();
                comp.Add(u);
                var su = segs[u];
                for (var v = 0; v < segs.Count; v++)
                {
                    if (visited[v] != 0) continue;
                    var sv = segs[v];
                    if (Math.Abs(su.Coord - sv.Coord) < TrackGap && su.Span0 < sv.Span1 + TrackGap && sv.Span0 < su.Span1 + TrackGap)
                    {
                        visited[v] = 1;
                        queue.Enqueue(v);
                    }
                }
            }
            if (comp.Count < 2) continue;

            comp.Sort((a, b) =>
            {
                var sa = segs[a];
                var sb = segs[b];
                var biasA = sa.DirBefore + sa.DirAfter;
                var biasB = sb.DirBefore + sb.DirAfter;
                if (biasA != biasB) return biasA.CompareTo(biasB);
                if (biasA == 0)
                {
                    var pa = polylines[sa.EdgeIdx];
                    var pb = polylines[sb.EdgeIdx];
                    var aLoSpan = sa.DirBefore < 0 ? (horizontal ? pa[sa.SegIdx].X : pa[sa.SegIdx].Y) : (horizontal ? pa[sa.SegIdx + 1].X : pa[sa.SegIdx + 1].Y);
                    var bLoSpan = sb.DirBefore < 0 ? (horizontal ? pb[sb.SegIdx].X : pb[sb.SegIdx].Y) : (horizontal ? pb[sb.SegIdx + 1].X : pb[sb.SegIdx + 1].Y);
                    var aHiSpan = sa.DirBefore > 0 ? (horizontal ? pa[sa.SegIdx].X : pa[sa.SegIdx].Y) : (horizontal ? pa[sa.SegIdx + 1].X : pa[sa.SegIdx + 1].Y);
                    var bHiSpan = sb.DirBefore > 0 ? (horizontal ? pb[sb.SegIdx].X : pb[sb.SegIdx].Y) : (horizontal ? pb[sb.SegIdx + 1].X : pb[sb.SegIdx + 1].Y);
                    var aBeforeB = (bLoSpan > sa.Span0 && bLoSpan < sa.Span1 ? 1 : 0) + (aHiSpan > sb.Span0 && aHiSpan < sb.Span1 ? 1 : 0);
                    var bBeforeA = (aLoSpan > sb.Span0 && aLoSpan < sb.Span1 ? 1 : 0) + (bHiSpan > sa.Span0 && bHiSpan < sa.Span1 ? 1 : 0);
                    if (aBeforeB != bBeforeA) return aBeforeB.CompareTo(bBeforeA);
                }
                if (Math.Abs(sa.Coord - sb.Coord) > 1e-6) return sa.Coord < sb.Coord ? -1 : 1;
                return sa.EdgeIdx.CompareTo(sb.EdgeIdx);
            });

            var tracks = new List<List<InteriorSeg>>();
            var trackOf = new Dictionary<int, int>();
            foreach (var idx in comp)
            {
                var s = segs[idx];
                var placed = -1;
                for (var t = 0; t < tracks.Count; t++)
                {
                    if (!tracks[t].Any(other => s.Span0 < other.Span1 + TrackGap && other.Span0 < s.Span1 + TrackGap))
                    {
                        placed = t;
                        break;
                    }
                }
                if (placed == -1)
                {
                    placed = tracks.Count;
                    tracks.Add([]);
                }
                tracks[placed].Add(s);
                trackOf[idx] = placed;
            }

            var trackCount = tracks.Count;
            if (trackCount < 2) continue;

            var lo = double.NegativeInfinity;
            var hi = double.PositiveInfinity;
            var sum = 0.0;
            foreach (var idx in comp)
            {
                var s = segs[idx];
                lo = Math.Max(lo, s.Lo);
                hi = Math.Min(hi, s.Hi);
                sum += s.Coord;
            }
            var mid = sum / comp.Count;
            if (lo > hi) { lo = mid; hi = mid; }

            var needed = (trackCount - 1) * TrackGap;
            var avail = hi - lo;
            var coords = new double[trackCount];
            if (avail >= needed)
            {
                var start = mid - needed / 2;
                if (start < lo) start = lo;
                if (start + needed > hi) start = hi - needed;
                for (var t = 0; t < trackCount; t++) coords[t] = Lanes.Round3(start + t * TrackGap);
            }
            else
            {
                var step = avail / (trackCount - 1);
                for (var t = 0; t < trackCount; t++) coords[t] = Lanes.Round3(lo + t * step);
            }

            foreach (var idx in comp)
            {
                var s = segs[idx];
                var c = coords[trackOf[idx]];
                var pts = polylines[s.EdgeIdx];
                if (horizontal)
                {
                    pts[s.SegIdx] = pts[s.SegIdx] with { Y = c };
                    pts[s.SegIdx + 1] = pts[s.SegIdx + 1] with { Y = c };
                }
                else
                {
                    pts[s.SegIdx] = pts[s.SegIdx] with { X = c };
                    pts[s.SegIdx + 1] = pts[s.SegIdx + 1] with { X = c };
                }
            }
        }
    }

    /// <summary>Format a simplified orthogonal polyline as a rounded SVG path and find its label midpoint.</summary>
    public static OrthoPath BuildOrthoPath(IReadOnlyList<Pt> vertices, double cornerRadius = CornerRadius)
    {
        var pts = Simplify(vertices);
        if (pts.Count == 0) return new OrthoPath("", 0, 0, []);
        if (pts.Count == 1) return new OrthoPath($"M{PointText(pts[0])}", pts[0].X, pts[0].Y, pts);

        var path = $"M{PointText(pts[0])}";
        var last = pts.Count - 1;
        for (var i = 1; i < last; i++)
        {
            var a = pts[i - 1];
            var b = pts[i];
            var c = pts[i + 1];
            var before = Math.Abs(b.X - a.X) + Math.Abs(b.Y - a.Y);
            var after = Math.Abs(c.X - b.X) + Math.Abs(c.Y - b.Y);
            var r = Math.Min(cornerRadius, Math.Min(before / 2, after / 2));
            if (r <= 0 || (a.X == b.X && b.X == c.X) || (a.Y == b.Y && b.Y == c.Y))
            {
                path += $"L{PointText(b)}";
                continue;
            }
            var enter = Rounded(b.X - Sign(b.X - a.X) * r, b.Y - Sign(b.Y - a.Y) * r);
            var leave = Rounded(b.X + Sign(c.X - b.X) * r, b.Y + Sign(c.Y - b.Y) * r);
            path += $"L{PointText(enter)}Q{PointText(b)} {PointText(leave)}";
        }
        path += $"L{PointText(pts[last])}";

        var total = 0.0;
        var segLens = new double[last];
        for (var i = 0; i < last; i++)
        {
            var len = Math.Abs(pts[i + 1].X - pts[i].X) + Math.Abs(pts[i + 1].Y - pts[i].Y);
            segLens[i] = len;
            total += len;
        }
        var bestIdx = 0;
        var bestLen = -1.0;
        var bestMidDist = double.PositiveInfinity;
        var acc = 0.0;
        for (var i = 0; i < segLens.Length; i++)
        {
            var len = segLens[i];
            var midDist = Math.Abs(acc + len / 2 - total / 2);
            if (len > bestLen + 1e-6 || (Math.Abs(len - bestLen) <= 1e-6 && midDist < bestMidDist))
            {
                bestLen = len;
                bestMidDist = midDist;
                bestIdx = i;
            }
            acc += len;
        }
        var lx = Lanes.Round3((pts[bestIdx].X + pts[bestIdx + 1].X) / 2);
        var ly = Lanes.Round3((pts[bestIdx].Y + pts[bestIdx + 1].Y) / 2);
        return new OrthoPath(path, lx, ly, pts);
    }

    /// <summary>Route all right-angled edges in a view together so ports spread cleanly, boxes are avoided and parallel segments stay separated.</summary>
    public static Dictionary<string, OrthoPath> RouteOrthogonal(IReadOnlyList<OrthoBox> boxes, IReadOnlyList<OrthoEdge> edges)
    {
        var result = new Dictionary<string, OrthoPath>(StringComparer.Ordinal);
        if (edges.Count == 0 || boxes.Count == 0) return result;

        var boxMap = new Dictionary<string, OrthoBox>(StringComparer.Ordinal);
        foreach (var b in boxes) boxMap[b.Id] = b;

        var specs = AssignPorts(boxMap, edges);
        if (specs.Count == 0) return result;

        var polylines = RouteOnGrid(boxes, specs);
        SeparateTracks(boxes, specs, polylines, true);
        SeparateTracks(boxes, specs, polylines, false);

        for (var i = 0; i < specs.Count; i++)
            result[specs[i].Edge.Id] = BuildOrthoPath(polylines[i]);

        return result;
    }
}

using System;
using System.Collections.Generic;

namespace Geohash
{
    /// <summary>
    /// Checks the OGC rules for a polygon: simple rings, holes in the shell, no nested holes, connected interior.
    /// </summary>
    /// <remarks>
    /// Two closed curves that cross at one point cross at a second one. So if two rings share at most one point, that
    /// point is a touch, and any other vertex tells which ring is inside the other. Rings that share two points, or that
    /// form a cycle of touches, separate the interior. No further analysis of the touching points is necessary.
    /// A path that always goes, for example, east cannot meet itself. Such parts of a ring need no test of edge pairs.
    /// </remarks>
    internal sealed class PolygonTopology
    {
        private const int LeafSize = 16;

        // Directions of the edges below a node.
        private const int West = 1, East = 2, SameX = 4, South = 8, North = 16, SameY = 32;
        private const int NotOnePath = 64; // contains the end of a ring

        private struct Box
        {
            internal double MinX, MinY, MaxX, MaxY;
        }

        private readonly double[] _x, _y;
        private readonly int[] _ringStart;
        private readonly int[]? _ring; // ring of each vertex; null if there is only one ring
        // A binary tree over the edges in ring order: neighbors on a ring are neighbors on the map.
        private readonly Box[] _box;
        private readonly byte[] _directions;
        private readonly int _leafCount;
        // Which ring passes through which shared point.
        private readonly HashSet<(int ring, double x, double y)> _touches = new HashSet<(int, double, double)>();

        internal static string? FindError(double[] x, double[] y, int[] ringStart)
        {
            for (int r = 0; r + 1 < ringStart.Length; r++)
            {
                if (ringStart[r + 1] - ringStart[r] < 3)
                    return "a ring needs at least three different points.";
            }

            var topology = new PolygonTopology(x, y, ringStart);
            if (!topology.SelfJoin(1)) return "the rings cross, overlap or touch themselves.";
            return ringStart.Length > 2 ? topology.FindHoleError() : null;
        }

        private PolygonTopology(double[] x, double[] y, int[] ringStart)
        {
            _x = x;
            _y = y;
            _ringStart = ringStart;
            int n = x.Length;
            if (ringStart.Length > 2)
            {
                _ring = new int[n];
                for (int r = 1; r + 1 < ringStart.Length; r++)
                    Array.Fill(_ring, r, ringStart[r], ringStart[r + 1] - ringStart[r]);
            }

            _leafCount = 1;
            while ((long)_leafCount * LeafSize < n) _leafCount *= 2;

            _box = new Box[_leafCount * 2];
            _directions = new byte[_leafCount * 2];
            for (int node = _leafCount * 2 - 1; node >= _leafCount; node--) FillLeaf(node);
            for (int node = _leafCount - 1; node > 0; node--)
            {
                ref readonly Box a = ref _box[node * 2], b = ref _box[node * 2 + 1];
                ref Box box = ref _box[node];
                box.MinX = a.MinX < b.MinX ? a.MinX : b.MinX;
                box.MinY = a.MinY < b.MinY ? a.MinY : b.MinY;
                box.MaxX = a.MaxX > b.MaxX ? a.MaxX : b.MaxX;
                box.MaxY = a.MaxY > b.MaxY ? a.MaxY : b.MaxY;
                _directions[node] = (byte)(_directions[node * 2] | _directions[node * 2 + 1]);
            }
        }

        private void FillLeaf(int node)
        {
            double minX = double.PositiveInfinity, minY = minX, maxX = double.NegativeInfinity, maxY = maxX;
            int directions = 0;
            GetEdges(node, out int first, out int end);
            for (int i = first; i < end; i++)
            {
                int j = Next(i);
                if (j != i + 1) directions |= NotOnePath;
                double ax = _x[i], ay = _y[i], bx = _x[j], by = _y[j];
                directions |= bx > ax ? East : bx < ax ? West : SameX;
                directions |= by > ay ? North : by < ay ? South : SameY;
                if (ax < minX) minX = ax;
                if (ax > maxX) maxX = ax;
                if (bx < minX) minX = bx;
                if (bx > maxX) maxX = bx;
                if (ay < minY) minY = ay;
                if (ay > maxY) maxY = ay;
                if (by < minY) minY = by;
                if (by > maxY) maxY = by;
            }

            _box[node] = new Box { MinX = minX, MinY = minY, MaxX = maxX, MaxY = maxY };
            _directions[node] = (byte)directions;
        }

        private int Ring(int i) => _ring == null ? 0 : _ring[i];

        private int Next(int i)
        {
            int r = Ring(i);
            return i + 1 < _ringStart[r + 1] ? i + 1 : _ringStart[r];
        }

        private void GetEdges(int leaf, out int first, out int end)
        {
            first = Math.Min((leaf - _leafCount) * LeafSize, _x.Length);
            end = Math.Min(first + LeafSize, _x.Length);
        }

        // True if edges with these directions, one after another, cannot meet again or go back.
        private static bool IsSimplePath(int directions)
        {
            if (directions >= NotOnePath) return false;
            int x = directions & (West | East | SameX), y = directions & (South | North | SameY);
            return x == East || x == West || y == North || y == South ||
                   ((x & (West | East)) != (West | East) && (y & (South | North)) != (South | North));
        }

        // ---------- Edge pairs ----------

        // False as soon as one pair of edges is not allowed.
        private bool SelfJoin(int node)
        {
            if (IsSimplePath(_directions[node])) return true;
            if (node < _leafCount)
                return SelfJoin(node * 2) && SelfJoin(node * 2 + 1) && Join(node * 2, node * 2 + 1);

            GetEdges(node, out int first, out int end);
            for (int i = first; i < end; i++)
                for (int j = i + 1; j < end; j++)
                    if (!IsPairAllowed(i, j)) return false;
            return true;
        }

        // Both nodes are always on the same level, and a is before b.
        private bool Join(int a, int b)
        {
            ref readonly Box boxA = ref _box[a], boxB = ref _box[b];
            if (boxA.MinX > boxB.MaxX || boxB.MinX > boxA.MaxX || boxA.MinY > boxB.MaxY || boxB.MinY > boxA.MaxY)
                return true;
            if (b == a + 1 && IsSimplePath(_directions[a] | _directions[b])) return true;

            if (a < _leafCount)
            {
                return Join(a * 2, b * 2) && Join(a * 2, b * 2 + 1) &&
                       Join(a * 2 + 1, b * 2) && Join(a * 2 + 1, b * 2 + 1);
            }

            GetEdges(a, out int firstA, out int endA);
            GetEdges(b, out int firstB, out int endB);
            for (int i = firstA; i < endA; i++)
            {
                int i2 = Next(i);
                if ((_x[i] < boxB.MinX && _x[i2] < boxB.MinX) || (_x[i] > boxB.MaxX && _x[i2] > boxB.MaxX) ||
                    (_y[i] < boxB.MinY && _y[i2] < boxB.MinY) || (_y[i] > boxB.MaxY && _y[i2] > boxB.MaxY))
                    continue;

                for (int j = firstB; j < endB; j++)
                    if (!IsPairAllowed(i, j)) return false;
            }

            return true;
        }

        private bool IsPairAllowed(int i, int j)
        {
            int i2 = Next(i), j2 = Next(j);
            double ax = _x[i], ay = _y[i], bx = _x[i2], by = _y[i2];
            double cx = _x[j], cy = _y[j], dx = _x[j2], dy = _y[j2];

            if (Math.Max(ax, bx) < Math.Min(cx, dx) || Math.Max(cx, dx) < Math.Min(ax, bx) ||
                Math.Max(ay, by) < Math.Min(cy, dy) || Math.Max(cy, dy) < Math.Min(ay, by))
                return true;

            if (i2 == j) return !IsSpike(ax, ay, bx, by, dx, dy);
            if (j2 == i) return !IsSpike(cx, cy, ax, ay, bx, by);

            int c = Orientation(ax, ay, bx, by, cx, cy);
            int d = Orientation(ax, ay, bx, by, dx, dy);
            if (c * d > 0) return true;
            int a = Orientation(cx, cy, dx, dy, ax, ay);
            int b = Orientation(cx, cy, dx, dy, bx, by);
            if (a * b > 0) return true;

            // The edges share at least one point.
            if (Ring(i) == Ring(j)) return false;
            if (c != 0 && d != 0 && a != 0 && b != 0) return false;

            if ((c | d) == 0)
            {
                // On one line and with overlapping boxes: only a shared end point is allowed.
                bool touch = ax == cx && ay == cy ? !IsSpike(bx, by, ax, ay, dx, dy)
                    : ax == dx && ay == dy ? !IsSpike(bx, by, ax, ay, cx, cy)
                    : bx == cx && by == cy ? !IsSpike(ax, ay, bx, by, dx, dy)
                    : bx == dx && by == dy && !IsSpike(ax, ay, bx, by, cx, cy);
                if (!touch) return false;
                bool atA = (ax == cx && ay == cy) || (ax == dx && ay == dy);
                AddTouch(i, j, atA ? ax : bx, atA ? ay : by);
                return true;
            }

            if (c == 0) AddTouch(i, j, cx, cy);
            else if (d == 0) AddTouch(i, j, dx, dy);
            else if (a == 0) AddTouch(i, j, ax, ay);
            else AddTouch(i, j, bx, by);
            return true;
        }

        private void AddTouch(int i, int j, double x, double y)
        {
            _touches.Add((Ring(i), x, y));
            _touches.Add((Ring(j), x, y));
        }

        // True if the path a, b, c goes back on itself in b.
        private static bool IsSpike(double ax, double ay, double bx, double by, double cx, double cy)
        {
            bool goesBack = ax != bx ? (ax < bx) == (cx < bx) && cx != bx : (ay < by) == (cy < by) && cy != by;
            return goesBack && Orientation(ax, ay, bx, by, cx, cy) == 0;
        }

        // ---------- Holes ----------

        private string? FindHoleError()
        {
            int ringCount = _ringStart.Length - 1;

            // Rings and shared points as a graph: a cycle encloses a separate part of the interior.
            var parent = new int[ringCount + _touches.Count];
            for (int i = 0; i < parent.Length; i++) parent[i] = i;
            var pointIds = new Dictionary<(double, double), int>();
            foreach (var (ring, x, y) in _touches)
            {
                if (!pointIds.TryGetValue((x, y), out int id))
                    pointIds.Add((x, y), id = ringCount + pointIds.Count);
                int a = Find(parent, ring), b = Find(parent, id);
                if (a == b) return "a hole touches other rings so that the interior is not connected.";
                parent[a] = b;
            }

            // Two vertices per hole: one ring cannot touch both of them.
            var odd = new bool[ringCount];
            var hits = new List<int>();
            for (int hole = 1; hole < ringCount; hole++)
            {
                bool inShell = false;
                for (int k = 0; k < 2; k++)
                {
                    double px = _x[_ringStart[hole] + k], py = _y[_ringStart[hole] + k];
                    hits.Clear();
                    CastRay(1, px, py, odd, hits);
                    bool nested = false;
                    foreach (int ring in hits)
                    {
                        if (odd[ring] && ring != hole && !_touches.Contains((ring, px, py)))
                        {
                            if (ring == 0) inShell = true;
                            else nested = true;
                        }

                        odd[ring] = false;
                    }

                    if (nested) return "a hole is inside another hole.";
                }

                if (!inShell) return "a hole is outside the exterior ring.";
            }

            return null;
        }

        private static int Find(int[] parent, int i)
        {
            while (parent[i] != i) i = parent[i] = parent[parent[i]];
            return i;
        }

        // Even-odd ray to the right, counted per ring.
        private void CastRay(int node, double px, double py, bool[] odd, List<int> hits)
        {
            ref readonly Box box = ref _box[node];
            if (box.MinY > py || box.MaxY < py || box.MaxX < px) return;
            if (node < _leafCount)
            {
                CastRay(node * 2, px, py, odd, hits);
                CastRay(node * 2 + 1, px, py, odd, hits);
                return;
            }

            GetEdges(node, out int first, out int end);
            for (int i = first; i < end; i++)
            {
                int j = Next(i);
                if (_y[i] <= py == _y[j] <= py) continue;
                if (Orientation(_x[i], _y[i], _x[j], _y[j], px, py) > 0 != _y[j] > _y[i]) continue;
                int r = Ring(i);
                odd[r] = !odd[r];
                hits.Add(r);
            }
        }

        // ---------- Exact orientation ----------

        /// <summary>1 if c is left of the line a-b, -1 if right, 0 if on it. Exact, except for underflow.</summary>
        internal static int Orientation(double ax, double ay, double bx, double by, double cx, double cy)
        {
            double left = (ax - cx) * (by - cy);
            double right = (ay - cy) * (bx - cx);
            double det = left - right;
            // Error bound of Shewchuk, "Adaptive Precision Floating-Point Arithmetic", ccwerrboundA.
            if (Math.Abs(det) > 3.3306690738754716e-16 * (Math.Abs(left) + Math.Abs(right)))
                return det > 0.0 ? 1 : -1;
            return OrientationExact(ax, ay, bx, by, cx, cy);
        }

        private static int OrientationExact(double ax, double ay, double bx, double by, double cx, double cy)
        {
            Span<double> sum = stackalloc double[12]; // non-overlapping, smallest first
            int count = 0;
            AddProduct(sum, ref count, ax, by);
            AddProduct(sum, ref count, -ay, bx);
            AddProduct(sum, ref count, bx, cy);
            AddProduct(sum, ref count, -by, cx);
            AddProduct(sum, ref count, cx, ay);
            AddProduct(sum, ref count, -cy, ax);
            return count == 0 ? 0 : Math.Sign(sum[count - 1]);
        }

        private static void AddProduct(Span<double> sum, ref int count, double a, double b)
        {
            const double Splitter = 134217729.0; // 2^27 + 1
            double p = a * b;
            double t = Splitter * a, aHigh = t - (t - a), aLow = a - aHigh;
            t = Splitter * b;
            double bHigh = t - (t - b), bLow = b - bHigh;
            double error = aLow * bLow - (p - aHigh * bHigh - aLow * bHigh - aHigh * bLow);
            Add(sum, ref count, error);
            Add(sum, ref count, p);
        }

        private static void Add(Span<double> sum, ref int count, double value)
        {
            int write = 0;
            for (int i = 0; i < count; i++)
            {
                double s = value + sum[i];
                double v = s - value;
                double error = (value - (s - v)) + (sum[i] - v);
                if (error != 0.0) sum[write++] = error;
                value = s;
            }

            if (value != 0.0) sum[write++] = value;
            count = write;
        }
    }
}

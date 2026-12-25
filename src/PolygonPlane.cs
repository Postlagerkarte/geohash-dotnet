using System;
using System.Collections.Generic;

namespace Geohash
{
    /// <summary>
    /// The rings of a polygon in a plane where no edge jumps at the date line: X can go beyond +/-180. Rings are open
    /// here (no closing vertex) and without repeated points. Ring r (0 = exterior) is [RingStart[r], RingStart[r + 1]).
    /// </summary>
    /// <remarks>
    /// A ring around a pole does not close in this plane: it ends 360 degrees further east. It is repeated until it
    /// passes the window from -180 to 180 on both sides, and then closed beyond the pole. The closing edges are outside
    /// the area where cells and points can be, so they never count as a border. Holes are repeated in the same way.
    /// </remarks>
    internal sealed class PolygonPlane
    {
        // Latitudes for the closing edges, on the side of the pole. A hole must close inside the exterior ring.
        private const double ExteriorCap = 100.0, HoleCap = 95.0;

        internal double[] X = Array.Empty<double>();
        internal double[] Y = Array.Empty<double>();
        internal int[] RingStart = { 0 };
        internal double MinX, MaxX, MinY, MaxY;
        private int _count;

        // A ring laid out with continuous longitudes.
        private readonly struct Extent
        {
            internal readonly int Winding; // full turns between the first point and the closing point
            internal readonly double Min, Max;
            internal readonly bool HasFullTurn; // has an edge between -180 and 180

            internal Extent(int winding, double min, double max, bool hasFullTurn)
            {
                Winding = winding;
                Min = min;
                Max = max;
                HasFullTurn = hasFullTurn;
            }
        }

        // A ring and the copies of it that reach the window from -180 to 180.
        private readonly struct Copies
        {
            internal readonly GeoPoint[] Ring;
            internal readonly bool AroundPole, FullTurnIsStep;
            internal readonly int First, Last;
            internal readonly double Min, Max;

            internal Copies(GeoPoint[] ring, bool aroundPole, bool fullTurnIsStep, double from, double to)
            {
                Ring = ring;
                AroundPole = aroundPole;
                FullTurnIsStep = fullTurnIsStep;
                Extent extent = Unroll(ring, 0, fullTurnIsStep);
                First = (int)Math.Ceiling((from - extent.Max) / 360.0);
                Last = (int)Math.Floor((to - extent.Min) / 360.0);
                Min = extent.Min + 360.0 * First;
                Max = extent.Max + 360.0 * Last;
            }

            internal int MaxVertexCount => checked((Last - First + 1) * (Ring.Length - 1) + 3);
        }

        /// <summary>Lays out closed rings and checks that they form a valid polygon.</summary>
        internal static PolygonPlane Create(GeoPoint[] exterior, List<GeoPoint[]> holes)
        {
            bool isRegular = TryGetRegular(exterior, out bool fullTurnIsStep, out Extent extent);
            int pole = isRegular && fullTurnIsStep ? 0 : FindPole(exterior);
            if (!isRegular && pole == 0)
            {
                throw new ArgumentException(
                    "A polygon ring goes around the Earth and is not on one side of the equator, so it is not clear " +
                    "which pole is inside. Add points at longitude -180 and 180 on the latitude of the pole.",
                    "exteriorRing");
            }

            PolygonPlane plane = pole != 0 && IsAroundPole(exterior, pole, "exteriorRing")
                ? CreateAroundPole(exterior, holes, pole)
                : CreateRegular(exterior, fullTurnIsStep, extent, holes);
            if (FindError(plane) is { } error)
            {
                throw new ArgumentException(
                    "Polygon must be valid: " + error,
                    error.StartsWith("a hole", StringComparison.Ordinal) ? "holes" : "exteriorRing");
            }

            return plane;
        }

        private static string? FindError(PolygonPlane plane) =>
            PolygonTopology.FindError(plane.X, plane.Y, plane.RingStart);

        // One edge between -180 and 180 has two meanings: a step over the date line, which leaves a ring around the
        // pole, or a line around the world, as in a ring that follows the pole itself. Usually only one of them gives
        // a valid ring. The two areas have nothing in common, so there is no guess if both do.
        private static bool IsAroundPole(GeoPoint[] ring, int pole, string parameterName)
        {
            int winding = Unroll(ring, 0, true).Winding;
            if (winding == 0) return false;
            if (Math.Abs(winding) > 1)
                throw new ArgumentException("Polygon must be valid: a ring goes around the Earth more than once.", parameterName);
            if (!TryGetRegular(ring, out bool fullTurnIsStep, out Extent extent)) return true;

            var noHoles = new List<GeoPoint[]>();
            if (FindError(CreateAroundPole(ring, noHoles, pole)) != null) return false;
            if (FindError(CreateRegular(ring, fullTurnIsStep, extent, noHoles)) != null) return true;
            throw new ArgumentException(
                "A ring has one edge between longitude -180 and 180, and it is not clear if that edge goes around the " +
                "Earth. If it does, add a point at longitude 0 on it. If the ring goes around a pole instead, add " +
                "points at longitude -180 and 180 on the latitude of the pole.",
                parameterName);
        }

        // ---------- Rings that close in the plane ----------

        private static PolygonPlane CreateRegular(
            GeoPoint[] exterior, bool fullTurnIsStep, Extent extent, List<GeoPoint[]> holes)
        {
            // A polygon completely on the far side belongs to the regular range.
            int turn = extent.Max <= -180.0 ? 1 : extent.Min >= 180.0 ? -1 : 0;
            if (turn != 0) extent = Unroll(exterior, turn, fullTurnIsStep);
            if (extent.Max - extent.Min > 360.0)
                throw new ArgumentException("Polygon must not span more than 360 degrees of longitude.", "exteriorRing");

            int capacity = exterior.Length - 1;
            foreach (GeoPoint[] hole in holes) capacity += hole.Length - 1;
            var plane = new PolygonPlane(capacity, holes.Count + 1) { MinX = extent.Min, MaxX = extent.Max };
            plane.SetLatitudeRange(exterior);
            plane.AddRegular(0, exterior, turn, fullTurnIsStep);

            for (int h = 0; h < holes.Count; h++)
            {
                if (!TryGetRegular(holes[h], out bool isStep, out _))
                {
                    throw new ArgumentException(
                        "A hole goes around a pole. That needs an exterior ring around the same pole, without points " +
                        "along the pole itself.",
                        nameof(holes));
                }

                plane.AddRegular(h + 1, holes[h], plane.GetHoleTurn(holes[h], isStep), isStep);
            }

            plane.Trim();
            return plane;
        }

        // The turn that puts a hole into the longitude range of the exterior ring.
        private int GetHoleTurn(GeoPoint[] hole, bool fullTurnIsStep)
        {
            for (int turn = -2; turn <= 2; turn++)
            {
                Extent extent = Unroll(hole, turn, fullTurnIsStep);
                if (extent.Min >= MinX && extent.Max <= MaxX) return turn;
            }

            // A polygon around the whole world has a border where it starts and ends, and the hole lies across it.
            if (MaxX - MinX >= 360.0)
            {
                throw new ArgumentException(
                    "A hole crosses the longitude where a polygon around the whole world starts and ends. " +
                    "Use two polygons, for example one per hemisphere.",
                    "holes");
            }

            return 0; // not in the exterior ring: the topology check rejects it
        }

        // ---------- Rings around a pole ----------

        private static PolygonPlane CreateAroundPole(GeoPoint[] exterior, List<GeoPoint[]> holes, int pole)
        {
            // The exterior ring must also enclose the parts of the holes that stick out of the window.
            double from = -180.0, to = 180.0;
            var holeCopies = new List<Copies>(holes.Count);
            int capacity = 0;
            foreach (GeoPoint[] hole in holes)
            {
                Copies copies;
                if (IsAroundPole(hole, pole, nameof(holes)))
                {
                    copies = new Copies(StartAtPole(hole, pole), true, true, -180.0, 180.0);
                }
                else
                {
                    TryGetRegular(hole, out bool isStep, out _);
                    copies = new Copies(hole, false, isStep, -180.0, 180.0);
                }

                holeCopies.Add(copies);
                capacity = checked(capacity + copies.MaxVertexCount);
                from = Math.Min(from, copies.Min);
                to = Math.Max(to, copies.Max);
            }

            var ring = new Copies(StartAtPole(exterior, pole), true, true, from, to);
            int ringCount = 1;
            foreach (Copies copies in holeCopies) ringCount += copies.AroundPole ? 1 : copies.Last - copies.First + 1;

            var plane = new PolygonPlane(checked(capacity + ring.MaxVertexCount), ringCount) { MinX = -180.0, MaxX = 180.0 };
            plane.SetLatitudeRange(exterior);
            if (pole > 0) plane.MaxY = 90.0;
            else plane.MinY = -90.0;

            int r = 0;
            plane.AddAroundPole(r++, ring, pole * ExteriorCap);
            foreach (Copies copies in holeCopies)
            {
                if (copies.AroundPole)
                {
                    plane.AddAroundPole(r++, copies, pole * HoleCap);
                    continue;
                }

                for (int turn = copies.First; turn <= copies.Last; turn++)
                    plane.AddRegular(r++, copies.Ring, turn, copies.FullTurnIsStep);
            }

            plane.Trim();
            return plane;
        }

        // The pole inside a ring that goes around the Earth: 1 north, -1 south, 0 not clear.
        private static int FindPole(GeoPoint[] ring)
        {
            double min = ring[0].Latitude, max = min;
            foreach (GeoPoint point in ring)
            {
                min = Math.Min(min, point.Latitude);
                max = Math.Max(max, point.Latitude);
            }

            return min >= 0.0 && max > 0.0 ? 1 : max <= 0.0 && min < 0.0 ? -1 : 0;
        }

        // The same closed ring, going east, from the point that is nearest to the pole. Nothing of the ring is between
        // this point and the pole, so the closing edges do not cross it.
        private static GeoPoint[] StartAtPole(GeoPoint[] ring, int pole)
        {
            int winding = Unroll(ring, 0, true).Winding;
            int n = ring.Length - 1, start = 0;
            for (int i = 1; i < n; i++)
                if (ring[i].Latitude * pole > ring[start].Latitude * pole) start = i;

            var result = new GeoPoint[n + 1];
            for (int i = 0; i <= n; i++)
                result[i] = ring[(start + (winding > 0 ? i : n - i)) % n];
            return result;
        }

        private void AddAroundPole(int r, in Copies copies, double cap)
        {
            int start = _count;
            for (int turn = copies.First; turn <= copies.Last; turn++)
                Unroll(copies.Ring, turn, true, this, start);

            double end = copies.Ring[0].Longitude + 360.0 * (copies.Last + 1);
            Add(start, end, copies.Ring[0].Latitude);
            Add(start, end, cap);
            Add(start, X[start], cap);
            RingStart[r + 1] = _count;
        }

        // ---------- Shared ----------

        private PolygonPlane(int capacity, int ringCount)
        {
            X = new double[capacity];
            Y = new double[capacity];
            RingStart = new int[ringCount + 1];
        }

        // False if the ring goes around a pole. An edge between -180 and 180 is one step over the date line if that
        // gives a closed ring with some width. Otherwise it goes around the world, as in a ring for the whole world.
        private static bool TryGetRegular(GeoPoint[] ring, out bool fullTurnIsStep, out Extent extent)
        {
            extent = Unroll(ring, 0, true);
            fullTurnIsStep = extent.Winding == 0 && (!extent.HasFullTurn || extent.Max > extent.Min);
            if (fullTurnIsStep) return true;
            if (!extent.HasFullTurn) return false;

            extent = Unroll(ring, 0, false);
            return extent.Winding == 0 && extent.Max > extent.Min;
        }

        // Walks along a closed ring with continuous longitudes, and adds the points without the closing one to the plane.
        private static Extent Unroll(
            GeoPoint[] ring, int turn, bool fullTurnIsStep, PolygonPlane? plane = null, int start = 0)
        {
            int firstTurn = turn;
            bool hasFullTurn = false;
            double previous = ring[0].Longitude;
            double min = double.PositiveInfinity, max = double.NegativeInfinity;
            for (int i = 0; i < ring.Length; i++)
            {
                double longitude = ring[i].Longitude, diff = longitude - previous;
                previous = longitude;
                if (diff > 180.0 || diff < -180.0)
                {
                    bool isFullTurn = Math.Abs(diff) >= 360.0;
                    hasFullTurn |= isFullTurn;
                    if (fullTurnIsStep || !isFullTurn) turn -= Math.Sign(diff);
                }

                double x = longitude + 360.0 * turn; // -0.0 becomes 0.0
                if (x < min) min = x;
                if (x > max) max = x;
                if (plane != null && i < ring.Length - 1) plane.Add(start, x, ring[i].Latitude + 0.0);
            }

            return new Extent(turn - firstTurn, min, max, hasFullTurn);
        }

        private void AddRegular(int r, GeoPoint[] ring, int turn, bool fullTurnIsStep)
        {
            int start = _count;
            Unroll(ring, turn, fullTurnIsStep, this, start);
            if (_count - start > 1 && X[_count - 1] == X[start] && Y[_count - 1] == Y[start]) _count--;
            RingStart[r + 1] = _count;
        }

        // Adds a point of the ring that begins at start, unless it repeats the previous one.
        private void Add(int start, double x, double y)
        {
            if (_count > start && X[_count - 1] == x && Y[_count - 1] == y) return;
            X[_count] = x;
            Y[_count++] = y;
        }

        private void SetLatitudeRange(GeoPoint[] exterior)
        {
            double min = exterior[0].Latitude, max = min;
            foreach (GeoPoint point in exterior)
            {
                double latitude = point.Latitude;
                if (latitude < min) min = latitude;
                if (latitude > max) max = latitude;
            }

            MinY = min;
            MaxY = max;
        }

        private void Trim()
        {
            if (_count == X.Length) return;
            Array.Resize(ref X, _count);
            Array.Resize(ref Y, _count);
        }
    }
}

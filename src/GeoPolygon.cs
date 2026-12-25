using System;
using System.Collections.Generic;

namespace Geohash
{
    /// <summary>
    /// An immutable polygon in latitude/longitude degrees: one outer ring and optional holes. Edges are straight in
    /// degrees. An edge that spans more than 180 degrees of longitude crosses the date line.
    /// </summary>
    /// <remarks>
    /// Rings can be open or closed and can have either orientation. All checks run in the constructor, so an instance
    /// is always valid. Instances are thread-safe.
    /// </remarks>
    public sealed class GeoPolygon
    {
        /// <summary>A polygon without any points.</summary>
        public static GeoPolygon Empty { get; } = new GeoPolygon(Array.Empty<GeoPoint>());

        // Vertices of all rings in a plane where no edge jumps: X can go beyond +/-180. Rings are open here (no closing
        // vertex) and without repeated points. Ring r (0 = exterior) is [RingStart[r], RingStart[r + 1]).
        internal readonly double[] X;
        internal readonly double[] Y;
        internal readonly int[] RingStart;
        internal readonly double MinX, MaxX, MinY, MaxY;

        /// <summary>Creates a polygon and checks that it is valid.</summary>
        /// <param name="exteriorRing">Outer ring. The closing point is optional.</param>
        /// <param name="holes">Inner rings, or null. Empty rings are ignored.</param>
        /// <exception cref="ArgumentNullException"><paramref name="exteriorRing"/> is null.</exception>
        /// <exception cref="ArgumentException">
        /// A coordinate is not finite or out of range, a ring goes around a pole, or the rings do not form a valid
        /// polygon: they cross, overlap or touch themselves, or a hole is not inside the outer ring.
        /// </exception>
        public GeoPolygon(IEnumerable<GeoPoint> exteriorRing, IEnumerable<IEnumerable<GeoPoint>>? holes = null)
        {
            if (exteriorRing == null) throw new ArgumentNullException(nameof(exteriorRing));

            var xs = new List<double>();
            var ys = new List<double>();
            var starts = new List<int> { 0 };

            ExteriorRing = ReadRing(exteriorRing, xs, ys, nameof(exteriorRing));
            int exteriorCount = xs.Count;
            if (exteriorCount > 0)
            {
                int[]? turns = Unwrap(xs, 0, nameof(exteriorRing));
                GetRange(xs, 0, turns, 0, out MinX, out MaxX);

                // A polygon completely on the far side belongs to the regular range.
                int turn = MaxX <= -180.0 ? 1 : MinX >= 180.0 ? -1 : 0;
                Append(xs, ys, 0, turns, turn);
                GetRange(xs, 0, null, 0, out MinX, out MaxX);
                if (MaxX - MinX > 360.0)
                    throw new ArgumentException("Polygon must not span more than 360 degrees of longitude.", nameof(exteriorRing));

                MinY = double.PositiveInfinity;
                MaxY = double.NegativeInfinity;
                foreach (double y in ys)
                {
                    MinY = Math.Min(MinY, y);
                    MaxY = Math.Max(MaxY, y);
                }

                starts.Add(xs.Count);
            }

            var holeRings = new List<IReadOnlyList<GeoPoint>>();
            if (holes != null)
            {
                foreach (var hole in holes)
                {
                    if (hole == null) throw new ArgumentException("A hole must not be null.", nameof(holes));

                    int start = xs.Count;
                    IReadOnlyList<GeoPoint> ring = ReadRing(hole, xs, ys, nameof(holes));
                    if (ring.Count == 0) continue;
                    if (exteriorCount == 0)
                        throw new ArgumentException("A polygon without an exterior ring cannot have holes.", nameof(holes));

                    int[]? turns = Unwrap(xs, start, nameof(holes));
                    Append(xs, ys, start, turns, GetHoleTurn(xs, start, turns));
                    starts.Add(xs.Count);
                    holeRings.Add(ring);
                }
            }

            Holes = holeRings.AsReadOnly();
            X = xs.ToArray();
            Y = ys.ToArray();
            RingStart = starts.ToArray();

            if (exteriorCount > 0 && PolygonTopology.FindError(X, Y, RingStart) is { } error)
            {
                throw new ArgumentException(
                    "Polygon must be valid: " + error,
                    error.StartsWith("a hole", StringComparison.Ordinal) ? nameof(holes) : nameof(exteriorRing));
            }
        }

        /// <summary>The outer ring as given, but always closed: the last point equals the first.</summary>
        public IReadOnlyList<GeoPoint> ExteriorRing { get; }

        /// <summary>The holes as given, but always closed.</summary>
        public IReadOnlyList<IReadOnlyList<GeoPoint>> Holes { get; }

        /// <summary>True if the polygon has no points.</summary>
        public bool IsEmpty => X.Length == 0;

        /// <summary>Exact test if a point is in the polygon. Points on a border, also of a hole, are included.</summary>
        /// <param name="latitude">Outside ±90 the result is false.</param>
        /// <param name="longitude">Outside ±180 the value is wrapped.</param>
        /// <exception cref="ArgumentOutOfRangeException">A value is not finite.</exception>
        public bool Contains(double latitude, double longitude)
        {
            if (!GeographicMath.IsFinite(latitude))
                throw new ArgumentOutOfRangeException(nameof(latitude), latitude, "Latitude must be finite.");
            if (!GeographicMath.IsFinite(longitude))
                throw new ArgumentOutOfRangeException(nameof(longitude), longitude, "Longitude must be finite.");

            if (IsEmpty || latitude < MinY || latitude > MaxY) return false;
            if (longitude < -180.0 || longitude > 180.0) longitude = GeographicMath.NormalizeLongitude(longitude);

            for (int turn = -1; turn <= 1; turn++)
            {
                double x = longitude + 360.0 * turn;
                if (x >= MinX && x <= MaxX && ContainsPlanar(x, latitude)) return true;
            }

            return false;
        }

        private bool ContainsPlanar(double px, double py)
        {
            bool inside = false;
            for (int r = 0; r + 1 < RingStart.Length; r++)
            {
                int end = RingStart[r + 1];
                for (int i = RingStart[r], j = end - 1; i < end; j = i++)
                {
                    double ax = X[j], ay = Y[j], bx = X[i], by = Y[i];
                    if (Math.Max(ay, by) < py || Math.Min(ay, by) > py || Math.Max(ax, bx) < px) continue;

                    int side = PolygonTopology.Orientation(ax, ay, bx, by, px, py);
                    if (side == 0 && Math.Min(ax, bx) <= px) return true;
                    if (ay <= py != by <= py && side > 0 == by > ay) inside = !inside;
                }
            }

            return inside;
        }

        // Checks and appends the points of a ring, without the closing point. Returns the closed ring.
        private static IReadOnlyList<GeoPoint> ReadRing(
            IEnumerable<GeoPoint> ring, List<double> xs, List<double> ys, string parameterName)
        {
            var points = new List<GeoPoint>(ring);
            if (points.Count == 0) return Array.Empty<GeoPoint>();
            if (points.Count == 1 || points[0] != points[points.Count - 1]) points.Add(points[0]);

            for (int i = 0; i < points.Count; i++)
            {
                var (latitude, longitude) = points[i];
                if (!GeographicMath.IsFinite(latitude) || !GeographicMath.IsFinite(longitude))
                    throw new ArgumentException("Polygon coordinates must be finite.", parameterName);
                if (latitude < -90.0 || latitude > 90.0)
                    throw new ArgumentException(
                        "Polygon latitude must be between -90 and 90. Check the order of latitude and longitude.",
                        parameterName);
                if (longitude < -180.0 || longitude > 180.0)
                    throw new ArgumentException(
                        "Polygon longitude must be between -180 and 180. " +
                        "Represent antimeridian crossings using coordinates within that range.",
                        parameterName);

                if (i == points.Count - 1) break;
                xs.Add(longitude + 0.0); // -0.0 becomes 0.0
                ys.Add(latitude + 0.0);
            }

            return points.AsReadOnly();
        }

        // Number of full turns to add to each longitude so that no edge jumps. Null: nothing to add.
        private static int[]? Unwrap(List<double> xs, int start, string parameterName)
        {
            bool jump = false;
            for (int i = start, j = xs.Count - 1; i < xs.Count; j = i++)
                jump |= Math.Abs(xs[i] - xs[j]) > 180.0;
            if (!jump) return null;

            // An edge between -180 and 180 is one step over the date line if that gives a closed ring with some width.
            // Otherwise it goes around the world, as in a ring for the whole world or for Antarctica.
            var turns = new int[xs.Count - start];
            if (TryUnwrap(xs, start, turns, fullTurnIsStep: true) || TryUnwrap(xs, start, turns, fullTurnIsStep: false))
                return turns;

            throw new ArgumentException(
                "A polygon ring goes around a pole. Add points at longitude -180 and 180 on the latitude of the pole.",
                parameterName);
        }

        private static bool TryUnwrap(List<double> xs, int start, int[] turns, bool fullTurnIsStep)
        {
            int turn = 0;
            double min = xs[start], max = min;
            for (int i = 1; i <= turns.Length; i++)
            {
                double x = xs[start + i % turns.Length];
                double diff = x - xs[start + i - 1];
                if (Math.Abs(diff) > 180.0 && (fullTurnIsStep || Math.Abs(diff) < 360.0))
                    turn -= Math.Sign(diff);
                if (i == turns.Length) break;

                turns[i] = turn;
                min = Math.Min(min, x + 360.0 * turn);
                max = Math.Max(max, x + 360.0 * turn);
            }

            return turn == 0 && max > min;
        }

        private static void GetRange(List<double> xs, int start, int[]? turns, int extraTurn, out double min, out double max)
        {
            min = double.PositiveInfinity;
            max = double.NegativeInfinity;
            for (int i = start; i < xs.Count; i++)
            {
                double x = xs[i] + 360.0 * ((turns?[i - start] ?? 0) + extraTurn);
                min = Math.Min(min, x);
                max = Math.Max(max, x);
            }
        }

        // The turn that puts a hole into the longitude range of the exterior ring.
        private int GetHoleTurn(List<double> xs, int start, int[]? turns)
        {
            for (int extra = -2; extra <= 2; extra++)
            {
                GetRange(xs, start, turns, extra, out double min, out double max);
                if (min >= MinX && max <= MaxX) return extra;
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

        // Applies the turns and removes repeated points, in place.
        private static void Append(List<double> xs, List<double> ys, int start, int[]? turns, int extraTurn)
        {
            int write = start;
            for (int i = start; i < xs.Count; i++)
            {
                double x = xs[i] + 360.0 * ((turns?[i - start] ?? 0) + extraTurn);
                double y = ys[i];
                if (write > start && xs[write - 1] == x && ys[write - 1] == y) continue;
                xs[write] = x;
                ys[write++] = y;
            }

            if (write - start > 1 && xs[write - 1] == xs[start] && ys[write - 1] == ys[start]) write--;
            xs.RemoveRange(write, xs.Count - write);
            ys.RemoveRange(write, ys.Count - write);
        }
    }
}

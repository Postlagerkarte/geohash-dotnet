using System;
using System.Collections.Generic;

namespace Geohash
{
    /// <summary>
    /// An immutable polygon in latitude/longitude degrees: one outer ring and optional holes. Edges are straight in
    /// degrees. An edge that spans more than 180 degrees of longitude crosses the date line. A ring that goes around the
    /// Earth on one side of the equator encloses the pole on that side.
    /// </summary>
    /// <remarks>
    /// Rings can be open or closed and can have either orientation. All checks run in the constructor, so an instance
    /// is always valid. Instances are thread-safe.
    /// </remarks>
    public sealed class GeoPolygon
    {
        /// <summary>A polygon without any points.</summary>
        public static GeoPolygon Empty { get; } = new GeoPolygon(Array.Empty<GeoPoint>());

        // The rings as PolygonPlane lays them out: X can go beyond +/-180.
        internal readonly double[] X;
        internal readonly double[] Y;
        internal readonly int[] RingStart;
        internal readonly double MinX, MaxX, MinY, MaxY;

        /// <summary>Creates a polygon and checks that it is valid.</summary>
        /// <param name="exteriorRing">Outer ring. The closing point is optional.</param>
        /// <param name="holes">Inner rings, or null. Empty rings are ignored.</param>
        /// <exception cref="ArgumentNullException"><paramref name="exteriorRing"/> is null.</exception>
        /// <exception cref="ArgumentException">
        /// A coordinate is not finite or out of range, a ring goes around the Earth on both sides of the equator, or the
        /// rings do not form a valid polygon: they cross, overlap or touch themselves, or a hole is not inside the outer
        /// ring.
        /// </exception>
        public GeoPolygon(IEnumerable<GeoPoint> exteriorRing, IEnumerable<IEnumerable<GeoPoint>>? holes = null)
        {
            if (exteriorRing == null) throw new ArgumentNullException(nameof(exteriorRing));

            GeoPoint[] exterior = ReadRing(exteriorRing, nameof(exteriorRing));
            var holeRings = new List<GeoPoint[]>();
            if (holes != null)
            {
                foreach (var hole in holes)
                {
                    if (hole == null) throw new ArgumentException("A hole must not be null.", nameof(holes));

                    GeoPoint[] ring = ReadRing(hole, nameof(holes));
                    if (ring.Length == 0) continue;
                    if (exterior.Length == 0)
                        throw new ArgumentException("A polygon without an exterior ring cannot have holes.", nameof(holes));
                    holeRings.Add(ring);
                }
            }

            ExteriorRing = Array.AsReadOnly(exterior);
            Holes = Array.AsReadOnly(holeRings.ConvertAll(ring => (IReadOnlyList<GeoPoint>)Array.AsReadOnly(ring)).ToArray());
            if (exterior.Length == 0)
            {
                X = Y = Array.Empty<double>();
                RingStart = new[] { 0 };
                return;
            }

            PolygonPlane plane = PolygonPlane.Create(exterior, holeRings);
            X = plane.X;
            Y = plane.Y;
            RingStart = plane.RingStart;
            MinX = plane.MinX;
            MaxX = plane.MaxX;
            MinY = plane.MinY;
            MaxY = plane.MaxY;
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

        // Copies and checks the points of a ring, and closes it.
        private static GeoPoint[] ReadRing(IEnumerable<GeoPoint> ring, string parameterName)
        {
            IList<GeoPoint> source = ring as IList<GeoPoint> ?? new List<GeoPoint>(ring);
            int count = source.Count;
            if (count == 0) return Array.Empty<GeoPoint>();

            bool isClosed = count > 1 && source[0] == source[count - 1];
            var points = new GeoPoint[isClosed ? count : count + 1];
            source.CopyTo(points, 0);
            points[points.Length - 1] = points[0];

            foreach (var (latitude, longitude) in points)
            {
                if (latitude >= -90.0 && latitude <= 90.0 && longitude >= -180.0 && longitude <= 180.0) continue;
                if (!GeographicMath.IsFinite(latitude) || !GeographicMath.IsFinite(longitude))
                    throw new ArgumentException("Polygon coordinates must be finite.", parameterName);
                if (latitude < -90.0 || latitude > 90.0)
                    throw new ArgumentException(
                        "Polygon latitude must be between -90 and 90. Check the order of latitude and longitude.",
                        parameterName);
                throw new ArgumentException(
                    "Polygon longitude must be between -180 and 180. " +
                    "Represent antimeridian crossings using coordinates within that range.",
                    parameterName);
            }

            return points;
        }
    }
}

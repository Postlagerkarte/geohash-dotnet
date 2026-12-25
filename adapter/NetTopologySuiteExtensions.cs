using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NetTopologySuite.Geometries;

namespace Geohash
{
    /// <summary>Lets <see cref="PolygonHasher"/> take NetTopologySuite polygons (x = longitude, y = latitude).</summary>
    public static class NetTopologySuiteExtensions
    {
        /// <summary>
        /// Generates geohashes covering a NetTopologySuite polygon. If you hash the same polygon more than once, call
        /// <see cref="ToGeoPolygon"/> once and use the result: the conversion checks the polygon every time.
        /// </summary>
        /// <param name="hasher">The hasher.</param>
        /// <param name="polygon">The area to cover. It can cross the date line.</param>
        /// <param name="geohashPrecision">1–12; each level multiplies the cell count by 32.</param>
        /// <param name="geohashInclusionCriteria">
        /// <see cref="GeohashInclusionCriteria.Intersects"/> returns every cell that the polygon touches, so no point of the
        /// polygon is missed. <see cref="GeohashInclusionCriteria.Contains"/> returns only cells that are completely inside,
        /// and nothing if the polygon is smaller than a cell.
        /// </param>
        /// <param name="progress">Reports 0.0 to 1.0; updates throttled to 1% increments.</param>
        /// <param name="cancellationToken">Token to cancel the operation.</param>
        /// <param name="maxCandidateCells">Safety limit on the number of bounding-grid cells examined (must be positive).</param>
        /// <returns>Set of geohash strings covering the polygon.</returns>
        /// <exception cref="ArgumentException">The polygon is not valid, or the candidate-cell limit is exceeded.</exception>
        public static HashSet<string> GetHashes(
            this PolygonHasher hasher,
            Polygon polygon,
            int geohashPrecision,
            GeohashInclusionCriteria geohashInclusionCriteria,
            IProgress<double>? progress = null,
            CancellationToken cancellationToken = default,
            long maxCandidateCells = 10_000_000)
        {
            if (hasher == null) throw new ArgumentNullException(nameof(hasher));
            return hasher.GetHashes(
                polygon.ToGeoPolygon(), geohashPrecision, geohashInclusionCriteria, progress, cancellationToken, maxCandidateCells);
        }

        /// <summary>Copies the rings of a NetTopologySuite polygon. Z and M values are dropped.</summary>
        /// <param name="polygon">Longitudes (x) within ±180, latitudes (y) within ±90.</param>
        /// <exception cref="ArgumentException">The polygon is not valid.</exception>
        public static GeoPolygon ToGeoPolygon(this Polygon polygon)
        {
            if (polygon == null) throw new ArgumentNullException(nameof(polygon));

            try
            {
                return new GeoPolygon(GetPoints(polygon.ExteriorRing), polygon.InteriorRings.Select(GetPoints));
            }
            catch (ArgumentException e)
            {
                // Name the argument that the caller knows.
                string suffix = new ArgumentException(string.Empty, e.ParamName).Message;
                throw new ArgumentException(e.Message.Replace(suffix, string.Empty), nameof(polygon), e);
            }
        }

        private static GeoPoint[] GetPoints(LineString ring)
        {
            CoordinateSequence sequence = ring.CoordinateSequence;
            var points = new GeoPoint[sequence.Count];
            for (int i = 0; i < points.Length; i++)
                points[i] = new GeoPoint(sequence.GetY(i), sequence.GetX(i));
            return points;
        }
    }
}

#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NetTopologySuite.Geometries;

namespace Geohash
{
    /// <summary>Test helper for converting NetTopologySuite polygons (x = longitude, y = latitude) to <see cref="GeoPolygon"/>.</summary>
    internal static class NetTopologySuiteTestExtensions
    {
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

        public static GeoPolygon ToGeoPolygon(this Polygon polygon)
        {
            if (polygon == null) throw new ArgumentNullException(nameof(polygon));

            return new GeoPolygon(GetPoints(polygon.ExteriorRing), polygon.InteriorRings.Select(GetPoints));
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

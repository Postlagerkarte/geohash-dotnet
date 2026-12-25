using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NetTopologySuite.Geometries;
using Xunit;

namespace Geohash.Tests
{
    /// <summary>
    /// End-to-end checks of what the library is typically used for.
    /// Results are compared with an independent brute-force answer, not with stored output.
    /// </summary>
    public sealed class TypicalUsageTests
    {
        private const double BerlinLat = 52.5163;
        private const double BerlinLng = 13.3777;

        private readonly Geohasher _geohasher = new Geohasher();
        private readonly RadiusHasher _radiusHasher = new RadiusHasher();
        private readonly PolygonHasher _polygonHasher = new PolygonHasher();
        private readonly GeohashCompressor _compressor = new GeohashCompressor();

        [Theory]
        [InlineData(52.5163, 13.3777)]    // Berlin
        [InlineData(40.7128, -74.0060)]   // New York
        [InlineData(-33.8688, 151.2093)]  // Sydney
        [InlineData(-22.9068, -43.1729)]  // Rio de Janeiro
        public void EncodeThenDecode_ReturnsACellAroundTheOriginalPoint(double lat, double lng)
        {
            for (int precision = 1; precision <= 12; precision++)
            {
                string hash = _geohasher.Encode(lat, lng, precision);
                BoundingBox box = _geohasher.GetBoundingBox(hash);
                var (centerLat, centerLng) = _geohasher.Decode(hash);

                Assert.Equal(precision, hash.Length);
                Assert.InRange(lat, box.MinLat, box.MaxLat);
                Assert.InRange(lng, box.MinLng, box.MaxLng);
                Assert.Equal(hash, _geohasher.Encode(centerLat, centerLng, precision));
            }
        }

        [Theory]
        [InlineData(500, 7)]
        [InlineData(1_500, 6)]
        [InlineData(5_000, 5)]
        public void NearbySearch_WithGeohashIndex_FindsSamePlacesAsFullScan(double radius, int precision)
        {
            var places = PointsAroundBerlin(5_000);
            var index = places.ToLookup(p => _geohasher.Encode(p.Lat, p.Lng, precision));

            var expected = places.Where(p => DistanceToCenter(p) <= radius).ToHashSet();
            var actual = _radiusHasher.GetHashes(BerlinLat, BerlinLng, radius, precision)
                .SelectMany(cell => index[cell])
                .Where(p => DistanceToCenter(p) <= radius)
                .ToHashSet();

            Assert.NotEmpty(expected);
            Assert.True(expected.SetEquals(actual));
        }

        [Fact]
        public void NearbySearch_WithSuggestedPrecision_FindsSamePlacesAsFullScan()
        {
            const double radius = 2_000;
            var places = PointsAroundBerlin(5_000);

            int precision = RadiusHasher.GetPrecisionForRadius(radius, BerlinLat);
            var cells = _radiusHasher.GetHashes(BerlinLat, BerlinLng, radius, precision);

            var expected = places.Where(p => DistanceToCenter(p) <= radius).ToList();
            Assert.NotEmpty(expected);
            Assert.All(expected, p => Assert.Contains(_geohasher.Encode(p.Lat, p.Lng, precision), cells));
        }

        [Fact]
        public void Geofence_InnerAndEdgeCells_ClassifyPingsLikeExactDistance()
        {
            const double radius = 2_000;
            var inner = _radiusHasher.GetHashes(BerlinLat, BerlinLng, radius, 7, GeohashInclusionCriteria.Contains);
            var edge = _radiusHasher.GetHashes(BerlinLat, BerlinLng, radius, 7, GeohashInclusionCriteria.Intersects);
            edge.ExceptWith(inner);

            int decidedWithoutMath = 0;
            foreach (var ping in PointsAroundBerlin(5_000))
            {
                string cell = _geohasher.Encode(ping.Lat, ping.Lng, 7);
                bool exact = DistanceToCenter(ping) <= radius;

                if (inner.Contains(cell)) { Assert.True(exact); decidedWithoutMath++; }
                else if (!edge.Contains(cell)) Assert.False(exact);
            }

            Assert.True(decidedWithoutMath > 0);
        }

        [Fact]
        public void DeliveryZone_CompressedCoverage_AgreesWithThePolygon()
        {
            Polygon zone = CreateDeliveryZone();
            var maybe = _compressor.Compress(
                _polygonHasher.GetHashes(zone, 7, GeohashInclusionCriteria.Intersects)).ToHashSet();
            var certain = _compressor.Compress(
                _polygonHasher.GetHashes(zone, 7, GeohashInclusionCriteria.Contains)).ToHashSet();

            int inside = 0, outside = 0;
            foreach (var address in PointsAroundBerlin(5_000))
            {
                string hash = _geohasher.Encode(address.Lat, address.Lng, 7);
                if (zone.Contains(new Point(address.Lng, address.Lat)))
                {
                    Assert.True(IsCovered(maybe, hash));
                    inside++;
                }
                else
                {
                    Assert.False(IsCovered(certain, hash));
                    outside++;
                }
            }

            Assert.True(inside > 0 && outside > 0);
        }

        [Fact]
        public void CompressedCoverage_ExpandsBackToTheSameCells()
        {
            var cells = _polygonHasher.GetHashes(CreateDeliveryZone(), 7, GeohashInclusionCriteria.Intersects);
            List<string> compressed = _compressor.Compress(cells);

            IEnumerable<string> expanded = compressed;
            for (int length = 1; length < 7; length++)
                expanded = expanded.SelectMany(h => h.Length < 7 ? _geohasher.GetSubhashes(h) : new[] { h }).ToList();

            Assert.True(compressed.Count < cells.Count);
            Assert.Equal(cells.Count, expanded.Count());
            Assert.True(cells.SetEquals(expanded));
        }

        [Fact]
        public void CellAndItsNeighbors_ContainEveryPointWithinOneCellSize()
        {
            string home = _geohasher.Encode(BerlinLat, BerlinLng, 6);
            var block = _geohasher.GetNeighbors(home).Values.Append(home).ToHashSet();
            var (width, height) = RadiusHasher.GetCellSizeMeters(6, BerlinLat);
            double reach = Math.Min(width, height) * 0.99;

            var close = PointsAroundBerlin(5_000).Where(p => DistanceToCenter(p) <= reach).ToList();

            Assert.NotEmpty(close);
            Assert.All(close, p => Assert.Contains(_geohasher.Encode(p.Lat, p.Lng, 6), block));
        }

        [Fact]
        public void Heatmap_RollingUpToParents_GivesSameCountsAsCoarserEncoding()
        {
            var points = PointsAroundBerlin(5_000);
            var fine = points.GroupBy(p => _geohasher.Encode(p.Lat, p.Lng, 7)).ToDictionary(g => g.Key, g => g.Count());

            var rolledUp = fine.GroupBy(c => _geohasher.GetParent(c.Key))
                .ToDictionary(g => g.Key, g => g.Sum(c => c.Value));
            var direct = points.GroupBy(p => _geohasher.Encode(p.Lat, p.Lng, 6)).ToDictionary(g => g.Key, g => g.Count());

            Assert.Equal(direct.OrderBy(c => c.Key), rolledUp.OrderBy(c => c.Key));
        }

        [Fact]
        public void SharedInstances_UsedInParallel_GiveSameResultsAsSequentialCalls()
        {
            var points = PointsAroundBerlin(500);
            string Search((double Lat, double Lng) p) => string.Join(",",
                _compressor.Compress(_radiusHasher.GetHashes(p.Lat, p.Lng, 1_500, 6)));

            var expected = points.Select(Search).ToArray();
            var actual = new string[points.Length];
            Parallel.For(0, points.Length, i => actual[i] = Search(points[i]));

            Assert.Equal(expected, actual);
        }

        private static double DistanceToCenter((double Lat, double Lng) p) =>
            RadiusHasher.GetDistanceMeters(BerlinLat, BerlinLng, p.Lat, p.Lng);

        private static bool IsCovered(HashSet<string> cells, string hash) =>
            Enumerable.Range(1, hash.Length).Any(length => cells.Contains(hash.Substring(0, length)));

        // Fixed seed: the same points on every run, roughly 14 km x 14 km.
        private static (double Lat, double Lng)[] PointsAroundBerlin(int count)
        {
            var random = new Random(42);
            return Enumerable.Range(0, count)
                .Select(_ => (BerlinLat + (random.NextDouble() - 0.5) * 0.13,
                              BerlinLng + (random.NextDouble() - 0.5) * 0.21))
                .ToArray();
        }

        // An irregular zone with an area in the middle that is not served.
        private static Polygon CreateDeliveryZone()
        {
            var shell = new LinearRing(new[]
            {
                new Coordinate(13.31, 52.49), new Coordinate(13.36, 52.47), new Coordinate(13.43, 52.48),
                new Coordinate(13.46, 52.53), new Coordinate(13.40, 52.56), new Coordinate(13.33, 52.55),
                new Coordinate(13.31, 52.49)
            });
            var park = new LinearRing(new[]
            {
                new Coordinate(13.34, 52.508), new Coordinate(13.375, 52.508), new Coordinate(13.375, 52.518),
                new Coordinate(13.34, 52.518), new Coordinate(13.34, 52.508)
            });
            return new Polygon(shell, new[] { park });
        }
    }
}

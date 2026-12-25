using System;
using System.Collections.Generic;
using System.Linq;
using NetTopologySuite.Geometries;
using Xunit;

namespace Geohash.Tests
{
    /// <summary>
    /// A ring around a pole needs no edge along the pole. The expected values come from the same shape with that edge,
    /// which is an ordinary polygon in the plane, or from NetTopologySuite.
    /// </summary>
    public sealed class PolygonAroundPoleTests
    {
        private readonly PolygonHasher _hasher = new PolygonHasher();
        private readonly Geohasher _geohasher = new Geohasher();

        public static IEnumerable<object[]> Cases =>
            from criteria in new[] { GeohashInclusionCriteria.Contains, GeohashInclusionCriteria.Intersects }
            from pole in new[] { 1, -1 }
            select new object[] { criteria, pole };

        [Theory, MemberData(nameof(Cases))]
        public void Ring_GivesTheSameCellsAsWithTheEdgeAlongThePole(GeohashInclusionCriteria criteria, int pole)
        {
            var random = new Random(21);
            int overhangs = 0;
            for (int n = 0; n < 60; n++)
            {
                // Going east from -180 to 180. Some steps go back west, but not over the date line.
                List<GeoPoint> ring = WavyRing(random, pole, ref overhangs);
                var expected = _hasher.GetHashes(new GeoPolygon(WithPoleEdge(ring, pole)), 3, criteria);
                Assert.NotEmpty(expected);

                // Turned by whole cells, so that any part of the ring can be on the date line. Then any start and orientation.
                int columns = random.Next(8);
                var points = ring.Take(ring.Count - 1).Select(p => P(p.Latitude, Turn(p.Longitude, columns * 45))).ToList();
                int start = random.Next(points.Count);
                points = points.Skip(start).Concat(points.Take(start)).ToList();
                if (random.Next(2) == 0) points.Reverse();

                var actual = _hasher.GetHashes(new GeoPolygon(points), 3, criteria);
                Assert.Equal(
                    expected.Select(h => TurnCell(h, columns * 45)).OrderBy(h => h, StringComparer.Ordinal),
                    actual.OrderBy(h => h, StringComparer.Ordinal));
            }

            Assert.True(overhangs > 50, $"Only {overhangs} steps back.");
        }

        [Theory]
        [InlineData(1)]
        [InlineData(-1)]
        public void Contains_AgreesWithNetTopologySuite(int pole)
        {
            var random = new Random(22);
            int overhangs = 0, inside = 0;
            for (int n = 0; n < 40; n++)
            {
                List<GeoPoint> ring = WavyRing(random, pole, ref overhangs);
                var expected = new Polygon(new LinearRing(WithPoleEdge(ring, pole)
                    .Append(ring[0]).Select(p => new Coordinate(p.Longitude, p.Latitude)).ToArray()));
                var turned = new GeoPolygon(ring.Skip(1).Select(p => P(p.Latitude, Turn(p.Longitude, 135))));
                for (int k = 0; k < 300; k++)
                {
                    double lat = pole * Dyadic(20 + 70 * random.NextDouble()), lng = Dyadic(360 * random.NextDouble() - 180);
                    bool covered = expected.Covers(new Point(lng, lat));
                    if (covered) inside++;
                    Assert.Equal(covered, turned.Contains(lat, Turn(lng, 135)));
                }

                foreach (GeoPoint corner in ring) Assert.True(turned.Contains(corner.Latitude, Turn(corner.Longitude, 135)));
                Assert.True(turned.Contains(pole * 90, 12));
                Assert.False(turned.Contains(pole * -90, 12));
            }

            Assert.InRange(inside, 2_000, 10_000);
        }

        [Fact]
        public void Ring_CanStartAndEndOnTheDateLine()
        {
            // The usual form of data that was cut at longitude 180, with and without the edge along the pole.
            var coast = new[] { P(-70, -180), P(-65, -90), P(-72, 0), P(-66, 90), P(-70, 180) };
            var open = new GeoPolygon(coast);
            var closed = new GeoPolygon(coast.Concat(new[] { P(-90, 180), P(-90, -180) }));
            foreach (var criteria in new[] { GeohashInclusionCriteria.Contains, GeohashInclusionCriteria.Intersects })
                Assert.True(_hasher.GetHashes(open, 4, criteria).SetEquals(_hasher.GetHashes(closed, 4, criteria)));
            Assert.True(open.Contains(-89, 45));
            Assert.True(open.Contains(-70, 180));
            Assert.False(open.Contains(-60, 45));
            Assert.Equal(coast.Append(coast[0]), open.ExteriorRing);
        }

        [Fact]
        public void BandAroundTheWorld_StaysABand()
        {
            // One long side has more points than the other: that alone does not make it a ring around a pole.
            var band = new GeoPolygon(new[] { P(10, -180), P(10, 0), P(10, 180), P(20, 180), P(20, -180) });
            Assert.True(band.Contains(15, 60));
            Assert.False(band.Contains(80, 60));
            Assert.False(band.Contains(5, 60));
        }

        [Fact]
        public void RingWithTwoMeanings_Throws_AndBothCanBeWrittenClearly()
        {
            // One edge between -180 and 180. North of it is an arch around the world, or the ring is around the pole.
            foreach (var ring in new[]
            {
                new[] { P(0, -180), P(0, 180), P(60, 0) },
                new[] { P(10, -180), P(10, 180), P(40, 90), P(30, 0), P(40, -90) },
            })
            {
                var e = Assert.Throws<ArgumentException>(() => new GeoPolygon(ring));
                Assert.Equal("exteriorRing", e.ParamName);
                Assert.Contains("not clear", e.Message);

                var arch = new GeoPolygon(ring.Take(1).Append(P(ring[0].Latitude, 0)).Concat(ring.Skip(1)));
                Assert.True(arch.Contains(20, 0));
                Assert.False(arch.Contains(80, 0));

                var aroundPole = new GeoPolygon(ring.Take(1).Append(P(90, -180)).Append(P(90, 180)).Concat(ring.Skip(1)));
                Assert.False(aroundPole.Contains(20, 0));
                Assert.True(aroundPole.Contains(80, 0));

                // Without the second name for the same corner there is no such edge, and only one meaning.
                Assert.True(new GeoPolygon(ring.Skip(1)
                    .Concat(ring.Length == 3 ? new[] { P(50, -90) } : Array.Empty<GeoPoint>())).Contains(80, 0));
            }

            var hole = new[] { P(60, -180), P(60, 180), P(70, 0) };
            Assert.Equal("holes", Assert.Throws<ArgumentException>(
                () => new GeoPolygon(new[] { P(50, 0), P(50, 120), P(50, -120) }, new[] { hole })).ParamName);
        }

        [Fact]
        public void Ring_CanTouchThePole()
        {
            // A wedge without its tip is outside: from longitude 100 to 140 the ring goes up to the pole.
            var polygon = new GeoPolygon(new[] { P(70, -120), P(70, 0), P(70, 100), P(90, 120), P(70, 140) });
            Assert.True(polygon.Contains(80, 0));
            Assert.True(polygon.Contains(90, -50));
            Assert.False(polygon.Contains(80, 120));
            Assert.True(polygon.Contains(80, 170));
        }

        [Theory, MemberData(nameof(Cases))]
        public void Holes_AreLeftOut_AlsoAcrossTheDateLineAndAroundThePole(GeohashInclusionCriteria criteria, int pole)
        {
            GeoPoint[] Circle(double latitude) =>
                new[] { -135, -45, 45, 135 }.Select(lng => P(pole * latitude, lng)).ToArray();
            GeoPoint[] Box(double west, double east) => new[]
            {
                P(pole * 60, west), P(pole * 60, east), P(pole * 65, east), P(pole * 65, west),
            };

            var polygon = new GeoPolygon(Circle(50.25), new[] { Circle(80.5), Box(170, -170), Box(-10, 10), Box(100, 120) });
            Assert.False(polygon.Contains(pole * 85, 0));
            Assert.False(polygon.Contains(pole * 90, 0));
            Assert.False(polygon.Contains(pole * 62, 180));
            Assert.False(polygon.Contains(pole * 62, -175));
            Assert.False(polygon.Contains(pole * 62, 5));
            Assert.True(polygon.Contains(pole * 62, 165));
            Assert.True(polygon.Contains(pole * 80.5, 180));
            Assert.True(polygon.Contains(pole * 75, -180));

            // Every part is a rectangle here, so the cells can be tested one by one.
            var expected = new List<string>();
            bool touching = criteria == GeohashInclusionCriteria.Intersects;
            foreach (string cell in AllCells(3))
            {
                BoundingBox b = _geohasher.GetBoundingBox(cell);
                double south = pole > 0 ? b.MinLat : -b.MaxLat, north = pole > 0 ? b.MaxLat : -b.MinLat;
                bool inRing = touching ? north >= 50.25 && south <= 80.5 : south >= 50.25 && north <= 80.5;
                bool inHoles = new[] { (170.0, 190.0), (-190, -170), (-10, 10), (100, 120) }.Any(h => touching
                    ? south > 60 && north < 65 && b.MinLng > h.Item1 && b.MaxLng < h.Item2
                    : south < 65 && north > 60 && b.MinLng < h.Item2 && b.MaxLng > h.Item1);
                if (inRing && !inHoles) expected.Add(cell);
            }

            Assert.Equal(
                expected.OrderBy(h => h, StringComparer.Ordinal),
                _hasher.GetHashes(polygon, 3, criteria).OrderBy(h => h, StringComparer.Ordinal));
        }

        [Fact]
        public void HolesThatFitOnlyWithoutTheRing_Throw()
        {
            var ring = new[] { P(60, 0), P(65, 90), P(60, 180), P(65, -90) };
            void Rejects(string part, params GeoPoint[][] holes)
            {
                var e = Assert.Throws<ArgumentException>(() => new GeoPolygon(ring, holes));
                Assert.Contains(part, e.Message);
            }

            Rejects("outside", new[] { P(10, 10), P(10, 20), P(20, 15) });
            Rejects("cross", new[] { P(50, 170), P(70, 170), P(70, -170), P(50, -170) }); // over the ring and the date line
            Rejects("cross", new[] { P(50, 10), P(50, 130), P(50, -110) });               // around the ring
            Rejects("inside another hole",
                new[] { P(70, 170), P(70, -170), P(80, -170), P(80, 170) }, new[] { P(73, 175), P(73, -175), P(77, 180) });
        }

        [Fact]
        public void HoleAroundThePole_InAnExteriorRingWithoutThePole_Throws()
        {
            var hole = new[] { P(80, 0), P(80, 120), P(80, -120) };
            var world = new[] { P(-90, -180), P(-90, 180), P(90, 180), P(90, -180) };
            var e = Assert.Throws<ArgumentException>(() => new GeoPolygon(world, new[] { hole }));
            Assert.Equal("holes", e.ParamName);
            Assert.Contains("around a pole", e.Message);
        }

        [Fact]
        public void RingOnBothSidesOfTheEquator_Throws()
        {
            var e = Assert.Throws<ArgumentException>(() => new GeoPolygon(new[] { P(-10, 0), P(10, 120), P(0, -120) }));
            Assert.Equal("exteriorRing", e.ParamName);
            Assert.Contains("which pole", e.Message);
            Assert.Throws<ArgumentException>(() => new GeoPolygon(new[] { P(0, 0), P(0, 120), P(0, -120) }));
        }

        [Fact]
        public void RingThatCrossesItself_Throws()
        {
            // Twice around, and a crossing that is only visible across the date line.
            Assert.Throws<ArgumentException>(() => new GeoPolygon(new[]
            {
                P(60, 0), P(60, 120), P(60, -120), P(70, 0), P(70, 120), P(70, -120),
            }));
            Assert.Throws<ArgumentException>(() => new GeoPolygon(new[]
            {
                P(60, -170), P(60, 0), P(60, 170), P(70, -160), P(50, -160), P(65, 170), P(66, 175),
            }));
        }

        [Theory, MemberData(nameof(Cases))]
        public void NetTopologySuitePolygons_CanGoAroundAPoleToo(GeohashInclusionCriteria criteria, int pole)
        {
            var points = new[] { P(pole * 60, 0), P(pole * 65, 90), P(pole * 60, 180), P(pole * 65, -90) };
            var polygon = new Polygon(new LinearRing(
                points.Append(points[0]).Select(p => new Coordinate(p.Longitude, p.Latitude)).ToArray()));
            var cells = _hasher.GetHashes(polygon, 3, criteria);
            Assert.True(cells.SetEquals(_hasher.GetHashes(new GeoPolygon(points), 3, criteria)));
            Assert.Contains(_geohasher.Encode(pole * 89.9, 33, 3), cells);
        }

        // ---------- Helpers ----------

        private static GeoPoint P(double latitude, double longitude) => new GeoPoint(latitude, longitude);

        private static double Dyadic(double value) => Math.Round(value * 1024) / 1024;

        private static double Turn(double longitude, double degrees)
        {
            double result = longitude + degrees;
            return result > 180 ? result - 360 : result;
        }

        private string TurnCell(string hash, double degrees)
        {
            var (latitude, longitude) = _geohasher.Decode(hash);
            return _geohasher.Encode(latitude, longitude + degrees, hash.Length);
        }

        private IEnumerable<string> AllCells(int precision) => precision == 0
            ? new[] { "" }
            : AllCells(precision - 1).SelectMany(h => "0123456789bcdefghjkmnpqrstuvwxyz".Select(c => h + c));

        private static List<GeoPoint> WithPoleEdge(List<GeoPoint> ring, int pole) =>
            ring.Concat(new[] { P(pole * 90, 180), P(pole * 90, -180) }).ToList();

        // From (a, -180) to (a, 180). Each S-shaped fold goes back west at a latitude of its own.
        private static List<GeoPoint> WavyRing(Random random, int pole, ref int overhangs)
        {
            double first = pole * Dyadic(40 + 30 * random.NextDouble());
            var ring = new List<GeoPoint> { P(first, -180) };
            double lng = -180;
            while (true)
            {
                lng += Dyadic(20 + 40 * random.NextDouble());
                if (lng > 150) break;
                double low = Dyadic(30 + 20 * random.NextDouble()), high = Dyadic(60 + 20 * random.NextDouble());
                if (random.Next(2) == 0)
                {
                    ring.Add(P(pole * low, lng));
                    continue;
                }

                double back = Dyadic(1 + 15 * random.NextDouble());
                ring.Add(P(pole * low, lng));
                ring.Add(P(pole * 55, lng - back));
                ring.Add(P(pole * high, lng));
                overhangs++;
            }

            ring.Add(P(first, 180));
            // The folds can cross a neighbor: such a ring is not a test case.
            var plane = new LinearRing(WithPoleEdge(ring, pole).Append(ring[0])
                .Select(p => new Coordinate(p.Longitude, p.Latitude)).ToArray());
            return new Polygon(plane).IsValid ? ring : WavyRing(random, pole, ref overhangs);
        }
    }
}

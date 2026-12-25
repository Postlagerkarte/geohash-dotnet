using System;
using System.Collections.Generic;
using System.Linq;
using NetTopologySuite.Algorithm.Locate;
using NetTopologySuite.Geometries;
using Xunit;

namespace Geohash.Tests
{
    public sealed class GeoPolygonTests
    {
        private readonly PolygonHasher _hasher = new PolygonHasher();
        private readonly Geohasher _geohasher = new Geohasher();

        // ---------- Input ----------

        [Fact]
        public void OpenAndClosedRings_AreTheSamePolygon()
        {
            var open = new[] { P(52.49, 13.31), P(52.48, 13.43), P(52.53, 13.46), P(52.55, 13.33) };
            var closed = open.Append(open[0]).ToArray();
            var a = new GeoPolygon(open);
            var b = new GeoPolygon(closed);

            Assert.Equal(closed, a.ExteriorRing);
            Assert.Equal(closed, b.ExteriorRing);
            foreach (var criteria in new[] { GeohashInclusionCriteria.Contains, GeohashInclusionCriteria.Intersects })
                Assert.True(_hasher.GetHashes(a, 7, criteria).SetEquals(_hasher.GetHashes(b, 7, criteria)));
        }

        [Fact]
        public void Rings_CanBeReadBack_AndDoNotFollowTheInput()
        {
            var exterior = Square(-10, 175, 10, -175);
            var hole = Square(-2, 177, 2, 179);
            var polygon = new GeoPolygon(exterior, new[] { hole, Array.Empty<GeoPoint>() });
            GeoPoint first = exterior[0];
            exterior[0] = P(0, 0);

            Assert.False(polygon.IsEmpty);
            Assert.Equal(first, polygon.ExteriorRing[0]);
            Assert.Equal(first, polygon.ExteriorRing[4]);
            Assert.Equal(-175, polygon.ExteriorRing[1].Longitude); // as given, not unwrapped
            Assert.Equal(hole.Append(hole[0]), Assert.Single(polygon.Holes));
        }

        [Fact]
        public void EmptyPolygon_HasNoCells()
        {
            Assert.True(GeoPolygon.Empty.IsEmpty);
            Assert.Empty(GeoPolygon.Empty.ExteriorRing);
            Assert.False(GeoPolygon.Empty.Contains(0, 0));
            Assert.Empty(_hasher.GetHashes(GeoPolygon.Empty, 5, GeohashInclusionCriteria.Contains));
        }

        [Theory]
        [InlineData(double.NaN, 0)]
        [InlineData(0, double.PositiveInfinity)]
        [InlineData(90.1, 0)]
        [InlineData(0, -180.1)]
        public void BadCoordinates_Throw(double latitude, double longitude)
        {
            var ring = new[] { P(1, 1), P(1, 2), P(latitude, longitude) };
            Assert.Equal("exteriorRing", Assert.Throws<ArgumentException>(() => new GeoPolygon(ring)).ParamName);
            Assert.Equal("holes", Assert.Throws<ArgumentException>(
                () => new GeoPolygon(Square(-10, -10, 10, 10), new[] { ring })).ParamName);
        }

        [Fact]
        public void NullArguments_Throw()
        {
            Assert.Throws<ArgumentNullException>(() => new GeoPolygon(null!));
            Assert.Throws<ArgumentException>(() => new GeoPolygon(Square(0, 0, 1, 1), new GeoPoint[][] { null! }));
            Assert.Throws<ArgumentException>(() => new GeoPolygon(Array.Empty<GeoPoint>(), new[] { Square(0, 0, 1, 1) }));
        }

        [Fact]
        public void Adapter_NamesItsOwnArgument()
        {
            var bowTie = new Polygon(new LinearRing(new[]
            {
                new Coordinate(0, 0), new Coordinate(2, 2), new Coordinate(2, 0), new Coordinate(0, 2), new Coordinate(0, 0),
            }));
            var e = Assert.Throws<ArgumentException>(() => bowTie.ToGeoPolygon());
            Assert.Equal("polygon", e.ParamName);
            Assert.DoesNotContain("exteriorRing", e.Message);
        }

        // ---------- Validity ----------

        [Theory]
        [InlineData("BowTie")]
        [InlineData("SelfTouchPinch")]
        [InlineData("Spike")]
        [InlineData("CollinearOverlap")]
        [InlineData("ZeroArea")]
        [InlineData("HoleOutsideDisjoint")]
        [InlineData("HoleOutsideTangent")]
        [InlineData("NestedHolesDisjoint")]
        [InlineData("NestedHolesTangent")]
        [InlineData("HoleEdgeOnExteriorEdge")]
        [InlineData("TwoHolesWithSharedEdge")]
        [InlineData("HoleSplitsTheInterior")]
        [InlineData("ChainOfHolesSplitsTheInterior")]
        [InlineData("CycleOfHolesSplitsTheInterior")]
        public void InvalidShapes_Throw(string name)
        {
            var (exterior, holes) = Case(name);
            Assert.Throws<ArgumentException>(() => new GeoPolygon(exterior, holes));
            Assert.False(ToNts(exterior, holes).IsValid);
        }

        [Theory]
        [InlineData("HoleTouchesExteriorVertex")]
        [InlineData("HoleVertexOnExteriorEdge")]
        [InlineData("TwoHolesTouchInOnePoint")]
        [InlineData("ThreeRingsTouchInOnePoint")]
        [InlineData("HoleInTheBayOfAnotherHole")]
        public void ValidShapesWithTouchingRings_AreAccepted(string name)
        {
            var (exterior, holes) = Case(name);
            Assert.True(ToNts(exterior, holes).IsValid);
            Assert.NotEmpty(_hasher.GetHashes(new GeoPolygon(exterior, holes), 4, GeohashInclusionCriteria.Intersects));
        }

        [Fact]
        public void VeryThinTriangles_AreDecidedExactly()
        {
            // Nearly on one line: a rounded area is 0, but the corners are not collinear.
            new GeoPolygon(new[] { P(0.5, 0.4), P(0.30000000000000004, 0.2), P(0.2, 0.1) });
            new GeoPolygon(new[] { P(0.1, 0.5), P(0.6000000000000001, 0), P(0.4, 0.2) });
        }

        [Fact]
        public void RandomShapes_AreJudgedLikeNetTopologySuite()
        {
            // Small grids give many touching, overlapping and collinear edges.
            var random = new Random(11);
            int valid = 0, validWithHoles = 0;
            for (int n = 0; n < 60_000; n++)
            {
                int grid = random.Next(4, 13), holeCount = random.Next(0, 5);
                double step = random.Next(3) == 0 ? 0.1 : 1;
                var exterior = holeCount == 0
                    ? Enumerable.Range(0, random.Next(3, 9)).Select(_ => P(random.Next(grid) * step, random.Next(grid) * step)).ToArray()
                    : Square(0, 0, grid * step, grid * step);
                var holes = Enumerable.Range(0, holeCount).Select(_ =>
                {
                    int lat = random.Next(grid), lng = random.Next(grid), size = random.Next(2, 5);
                    return Enumerable.Range(0, random.Next(3, 6))
                        .Select(__ => P((lat + random.Next(size)) * step, (lng + random.Next(size)) * step)).ToArray();
                }).ToArray();

                Polygon expected = ToNts(exterior, holes);
                bool accepted = true;
                try { _ = new GeoPolygon(exterior, holes); }
                catch (ArgumentException) { accepted = false; }

                Assert.True(expected.IsValid == accepted, $"Shape {n}: {expected}");
                if (accepted) valid++;
                if (accepted && holeCount > 0) validWithHoles++;
            }

            Assert.True(valid > 3_000 && validWithHoles > 1_000, $"{valid} valid shapes, {validWithHoles} with holes.");
        }

        [Fact]
        public void LargerRings_AreJudgedLikeNetTopologySuite()
        {
            // Smooth, rough and stepped rings of many sizes; in most of them one corner is moved a little.
            var random = new Random(13);
            int valid = 0, invalid = 0;
            for (int n = 0; n < 6_000; n++)
            {
                int count = random.Next(9, 300), kind = random.Next(3);
                double step = kind == 0 ? 1.0 / 1024 : kind == 1 ? 0.25 : 1;
                var ring = Enumerable.Range(0, count).Select(i =>
                {
                    double angle = 2 * Math.PI * i / count, r = 30 + (kind == 1 ? 8 * random.NextDouble() : 0);
                    return P(Math.Round(r * Math.Sin(angle) / step) * step, Math.Round(r * Math.Cos(angle) / step) * step);
                }).ToArray();
                int change = random.Next(4), i = random.Next(count - 1);
                if (change == 0)
                {
                    (ring[i], ring[i + 1]) = (ring[i + 1], ring[i]);
                }
                else if (change < 3)
                {
                    ring[i] = P(ring[i].Latitude + random.Next(-12, 13) * 0.5, ring[i].Longitude + random.Next(-12, 13) * 0.5);
                }

                Polygon expected = ToNts(ring);
                bool accepted = true;
                try { _ = new GeoPolygon(ring); }
                catch (ArgumentException) { accepted = false; }

                Assert.True(expected.IsValid == accepted, $"Ring {n}: {expected}");
                if (accepted) valid++;
                else invalid++;
            }

            Assert.True(valid > 1_000 && invalid > 1_000, $"{valid} valid rings, {invalid} not valid.");
        }

        // ---------- Contains ----------

        [Fact]
        public void Contains_AgreesWithNetTopologySuite_AlsoAcrossTheDateLine()
        {
            var random = new Random(12);
            int borderPoints = 0;
            for (int n = 0; n < 60; n++)
            {
                var ring = Enumerable.Range(0, 12).Select(i =>
                {
                    double angle = 2 * Math.PI * i / 12, r = 3 + 6 * random.NextDouble();
                    return (Lat: Quarter(r * Math.Sin(angle)), Lng: Quarter(r * Math.Cos(angle)));
                }).ToArray();
                Polygon expected = ToNts(ring.Select(p => P(p.Lat, p.Lng)).ToArray());
                if (!expected.IsValid) continue;

                var here = new GeoPolygon(ring.Select(p => P(p.Lat, p.Lng)));
                var atDateLine = new GeoPolygon(ring.Select(p => P(p.Lat, Opposite(p.Lng))));
                for (int k = 0; k < 400; k++)
                {
                    double lat = Quarter(random.NextDouble() * 20 - 10), lng = Quarter(random.NextDouble() * 20 - 10);
                    var point = new Point(lng, lat);
                    bool covered = expected.Covers(point);
                    if (expected.Boundary.Intersects(point)) borderPoints++;

                    Assert.Equal(covered, here.Contains(lat, lng));
                    Assert.Equal(covered, atDateLine.Contains(lat, Opposite(lng)));
                    Assert.Equal(covered, atDateLine.Contains(lat, lng + 180)); // beyond 180: wrapped
                }
            }

            Assert.True(borderPoints > 100, $"Only {borderPoints} points on a border.");
        }

        [Theory]
        [InlineData(15)]
        [InlineData(16)]
        [InlineData(17)]
        [InlineData(31)]
        [InlineData(32)]
        [InlineData(33)]
        [InlineData(200)]
        public void Contains_WithManyVerticesAndAHole_AgreesWithNetTopologySuite(int count)
        {
            // Coordinates are multiples of 1/1024, so the middle of an edge is exactly on the border.
            static double Round(double value) => Math.Round(value * 1024) / 1024;
            var random = new Random(count);
            for (int n = 0; n < 12; n++)
            {
                GeoPoint[] Ring(double from, double to) => Enumerable.Range(0, count).Select(i =>
                {
                    double angle = 2 * Math.PI * (i + 0.8 * random.NextDouble()) / count, r = from + (to - from) * random.NextDouble();
                    return P(Round(r * Math.Sin(angle)), Round(r * Math.Cos(angle)));
                }).ToArray();
                GeoPoint[] exterior = Ring(6, 10), hole = Ring(2, 5);
                var expected = new IndexedPointInAreaLocator(ToNts(exterior, hole)); // much faster than Covers
                var polygon = new GeoPolygon(exterior, new[] { hole });

                void AssertSame(double lat, double lng)
                {
                    bool covered = expected.Locate(new Coordinate(lng, lat)) != Location.Exterior;
                    Assert.True(covered == polygon.Contains(lat, lng), $"{count} vertices, shape {n}, ({lat:R}, {lng:R}): {covered} expected.");
                }

                foreach (GeoPoint[] ring in new[] { exterior, hole })
                {
                    for (int i = 0, j = count - 1; i < count; j = i++)
                    {
                        AssertSame(ring[i].Latitude, ring[i].Longitude);
                        double lat = (ring[i].Latitude + ring[j].Latitude) / 2, lng = (ring[i].Longitude + ring[j].Longitude) / 2;
                        Assert.True(polygon.Contains(lat, lng));
                        AssertSame(Math.BitIncrement(lat), lng);
                        AssertSame(lat, Math.BitDecrement(lng));
                    }
                }

                for (int k = 0; k < 300; k++) AssertSame(22 * random.NextDouble() - 11, 22 * random.NextDouble() - 11);
            }
        }

        [Fact]
        public void Contains_NotFinite_Throws()
        {
            var polygon = new GeoPolygon(Square(0, 0, 1, 1));
            Assert.Throws<ArgumentOutOfRangeException>(() => polygon.Contains(double.NaN, 0));
            Assert.Throws<ArgumentOutOfRangeException>(() => polygon.Contains(0, double.NegativeInfinity));
            Assert.False(polygon.Contains(95, 0.5));
        }

        // ---------- Date line and poles ----------

        [Fact]
        public void ConcavePolygonAcrossTheDateLine_LeavesTheNotchOut()
        {
            var polygon = new GeoPolygon(new[] { P(-19, 178), P(-19, -178), P(-16, -178), P(-18, -179.5), P(-15, 179) });
            Assert.Equal(189, _hasher.GetHashes(polygon, 4, GeohashInclusionCriteria.Intersects).Count);
            Assert.True(polygon.Contains(-18.5, 179.5));
            Assert.True(polygon.Contains(-18.5, -179));
            Assert.False(polygon.Contains(-17, -179.2));
        }

        [Fact]
        public void WidePolygonAcrossTheDateLine_PutsTheHoleInTheRightPlace()
        {
            var polygon = new GeoPolygon(
                new[] { P(-10, 10), P(-10, 100), P(-10, -160), P(10, -160), P(10, 100), P(10, 10) },
                new[] { Square(-4, -168, 4, -162) });
            Assert.False(polygon.Contains(0, -165));
            Assert.True(polygon.Contains(0, -175));

            var cells = _hasher.GetHashes(polygon, 3, GeohashInclusionCriteria.Intersects);
            Assert.DoesNotContain(_geohasher.Encode(0, -165, 3), cells);
            Assert.Contains(_geohasher.Encode(0, -175, 3), cells);
        }

        [Theory]
        [InlineData(170, 180)]
        [InlineData(170, -180)]
        [InlineData(-180, -170)]
        [InlineData(180, -170)]
        public void PolygonThatOnlyTouchesTheDateLine_StaysOnItsSide(double west, double east)
        {
            // The sign of the 180 must not matter.
            string cell = Assert.Single(_hasher.GetHashes(
                new GeoPolygon(Square(1, west, 5, east)), 2, GeohashInclusionCriteria.Intersects));
            Assert.Equal(_geohasher.Encode(3, Math.Abs(west) == 180 ? -175 : 175, 2), cell);
        }

        [Fact]
        public void WholeWorld_IsAccepted_ButNotWithAHoleAcrossItsBorder()
        {
            var world = Square(-90, -180, 90, 180);
            Assert.Equal(1024, _hasher.GetHashes(new GeoPolygon(world), 2, GeohashInclusionCriteria.Contains).Count);
            Assert.False(new GeoPolygon(world, new[] { Square(-30, -30, 30, 30) }).Contains(0, 0));

            var e = Assert.Throws<ArgumentException>(() => new GeoPolygon(world, new[] { Square(-30, 150, 30, -150) }));
            Assert.Equal("holes", e.ParamName);
            Assert.Contains("two polygons", e.Message);
        }

        [Fact]
        public void PolygonAroundAPole_CanHaveAnEdgeAlongThePole()
        {
            var antarctica = new GeoPolygon(new[]
            {
                P(-70, -180), P(-65, -90), P(-70, 0), P(-66, 90), P(-70, 180), P(-90, 180), P(-90, -180),
            });
            Assert.True(antarctica.Contains(-89, 45));
            Assert.False(antarctica.Contains(-60, 45));
        }

        [Fact]
        public void PolygonThatOverlapsItselfAroundTheWorld_Throws()
        {
            Assert.Throws<ArgumentException>(() => new GeoPolygon(new[]
            {
                P(0, 0), P(15, 150), P(30, -60), P(45, 90), P(50, 90), P(35, -60), P(20, 150), P(5, 0),
            }));
        }

        // ---------- Helpers ----------

        private static GeoPoint P(double latitude, double longitude) => new GeoPoint(latitude, longitude);

        private static double Quarter(double value) => Math.Round(value * 4) / 4;

        private static double Opposite(double longitude) => longitude > 0 ? longitude - 180 : longitude + 180;

        private static GeoPoint[] Square(double south, double west, double north, double east) =>
            new[] { P(south, west), P(south, east), P(north, east), P(north, west) };

        private static Polygon ToNts(GeoPoint[] exterior, params GeoPoint[][] holes)
        {
            static LinearRing Ring(GeoPoint[] ring) => new LinearRing(
                ring.Append(ring[0]).Select(p => new Coordinate(p.Longitude, p.Latitude)).ToArray());
            return new Polygon(Ring(exterior), holes.Select(Ring).ToArray());
        }

        private static (GeoPoint[] Exterior, GeoPoint[][] Holes) Case(string name)
        {
            static (GeoPoint[], GeoPoint[][]) Shape(GeoPoint[] exterior, params GeoPoint[][] holes) => (exterior, holes);
            GeoPoint[] small = Square(0, 0, 10, 10), large = Square(0, 0, 20, 20);

            return name switch
            {
                "BowTie" => Shape(new[] { P(0, 0), P(10, 10), P(0, 10), P(10, 0) }),
                "SelfTouchPinch" => Shape(new[] { P(0, 0), P(0, 10), P(10, 10), P(0, 5), P(10, 0) }),
                "Spike" => Shape(new[] { P(0, 0), P(0, 10), P(0, 5), P(10, 5), P(10, 0) }),
                "CollinearOverlap" => Shape(new[]
                {
                    P(0, 0), P(0, 10), P(10, 10), P(10, 4), P(0, 4), P(0, 6), P(8, 6), P(8, 0),
                }),
                "ZeroArea" => Shape(new[] { P(0, 0), P(5, 5), P(10, 10) }),
                "HoleOutsideDisjoint" => Shape(small, Square(20, 20, 25, 25)),
                "HoleOutsideTangent" => Shape(small, new[] { P(0, 5), P(-4, 7), P(-4, 3) }),
                "NestedHolesDisjoint" => Shape(large, Square(2, 2, 18, 18), Square(6, 6, 10, 10)),
                "NestedHolesTangent" => Shape(large, Square(2, 2, 18, 18), new[] { P(2, 10), P(8, 14), P(8, 6) }),
                "HoleEdgeOnExteriorEdge" => Shape(small, Square(0, 3, 5, 7)),
                "TwoHolesWithSharedEdge" => Shape(small, Square(2, 2, 8, 5), Square(2, 5, 8, 8)),
                "HoleSplitsTheInterior" => Shape(small, new[] { P(0, 5), P(5, 8), P(10, 5), P(5, 2) }),
                "ChainOfHolesSplitsTheInterior" => Shape(small,
                    new[] { P(0, 5), P(5, 7), P(5, 3) }, new[] { P(5, 5), P(10, 5), P(8, 2) }),
                "CycleOfHolesSplitsTheInterior" => Shape(large,
                    new[] { P(4, 10), P(10, 6), P(6, 4) },
                    new[] { P(10, 6), P(10, 14), P(15, 10) },
                    new[] { P(10, 14), P(4, 10), P(6, 16) }),
                "HoleTouchesExteriorVertex" => Shape(small, new[] { P(0, 0), P(5, 8), P(8, 5) }),
                "HoleVertexOnExteriorEdge" => Shape(small, new[] { P(4, 0), P(6, 5), P(2, 5) }),
                "TwoHolesTouchInOnePoint" => Shape(small,
                    new[] { P(2, 2), P(5, 5), P(2, 5) }, new[] { P(5, 5), P(8, 8), P(5, 8) }),
                "ThreeRingsTouchInOnePoint" => Shape(small,
                    new[] { P(0, 5), P(4, 2), P(4, 4) }, new[] { P(0, 5), P(4, 6), P(4, 8) }),
                "HoleInTheBayOfAnotherHole" => Shape(large,
                    new[] { P(2, 2), P(2, 18), P(18, 18), P(18, 2), P(14, 2), P(14, 14), P(6, 14), P(6, 2) },
                    Square(8, 4, 12, 10)),
                _ => throw new ArgumentOutOfRangeException(nameof(name)),
            };
        }
    }
}

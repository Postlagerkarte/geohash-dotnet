using System;
using System.Collections.Generic;
using System.Linq;
using NetTopologySuite.Geometries;
using Xunit;

namespace Geohash.Tests
{
    /// <summary>
    /// Expected values come from the same shape around longitude 0, where nothing wraps. Moving it by 180 degrees
    /// moves whole cells, and only flips the highest longitude bit of each hash.
    /// </summary>
    public sealed class PolygonHasherDateLineTests
    {
        private const string Alphabet = "0123456789bcdefghjkmnpqrstuvwxyz";
        private readonly PolygonHasher _sut = new PolygonHasher();

        public static IEnumerable<object[]> Criteria => new[]
        {
            new object[] { GeohashInclusionCriteria.Contains },
            new object[] { GeohashInclusionCriteria.Intersects },
        };

        [Theory, MemberData(nameof(Criteria))]
        public void NonConvexPolygon_IsAccepted(GeohashInclusionCriteria criteria)
        {
            var shape = Shape(new[] { (-2.0, -19.0), (2, -19), (2, -16), (0.5, -18), (-1, -15) });
            Assert.False(MoveToDateLine(shape).IsValid); // the raw coordinates look self-intersecting
            AssertSameAsAtGreenwich(shape, criteria, 1, 2, 3, 4, 5);
        }

        [Theory, MemberData(nameof(Criteria))]
        public void Holes_OnEitherSideAndOnTheDateLine_AreLeftOut(GeohashInclusionCriteria criteria)
        {
            var shape = Shape(
                new[] { (-5.0, -5.0), (5, -5), (5, 5), (-5, 5) },
                new[] { (-4.0, -1.0), (-2, -1), (-2, 1), (-4, 1) },
                new[] { (-1.0, -1.0), (1, -1), (1, 1), (-1, 1) },
                new[] { (2.0, -1.0), (4, -1), (4, 1), (2, 1) });
            AssertSameAsAtGreenwich(shape, criteria, 2, 3, 4, 5);
        }

        [Theory, MemberData(nameof(Criteria))]
        public void WidePolygon_WithHoleFarFromTheFirstCorner_IsAccepted(GeohashInclusionCriteria criteria)
        {
            var shape = Shape(
                new[] { (-170.0, -20.0), (0, -20), (100, -20), (100, 20), (0, 20), (-170, 20) },
                new[] { (80.0, -5.0), (90, -5), (90, 5), (80, 5) },
                new[] { (-160.0, -5.0), (-150, -5), (-150, 5), (-160, 5) });
            AssertSameAsAtGreenwich(shape, criteria, 1, 2, 3);
        }

        [Theory, MemberData(nameof(Criteria))]
        public void CornersOnTheDateLine_WrittenWithBothSigns_AreTheSamePlace(GeohashInclusionCriteria criteria)
        {
            var raw = Shape(new[]
            {
                (178.0, -19.0), (180, -19), (-180, -19), (-178, -19), (-178, -16), (-180, -16), (180, -16), (178, -16)
            });
            var shape = Shape(new[] { (-2.0, -19.0), (2, -19), (2, -16), (-2, -16) });
            Assert.Equal(Moved(_sut.GetHashes(shape, 4, criteria)), _sut.GetHashes(raw, 4, criteria).OrderBy(h => h, StringComparer.Ordinal));
        }

        [Theory, MemberData(nameof(Criteria))]
        public void RandomStarsWithHole_GiveTheSameCellsAsAtGreenwich(GeohashInclusionCriteria criteria)
        {
            var random = new Random(7);
            int rejectedBefore = 0;
            for (int n = 0; n < 150; n++)
            {
                double size = new[] { 0.5, 4, 40 }[n % 3];
                double centerX = Dyadic((random.NextDouble() - 0.5) * size), centerY = Dyadic((random.NextDouble() - 0.5) * 80);
                (double, double)[] Star(int corners, double min, double max) => Enumerable.Range(0, corners).Select(i =>
                {
                    double angle = 2 * Math.PI * i / corners, r = size * (min + (max - min) * random.NextDouble());
                    return (Dyadic(centerX + r * Math.Cos(angle)), Dyadic(centerY + r * Math.Sin(angle)));
                }).ToArray();

                var shape = Shape(Star(random.Next(5, 30), 0.4, 1), Star(6, 0.05, 0.2));
                if (!shape.IsValid) continue;
                if (!MoveToDateLine(shape).IsValid) rejectedBefore++;
                AssertSameAsAtGreenwich(shape, criteria, size < 1 ? 5 : size < 10 ? 4 : 3);
            }
            Assert.True(rejectedBefore > 50, $"Only {rejectedBefore} shapes had invalid raw coordinates.");
        }

        [Fact]
        public void SelfIntersectingPolygonAcrossTheDateLine_Throws()
        {
            var bowTie = MoveToDateLine(Shape(new[] { (-2.0, -2.0), (2, 2), (2, -2), (-2, 2) }));
            Assert.Equal("exteriorRing", Assert.Throws<ArgumentException>(() => _sut.GetHashes(bowTie, 3, GeohashInclusionCriteria.Contains)).ParamName);
        }

        [Fact]
        public void HoleOutsideThePolygonAcrossTheDateLine_Throws()
        {
            var shape = MoveToDateLine(Shape(
                new[] { (-2.0, -2.0), (2, -2), (2, 2), (-2, 2) },
                new[] { (10.0, -1.0), (11, -1), (11, 1), (10, 1) }));
            Assert.Throws<ArgumentException>(() => _sut.GetHashes(shape, 3, GeohashInclusionCriteria.Contains));
        }

        private void AssertSameAsAtGreenwich(Polygon shape, GeohashInclusionCriteria criteria, params int[] precisions)
        {
            Assert.True(shape.IsValid);
            Polygon atDateLine = MoveToDateLine(shape);
            foreach (int precision in precisions)
                Assert.Equal(
                    Moved(_sut.GetHashes(shape, precision, criteria)),
                    _sut.GetHashes(atDateLine, precision, criteria).OrderBy(h => h, StringComparer.Ordinal));
        }

        private static IEnumerable<string> Moved(IEnumerable<string> hashes) =>
            hashes.Select(h => Alphabet[Alphabet.IndexOf(h[0]) ^ 16] + h.Substring(1)).OrderBy(h => h, StringComparer.Ordinal);

        private static Polygon MoveToDateLine(Polygon shape)
        {
            LinearRing Move(LineString ring) => new LinearRing(ring.Coordinates
                .Select(c => new Coordinate(c.X > 0 ? c.X - 180 : c.X + 180, c.Y)).ToArray());
            return new Polygon(Move(shape.ExteriorRing), shape.InteriorRings.Select(Move).ToArray());
        }

        private static Polygon Shape((double X, double Y)[] shell, params (double X, double Y)[][] holes)
        {
            LinearRing Ring((double X, double Y)[] corners) => new LinearRing(corners.Append(corners[0])
                .Select(c => new Coordinate(c.X, c.Y)).ToArray());
            return new Polygon(Ring(shell), holes.Select(Ring).ToArray());
        }

        // Moving such a value by 180 degrees is exact.
        private static double Dyadic(double value) => Math.Round(value * 4096) / 4096;
    }
}

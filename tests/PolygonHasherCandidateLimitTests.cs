using System;
using System.Collections.Generic;
using System.Threading;
using NetTopologySuite.Geometries;
using Xunit;

namespace Geohash.Tests
{
    public class PolygonHasherCandidateLimitTests
    {
        private readonly PolygonHasher _sut = new PolygonHasher();
        private readonly GeometryFactory _factory = new GeometryFactory();

        private static GeoPolygon CreateSquare(double minLat, double maxLat, double minLng, double maxLng) =>
            new GeoPolygon(new[]
            {
                new GeoPoint(minLat, minLng),
                new GeoPoint(maxLat, minLng),
                new GeoPoint(maxLat, maxLng),
                new GeoPoint(minLat, maxLng)
            });

        [Theory]
        [InlineData(0)]
        [InlineData(-1)]
        [InlineData(long.MinValue)]
        public void GetHashes_NonPositiveMaxCandidateCells_ThrowsArgumentOutOfRangeException(long limit)
        {
            GeoPolygon square = CreateSquare(52.0, 53.0, 13.0, 14.0);

            var ex = Assert.Throws<ArgumentOutOfRangeException>(
                () => _sut.GetHashes(square, 4, GeohashInclusionCriteria.Intersects, maxCandidateCells: limit));

            Assert.Equal("maxCandidateCells", ex.ParamName);
        }

        [Theory]
        [InlineData(0)]
        [InlineData(-5)]
        public void GetHashes_EmptyPolygon_WithInvalidMaxCandidateCells_ThrowsBeforeEmptyCheck(long limit)
        {
            bool progressReported = false;
            var progress = new Progress<double>(_ => progressReported = true);

            var ex = Assert.Throws<ArgumentOutOfRangeException>(
                () => _sut.GetHashes(
                    GeoPolygon.Empty,
                    4,
                    GeohashInclusionCriteria.Intersects,
                    progress,
                    CancellationToken.None,
                    maxCandidateCells: limit));

            Assert.Equal("maxCandidateCells", ex.ParamName);
            Assert.False(progressReported);
        }

        [Fact]
        public void GetHashes_ExceedsDefaultLimit_ThrowsArgumentExceptionWithActionableMessage()
        {
            // World polygon at precision 6 has 2^15 * 2^15 = 1,073,741,824 cells >> 10,000,000.
            GeoPolygon world = CreateSquare(-90.0, 90.0, -180.0, 180.0);
            bool progressReported = false;
            var progress = new SynchronousProgress(_ => progressReported = true);

            var ex = Assert.Throws<ArgumentException>(
                () => _sut.GetHashes(world, 6, GeohashInclusionCriteria.Intersects, progress));

            Assert.Equal("maxCandidateCells", ex.ParamName);
            Assert.Contains("precision", ex.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("maxCandidateCells", ex.Message, StringComparison.Ordinal);
            Assert.False(progressReported);
        }

        [Fact]
        public void GetHashes_HugePolygonAtPrecision12_DoesNotOverflowAndThrowsArgumentException()
        {
            // Precision 12 world polygon: 2^30 * 2^30 = 2^60 cells. Must not overflow int subtraction or product.
            GeoPolygon world = CreateSquare(-90.0, 90.0, -180.0, 180.0);

            var ex = Assert.Throws<ArgumentException>(
                () => _sut.GetHashes(world, 12, GeohashInclusionCriteria.Intersects));

            Assert.Equal("maxCandidateCells", ex.ParamName);
        }

        [Fact]
        public void GetHashes_CustomLimitExceededThenRaised_ThrowsThenSucceeds()
        {
            GeoPolygon square = CreateSquare(52.0, 53.0, 13.0, 14.0);

            var ex = Assert.Throws<ArgumentException>(
                () => _sut.GetHashes(square, 5, GeohashInclusionCriteria.Intersects, maxCandidateCells: 10));
            Assert.Equal("maxCandidateCells", ex.ParamName);

            HashSet<string> withDefault = _sut.GetHashes(square, 5, GeohashInclusionCriteria.Intersects);
            HashSet<string> withRaised = _sut.GetHashes(
                square, 5, GeohashInclusionCriteria.Intersects, maxCandidateCells: 100_000);

            Assert.NotEmpty(withDefault);
            Assert.Equal(withDefault, withRaised);
        }

        [Fact]
        public void GetHashes_PositionalCallWithProgressAndCancellationToken_RemainsCompatible()
        {
            GeoPolygon square = CreateSquare(52.4, 52.6, 13.3, 13.5);
            var reports = new List<double>();
            var progress = new SynchronousProgress(p => reports.Add(p));

            HashSet<string> result = _sut.GetHashes(
                square, 5, GeohashInclusionCriteria.Intersects, progress, CancellationToken.None);

            Assert.NotEmpty(result);
            Assert.Equal(1.0, reports[reports.Count - 1]);
        }

        [Fact]
        public void NtsAdapter_GetHashes_ForwardsMaxCandidateCells()
        {
            Polygon ntsSquare = _factory.CreatePolygon(new[]
            {
                new Coordinate(13.0, 52.0),
                new Coordinate(13.0, 53.0),
                new Coordinate(14.0, 53.0),
                new Coordinate(14.0, 52.0),
                new Coordinate(13.0, 52.0)
            });

            var aoore = Assert.Throws<ArgumentOutOfRangeException>(
                () => _sut.GetHashes(ntsSquare, 4, GeohashInclusionCriteria.Intersects, maxCandidateCells: 0));
            Assert.Equal("maxCandidateCells", aoore.ParamName);

            var ae = Assert.Throws<ArgumentException>(
                () => _sut.GetHashes(ntsSquare, 5, GeohashInclusionCriteria.Intersects, maxCandidateCells: 10));
            Assert.Equal("maxCandidateCells", ae.ParamName);

            HashSet<string> expected = _sut.GetHashes(
                ntsSquare.ToGeoPolygon(), 5, GeohashInclusionCriteria.Intersects, maxCandidateCells: 100_000);
            HashSet<string> actual = _sut.GetHashes(
                ntsSquare, 5, GeohashInclusionCriteria.Intersects, maxCandidateCells: 100_000);

            Assert.Equal(expected, actual);
        }

        private sealed class SynchronousProgress : IProgress<double>
        {
            private readonly Action<double> _handler;
            public SynchronousProgress(Action<double> handler) => _handler = handler;
            public void Report(double value) => _handler(value);
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NetTopologySuite.Geometries;
using Xunit;

namespace Geohash.Tests
{
    public sealed class V3QuickWinsTests
    {
        // =====================================================================
        // P0.1 — RadiusHasher.GetCellSizeMeters precision validation
        // =====================================================================

        [Theory]
        [InlineData(0)]
        [InlineData(-1)]
        [InlineData(-100)]
        [InlineData(13)]
        [InlineData(64)]
        [InlineData(int.MinValue)]
        [InlineData(int.MaxValue)]
        public void GetCellSizeMeters_PrecisionOutOfRange_ThrowsArgumentOutOfRangeWithParamNameAndActualValue(int precision)
        {
            var ex = Assert.Throws<ArgumentOutOfRangeException>(
                () => RadiusHasher.GetCellSizeMeters(precision));

            Assert.Equal("precision", ex.ParamName);
            Assert.Equal(precision, ex.ActualValue);
        }

        [Theory]
        [InlineData(1)]
        [InlineData(Geohasher.MaxPrecision)]
        public void GetCellSizeMeters_BoundaryPrecisions_ReturnPositiveFiniteDimensions(int precision)
        {
            var (width, height) = RadiusHasher.GetCellSizeMeters(precision, latitude: 0);

            Assert.True(double.IsFinite(width) && width > 0);
            Assert.True(double.IsFinite(height) && height > 0);
        }

        // =====================================================================
        // P0.2 — GeohashCompressor validates full hash before truncating
        // =====================================================================

        [Theory]
        [InlineData("u33dba", 5)]      // 'a' is invalid base-32 past maxLevel
        [InlineData("u33db!?", 5)]     // invalid symbols past maxLevel
        [InlineData("u33db2mi", 6)]    // 'i' is invalid base-32 past maxLevel
        [InlineData("u33db2ml", 6)]    // 'l' is invalid base-32 past maxLevel
        [InlineData("u33db2mo", 6)]    // 'o' is invalid base-32 past maxLevel
        public void Compress_CorruptCharacterPastMaxLevel_ThrowsArgumentException(string corruptHash, int maxLevel)
        {
            var compressor = new GeohashCompressor();

            Assert.Throws<ArgumentException>(
                () => compressor.Compress(new[] { corruptHash }, minLevel: 1, maxLevel: maxLevel));
        }

        [Theory]
        [InlineData("u33db2m012345", 5)]   // length 13 > MaxPrecision, truncated to 5
        [InlineData("u33db2m012345", 12)]  // length 13 > MaxPrecision, maxLevel 12
        [InlineData("u33db2m01234567890", 4)]
        public void Compress_HashLongerThanMaxPrecision_ThrowsArgumentException(string overlongHash, int maxLevel)
        {
            var compressor = new GeohashCompressor();

            Assert.Throws<ArgumentException>(
                () => compressor.Compress(new[] { overlongHash }, minLevel: 1, maxLevel: maxLevel));
        }

        [Fact]
        public void Compress_ValidHashLongerThanMaxLevel_TruncatesAndNormalizes()
        {
            var compressor = new GeohashCompressor();

            var result = compressor.Compress(new[] { "U33DB2M" }, minLevel: 1, maxLevel: 5);

            Assert.Equal(new[] { "u33db" }, result);
        }

        // =====================================================================
        // P0.5 — Unified top-level GeohashInclusionCriteria
        // =====================================================================

        [Fact]
        public void PolygonHasher_UsesTopLevelGeohashInclusionCriteria()
        {
            Assert.Null(typeof(PolygonHasher).GetNestedType("GeohashInclusionCriteria"));

            var method = typeof(PolygonHasher).GetMethod(nameof(PolygonHasher.GetHashes));
            Assert.NotNull(method);

            var criteriaParam = method!.GetParameters()
                .Single(p => p.Name == "geohashInclusionCriteria");
            Assert.Equal(typeof(GeohashInclusionCriteria), criteriaParam.ParameterType);

            var factory = new GeometryFactory();
            var square = factory.CreatePolygon(new[]
            {
                new Coordinate(13.3, 52.4),
                new Coordinate(13.5, 52.4),
                new Coordinate(13.5, 52.6),
                new Coordinate(13.3, 52.6),
                new Coordinate(13.3, 52.4)
            });

            var polygonHasher = new PolygonHasher();
            var radiusHasher = new RadiusHasher();

            GeohashInclusionCriteria intersects = GeohashInclusionCriteria.Intersects;
            GeohashInclusionCriteria contains = GeohashInclusionCriteria.Contains;

            var polyIntersects = polygonHasher.GetHashes(square, 5, intersects);
            var polyContains = polygonHasher.GetHashes(square, 5, contains);
            var radiusIntersects = radiusHasher.GetHashes(52.5, 13.4, 5_000, 5, intersects);

            Assert.NotEmpty(polyIntersects);
            Assert.Subset(polyIntersects, polyContains);
            Assert.NotEmpty(radiusIntersects);
        }

        // =====================================================================
        // P0.7 — PolygonHasher progress is strictly monotonic & emits 1.0 once
        // =====================================================================

        private sealed class SynchronousProgressRecorder : IProgress<double>
        {
            private int _inReport;
            public bool SawConcurrentReentry { get; private set; }
            public List<double> Values { get; } = new List<double>();

            public void Report(double value)
            {
                if (Interlocked.Exchange(ref _inReport, 1) != 0)
                    SawConcurrentReentry = true;

                try
                {
                    Values.Add(value);
                }
                finally
                {
                    Volatile.Write(ref _inReport, 0);
                }
            }
        }

        [Fact]
        public void PolygonHasher_GetHashes_SynchronousProgress_IsStrictlyMonotonicAndEmitsSingleOne()
        {
            var factory = new GeometryFactory();
            // Spans 1.0° of latitude: at precision 6 (latStep ≈ 0.00549°), ~183 latitude rows
            // processed in parallel via Parallel.For.
            var polygon = factory.CreatePolygon(new[]
            {
                new Coordinate(13.0, 52.0),
                new Coordinate(13.2, 52.0),
                new Coordinate(13.2, 53.0),
                new Coordinate(13.0, 53.0),
                new Coordinate(13.0, 52.0)
            });

            var hasher = new PolygonHasher();

            for (int iteration = 0; iteration < 5; iteration++)
            {
                var recorder = new SynchronousProgressRecorder();

                var hashes = hasher.GetHashes(
                    polygon,
                    geohashPrecision: 6,
                    geohashInclusionCriteria: GeohashInclusionCriteria.Intersects,
                    progress: recorder);

                Assert.NotEmpty(hashes);
                Assert.False(recorder.SawConcurrentReentry, "progress.Report was invoked concurrently.");
                Assert.NotEmpty(recorder.Values);

                for (int i = 0; i < recorder.Values.Count; i++)
                {
                    Assert.InRange(recorder.Values[i], 0.0, 1.0);
                    if (i > 0)
                    {
                        Assert.True(
                            recorder.Values[i] > recorder.Values[i - 1],
                            $"Progress was not strictly monotonic at index {i}: {recorder.Values[i - 1]} -> {recorder.Values[i]}");
                    }
                }

                Assert.Equal(1.0, recorder.Values[recorder.Values.Count - 1]);
                Assert.Equal(1, recorder.Values.Count(v => v == 1.0));
            }
        }

        [Fact]
        public void PolygonHasher_GetHashes_EmptyPolygon_EmitsSingleOne()
        {
            var hasher = new PolygonHasher();
            var recorder = new SynchronousProgressRecorder();

            var hashes = hasher.GetHashes(Polygon.Empty, 5, GeohashInclusionCriteria.Intersects, recorder);

            Assert.Empty(hashes);
            Assert.Equal(new[] { 1.0 }, recorder.Values);
        }

        [Fact]
        public void PolygonHasher_GetHashes_TinyPolygon_EmitsSingleOne()
        {
            var factory = new GeometryFactory();
            var tiny = factory.CreatePolygon(new[]
            {
                new Coordinate(13.3770, 52.5160),
                new Coordinate(13.3780, 52.5160),
                new Coordinate(13.3780, 52.5170),
                new Coordinate(13.3770, 52.5170),
                new Coordinate(13.3770, 52.5160)
            });

            var hasher = new PolygonHasher();
            var recorder = new SynchronousProgressRecorder();

            var hashes = hasher.GetHashes(tiny, 3, GeohashInclusionCriteria.Intersects, recorder);

            Assert.NotEmpty(hashes);
            Assert.False(recorder.SawConcurrentReentry);
            Assert.Equal(1.0, recorder.Values[recorder.Values.Count - 1]);
            Assert.Equal(1, recorder.Values.Count(v => v == 1.0));
        }

        // =====================================================================
        // P1.6 — Geohasher.GetSubhashes and GetParent lowercase normalization
        // =====================================================================

        [Theory]
        [InlineData("U33DB", "u33db")]
        [InlineData("U33dB", "u33db")]
        [InlineData("EZS42", "ezs42")]
        [InlineData("9Q8YYK8YU", "9q8yyk8yu")]
        public void GetSubhashes_UppercaseOrMixedCaseInput_ReturnsLowercaseMatchesLowercaseInput(
            string input, string expectedLower)
        {
            var hasher = new Geohasher();

            string[] actual = hasher.GetSubhashes(input);
            string[] expected = hasher.GetSubhashes(expectedLower);

            Assert.Equal(32, actual.Length);
            Assert.Equal(expected, actual);
            Assert.All(actual, h => Assert.Equal(h.ToLowerInvariant(), h));
        }

        [Theory]
        [InlineData("U33DB", "u33d")]
        [InlineData("U33dB", "u33d")]
        [InlineData("EZS42", "ezs4")]
        [InlineData("9Q", "9")]
        public void GetParent_UppercaseOrMixedCaseInput_ReturnsLowercaseParent(
            string input, string expectedParent)
        {
            var hasher = new Geohasher();

            string actual = hasher.GetParent(input);

            Assert.Equal(expectedParent, actual);
            Assert.Equal(actual.ToLowerInvariant(), actual);
        }
    }
}

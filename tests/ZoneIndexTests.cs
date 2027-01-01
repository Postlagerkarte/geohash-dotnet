using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Geohash.Tests
{
    /// <summary>The expected values come from a loop over <see cref="GeoPolygon.Contains"/>.</summary>
    public sealed class ZoneIndexTests
    {
        // Vertex counts below, at and above multiples of the block size of GeoPolygon.
        private static readonly int[] VertexCounts = { 8, 15, 16, 17, 31, 32, 33, 48, 49, 100 };

        [Fact]
        public void RandomZonesAndPoints_AgreeWithTheLoop()
        {
            var random = new Random(1);
            var zones = Enumerable.Range(0, 250).Select(i => (i, RandomShape(random, i).Polygon)).ToArray();
            var index = new ZoneIndex<int>(zones);
            Assert.Equal(250, index.Count);

            int empty = 0, several = 0;
            for (int n = 0; n < 6_000; n++)
            {
                double latitude = 200 * random.NextDouble() - 100, longitude = 1_500 * random.NextDouble() - 750;
                int count = AssertSameAsLoop(zones, index, latitude, longitude).Length;
                if (count == 0) empty++;
                if (count > 1) several++;
            }

            Assert.True(empty > 500 && several > 500, $"{empty} empty, {several} with several zones");
        }

        [Fact]
        public void PointsOnCornersEdgesAndBoxes_AgreeWithTheLoop()
        {
            var random = new Random(2);
            var shapes = Enumerable.Range(0, 60).Select(i => RandomShape(random, i)).ToArray();
            AssertBorders(shapes);
        }

        [Theory]
        [InlineData(1)]
        [InlineData(-1)]
        public void ZonesAroundAPole_AgreeWithTheLoop(int pole)
        {
            var random = new Random(3);
            var shapes = new List<Shape>();
            foreach (int count in new[] { 8, 16, 17, 31, 32, 33, 49 })
            {
                shapes.Add(PoleShape(random, pole, count, withHoles: false));
                shapes.Add(PoleShape(random, pole, count, withHoles: true));
            }

            AssertBorders(shapes);

            var zones = shapes.Select((shape, i) => (i, shape.Polygon)).ToArray();
            var index = new ZoneIndex<int>(zones);
            for (int n = 0; n < 1_000; n++)
                AssertSameAsLoop(zones, index, pole * (40 + 50 * random.NextDouble()), 1_100 * random.NextDouble() - 550);
            foreach (double longitude in new[] { -540.0, -180, -90, 0, 12.5, 180, 181, 540 })
            {
                // Every second zone has a hole around the pole.
                Assert.Equal(shapes.Count / 2, AssertSameAsLoop(zones, index, pole * 90, longitude).Length);
                Assert.Empty(AssertSameAsLoop(zones, index, pole * -90, longitude));
                Assert.Empty(AssertSameAsLoop(zones, index, pole * 90.5, longitude));
                Assert.Empty(AssertSameAsLoop(zones, index, pole * 97, longitude));
            }
        }

        [Fact]
        public void DateLine_IsNoBorder()
        {
            var zones = new[]
            {
                ("across", Box(-10, 170, 10, -170)),
                ("west of it", Box(-10, 175, 10, 180)),
                ("east of it", Box(-10, -180, 10, -175)),
                ("world", new GeoPolygon(new[] { P(-90, -180), P(-90, 0), P(-90, 180), P(90, 180), P(90, 0), P(90, -180) })),
                ("Greenwich", Box(-10, -5, 10, 5)),
            };
            var index = new ZoneIndex<string>(zones);

            foreach (double longitude in new[] { 180.0, -180, 540, -540, 900 })
                Assert.Equal(new[] { "across", "west of it", "east of it", "world" }, AssertSameAsLoop(zones, index, 0, longitude));
            foreach (double longitude in new[] { 181.0, -179, 541 })
                Assert.Equal(new[] { "across", "east of it", "world" }, AssertSameAsLoop(zones, index, 0, longitude));
            foreach (double longitude in new[] { 179.0, -181, -541 })
                Assert.Equal(new[] { "across", "west of it", "world" }, AssertSameAsLoop(zones, index, 0, longitude));
            foreach (double longitude in new[] { 0.0, -0.0, 360, -360, 720 })
                Assert.Equal(new[] { "world", "Greenwich" }, AssertSameAsLoop(zones, index, 0, longitude));
        }

        [Fact]
        public void OverlappingZones_ComeInInputOrder()
        {
            // 300 squares around one point, in random order of size.
            var random = new Random(4);
            var sizes = Enumerable.Range(1, 300).OrderBy(_ => random.Next()).ToArray();
            var zones = sizes.Select(size => (size, Box(-size / 8.0, -size / 8.0, size / 8.0, size / 8.0))).ToArray();
            var index = new ZoneIndex<int>(zones);

            Assert.Equal(sizes, index.Find(0, 0));
            for (int size = 1; size <= 301; size++)
                Assert.Equal(sizes.Where(s => s >= size), AssertSameAsLoop(zones, index, size / 8.0, -size / 8.0));
        }

        [Fact]
        public void KeyWithSeveralParts_IsReturnedOnce_AtTheFirstMatchingPart()
        {
            // The two A are equal, but not the same object.
            var zones = new[]
            {
                (new string('A', 1), Box(0, 0, 10, 10)), ("B", Box(0, 0, 10, 30)), (new string('A', 1), Box(0, 10, 10, 30)),
            };
            var index = new ZoneIndex<string>(zones);
            Assert.Equal(3, index.Count);
            Assert.Equal(new[] { "A", "B" }, index.Find(5, 5));
            Assert.Equal(new[] { "B", "A" }, index.Find(5, 20));
            Assert.Equal(new[] { "A", "B" }, index.Find(5, 10));

            var random = new Random(5);
            var parts = Enumerable.Range(0, 400).Select(i => (random.Next(60), RandomShape(random, i).Polygon)).ToArray();
            var partIndex = new ZoneIndex<int>(parts);
            int repeated = 0;
            for (int n = 0; n < 3_000; n++)
            {
                double latitude = 180 * random.NextDouble() - 90, longitude = 360 * random.NextDouble() - 180;
                int count = AssertSameAsLoop(parts, partIndex, latitude, longitude).Length;
                if (count < parts.Count(z => z.Polygon.Contains(latitude, longitude))) repeated++;
            }

            Assert.True(repeated > 200, $"Only {repeated} points in several parts of a zone.");
        }

        [Fact]
        public void EmptyIndexAndEmptyPolygons_NeverMatch()
        {
            var none = new ZoneIndex<string>(Array.Empty<(string, GeoPolygon)>());
            Assert.Equal(0, none.Count);
            Assert.Same(Array.Empty<string>(), none.Find(0, 0));
            Assert.False(none.Contains(0, 0));

            var onlyEmpty = new ZoneIndex<string>(new[] { ("a", GeoPolygon.Empty) });
            Assert.Equal(1, onlyEmpty.Count);
            Assert.Same(Array.Empty<string>(), onlyEmpty.Find(0, 0));
            Assert.False(onlyEmpty.Contains(0, 0));

            var mixed = new ZoneIndex<string>(new[] { ("a", GeoPolygon.Empty), ("b", Box(-1, -1, 1, 1)), ("c", GeoPolygon.Empty) });
            Assert.Equal(3, mixed.Count);
            Assert.Equal(new[] { "b" }, mixed.Find(0, 0));
            Assert.Same(Array.Empty<string>(), mixed.Find(5, 5));
        }

        [Fact]
        public void InvalidInput_Throws()
        {
            Assert.Equal("zones", Assert.Throws<ArgumentNullException>(() => new ZoneIndex<int>((IEnumerable<(int, GeoPolygon)>)null!)).ParamName);
            Assert.Equal("zones", Assert.Throws<ArgumentException>(
                () => new ZoneIndex<int>(new[] { (1, Box(0, 0, 1, 1)), (2, null!) })).ParamName);
            Assert.Equal("zones", Assert.Throws<ArgumentException>(
                () => new ZoneIndex<string>(new[] { ((string)null!, Box(0, 0, 1, 1)) })).ParamName);

            foreach (var index in new[]
            {
                new ZoneIndex<int>(Array.Empty<(int, GeoPolygon)>()), new ZoneIndex<int>(new[] { (1, Box(0, 0, 1, 1)) }),
            })
            {
                foreach (double value in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity })
                {
                    Assert.Equal("latitude", Assert.Throws<ArgumentOutOfRangeException>(() => index.Find(value, 0)).ParamName);
                    Assert.Equal("longitude", Assert.Throws<ArgumentOutOfRangeException>(() => index.Find(0, value)).ParamName);
                    Assert.Equal("latitude", Assert.Throws<ArgumentOutOfRangeException>(() => index.Contains(value, 0)).ParamName);
                    Assert.Equal("longitude", Assert.Throws<ArgumentOutOfRangeException>(() => index.Contains(0, value)).ParamName);
                }
            }
        }

        [Fact]
        public void ExtremeFiniteValues_AgreeWithTheLoop()
        {
            var zones = new[] { (1, Box(-90, -180, 90, -10)), (2, Box(-90, -10, 90, 120)), (3, Box(-90, 120, 90, 180)) };
            var index = new ZoneIndex<int>(zones);
            var values = new[] { 0.0, double.Epsilon, 1e-300, 90, Math.BitIncrement(90.0), 180, Math.BitIncrement(180.0), 1e18, 1e300, double.MaxValue };
            foreach (double latitude in values.Concat(values.Select(v => -v)))
            {
                foreach (double longitude in values.Concat(values.Select(v => -v)))
                {
                    var keys = AssertSameAsLoop(zones, index, latitude, longitude);
                    Assert.Equal(Math.Abs(latitude) <= 90, keys.Length > 0);
                }
            }
        }

        [Fact]
        public void Input_IsReadOnce_AndCanBeChangedAfterwards()
        {
            int starts = 0;
            IEnumerable<(int, GeoPolygon)> Zones()
            {
                starts++;
                yield return (1, Box(0, 0, 10, 10));
                yield return (2, Box(5, 5, 15, 15));
            }

            Assert.Equal(new[] { 1, 2 }, new ZoneIndex<int>(Zones()).Find(7, 7));
            Assert.Equal(1, starts);

            var list = Zones().ToList();
            var index = new ZoneIndex<int>(list);
            list[0] = (3, Box(50, 50, 60, 60));
            list.RemoveAt(1);
            Assert.Equal(2, index.Count);
            Assert.Equal(new[] { 1, 2 }, index.Find(7, 7));
            Assert.False(index.Contains(55, 55));
        }

        [Fact]
        public void ParallelLookups_AgreeWithTheLoop()
        {
            // Up to 200 zones per point and a key for every two zones, so that all threads need large buffers.
            var random = new Random(6);
            var zones = Enumerable.Range(0, 200)
                .Select(i => (i / 2, Star(random, 0, 175 + 10 * random.NextDouble(), 10 + 20 * random.NextDouble(), 40, false).Polygon))
                .OrderBy(_ => random.Next()).ToArray();
            var index = new ZoneIndex<int>(zones);
            var points = Enumerable.Range(0, 400)
                .Select(_ => (Latitude: 60 * random.NextDouble() - 30, Longitude: 150 + 60 * random.NextDouble())).ToArray();
            var expected = points.Select(p => Loop(zones, p.Latitude, p.Longitude)).ToArray();
            Assert.Contains(expected, keys => keys.Length > 64);

            int different = 0;
            Parallel.For(0, 8, new ParallelOptions { MaxDegreeOfParallelism = 8 }, thread =>
            {
                for (int n = 0; n < 1_000; n++)
                {
                    int i = (n * 7 + thread * 53) % points.Length;
                    var (latitude, longitude) = points[i];
                    if (!index.Find(latitude, longitude).SequenceEqual(expected[i]) ||
                        index.Contains(latitude, longitude) != expected[i].Length > 0)
                        Interlocked.Increment(ref different);
                }
            });
            Assert.Equal(0, different);
        }

        [Fact]
        public void LookupWithoutMatch_AllocatesNothing()
        {
            var random = new Random(7);
            var index = new ZoneIndex<int>(Enumerable.Range(0, 100).Select(i => (i, RandomShape(random, i).Polygon)).Append((100, Box(0, 0, 1, 1))));
            var misses = Enumerable.Range(0, 2_000).Select(_ => (180 * random.NextDouble() - 90, 360 * random.NextDouble() - 180))
                .Where(p => !index.Contains(p.Item1, p.Item2)).ToArray();
            Assert.True(misses.Length > 100);

            long before = GC.GetAllocatedBytesForCurrentThread();
            bool found = index.Contains(0.5, 0.5);
            int count = 0;
            foreach (var (latitude, longitude) in misses) count += index.Find(latitude, longitude).Count;
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

            Assert.True(found);
            Assert.Equal(0, count);
            Assert.Equal(0, allocated);
        }

        // ---------- Comparison with the loop ----------

        private static TKey[] Loop<TKey>((TKey key, GeoPolygon polygon)[] zones, double latitude, double longitude)
        {
            var keys = new List<TKey>();
            foreach (var (key, polygon) in zones)
                if (polygon.Contains(latitude, longitude) && !keys.Contains(key)) keys.Add(key);
            return keys.ToArray();
        }

        private static TKey[] AssertSameAsLoop<TKey>(
            (TKey key, GeoPolygon polygon)[] zones, ZoneIndex<TKey> index, double latitude, double longitude) where TKey : notnull
        {
            TKey[] expected = Loop(zones, latitude, longitude);
            IReadOnlyList<TKey> actual = index.Find(latitude, longitude);
            if (!expected.SequenceEqual(actual))
                Assert.Fail($"({latitude:R}, {longitude:R}): {string.Join(",", expected)} expected, {string.Join(",", actual)} found.");
            if (index.Contains(latitude, longitude) != expected.Length > 0)
                Assert.Fail($"({latitude:R}, {longitude:R}): Contains is {expected.Length == 0}.");
            return expected;
        }

        // Points on the border of each shape and on its bounding box, on every turn, and their direct neighbors.
        private static void AssertBorders(IReadOnlyList<Shape> shapes)
        {
            var zones = shapes.Select((shape, i) => (i, shape.Polygon)).ToArray();
            var index = new ZoneIndex<int>(zones);
            for (int i = 0; i < zones.Length; i++)
            {
                foreach (GeoPoint point in shapes[i].Border)
                    for (int turn = -1; turn <= 1; turn++)
                        Assert.Contains(i, AssertSameAsLoop(zones, index, point.Latitude, point.Longitude + 360 * turn));

                foreach (var (latitude, longitude) in shapes[i].Border.Where((_, n) => n % 4 == 0).Concat(shapes[i].BoxPoints))
                {
                    AssertSameAsLoop(zones, index, latitude, longitude);
                    AssertSameAsLoop(zones, index, Math.BitIncrement(latitude), longitude);
                    AssertSameAsLoop(zones, index, Math.BitDecrement(latitude), longitude);
                    AssertSameAsLoop(zones, index, latitude, Math.BitIncrement(longitude));
                    AssertSameAsLoop(zones, index, latitude, Math.BitDecrement(longitude));
                }
            }
        }

        // ---------- Shapes ----------

        // Border: corners and the middle of each edge. All coordinates are multiples of 1/1024, so these points are exactly on
        // the border. Longitudes in Border and BoxPoints can be outside +/-180.
        private sealed record Shape(GeoPolygon Polygon, List<GeoPoint> Border, List<GeoPoint> BoxPoints);

        private static GeoPoint P(double latitude, double longitude) => new GeoPoint(latitude, longitude);

        private static double Dyadic(double value) => Math.Round(value * 1024) / 1024;

        private static GeoPolygon Box(double south, double west, double north, double east) =>
            new GeoPolygon(new[] { P(south, west), P(south, east), P(north, east), P(north, west) });

        private static Shape RandomShape(Random random, int number) => Star(
            random, 120 * random.NextDouble() - 60, number % 3 == 0 ? 180 : 360 * random.NextDouble() - 180,
            3 + 25 * random.NextDouble(), VertexCounts[random.Next(VertexCounts.Length)], random.Next(2) == 0);

        private static Shape Star(Random random, double latitude, double longitude, double radius, int count, bool withHole)
        {
            // The first point decides if the longitudes in the polygon go beyond 180 or beyond -180.
            double start = 2 * Math.PI * random.NextDouble();
            List<GeoPoint> Ring(double from, double to)
            {
                var ring = new List<GeoPoint>();
                for (int i = 0; i < count; i++)
                {
                    double angle = start + 2 * Math.PI * (i + 0.8 * random.NextDouble()) / count;
                    double distance = radius * (from + (to - from) * random.NextDouble());
                    ring.Add(P(Dyadic(latitude + distance * Math.Sin(angle)), Dyadic(longitude + distance * Math.Cos(angle))));
                }

                ring.Add(ring[0]);
                return ring;
            }

            return CreateShape(Ring(0.6, 1), withHole ? new[] { Ring(0.2, 0.4) } : Array.Empty<List<GeoPoint>>());
        }

        private static Shape PoleShape(Random random, int pole, int count, bool withHoles)
        {
            // Goes around once: the last point is the first one, 360 degrees further east.
            List<GeoPoint> Ring(double from, double to)
            {
                double start = 360 * random.NextDouble() - 180;
                var ring = Enumerable.Range(0, count).Select(i => P(
                    pole * Dyadic(from + (to - from) * random.NextDouble()),
                    Dyadic(start + 360 * (i + 0.8 * random.NextDouble()) / count))).ToList();
                ring.Add(P(ring[0].Latitude, ring[0].Longitude + 360));
                return ring;
            }

            var holes = new List<List<GeoPoint>>();
            if (withHoles)
            {
                holes.Add(Ring(80, 85));
                foreach (double west in new[] { 170.0, -20 })
                    holes.Add(new List<GeoPoint>
                    {
                        P(pole * 72, west), P(pole * 72, west + 20), P(pole * 76, west + 20), P(pole * 76, west), P(pole * 72, west),
                    });
            }

            return CreateShape(Ring(50, 70), holes);
        }

        // Rings are closed and have continuous longitudes.
        private static Shape CreateShape(List<GeoPoint> exterior, IReadOnlyList<List<GeoPoint>> holes)
        {
            static IEnumerable<GeoPoint> Wrap(List<GeoPoint> ring) => ring.Take(ring.Count - 1).Select(
                p => P(p.Latitude, p.Longitude > 180 ? p.Longitude - 360 : p.Longitude < -180 ? p.Longitude + 360 : p.Longitude));

            var border = new List<GeoPoint>();
            foreach (var ring in holes.Prepend(exterior))
            {
                for (int i = 1; i < ring.Count; i++)
                {
                    border.Add(ring[i]);
                    border.Add(P((ring[i - 1].Latitude + ring[i].Latitude) / 2, (ring[i - 1].Longitude + ring[i].Longitude) / 2));
                }
            }

            double south = exterior.Min(p => p.Latitude), north = exterior.Max(p => p.Latitude);
            double west = exterior.Min(p => p.Longitude), east = exterior.Max(p => p.Longitude);
            var boxPoints = (from latitude in new[] { south, (south + north) / 2, north }
                             from longitude in new[] { west, (west + east) / 2, east }
                             select P(latitude, longitude)).ToList();
            return new Shape(new GeoPolygon(Wrap(exterior), holes.Select(Wrap)), border, boxPoints);
        }
    }
}

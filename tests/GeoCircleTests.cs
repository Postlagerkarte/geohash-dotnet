using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace Geohash.Tests
{
    public sealed class GeoCircleTests
    {
        [Fact]
        public void RandomPoints_AgreeWithDistance_AndIndex()
        {
            var random = new Random(42);
            var circles = Enumerable.Range(0, 80).Select(i =>
                (i, new GeoCircle(new GeoPoint(random.NextDouble() * 180 - 90, random.NextDouble() * 360 - 180),
                    i % 2 == 0 ? 1_000 : random.NextDouble() * 21_000_000))).ToArray();
            var index = new ZoneIndex<int>(circles);
            foreach (var (_, circle) in circles)
            {
                for (int n = 0; n < 100; n++)
                {
                    double lat = n < 50 ? circle.Center.Latitude + (random.NextDouble() - 0.5) * 0.04 : random.NextDouble() * 180 - 90;
                    double lng = n < 50 ? circle.Center.Longitude + (random.NextDouble() - 0.5) * 0.04 : random.NextDouble() * 1_440 - 720;
                    var expected = circles.Where(z => lat >= -90 && lat <= 90 &&
                        RadiusHasher.GetDistanceMeters(z.Item2.Center.Latitude, z.Item2.Center.Longitude, lat, lng) <= z.Item2.RadiusMeters)
                        .Select(z => z.i).ToArray();
                    Assert.Equal(expected, circles.Where(z => z.Item2.Contains(lat, lng)).Select(z => z.i));
                    Assert.Equal(expected, index.Find(lat, lng));
                    Assert.Equal(expected.Length > 0, index.Contains(lat, lng));
                }
            }
        }

        [Theory]
        [InlineData(0, 179.999)]
        [InlineData(89.999, 12)]
        [InlineData(-89.999, -120)]
        [InlineData(90, 180)]
        [InlineData(-90, -180)]
        [InlineData(52.52, 13.405)]
        public void NearBoundaryAndExtrema_IndexNeverLosesDirectHits(double lat, double lng)
        {
            var circle = new GeoCircle(new GeoPoint(lat, lng), 1_000);
            var index = new ZoneIndex<int>(new[] { (1, circle) });
            for (int bearing = 0; bearing < 360; bearing++)
            {
                foreach (double radius in new[] { 0, 999.999, 1_000, 1_000.001 })
                {
                    var p = Destination(circle.Center, radius, bearing);
                    Assert.Equal(circle.Contains(p.Latitude, p.Longitude), index.Contains(p.Latitude, p.Longitude));
                    if (radius != 1_000) Assert.Equal(radius < 1_000, circle.Contains(p.Latitude, p.Longitude));
                }
            }
        }

        [Theory]
        [InlineData(89.99999, 1)]
        [InlineData(-89.99999, 1)]
        [InlineData(89.999, 100)]
        [InlineData(45, 10_000_000)]
        [InlineData(0, 20_000_000)]
        public void SmallPolarAndLargeCircles_IndexAgreesAtExtrema(double latitude, double radius)
        {
            var circle = new GeoCircle(new GeoPoint(latitude, 179.99999), radius);
            var index = new ZoneIndex<int>(new[] { (1, circle) });
            for (int bearing = 0; bearing < 3_600; bearing++)
            {
                var point = Destination(circle.Center, radius, bearing / 10.0);
                Assert.Equal(circle.Contains(point.Latitude, point.Longitude), index.Contains(point.Latitude, point.Longitude));
            }
            double angularRadius = radius / RadiusHasher.EarthRadiusMeters;
            double phi = latitude * Math.PI / 180;
            if (Math.Abs(phi) + angularRadius < Math.PI / 2)
            {
                double delta = Math.Asin(Math.Sin(angularRadius) / Math.Cos(phi));
                double extremeLat = Math.Atan2(Math.Sin(phi), Math.Cos(phi) * Math.Cos(delta)) * 180 / Math.PI;
                foreach (double offset in new[] { -1e-7, -1e-8, -1e-9, -1e-10, 0, 1e-10, 1e-9, 1e-8, 1e-7 })
                {
                    double lng = circle.Center.Longitude + delta * 180 / Math.PI + offset;
                    Assert.Equal(circle.Contains(extremeLat, lng), index.Contains(extremeLat, lng));
                }
            }
        }

        [Fact]
        public void ZeroRadiusAndWholeEarth_HandleEquivalentCoordinates()
        {
            var zero = new GeoCircle(new GeoPoint(0, 180), 0);
            Assert.Equal(-180, zero.Center.Longitude);
            Assert.True(zero.Contains(0, 540));
            Assert.False(zero.Contains(double.Epsilon, -180));
            Assert.False(zero.Contains(0, -179.999));
            foreach (double pole in new[] { -90.0, 90 })
            {
                var circle = new GeoCircle(new GeoPoint(pole, 25), 0);
                var index = new ZoneIndex<int>(new[] { (1, circle) });
                Assert.True(circle.Contains(pole, -100));
                Assert.True(index.Contains(pole, -100));
                Assert.False(circle.Contains(-pole, 25));
            }
            foreach (double radius in new[] { Math.PI * RadiusHasher.EarthRadiusMeters, double.MaxValue })
            {
                var circle = new GeoCircle(new GeoPoint(52, 13), radius);
                var index = new ZoneIndex<int>(new[] { (1, circle) });
                Assert.True(index.Contains(-52, 193));
                Assert.True(index.Contains(90, 0));
                Assert.False(index.Contains(91, 0));
            }
        }

        [Fact]
        public void MixedShapes_PreserveInputOrderAndRepeatedKeys()
        {
            var polygon = new GeoPolygon(new[] { new GeoPoint(-1, -1), new GeoPoint(-1, 1), new GeoPoint(1, 1), new GeoPoint(1, -1) });
            var zones = new (string key, GeoShape shape)[]
            {
                ("A", new GeoCircle(new GeoPoint(10, 10), 1_000)),
                ("B", polygon),
                ("A", new GeoCircle(new GeoPoint(0, 0), 1_000)),
                ("B", new GeoCircle(new GeoPoint(0, 0), 1_000)),
                ("empty", GeoPolygon.Empty),
            };
            var index = new ZoneIndex<string>(zones);
            Assert.Equal(5, index.Count);
            Assert.Equal(new[] { "B", "A" }, index.Find(0, 0));
            Assert.Equal(new[] { "A" }, index.Find(10, 10));
            Parallel.For(0, 100, _ => Assert.Equal(new[] { "B", "A" }, index.Find(0, 360)));
            zones[1] = ("changed", GeoPolygon.Empty);
            Assert.Equal(new[] { "B", "A" }, index.Find(0, 0));
        }

        [Fact]
        public void InvalidInputs_ThrowWithParameterNames()
        {
            foreach (double value in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity })
            {
                Assert.Equal("center", Assert.Throws<ArgumentOutOfRangeException>(() => new GeoCircle(new GeoPoint(value, 0), 1)).ParamName);
                Assert.Equal("center", Assert.Throws<ArgumentOutOfRangeException>(() => new GeoCircle(new GeoPoint(0, value), 1)).ParamName);
                Assert.Equal("radiusMeters", Assert.Throws<ArgumentOutOfRangeException>(() => new GeoCircle(new GeoPoint(0, 0), value)).ParamName);
                var circle = new GeoCircle(new GeoPoint(0, 0), 1);
                Assert.Equal("latitude", Assert.Throws<ArgumentOutOfRangeException>(() => circle.Contains(value, 0)).ParamName);
                Assert.Equal("longitude", Assert.Throws<ArgumentOutOfRangeException>(() => circle.Contains(0, value)).ParamName);
            }
            Assert.Throws<ArgumentOutOfRangeException>(() => new GeoCircle(new GeoPoint(91, 0), 1));
            Assert.Throws<ArgumentOutOfRangeException>(() => new GeoCircle(new GeoPoint(-91, 0), 1));
            Assert.Throws<ArgumentOutOfRangeException>(() => new GeoCircle(new GeoPoint(0, 0), -1));
            Assert.Equal("zones", Assert.Throws<ArgumentNullException>(() => new ZoneIndex<int>((IEnumerable<(int, GeoCircle)>)null)).ParamName);
            Assert.Throws<ArgumentException>(() => new ZoneIndex<int>(new[] { (1, (GeoCircle)null) }));
            Assert.Throws<ArgumentException>(() => new ZoneIndex<int>(new[] { (1, (GeoShape)null) }));
            Assert.Empty(new ZoneIndex<int>(Array.Empty<(int, GeoCircle)>()).Find(0, 0));
        }

        private static GeoPoint Destination(GeoPoint center, double meters, double bearingDegrees)
        {
            double phi = center.Latitude * Math.PI / 180, lambda = center.Longitude * Math.PI / 180;
            double d = meters / RadiusHasher.EarthRadiusMeters, bearing = bearingDegrees * Math.PI / 180;
            double lat = Math.Asin(Math.Sin(phi) * Math.Cos(d) + Math.Cos(phi) * Math.Sin(d) * Math.Cos(bearing));
            double lng = lambda + Math.Atan2(Math.Sin(bearing) * Math.Sin(d) * Math.Cos(phi), Math.Cos(d) - Math.Sin(phi) * Math.Sin(lat));
            return new GeoPoint(lat * 180 / Math.PI, lng * 180 / Math.PI);
        }
    }
}

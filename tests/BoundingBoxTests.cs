using Xunit;

namespace Geohash.Tests
{
    public sealed class BoundingBoxTests
    {
        // -----------------------------------------------------------------
        // Geometry properties: Width, Height, CenterLat, CenterLng
        // -----------------------------------------------------------------

        [Theory]
        [InlineData(10.0, 20.0, 30.0, 50.0, 30.0, 20.0, 20.0, 35.0)]
        [InlineData(-40.0, -100.0, -10.0, -20.0, 80.0, 30.0, -25.0, -60.0)]
        [InlineData(-15.0, -30.0, 25.0, 10.0, 40.0, 40.0, 5.0, -10.0)]
        [InlineData(-90.0, -180.0, 90.0, 180.0, 360.0, 180.0, 0.0, 0.0)]
        [InlineData(42.5, -71.25, 42.5, -71.25, 0.0, 0.0, 42.5, -71.25)]
        public void GeometryProperties_ReturnExpectedWidthHeightAndCenter(
            double minLat, double minLng, double maxLat, double maxLng,
            double expectedWidth, double expectedHeight,
            double expectedCenterLat, double expectedCenterLng)
        {
            var box = new BoundingBox(minLat, minLng, maxLat, maxLng);

            Assert.Equal(minLat, box.MinLat);
            Assert.Equal(minLng, box.MinLng);
            Assert.Equal(maxLat, box.MaxLat);
            Assert.Equal(maxLng, box.MaxLng);
            Assert.Equal(expectedWidth, box.Width, 12);
            Assert.Equal(expectedHeight, box.Height, 12);
            Assert.Equal(expectedCenterLat, box.CenterLat, 12);
            Assert.Equal(expectedCenterLng, box.CenterLng, 12);
        }

        // -----------------------------------------------------------------
        // Contains
        // -----------------------------------------------------------------

        [Theory]
        // Strictly interior
        [InlineData(0.0, 0.0)]
        [InlineData(5.0, -5.0)]
        // All four edges
        [InlineData(-10.0, 0.0)]
        [InlineData(10.0, 0.0)]
        [InlineData(0.0, -20.0)]
        [InlineData(0.0, 20.0)]
        // All four corners
        [InlineData(-10.0, -20.0)]
        [InlineData(-10.0, 20.0)]
        [InlineData(10.0, -20.0)]
        [InlineData(10.0, 20.0)]
        public void Contains_PointInsideOrOnBorder_ReturnsTrue(double lat, double lng)
        {
            var box = new BoundingBox(-10.0, -20.0, 10.0, 20.0);

            Assert.True(box.Contains(lat, lng));
        }

        [Theory]
        // Outside each cardinal side
        [InlineData(10.0001, 0.0)]
        [InlineData(-10.0001, 0.0)]
        [InlineData(0.0, 20.0001)]
        [InlineData(0.0, -20.0001)]
        // Diagonally outside each corner
        [InlineData(11.0, 21.0)]
        [InlineData(11.0, -21.0)]
        [InlineData(-11.0, 21.0)]
        [InlineData(-11.0, -21.0)]
        public void Contains_PointOutside_ReturnsFalse(double lat, double lng)
        {
            var box = new BoundingBox(-10.0, -20.0, 10.0, 20.0);

            Assert.False(box.Contains(lat, lng));
        }

        // -----------------------------------------------------------------
        // Intersects
        // -----------------------------------------------------------------

        [Fact]
        public void Intersects_OverlappingBoxes_ReturnsTrueSymmetrically()
        {
            var a = new BoundingBox(0.0, 0.0, 10.0, 10.0);
            var neOverlap = new BoundingBox(5.0, 5.0, 15.0, 15.0);
            var swOverlap = new BoundingBox(-5.0, -5.0, 5.0, 5.0);
            var crossOverlap = new BoundingBox(3.0, -5.0, 7.0, 15.0);

            Assert.True(a.Intersects(neOverlap));
            Assert.True(neOverlap.Intersects(a));

            Assert.True(a.Intersects(swOverlap));
            Assert.True(swOverlap.Intersects(a));

            Assert.True(a.Intersects(crossOverlap));
            Assert.True(crossOverlap.Intersects(a));
        }

        [Theory]
        // Touching north edge (other.MinLat == a.MaxLat)
        [InlineData(10.0, 0.0, 20.0, 10.0)]
        // Touching south edge (other.MaxLat == a.MinLat)
        [InlineData(-10.0, 0.0, 0.0, 10.0)]
        // Touching east edge (other.MinLng == a.MaxLng)
        [InlineData(0.0, 10.0, 10.0, 20.0)]
        // Touching west edge (other.MaxLng == a.MinLng)
        [InlineData(0.0, -10.0, 10.0, 0.0)]
        // Touching single corners (NE, SE, SW, NW)
        [InlineData(10.0, 10.0, 20.0, 20.0)]
        [InlineData(-10.0, 10.0, 0.0, 20.0)]
        [InlineData(-10.0, -10.0, 0.0, 0.0)]
        [InlineData(10.0, -10.0, 20.0, 0.0)]
        public void Intersects_EdgeAndCornerTouchingBoxes_ReturnsTrueSymmetrically(
            double minLat, double minLng, double maxLat, double maxLng)
        {
            var a = new BoundingBox(0.0, 0.0, 10.0, 10.0);
            var touching = new BoundingBox(minLat, minLng, maxLat, maxLng);

            Assert.True(a.Intersects(touching));
            Assert.True(touching.Intersects(a));
        }

        [Fact]
        public void Intersects_ContainedAndIdenticalBoxes_ReturnsTrueSymmetrically()
        {
            var outer = new BoundingBox(-10.0, -10.0, 10.0, 10.0);
            var inner = new BoundingBox(-2.0, -3.0, 4.0, 5.0);
            var pointBox = new BoundingBox(1.0, 1.0, 1.0, 1.0);
            var same = new BoundingBox(-10.0, -10.0, 10.0, 10.0);

            Assert.True(outer.Intersects(inner));
            Assert.True(inner.Intersects(outer));

            Assert.True(outer.Intersects(pointBox));
            Assert.True(pointBox.Intersects(outer));

            Assert.True(outer.Intersects(same));
            Assert.True(same.Intersects(outer));
        }

        [Theory]
        // Disjoint strictly north (same longitude range)
        [InlineData(10.0001, 0.0, 20.0, 10.0)]
        // Disjoint strictly south (same longitude range)
        [InlineData(-20.0, 0.0, -0.0001, 10.0)]
        // Disjoint strictly east (same latitude range)
        [InlineData(0.0, 10.0001, 10.0, 20.0)]
        // Disjoint strictly west (same latitude range)
        [InlineData(0.0, -20.0, 10.0, -0.0001)]
        // Disjoint diagonally (NE, SE, SW, NW)
        [InlineData(11.0, 11.0, 20.0, 20.0)]
        [InlineData(-20.0, 11.0, -1.0, 20.0)]
        [InlineData(-20.0, -20.0, -1.0, -1.0)]
        [InlineData(11.0, -20.0, 20.0, -1.0)]
        public void Intersects_DisjointBoxesInAllDirections_ReturnsFalseSymmetrically(
            double minLat, double minLng, double maxLat, double maxLng)
        {
            var a = new BoundingBox(0.0, 0.0, 10.0, 10.0);
            var disjoint = new BoundingBox(minLat, minLng, maxLat, maxLng);

            Assert.False(a.Intersects(disjoint));
            Assert.False(disjoint.Intersects(a));
        }

        // -----------------------------------------------------------------
        // Value equality (readonly record struct)
        // -----------------------------------------------------------------

        [Fact]
        public void ValueEquality_IdenticalCoordinates_AreEqualWithSameHashCode()
        {
            var a = new BoundingBox(-10.5, -20.25, 30.75, 40.125);
            var b = new BoundingBox(-10.5, -20.25, 30.75, 40.125);

            Assert.True(a == b);
            Assert.False(a != b);
            Assert.True(a.Equals(b));
            Assert.True(a.Equals((object)b));
            Assert.Equal(a.GetHashCode(), b.GetHashCode());
            Assert.Equal(a, b);
        }

        [Fact]
        public void ValueEquality_DifferentSingleCoordinate_AreNotEqual()
        {
            var baseline = new BoundingBox(1.0, 2.0, 3.0, 4.0);
            var diffMinLat = baseline with { MinLat = 1.5 };
            var diffMinLng = baseline with { MinLng = 2.5 };
            var diffMaxLat = baseline with { MaxLat = 3.5 };
            var diffMaxLng = baseline with { MaxLng = 4.5 };

            Assert.NotEqual(baseline, diffMinLat);
            Assert.NotEqual(baseline, diffMinLng);
            Assert.NotEqual(baseline, diffMaxLat);
            Assert.NotEqual(baseline, diffMaxLng);

            Assert.True(baseline != diffMinLat);
            Assert.False(baseline == diffMinLat);
            Assert.False(baseline.Equals(diffMinLng));
            Assert.False(baseline.Equals((object)null));
            Assert.False(baseline.Equals("not a bounding box"));

            // Original remains immutable after with-expressions
            Assert.Equal(new BoundingBox(1.0, 2.0, 3.0, 4.0), baseline);
        }
    }
}

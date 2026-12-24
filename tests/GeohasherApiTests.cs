using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Geohash.Tests
{
    public sealed class GeohasherApiTests
    {
        private readonly Geohasher _geohasher = new Geohasher();

        private static readonly Direction[] AllDirections =
        {
            Direction.North,
            Direction.NorthEast,
            Direction.East,
            Direction.SouthEast,
            Direction.South,
            Direction.SouthWest,
            Direction.West,
            Direction.NorthWest
        };

        private static readonly Dictionary<Direction, Direction> OppositeDirections = new()
        {
            [Direction.North] = Direction.South,
            [Direction.NorthEast] = Direction.SouthWest,
            [Direction.East] = Direction.West,
            [Direction.SouthEast] = Direction.NorthWest,
            [Direction.South] = Direction.North,
            [Direction.SouthWest] = Direction.NorthEast,
            [Direction.West] = Direction.East,
            [Direction.NorthWest] = Direction.SouthEast
        };

        // -----------------------------------------------------------------
        // Geohasher.GetNeighbors
        // -----------------------------------------------------------------

        [Theory]
        [InlineData("k")]
        [InlineData("s00")]
        [InlineData("dr5reg")]
        [InlineData("u4pruyd")]
        [InlineData("r3gx2f")]
        public void GetNeighbors_InteriorCell_ReturnsAllEightAdjacentCells(string centerHash)
        {
            var centerBox = _geohasher.GetBoundingBox(centerHash);
            var neighbors = _geohasher.GetNeighbors(centerHash);

            Assert.Equal(8, neighbors.Count);

            // Every direction is populated and matches GetNeighbor(hash, dir)
            foreach (var dir in AllDirections)
            {
                Assert.True(neighbors.ContainsKey(dir), $"Missing direction {dir}");
                Assert.Equal(_geohasher.GetNeighbor(centerHash, dir), neighbors[dir]);
                Assert.Equal(centerHash.Length, neighbors[dir].Length);
                Assert.NotEqual(centerHash, neighbors[dir]);
            }

            // All 8 neighbors are distinct
            Assert.Equal(8, neighbors.Values.Distinct(StringComparer.Ordinal).Count());

            // Geometric adjacency assertions relative to center bounding box
            var nBox = _geohasher.GetBoundingBox(neighbors[Direction.North]);
            var sBox = _geohasher.GetBoundingBox(neighbors[Direction.South]);
            var eBox = _geohasher.GetBoundingBox(neighbors[Direction.East]);
            var wBox = _geohasher.GetBoundingBox(neighbors[Direction.West]);
            var neBox = _geohasher.GetBoundingBox(neighbors[Direction.NorthEast]);
            var seBox = _geohasher.GetBoundingBox(neighbors[Direction.SouthEast]);
            var swBox = _geohasher.GetBoundingBox(neighbors[Direction.SouthWest]);
            var nwBox = _geohasher.GetBoundingBox(neighbors[Direction.NorthWest]);

            Assert.Equal(centerBox.MaxLat, nBox.MinLat, 10);
            Assert.Equal(centerBox.MinLng, nBox.MinLng, 10);
            Assert.Equal(centerBox.MaxLng, nBox.MaxLng, 10);

            Assert.Equal(centerBox.MinLat, sBox.MaxLat, 10);
            Assert.Equal(centerBox.MinLng, sBox.MinLng, 10);
            Assert.Equal(centerBox.MaxLng, sBox.MaxLng, 10);

            Assert.Equal(centerBox.MaxLng, eBox.MinLng, 10);
            Assert.Equal(centerBox.MinLat, eBox.MinLat, 10);
            Assert.Equal(centerBox.MaxLat, eBox.MaxLat, 10);

            Assert.Equal(centerBox.MinLng, wBox.MaxLng, 10);
            Assert.Equal(centerBox.MinLat, wBox.MinLat, 10);
            Assert.Equal(centerBox.MaxLat, wBox.MaxLat, 10);

            Assert.Equal(centerBox.MaxLat, neBox.MinLat, 10);
            Assert.Equal(centerBox.MaxLng, neBox.MinLng, 10);

            Assert.Equal(centerBox.MinLat, seBox.MaxLat, 10);
            Assert.Equal(centerBox.MaxLng, seBox.MinLng, 10);

            Assert.Equal(centerBox.MinLat, swBox.MaxLat, 10);
            Assert.Equal(centerBox.MinLng, swBox.MaxLng, 10);

            Assert.Equal(centerBox.MaxLat, nwBox.MinLat, 10);
            Assert.Equal(centerBox.MinLng, nwBox.MaxLng, 10);

            // Stepping to each neighbor and back in the opposite direction returns the original cell
            foreach (var dir in AllDirections)
            {
                var opposite = OppositeDirections[dir];
                string back = _geohasher.GetNeighbors(neighbors[dir])[opposite];
                Assert.Equal(centerHash, back);
            }
        }

        [Fact]
        public void GetNeighbors_KnownReferenceCell_MatchesExpectedNeighbors()
        {
            var neighbors = _geohasher.GetNeighbors("ezs42");

            Assert.Equal("ezs48", neighbors[Direction.North]);
            Assert.Equal("ezs49", neighbors[Direction.NorthEast]);
            Assert.Equal("ezs43", neighbors[Direction.East]);
            Assert.Equal("ezs41", neighbors[Direction.SouthEast]);
            Assert.Equal("ezs40", neighbors[Direction.South]);
            Assert.Equal("ezefp", neighbors[Direction.SouthWest]);
            Assert.Equal("ezefr", neighbors[Direction.West]);
            Assert.Equal("ezefx", neighbors[Direction.NorthWest]);
        }

        [Fact]
        public void GetNeighbors_UppercaseInput_MatchesLowercaseNeighbors()
        {
            var lower = _geohasher.GetNeighbors("dr5reg");
            var upper = _geohasher.GetNeighbors("DR5REG");

            Assert.Equal(lower, upper);
        }

        [Fact]
        public void GetNeighbors_WestAntimeridianEdge_WrapsWestNeighborsToPositiveLongitude()
        {
            // Cell whose west edge lies on -180
            string westEdge = _geohasher.Encode(10.0, -179.99, 5);
            var centerBox = _geohasher.GetBoundingBox(westEdge);
            Assert.Equal(-180.0, centerBox.MinLng, 10);

            var neighbors = _geohasher.GetNeighbors(westEdge);

            var wBox = _geohasher.GetBoundingBox(neighbors[Direction.West]);
            var nwBox = _geohasher.GetBoundingBox(neighbors[Direction.NorthWest]);
            var swBox = _geohasher.GetBoundingBox(neighbors[Direction.SouthWest]);
            var eBox = _geohasher.GetBoundingBox(neighbors[Direction.East]);

            // West, NorthWest, and SouthWest wrap across -180 to touch +180
            Assert.Equal(180.0, wBox.MaxLng, 10);
            Assert.Equal(centerBox.MinLat, wBox.MinLat, 10);
            Assert.Equal(centerBox.MaxLat, wBox.MaxLat, 10);

            Assert.Equal(180.0, nwBox.MaxLng, 10);
            Assert.Equal(centerBox.MaxLat, nwBox.MinLat, 10);

            Assert.Equal(180.0, swBox.MaxLng, 10);
            Assert.Equal(centerBox.MinLat, swBox.MaxLat, 10);

            // East remains on the negative hemisphere immediately east of center
            Assert.Equal(centerBox.MaxLng, eBox.MinLng, 10);

            // Round-trip across the antimeridian
            Assert.Equal(westEdge, _geohasher.GetNeighbors(neighbors[Direction.West])[Direction.East]);
            Assert.Equal(westEdge, _geohasher.GetNeighbors(neighbors[Direction.NorthWest])[Direction.SouthEast]);
            Assert.Equal(westEdge, _geohasher.GetNeighbors(neighbors[Direction.SouthWest])[Direction.NorthEast]);
        }

        [Fact]
        public void GetNeighbors_EastAntimeridianEdge_WrapsEastNeighborsToNegativeLongitude()
        {
            // Cell whose east edge lies on +180
            string eastEdge = _geohasher.Encode(10.0, 179.99, 5);
            var centerBox = _geohasher.GetBoundingBox(eastEdge);
            Assert.Equal(180.0, centerBox.MaxLng, 10);

            var neighbors = _geohasher.GetNeighbors(eastEdge);

            var eBox = _geohasher.GetBoundingBox(neighbors[Direction.East]);
            var neBox = _geohasher.GetBoundingBox(neighbors[Direction.NorthEast]);
            var seBox = _geohasher.GetBoundingBox(neighbors[Direction.SouthEast]);
            var wBox = _geohasher.GetBoundingBox(neighbors[Direction.West]);

            // East, NorthEast, and SouthEast wrap across +180 to touch -180
            Assert.Equal(-180.0, eBox.MinLng, 10);
            Assert.Equal(centerBox.MinLat, eBox.MinLat, 10);
            Assert.Equal(centerBox.MaxLat, eBox.MaxLat, 10);

            Assert.Equal(-180.0, neBox.MinLng, 10);
            Assert.Equal(centerBox.MaxLat, neBox.MinLat, 10);

            Assert.Equal(-180.0, seBox.MinLng, 10);
            Assert.Equal(centerBox.MinLat, seBox.MaxLat, 10);

            // West remains on the positive hemisphere immediately west of center
            Assert.Equal(centerBox.MinLng, wBox.MaxLng, 10);

            // Round-trip across the antimeridian
            Assert.Equal(eastEdge, _geohasher.GetNeighbors(neighbors[Direction.East])[Direction.West]);
            Assert.Equal(eastEdge, _geohasher.GetNeighbors(neighbors[Direction.NorthEast])[Direction.SouthWest]);
            Assert.Equal(eastEdge, _geohasher.GetNeighbors(neighbors[Direction.SouthEast])[Direction.NorthWest]);
        }

        [Fact]
        public void GetNeighbors_PrecisionOneAntimeridian_WrapsBetween8AndX()
        {
            // "8" covers lat [0, 45], lng [-180, -135]; "x" covers lat [0, 45], lng [135, 180]
            var neighborsOf8 = _geohasher.GetNeighbors("8");
            var neighborsOfX = _geohasher.GetNeighbors("x");

            Assert.Equal("x", neighborsOf8[Direction.West]);
            Assert.Equal("8", neighborsOfX[Direction.East]);
        }

        [Fact]
        public void GetNeighbors_NorthPolarRow_ClampsNorthDirectionsToTopRow()
        {
            string topRowCell = _geohasher.Encode(89.99, 10.0, 5);
            var centerBox = _geohasher.GetBoundingBox(topRowCell);
            Assert.Equal(90.0, centerBox.MaxLat, 10);

            var neighbors = _geohasher.GetNeighbors(topRowCell);

            // Latitude clamps at +90, so N == self, NE == E, NW == W
            Assert.Equal(topRowCell, neighbors[Direction.North]);
            Assert.Equal(neighbors[Direction.East], neighbors[Direction.NorthEast]);
            Assert.Equal(neighbors[Direction.West], neighbors[Direction.NorthWest]);

            // East and West remain in the top polar row and are distinct from center
            Assert.NotEqual(topRowCell, neighbors[Direction.East]);
            Assert.NotEqual(topRowCell, neighbors[Direction.West]);
            Assert.Equal(90.0, _geohasher.GetBoundingBox(neighbors[Direction.East]).MaxLat, 10);
            Assert.Equal(90.0, _geohasher.GetBoundingBox(neighbors[Direction.West]).MaxLat, 10);

            // South directions step down to the immediately adjacent row south
            var sBox = _geohasher.GetBoundingBox(neighbors[Direction.South]);
            var seBox = _geohasher.GetBoundingBox(neighbors[Direction.SouthEast]);
            var swBox = _geohasher.GetBoundingBox(neighbors[Direction.SouthWest]);

            Assert.Equal(centerBox.MinLat, sBox.MaxLat, 10);
            Assert.Equal(centerBox.MinLat, seBox.MaxLat, 10);
            Assert.Equal(centerBox.MinLat, swBox.MaxLat, 10);
            Assert.NotEqual(topRowCell, neighbors[Direction.South]);
        }

        [Fact]
        public void GetNeighbors_SouthPolarRow_ClampsSouthDirectionsToBottomRow()
        {
            string bottomRowCell = _geohasher.Encode(-89.99, 10.0, 5);
            var centerBox = _geohasher.GetBoundingBox(bottomRowCell);
            Assert.Equal(-90.0, centerBox.MinLat, 10);

            var neighbors = _geohasher.GetNeighbors(bottomRowCell);

            // Latitude clamps at -90, so S == self, SE == E, SW == W
            Assert.Equal(bottomRowCell, neighbors[Direction.South]);
            Assert.Equal(neighbors[Direction.East], neighbors[Direction.SouthEast]);
            Assert.Equal(neighbors[Direction.West], neighbors[Direction.SouthWest]);

            // East and West remain in the bottom polar row and are distinct from center
            Assert.NotEqual(bottomRowCell, neighbors[Direction.East]);
            Assert.NotEqual(bottomRowCell, neighbors[Direction.West]);
            Assert.Equal(-90.0, _geohasher.GetBoundingBox(neighbors[Direction.East]).MinLat, 10);
            Assert.Equal(-90.0, _geohasher.GetBoundingBox(neighbors[Direction.West]).MinLat, 10);

            // North directions step up to the immediately adjacent row north
            var nBox = _geohasher.GetBoundingBox(neighbors[Direction.North]);
            var neBox = _geohasher.GetBoundingBox(neighbors[Direction.NorthEast]);
            var nwBox = _geohasher.GetBoundingBox(neighbors[Direction.NorthWest]);

            Assert.Equal(centerBox.MaxLat, nBox.MinLat, 10);
            Assert.Equal(centerBox.MaxLat, neBox.MinLat, 10);
            Assert.Equal(centerBox.MaxLat, nwBox.MinLat, 10);
            Assert.NotEqual(bottomRowCell, neighbors[Direction.North]);
        }

        [Fact]
        public void GetNeighbors_NorthPoleAntimeridianCorner_CombinesClampingAndWrapping()
        {
            string corner = _geohasher.Encode(89.99, 179.99, 5);
            var cornerBox = _geohasher.GetBoundingBox(corner);
            Assert.Equal(90.0, cornerBox.MaxLat, 10);
            Assert.Equal(180.0, cornerBox.MaxLng, 10);

            var neighbors = _geohasher.GetNeighbors(corner);

            Assert.Equal(corner, neighbors[Direction.North]);
            Assert.Equal(neighbors[Direction.East], neighbors[Direction.NorthEast]);
            Assert.Equal(neighbors[Direction.West], neighbors[Direction.NorthWest]);

            var eastBox = _geohasher.GetBoundingBox(neighbors[Direction.East]);
            Assert.Equal(90.0, eastBox.MaxLat, 10);
            Assert.Equal(-180.0, eastBox.MinLng, 10);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("s000000000000")]
        [InlineData("invalid")]
        [InlineData("u4é")]
        public void GetNeighbors_InvalidGeohash_ThrowsArgumentException(string invalid)
        {
            Assert.Throws<ArgumentException>(() => _geohasher.GetNeighbors(invalid));
        }

        // -----------------------------------------------------------------
        // Geohasher.GetParent
        // -----------------------------------------------------------------

        [Theory]
        [InlineData("s0", "s")]
        [InlineData("dr5", "dr")]
        [InlineData("u4pr", "u4p")]
        [InlineData("ezs42", "ezs4")]
        [InlineData("dr5reg", "dr5re")]
        [InlineData("u4pruyd", "u4pruy")]
        [InlineData("9q8yyk8y", "9q8yyk8")]
        [InlineData("xn774c06k", "xn774c06")]
        [InlineData("r3gx2f9b1c", "r3gx2f9b1")]
        [InlineData("k3vp528h0m2", "k3vp528h0m")]
        [InlineData("dr4jb0bn2180", "dr4jb0bn218")]
        public void GetParent_ValidPrecisions2Through12_ReturnsParentContainingChild(
            string child,
            string expectedParent)
        {
            string actualParent = _geohasher.GetParent(child);

            Assert.Equal(expectedParent, actualParent);
            Assert.Equal(child.Length - 1, actualParent.Length);

            // Parent bounding box must enclose the child bounding box
            var childBox = _geohasher.GetBoundingBox(child);
            var parentBox = _geohasher.GetBoundingBox(actualParent);
            Assert.True(parentBox.MinLat <= childBox.MinLat);
            Assert.True(parentBox.MaxLat >= childBox.MaxLat);
            Assert.True(parentBox.MinLng <= childBox.MinLng);
            Assert.True(parentBox.MaxLng >= childBox.MaxLng);

            // Round-trip consistency with GetSubhashes
            Assert.Contains(child, _geohasher.GetSubhashes(actualParent));
        }

        [Fact]
        public void GetParent_SteppingFromPrecision12DownTo1_TraversesAllPrecisions()
        {
            string current = "dr4jb0bn2180";

            for (int expectedLen = 11; expectedLen >= 1; expectedLen--)
            {
                string parent = _geohasher.GetParent(current);
                Assert.Equal(expectedLen, parent.Length);
                Assert.Equal(current.Substring(0, expectedLen), parent);
                current = parent;
            }

            Assert.Equal("d", current);
            Assert.Throws<ArgumentException>(() => _geohasher.GetParent(current));
        }

        [Fact]
        public void GetParent_UppercaseGeohash_NormalizesToLowercaseAndTruncatesLastChar()
        {
            Assert.Equal("dr5re", _geohasher.GetParent("DR5REG"));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("0")]
        [InlineData("s")]
        [InlineData("z")]
        [InlineData("S")]
        [InlineData("s000000000000")]
        [InlineData("ab")]
        [InlineData("u4i")]
        [InlineData("u4l")]
        [InlineData("u4o")]
        [InlineData("u4!")]
        [InlineData("u4 ")]
        [InlineData("u4é")]
        public void GetParent_InvalidOrPrecisionOne_ThrowsArgumentException(string invalid)
        {
            Assert.Throws<ArgumentException>(() => _geohasher.GetParent(invalid));
        }

        // -----------------------------------------------------------------
        // Geohasher.IsValid
        // -----------------------------------------------------------------

        [Theory]
        // Lengths 1 through 12 in lowercase
        [InlineData("0")]
        [InlineData("01")]
        [InlineData("012")]
        [InlineData("0123")]
        [InlineData("01234")]
        [InlineData("012345")]
        [InlineData("0123456")]
        [InlineData("01234567")]
        [InlineData("012345678")]
        [InlineData("0123456789")]
        [InlineData("0123456789b")]
        [InlineData("0123456789bc")]
        // Remaining base-32 alphabet letters (lowercase)
        [InlineData("defghjkmnpqr")]
        [InlineData("stuvwxyz")]
        // Lengths 1 through 12 in uppercase
        [InlineData("Z")]
        [InlineData("BC")]
        [InlineData("DR5")]
        [InlineData("0123456789BC")]
        [InlineData("DEFGHJKMNPQR")]
        [InlineData("STUVWXYZ")]
        // Mixed case
        [InlineData("Dr5ReG")]
        [InlineData("u4PrUyD09z")]
        public void IsValid_ValidLowercaseAndUppercaseGeohashes_ReturnsTrue(string geohash)
        {
            Assert.True(_geohasher.IsValid(geohash));
        }

        [Theory]
        // Null, empty, whitespace
        [InlineData(null)]
        [InlineData("")]
        [InlineData(" ")]
        [InlineData("\t")]
        [InlineData("\r\n")]
        [InlineData(" s00")]
        [InlineData("s00 ")]
        [InlineData("s0 0")]
        // Exceeds MaxPrecision (13 chars, all valid base-32)
        [InlineData("s000000000000")]
        [InlineData("0123456789bcd")]
        [InlineData("S000000000000")]
        // Forbidden base-32 characters: a, i, l, o (lower and upper)
        [InlineData("a")]
        [InlineData("i")]
        [InlineData("l")]
        [InlineData("o")]
        [InlineData("A")]
        [InlineData("I")]
        [InlineData("L")]
        [InlineData("O")]
        [InlineData("s0a0")]
        [InlineData("s0i0")]
        [InlineData("s0l0")]
        [InlineData("s0o0")]
        [InlineData("s0A0")]
        [InlineData("s0I0")]
        [InlineData("s0L0")]
        [InlineData("s0O0")]
        // Symbols and control characters
        [InlineData("!")]
        [InlineData("@")]
        [InlineData("-")]
        [InlineData("_")]
        [InlineData("/")]
        [InlineData(":")]
        [InlineData("~")]
        [InlineData("\0")]
        [InlineData("s0-0")]
        [InlineData("s0_0")]
        [InlineData("s0.0")]
        [InlineData("s0+0")]
        // Non-ASCII characters (>= 128)
        [InlineData("\u0080")]
        [InlineData("\u00FF")]
        [InlineData("é")]
        [InlineData("ø")]
        [InlineData("u4é")]
        [InlineData("s0ü0")]
        [InlineData("中")]
        [InlineData("😀")]
        public void IsValid_InvalidInputs_ReturnsFalse(string geohash)
        {
            Assert.False(_geohasher.IsValid(geohash));
        }
    }
}

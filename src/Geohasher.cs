using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace Geohash
{
    /// <summary>
    /// Encodes/decodes geohashes — a hierarchical spatial index.
    /// Handles antimeridian (date line) wrapping and clamps latitude at the poles.
    /// All members are thread-safe and the class is stateless.
    /// </summary>
    public sealed class Geohasher
    {
        /// <summary>Maximum supported geohash precision.</summary>
        public const int MaxPrecision = 12;

        internal const string Base32 = "0123456789bcdefghjkmnpqrstuvwxyz";

        private readonly struct PrecisionInfo
        {
            public readonly double LatStep;
            public readonly double LngStep;
            public readonly double HalfLatStep;
            public readonly double HalfLngStep;
            public readonly double InvLatStep;
            public readonly double InvLngStep;
            public readonly int HalfLat;
            public readonly int HalfLng;
            public readonly uint MaxLat;
            public readonly uint LngMask;

            public PrecisionInfo(int p)
            {
                int totalBits = 5 * p;
                int latBits = totalBits >> 1;
                int lngBits = (totalBits + 1) >> 1;
                long latCount = 1L << latBits;
                long lngCount = 1L << lngBits;
                LatStep = 180.0 / latCount;
                LngStep = 360.0 / lngCount;
                HalfLatStep = LatStep * 0.5;
                HalfLngStep = LngStep * 0.5;
                InvLatStep = 1.0 / LatStep;
                InvLngStep = 1.0 / LngStep;
                HalfLat = (int)(latCount >> 1);
                HalfLng = (int)(lngCount >> 1);
                MaxLat = (uint)(latCount - 1);
                LngMask = (uint)(lngCount - 1);
            }
        }

        // O(1) reverse lookup. -1 = invalid character. Accepts upper- and lowercase.
        internal static readonly sbyte[] DecodeMap = BuildDecodeMap();

        // Single-lookup fused validation + deinterleave tables for char pairs.
        // Invalid char => -1 (negative).
        // Even char (pos 0,2,4,...): 3 lng bits at [12..10], 2 lat bits at [4..3].
        // Odd  char (pos 1,3,5,...): 2 lng bits at [9..8],   3 lat bits at [2..0].
        private static readonly short[] EvenDeinterleave = BuildEvenDeinterleave();
        private static readonly short[] OddDeinterleave = BuildOddDeinterleave();

        // Single-lookup encoding tables:
        // PairEncode[(lng5 << 5) | lat5] packs two UTF-16 chars: low 16 = even char, high 16 = odd char.
        // EvenSingleEncode[(lng3 << 2) | lat2] returns the UTF-16 char for a trailing odd-length precision.
        private static readonly uint[] PairEncode = BuildPairEncode();
        private static readonly char[] EvenSingleEncode = BuildEvenSingleEncode();

        // Unified per-precision metadata (1 cache line per precision).
        // Every k * LatStep and k * LngStep is bit-for-bit exact in IEEE-754 double
        // because 180 = 45*2^2, 360 = 45*2^3, and 6 + 30 = 36 <= 53 mantissa bits.
        private static readonly PrecisionInfo[] Precisions = BuildPrecisions();

        private static sbyte[] BuildDecodeMap()
        {
            var map = new sbyte[128];
            for (int i = 0; i < map.Length; i++) map[i] = -1;
            for (sbyte i = 0; i < Base32.Length; i++)
            {
                map[Base32[i]] = i;
                map[char.ToUpperInvariant(Base32[i])] = i;
            }
            return map;
        }

        private static short[] BuildEvenDeinterleave()
        {
            var map = new short[128];
            for (int i = 0; i < 128; i++)
            {
                int v = DecodeMap[i];
                if (v < 0)
                {
                    map[i] = -1;
                }
                else
                {
                    int lng3 = ((v >> 2) & 4) | ((v >> 1) & 2) | (v & 1);
                    int lat2 = ((v >> 2) & 2) | ((v >> 1) & 1);
                    map[i] = (short)((lng3 << 10) | (lat2 << 3));
                }
            }
            return map;
        }

        private static short[] BuildOddDeinterleave()
        {
            var map = new short[128];
            for (int i = 0; i < 128; i++)
            {
                int v = DecodeMap[i];
                if (v < 0)
                {
                    map[i] = -1;
                }
                else
                {
                    int lng2 = ((v >> 2) & 2) | ((v >> 1) & 1);
                    int lat3 = ((v >> 2) & 4) | ((v >> 1) & 2) | (v & 1);
                    map[i] = (short)((lng2 << 8) | lat3);
                }
            }
            return map;
        }

        private static char[] BuildEvenSingleEncode()
        {
            var tbl = new char[32];
            for (int lng3 = 0; lng3 < 8; lng3++)
            {
                for (int lat2 = 0; lat2 < 4; lat2++)
                {
                    int code = ((lng3 & 4) << 2) | ((lat2 & 2) << 2) | ((lng3 & 2) << 1) | ((lat2 & 1) << 1) | (lng3 & 1);
                    tbl[(lng3 << 2) | lat2] = Base32[code];
                }
            }
            return tbl;
        }

        private static uint[] BuildPairEncode()
        {
            var tbl = new uint[1024];
            var evenSingle = BuildEvenSingleEncode();
            for (int lng5 = 0; lng5 < 32; lng5++)
            {
                int lng3 = lng5 >> 2;
                int lng2 = lng5 & 3;
                for (int lat5 = 0; lat5 < 32; lat5++)
                {
                    int lat2 = lat5 >> 3;
                    int lat3 = lat5 & 7;
                    char c0 = evenSingle[(lng3 << 2) | lat2];
                    int code1 = ((lat3 & 4) << 2) | ((lng2 & 2) << 2) | ((lat3 & 2) << 1) | ((lng2 & 1) << 1) | (lat3 & 1);
                    char c1 = Base32[code1];
                    tbl[(lng5 << 5) | lat5] = (uint)c0 | ((uint)c1 << 16);
                }
            }
            return tbl;
        }

        private static PrecisionInfo[] BuildPrecisions()
        {
            var arr = new PrecisionInfo[MaxPrecision + 1];
            for (int p = 1; p <= MaxPrecision; p++)
                arr[p] = new PrecisionInfo(p);
            return arr;
        }

        /// <summary>
        /// Encodes a latitude/longitude pair into a geohash string.
        /// Longitude is wrapped into [-180, 180); latitude is clamped to [-90, 90].
        /// </summary>
        /// <param name="latitude">Latitude in degrees.</param>
        /// <param name="longitude">Longitude in degrees.</param>
        /// <param name="precision">Length of the resulting hash (1–12). See <see cref="Precision"/>.</param>
        /// <exception cref="ArgumentOutOfRangeException">
        /// <paramref name="precision"/> is outside 1–12, or <paramref name="latitude"/> or <paramref name="longitude"/> is NaN or Infinity.
        /// </exception>
        public string Encode(double latitude, double longitude, int precision = 6)
        {
            if ((uint)(precision - 1) >= MaxPrecision)
                ThrowPrecisionOutOfRange(precision);

            if (!GeographicMath.IsFinite(latitude))
                ThrowLatitudeNotFinite(latitude);

            if (!GeographicMath.IsFinite(longitude))
                ThrowLongitudeNotFinite(longitude);

            if (latitude > 90.0) latitude = 90.0;
            else if (latitude < -90.0) latitude = -90.0;

            if (longitude < -180.0 || longitude >= 180.0)
                longitude = GeographicMath.NormalizeLongitude(longitude);

            ref readonly PrecisionInfo info = ref Precisions[precision];

            int latIdx = (int)Math.Floor(latitude * info.InvLatStep);
            double latLow = latIdx * info.LatStep;
            if (latitude < latLow) latIdx--;
            else if (latitude >= latLow + info.LatStep) latIdx++;
            int halfLat = info.HalfLat;
            if (latIdx >= halfLat) latIdx = halfLat - 1;
            else if (latIdx < -halfLat) latIdx = -halfLat;

            int lngIdx = (int)Math.Floor(longitude * info.InvLngStep);
            double lngLow = lngIdx * info.LngStep;
            if (longitude < lngLow) lngIdx--;
            else if (longitude >= lngLow + info.LngStep) lngIdx++;
            int halfLng = info.HalfLng;
            if (lngIdx >= halfLng) lngIdx = halfLng - 1;
            else if (lngIdx < -halfLng) lngIdx = -halfLng;

            return EncodeFromGrid((uint)(latIdx + halfLat), (uint)(lngIdx + halfLng), precision);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static unsafe string EncodeFromGrid(uint uLat, uint uLng, int precision)
        {
            char* buf = stackalloc char[MaxPrecision];
            int i = precision - 1;

            if ((precision & 1) != 0)
            {
                buf[i] = EvenSingleEncode[((uLng & 7u) << 2) | (uLat & 3u)];
                uLng >>= 3;
                uLat >>= 2;
                i--;
            }

            uint[] pairTbl = PairEncode;
            while (i >= 1)
            {
                uint idx = (((uLng & 31u) << 5) | (uLat & 31u)) & 1023u;
                *(uint*)(buf + i - 1) = pairTbl[idx];
                uLng >>= 5;
                uLat >>= 5;
                i -= 2;
            }

            return new string(buf, 0, precision);
        }

        /// <summary>Returns the (latitude, longitude) center point of the geohash cell.</summary>
        public (double latitude, double longitude) Decode(string geohash)
        {
            DecodeToGrid(geohash, out uint uLat, out uint uLng);
            ref readonly PrecisionInfo info = ref Precisions[geohash.Length];
            double minLat = -90.0 + uLat * info.LatStep;
            double minLng = -180.0 + uLng * info.LngStep;
            return (minLat + info.HalfLatStep, minLng + info.HalfLngStep);
        }

        /// <summary>Returns the exact bounding box of the geohash cell.</summary>
        public BoundingBox GetBoundingBox(string geohash)
        {
            DecodeToGrid(geohash, out uint uLat, out uint uLng);
            ref readonly PrecisionInfo info = ref Precisions[geohash.Length];
            double minLat = -90.0 + uLat * info.LatStep;
            double minLng = -180.0 + uLng * info.LngStep;
            return new BoundingBox(minLat, minLng, minLat + info.LatStep, minLng + info.LngStep);
        }

        /// <summary>
        /// Returns the neighboring geohash in the given direction.
        /// Longitude wraps across the antimeridian; latitude is clamped, so the
        /// North neighbor of a top-row cell is the cell itself (geohashes do not wrap over the poles).
        /// </summary>
        public string GetNeighbor(string geohash, Direction direction)
        {
            DecodeToGrid(geohash, out uint uLat, out uint uLng);
            int len = geohash.Length;

            int dLat, dLng;
            switch (direction)
            {
                case Direction.North:     dLat =  1; dLng =  0; break;
                case Direction.NorthEast: dLat =  1; dLng =  1; break;
                case Direction.East:      dLat =  0; dLng =  1; break;
                case Direction.SouthEast: dLat = -1; dLng =  1; break;
                case Direction.South:     dLat = -1; dLng =  0; break;
                case Direction.SouthWest: dLat = -1; dLng = -1; break;
                case Direction.West:      dLat =  0; dLng = -1; break;
                case Direction.NorthWest: dLat =  1; dLng = -1; break;
                default:
                    throw new ArgumentOutOfRangeException(
                        nameof(direction), direction, "Unknown neighbor direction.");
            }

            ref readonly PrecisionInfo info = ref Precisions[len];
            uint nLat = dLat > 0
                ? (uLat < info.MaxLat ? uLat + 1u : info.MaxLat)
                : (dLat < 0 ? (uLat > 0u ? uLat - 1u : 0u) : uLat);
            uint nLng = (uint)((int)uLng + dLng) & info.LngMask;

            return EncodeFromGrid(nLat, nLng, len);
        }

        /// <summary>Returns all 8 neighbors. Decodes the source hash only once.</summary>
        public Dictionary<Direction, string> GetNeighbors(string geohash)
        {
            DecodeToGrid(geohash, out uint uLat, out uint uLng);
            int len = geohash.Length;
            ref readonly PrecisionInfo info = ref Precisions[len];

            uint maxLat = info.MaxLat;
            uint lngMask = info.LngMask;

            uint latN = uLat < maxLat ? uLat + 1u : maxLat;
            uint latS = uLat > 0u ? uLat - 1u : 0u;
            uint lngE = (uLng + 1u) & lngMask;
            uint lngW = (uLng - 1u) & lngMask;

            string east = EncodeFromGrid(uLat, lngE, len);
            string west = EncodeFromGrid(uLat, lngW, len);

            string north, northEast, northWest;
            if (latN == uLat)
            {
                north = EncodeFromGrid(uLat, uLng, len);
                northEast = east;
                northWest = west;
            }
            else
            {
                north = EncodeFromGrid(latN, uLng, len);
                northEast = EncodeFromGrid(latN, lngE, len);
                northWest = EncodeFromGrid(latN, lngW, len);
            }

            string south, southEast, southWest;
            if (latS == uLat)
            {
                south = EncodeFromGrid(uLat, uLng, len);
                southEast = east;
                southWest = west;
            }
            else
            {
                south = EncodeFromGrid(latS, uLng, len);
                southEast = EncodeFromGrid(latS, lngE, len);
                southWest = EncodeFromGrid(latS, lngW, len);
            }

            var result = new Dictionary<Direction, string>(8);
            result.Add(Direction.North, north);
            result.Add(Direction.NorthEast, northEast);
            result.Add(Direction.East, east);
            result.Add(Direction.SouthEast, southEast);
            result.Add(Direction.South, south);
            result.Add(Direction.SouthWest, southWest);
            result.Add(Direction.West, west);
            result.Add(Direction.NorthWest, northWest);
            return result;
        }

        /// <summary>Returns all 32 child sub-hashes (precision + 1) in base-32 order.</summary>
        public unsafe string[] GetSubhashes(string geohash)
        {
            ValidateGeohash(geohash);
            if (geohash.Length >= MaxPrecision)
                throw new ArgumentException($"Cannot generate subhashes for precision {MaxPrecision}.", nameof(geohash));

            int prefixLen = geohash.Length;
            char* buf = stackalloc char[MaxPrecision];
            for (int i = 0; i < prefixLen; i++)
            {
                char c = geohash[i];
                buf[i] = (c >= 'A' && c <= 'Z') ? (char)(c | 0x20) : c;
            }

            int outLen = prefixLen + 1;
            var result = new string[32];
            for (int i = 0; i < 32; i++)
            {
                buf[prefixLen] = Base32[i];
                result[i] = new string(buf, 0, outLen);
            }
            return result;
        }

        /// <summary>Returns the parent geohash (precision - 1).</summary>
        public unsafe string GetParent(string geohash)
        {
            ValidateGeohash(geohash);
            if (geohash.Length <= 1)
                throw new ArgumentException("Cannot get parent of a precision-1 geohash.", nameof(geohash));

            int parentLen = geohash.Length - 1;
            char* buf = stackalloc char[MaxPrecision];
            for (int i = 0; i < parentLen; i++)
            {
                char c = geohash[i];
                buf[i] = (c >= 'A' && c <= 'Z') ? (char)(c | 0x20) : c;
            }
            return new string(buf, 0, parentLen);
        }

        /// <summary>Returns true if the string is a syntactically valid geohash (length 1–12, valid base-32 chars).</summary>
        public bool IsValid(string? geohash)
        {
            if (geohash is null || (uint)(geohash.Length - 1) >= MaxPrecision) return false;
            sbyte[] map = DecodeMap;
            for (int i = 0; i < geohash.Length; i++)
            {
                uint c = geohash[i];
                if (c >= 128u || map[c] < 0) return false;
            }
            return true;
        }

        // --- Internals ---

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static unsafe void DecodeToGrid(string geohash, out uint uLat, out uint uLng)
        {
            if (geohash is null || (uint)(geohash.Length - 1) >= MaxPrecision)
                ThrowInvalidGeohash(geohash);

            int len = geohash!.Length;
            short[] evenTbl = EvenDeinterleave;
            short[] oddTbl = OddDeinterleave;

            uint lat = 0;
            uint lng = 0;
            uint badChars = 0;
            int err = 0;
            int i = 0;
            int pairEnd = len & ~1;

            fixed (char* p = geohash)
            {
                while (i < pairEnd)
                {
                    uint c0 = p[i];
                    uint c1 = p[i + 1];
                    badChars |= c0 | c1;
                    int combined = evenTbl[c0 & 127u] | oddTbl[c1 & 127u];
                    err |= combined;
                    lat = (lat << 5) | (uint)(combined & 0x1F);
                    lng = (lng << 5) | (uint)(combined >> 8);
                    i += 2;
                }

                if (i < len)
                {
                    uint c = p[i];
                    badChars |= c;
                    int d = evenTbl[c & 127u];
                    err |= d;
                    lng = (lng << 3) | (uint)(d >> 10);
                    lat = (lat << 2) | (uint)((d >> 3) & 3);
                }
            }

            if ((badChars >= 128u) | (err < 0))
                ThrowInvalidGeohash(geohash);

            uLat = lat;
            uLng = lng;
        }

        internal static void ValidateGeohash(string geohash)
        {
            if (string.IsNullOrEmpty(geohash))
                throw new ArgumentException("Geohash must not be null or empty.", nameof(geohash));
            if (geohash.Length > MaxPrecision)
                throw new ArgumentException($"Geohash length cannot exceed {MaxPrecision}.", nameof(geohash));

            sbyte[] map = DecodeMap;
            for (int i = 0; i < geohash.Length; i++)
            {
                uint c = geohash[i];
                if (c >= 128u || map[c] < 0)
                    throw new ArgumentException($"Invalid character '{geohash[i]}' at position {i}.", nameof(geohash));
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ThrowInvalidGeohash(string? geohash)
        {
            ValidateGeohash(geohash!);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ThrowPrecisionOutOfRange(int precision) =>
            throw new ArgumentOutOfRangeException(nameof(precision), precision,
                $"Precision must be between 1 and {MaxPrecision}.");

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ThrowLatitudeNotFinite(double latitude) =>
            throw new ArgumentOutOfRangeException(
                nameof(latitude), latitude, "Latitude must be finite.");

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ThrowLongitudeNotFinite(double longitude) =>
            throw new ArgumentOutOfRangeException(
                nameof(longitude), longitude, "Longitude must be finite.");
    }
}

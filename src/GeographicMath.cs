using System;
using System.Runtime.CompilerServices;

namespace Geohash
{
    internal static class GeographicMath
    {
        private const long ExponentMask = 0x7FF0_0000_0000_0000L;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static bool IsFinite(double value) =>
            (BitConverter.DoubleToInt64Bits(value) & ExponentMask) != ExponentMask;

        // Caller must validate that longitude is finite.
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static double NormalizeLongitude(double longitude)
        {
            // Preserve already-normalized coordinates exactly. In particular,
            // do not add 180 and round a point across a cell boundary.
            if (longitude >= -180.0 && longitude < 180.0)
                return longitude;

            return NormalizeLongitudeSlow(longitude);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static double NormalizeLongitudeSlow(double longitude)
        {
            double result = longitude % 360.0;

            if (result >= 180.0)
                result -= 360.0;
            else if (result < -180.0)
                result += 360.0;

            return result;
        }
    }
}

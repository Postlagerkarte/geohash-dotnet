using System;
using System.Runtime.CompilerServices;

namespace Geohash
{
    internal static class GeographicMath
    {
        private const long ExponentMask = 0x7FF0_0000_0000_0000L;
        private const double DegToRad = Math.PI / 180.0;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static double CosLatitude(double latitude) =>
            latitude == -90.0 || latitude == 90.0 ? 0.0 : Math.Cos(latitude * DegToRad);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static double HaversineTerm(double lat1Rad, double cosLat1, double lat2Deg, double dLngDeg)
        {
            double sinLat = Math.Sin((lat2Deg * DegToRad - lat1Rad) * 0.5);
            double sinLng = Math.Sin(dLngDeg * (DegToRad * 0.5));
            double term = sinLat * sinLat + cosLat1 * CosLatitude(lat2Deg) * sinLng * sinLng;
            return term < 0.0 ? 0.0 : (term > 1.0 ? 1.0 : term);
        }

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

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;

namespace Geohash
{
    /// <summary>
    /// Generates geohashes covering a circle (point + radius) on a spherical Earth model.
    /// Handles antimeridian wrapping and circles covering the poles.
    /// All members are thread-safe and the class is stateless.
    /// </summary>
    public class RadiusHasher
    {
        /// <summary>Mean Earth radius (IUGG) in meters.</summary>
        public const double EarthRadiusMeters = 6_371_008.8;

        private const double DegToRad = Math.PI / 180.0;
        private const double RadToDeg = 180.0 / Math.PI;
        private const double MetersPerDegree = EarthRadiusMeters * DegToRad; // ≈ 111,195 m

        private static readonly Geohasher Hasher = new Geohasher();

        /// <summary>
        /// Generates geohashes covering a circle centered at (<paramref name="latitude"/>, <paramref name="longitude"/>)
        /// with radius <paramref name="radiusMeters"/> at the specified precision.
        /// </summary>
        /// <param name="latitude">Center latitude in degrees (must be finite and in [-90, 90]).</param>
        /// <param name="longitude">Center longitude in degrees (must be finite; normalized to [-180, 180)).</param>
        /// <param name="radiusMeters">Circle radius in meters (must be finite and non-negative).</param>
        /// <param name="geohashPrecision">Length of the resulting geohashes (1–12). See <see cref="Precision"/>.</param>
        /// <param name="criteria">Whether cells must be fully contained in the circle or merely intersect it.</param>
        /// <param name="maxCandidateCells">Safety limit on the number of bounding-grid cells examined (must be positive).</param>
        /// <param name="cancellationToken">Token to cancel the operation.</param>
        /// <returns>Set of geohash strings covering the circle.</returns>
        public HashSet<string> GetHashes(
            double latitude,
            double longitude,
            double radiusMeters,
            int geohashPrecision,
            GeohashInclusionCriteria criteria = GeohashInclusionCriteria.Intersects,
            long maxCandidateCells = 10_000_000,
            CancellationToken cancellationToken = default)
        {
            ValidateLatitude(latitude);
            ValidateRadius(radiusMeters);

            if (!GeographicMath.IsFinite(longitude))
                throw new ArgumentOutOfRangeException(
                    nameof(longitude), longitude, "Longitude must be finite.");

            if (geohashPrecision < 1 ||
                geohashPrecision > Geohasher.MaxPrecision)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(geohashPrecision), geohashPrecision,
                    $"Precision must be between 1 and {Geohasher.MaxPrecision}.");
            }

            if (criteria != GeohashInclusionCriteria.Contains &&
                criteria != GeohashInclusionCriteria.Intersects)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(criteria), criteria, "Unknown inclusion criterion.");
            }

            if (maxCandidateCells <= 0)
                throw new ArgumentOutOfRangeException(
                    nameof(maxCandidateCells), maxCandidateCells,
                    "The candidate-cell limit must be positive.");

            cancellationToken.ThrowIfCancellationRequested();

            longitude = GeographicMath.NormalizeLongitude(longitude);

            bool requireContains = criteria == GeohashInclusionCriteria.Contains;

            if (requireContains && radiusMeters == 0.0)
                return new HashSet<string>(StringComparer.Ordinal);

            double angularRadius = radiusMeters / EarthRadiusMeters;
            double radiusDeg = angularRadius * RadToDeg;

            double latMin = latitude - radiusDeg;
            double latMax = latitude + radiusDeg;

            bool fullLngRange = latMax >= 90.0 || latMin <= -90.0;

            double lngMin = -180.0;
            double lngMax = 180.0;
            double centerLatRad = latitude * DegToRad;
            double cosCenterLat = CosLatitude(latitude);

            if (!fullLngRange)
            {
                double ratio = Math.Sin(angularRadius) / cosCenterLat;

                if (ratio >= 1.0)
                {
                    fullLngRange = true;
                }
                else
                {
                    double deltaLngDeg = Math.Asin(Clamp(ratio, -1.0, 1.0)) * RadToDeg;
                    lngMin = longitude - deltaLngDeg;
                    lngMax = longitude + deltaLngDeg;
                }
            }

            latMin = Math.Max(latMin, -90.0);
            latMax = Math.Min(latMax, 90.0);

            int totalBits = 5 * geohashPrecision;
            int latBits = totalBits >> 1;
            int lngBits = (totalBits + 1) >> 1;

            int latCellCount = 1 << latBits;
            int lngCellCount = 1 << lngBits;
            int halfLat = latCellCount >> 1;
            int halfLng = lngCellCount >> 1;
            uint lngMask = (uint)(lngCellCount - 1);

            double latStep = 180.0 / latCellCount;
            double lngStep = 360.0 / lngCellCount;
            double invLngStep = 1.0 / lngStep;

            int worldLatStart = -halfLat;
            int worldLatEnd = halfLat;
            int worldLngStart = -halfLng;
            int worldLngEnd = halfLng;

            int padding = requireContains ? 0 : 1;

            int latStart = Math.Max(
                worldLatStart,
                (int)Math.Floor(latMin / latStep) - padding);

            int latEnd = Math.Min(
                worldLatEnd,
                (int)Math.Ceiling(latMax / latStep) + padding);

            int lngStart;
            int lngEnd;

            if (fullLngRange)
            {
                lngStart = worldLngStart;
                lngEnd = worldLngEnd;
            }
            else
            {
                lngStart = (int)Math.Floor(lngMin / lngStep) - padding;
                lngEnd = (int)Math.Ceiling(lngMax / lngStep) + padding;
            }

            long candidates =
                ((long)latEnd - latStart) * ((long)lngEnd - lngStart);

            if (candidates > maxCandidateCells)
            {
                throw new ArgumentException(
                    $"Search would examine {candidates:N0} cells " +
                    $"(limit {maxCandidateCells:N0}). " +
                    $"Reduce precision (currently {geohashPrecision}) or radius, " +
                    $"or raise {nameof(maxCandidateCells)}.",
                    nameof(maxCandidateCells));
            }

            int estCapacity = candidates > 1_000_000 ? 1_000_000 : (int)Math.Max(4, (candidates * 4) / 5);
            var results = new HashSet<string>(estCapacity, StringComparer.Ordinal);

            double s = Math.Sin(Math.Min(angularRadius, Math.PI) * 0.5);
            double threshold = s * s;
            double sinCenterLat = Math.Sin(centerLatRad);

            if (!fullLngRange && radiusMeters > 0.0 && angularRadius < 1.5 && (lngMax - lngMin) < 170.0)
            {
                if (requireContains)
                {
                    ScanContainsFast(
                        results, longitude, centerLatRad, cosCenterLat, threshold,
                        latStart, latEnd, lngStart, lngEnd, latStep, lngStep, invLngStep,
                        halfLat, halfLng, lngMask, geohashPrecision, cancellationToken);
                }
                else
                {
                    double cosTheta = Math.Cos(angularRadius);
                    double sinPhiStar = sinCenterLat / cosTheta;
                    double phiStarDeg = Math.Abs(sinPhiStar) < 1.0
                        ? Math.Asin(sinPhiStar) * RadToDeg
                        : (sinPhiStar >= 0.0 ? 90.0 : -90.0);

                    ScanIntersectsFast(
                        results, latitude, longitude, centerLatRad, sinCenterLat, cosCenterLat, threshold,
                        phiStarDeg, latStart, latEnd, lngStart, lngEnd, latStep, lngStep, invLngStep,
                        halfLat, halfLng, lngMask, geohashPrecision, cancellationToken);
                }

                return results;
            }

            // General exact path (polar caps, antipodal radii >= ~9,500 km, zero-radius).
            for (int latIdx = latStart; latIdx < latEnd; latIdx++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                double cellMinLat = latIdx * latStep;
                double cellMaxLat = cellMinLat + latStep;
                double cosMinLat = CosLatitude(cellMinLat);
                double cosMaxLat = CosLatitude(cellMaxLat);
                double sinMinLat = Math.Sin(cellMinLat * DegToRad);
                double sinMaxLat = Math.Sin(cellMaxLat * DegToRad);
                double sinLatMinHalf = Math.Sin((cellMinLat * DegToRad - centerLatRad) * 0.5);
                double sinLatMinSq = sinLatMinHalf * sinLatMinHalf;
                double sinLatMaxHalf = Math.Sin((cellMaxLat * DegToRad - centerLatRad) * 0.5);
                double sinLatMaxSq = sinLatMaxHalf * sinLatMaxHalf;
                uint uLat = (uint)(latIdx + halfLat);

                for (int lngIdx = lngStart; lngIdx < lngEnd; lngIdx++)
                {
                    if ((lngIdx & 1023) == 0)
                        cancellationToken.ThrowIfCancellationRequested();

                    double cellMinLng = lngIdx * lngStep;
                    double cellMaxLng = cellMinLng + lngStep;

                    double qLng = ShiftLongitudeToCell(
                        longitude, cellMinLng, cellMaxLng);

                    bool match = requireContains
                        ? FarthestHaversineTerm(
                            centerLatRad, sinCenterLat, cosCenterLat, latitude, qLng,
                            cellMinLat, cellMaxLat, sinMinLat, sinMaxLat, cosMinLat, cosMaxLat,
                            sinLatMinSq, sinLatMaxSq, cellMinLng, cellMaxLng) <= threshold
                        : IntersectsCellGeneral(
                            centerLatRad, sinCenterLat, cosCenterLat, latitude, qLng,
                            cellMinLat, cellMaxLat, sinMinLat, sinMaxLat, cosMinLat, cosMaxLat,
                            sinLatMinSq, sinLatMaxSq, cellMinLng, cellMaxLng, threshold);

                    if (match)
                    {
                        uint uLng = (uint)(lngIdx + halfLng) & lngMask;
                        results.Add(Geohasher.EncodeFromGrid(uLat, uLng, geohashPrecision));
                    }
                }
            }

            return results;
        }

        private static void ScanContainsFast(
            HashSet<string> results,
            double longitude,
            double centerLatRad,
            double cosCenterLat,
            double threshold,
            int latStart,
            int latEnd,
            int lngStart,
            int lngEnd,
            double latStep,
            double lngStep,
            double invLngStep,
            int halfLat,
            int halfLng,
            uint lngMask,
            int precision,
            CancellationToken cancellationToken)
        {
            // Reuse boundary row trig values between row i (maxLat) and row i+1 (minLat).
            double prevLat = latStart * latStep;
            double prevCosLat = CosLatitude(prevLat);
            double prevSinHalf = Math.Sin((prevLat * DegToRad - centerLatRad) * 0.5);
            double prevSinSq = prevSinHalf * prevSinHalf;
            double prevDLng = SolveHalfDeltaLngDeg(threshold, prevSinSq, cosCenterLat * prevCosLat);

            for (int latIdx = latStart; latIdx < latEnd; latIdx++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                double cosMinLat = prevCosLat;
                double sinLatMinSq = prevSinSq;
                double dLngMin = prevDLng;

                double cellMaxLat = (latIdx + 1) * latStep;
                double cosMaxLat = CosLatitude(cellMaxLat);
                double maxSinHalf = Math.Sin((cellMaxLat * DegToRad - centerLatRad) * 0.5);
                double sinLatMaxSq = maxSinHalf * maxSinHalf;
                double dLngMax = SolveHalfDeltaLngDeg(threshold, sinLatMaxSq, cosCenterLat * cosMaxLat);

                prevCosLat = cosMaxLat;
                prevSinSq = sinLatMaxSq;
                prevDLng = dLngMax;

                double w = dLngMin < dLngMax ? dLngMin : dLngMax;
                if (w <= 0.0) continue;

                int exactStart = (int)Math.Ceiling((longitude - w) * invLngStep);
                int exactEnd = (int)Math.Floor((longitude + w) * invLngStep);

                int lo = Math.Max(lngStart, exactStart - 1);
                int hi = Math.Min(lngEnd, exactEnd + 1);
                if (lo >= hi) continue;

                uint uLat = (uint)(latIdx + halfLat);
                int innerLo = Math.Max(lo, exactStart + 1);
                int innerHi = Math.Min(hi, exactEnd - 1);

                double cosProdMin = cosCenterLat * cosMinLat;
                double cosProdMax = cosCenterLat * cosMaxLat;

                int leftEnd = Math.Min(hi, innerLo);
                for (int lngIdx = lo; lngIdx < leftEnd; lngIdx++)
                {
                    if (ContainsCellFast(
                        longitude, cosProdMin, cosProdMax, sinLatMinSq, sinLatMaxSq,
                        lngIdx * lngStep, (lngIdx + 1) * lngStep, threshold))
                    {
                        results.Add(Geohasher.EncodeFromGrid(uLat, (uint)(lngIdx + halfLng) & lngMask, precision));
                    }
                }

                for (int lngIdx = innerLo; lngIdx < innerHi; lngIdx++)
                {
                    if ((lngIdx & 1023) == 0)
                        cancellationToken.ThrowIfCancellationRequested();

                    results.Add(Geohasher.EncodeFromGrid(uLat, (uint)(lngIdx + halfLng) & lngMask, precision));
                }

                int rightStart = Math.Max(leftEnd, innerHi);
                for (int lngIdx = rightStart; lngIdx < hi; lngIdx++)
                {
                    if (ContainsCellFast(
                        longitude, cosProdMin, cosProdMax, sinLatMinSq, sinLatMaxSq,
                        lngIdx * lngStep, (lngIdx + 1) * lngStep, threshold))
                    {
                        results.Add(Geohasher.EncodeFromGrid(uLat, (uint)(lngIdx + halfLng) & lngMask, precision));
                    }
                }
            }
        }

        private static void ScanIntersectsFast(
            HashSet<string> results,
            double centerLatDeg,
            double longitude,
            double centerLatRad,
            double sinCenterLat,
            double cosCenterLat,
            double threshold,
            double phiStarDeg,
            int latStart,
            int latEnd,
            int lngStart,
            int lngEnd,
            double latStep,
            double lngStep,
            double invLngStep,
            int halfLat,
            int halfLng,
            uint lngMask,
            int precision,
            CancellationToken cancellationToken)
        {
            // Reuse row boundary trig values across adjacent rows.
            double prevLat = latStart * latStep;
            double prevLatRad = prevLat * DegToRad;
            double prevCosLat = CosLatitude(prevLat);
            double prevSinLat = Math.Sin(prevLatRad);
            double prevSinHalf = Math.Sin((prevLatRad - centerLatRad) * 0.5);
            double prevSinSq = prevSinHalf * prevSinHalf;

            for (int latIdx = latStart; latIdx < latEnd; latIdx++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                double cellMinLat = prevLat;
                double cosMinLat = prevCosLat;
                double sinMinLat = prevSinLat;
                double sinLatMinSq = prevSinSq;

                double cellMaxLat = (latIdx + 1) * latStep;
                double maxLatRad = cellMaxLat * DegToRad;
                double cosMaxLat = CosLatitude(cellMaxLat);
                double sinMaxLat = Math.Sin(maxLatRad);
                double maxSinHalf = Math.Sin((maxLatRad - centerLatRad) * 0.5);
                double sinLatMaxSq = maxSinHalf * maxSinHalf;

                prevLat = cellMaxLat;
                prevCosLat = cosMaxLat;
                prevSinLat = sinMaxLat;
                prevSinSq = sinLatMaxSq;

                // Maximum longitude excursion within [cellMinLat, cellMaxLat] occurs at phiBest.
                double w;
                if (phiStarDeg <= cellMinLat)
                {
                    w = SolveHalfDeltaLngDeg(threshold, sinLatMinSq, cosCenterLat * cosMinLat);
                }
                else if (phiStarDeg >= cellMaxLat)
                {
                    w = SolveHalfDeltaLngDeg(threshold, sinLatMaxSq, cosCenterLat * cosMaxLat);
                }
                else
                {
                    double sinHalfBest = Math.Sin((phiStarDeg * DegToRad - centerLatRad) * 0.5);
                    w = SolveHalfDeltaLngDeg(threshold, sinHalfBest * sinHalfBest, cosCenterLat * CosLatitude(phiStarDeg));
                }

                if (w < 0.0) continue;

                int exactStart = (int)Math.Floor((longitude - w) * invLngStep);
                int exactEnd = (int)Math.Ceiling((longitude + w) * invLngStep);

                int lo = Math.Max(lngStart, exactStart - 1);
                int hi = Math.Min(lngEnd, exactEnd + 1);
                if (lo >= hi) continue;

                uint uLat = (uint)(latIdx + halfLat);
                int innerLo = Math.Max(lo, exactStart + 1);
                int innerHi = Math.Min(hi, exactEnd - 1);

                int leftEnd = Math.Min(hi, innerLo);
                for (int lngIdx = lo; lngIdx < leftEnd; lngIdx++)
                {
                    double cellMinLng = lngIdx * lngStep;
                    double cellMaxLng = cellMinLng + lngStep;
                    if (IntersectsCellGeneral(
                        centerLatRad, sinCenterLat, cosCenterLat, centerLatDeg, longitude,
                        cellMinLat, cellMaxLat, sinMinLat, sinMaxLat, cosMinLat, cosMaxLat,
                        sinLatMinSq, sinLatMaxSq, cellMinLng, cellMaxLng, threshold))
                    {
                        results.Add(Geohasher.EncodeFromGrid(uLat, (uint)(lngIdx + halfLng) & lngMask, precision));
                    }
                }

                for (int lngIdx = innerLo; lngIdx < innerHi; lngIdx++)
                {
                    if ((lngIdx & 1023) == 0)
                        cancellationToken.ThrowIfCancellationRequested();

                    results.Add(Geohasher.EncodeFromGrid(uLat, (uint)(lngIdx + halfLng) & lngMask, precision));
                }

                int rightStart = Math.Max(leftEnd, innerHi);
                for (int lngIdx = rightStart; lngIdx < hi; lngIdx++)
                {
                    double cellMinLng = lngIdx * lngStep;
                    double cellMaxLng = cellMinLng + lngStep;
                    if (IntersectsCellGeneral(
                        centerLatRad, sinCenterLat, cosCenterLat, centerLatDeg, longitude,
                        cellMinLat, cellMaxLat, sinMinLat, sinMaxLat, cosMinLat, cosMaxLat,
                        sinLatMinSq, sinLatMaxSq, cellMinLng, cellMaxLng, threshold))
                    {
                        results.Add(Geohasher.EncodeFromGrid(uLat, (uint)(lngIdx + halfLng) & lngMask, precision));
                    }
                }
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static double SolveHalfDeltaLngDeg(double threshold, double sinLatSq, double cosProduct)
        {
            double rem = threshold - sinLatSq;
            if (rem < 0.0) return -1.0;
            if (rem == 0.0) return 0.0;
            if (cosProduct <= 0.0) return 180.0;

            double sinHalfLngSq = rem / cosProduct;
            if (sinHalfLngSq >= 1.0) return 180.0;
            return 2.0 * Math.Asin(Math.Sqrt(sinHalfLngSq)) * RadToDeg;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static bool ContainsCellFast(
            double qLngDeg,
            double cosProdMin,
            double cosProdMax,
            double sinLatMinSq,
            double sinLatMaxSq,
            double cellMinLng,
            double cellMaxLng,
            double threshold)
        {
            // For angularRadius < pi/2 and non-antipodal cells, max distance is at one of the 4 corners.
            double dW = Math.Abs(qLngDeg - cellMinLng);
            double dE = Math.Abs(qLngDeg - cellMaxLng);
            double maxDLng = dW > dE ? dW : dE;
            double sinHalf = Math.Sin(maxDLng * (DegToRad * 0.5));
            double maxSinSqLng = sinHalf * sinHalf;

            return (sinLatMinSq + cosProdMin * maxSinSqLng <= threshold) &&
                   (sinLatMaxSq + cosProdMax * maxSinSqLng <= threshold);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static bool IntersectsCellGeneral(
            double centerLatRad,
            double sinCenterLat,
            double cosCenterLat,
            double centerLatDeg,
            double qLngDeg,
            double cellMinLat,
            double cellMaxLat,
            double sinMinLat,
            double sinMaxLat,
            double cosMinLat,
            double cosMaxLat,
            double sinLatMinSq,
            double sinLatMaxSq,
            double cellMinLng,
            double cellMaxLng,
            double threshold)
        {
            // Fast short-circuit on clamped point (handles cell interior + latitude edges).
            double cLat = Clamp(centerLatDeg, cellMinLat, cellMaxLat);
            double cLng = Clamp(qLngDeg, cellMinLng, cellMaxLng);

            double clampedTerm;
            if (cLat == cellMinLat)
            {
                double sh = Math.Sin((qLngDeg - cLng) * (DegToRad * 0.5));
                clampedTerm = sinLatMinSq + cosCenterLat * cosMinLat * (sh * sh);
            }
            else if (cLat == cellMaxLat)
            {
                double sh = Math.Sin((qLngDeg - cLng) * (DegToRad * 0.5));
                clampedTerm = sinLatMaxSq + cosCenterLat * cosMaxLat * (sh * sh);
            }
            else
            {
                // cLat == centerLatDeg => sinLat == 0!
                double sh = Math.Sin((qLngDeg - cLng) * (DegToRad * 0.5));
                clampedTerm = cosCenterLat * cosCenterLat * (sh * sh);
            }

            if (clampedTerm <= threshold)
                return true;

            if (MeridianHaversineMin(
                centerLatRad, sinCenterLat, cosCenterLat,
                qLngDeg, cellMinLng, cellMinLat, cellMaxLat,
                sinMinLat, sinMaxLat, cosMinLat, cosMaxLat, sinLatMinSq, sinLatMaxSq) <= threshold)
                return true;

            return MeridianHaversineMin(
                centerLatRad, sinCenterLat, cosCenterLat,
                qLngDeg, cellMaxLng, cellMinLat, cellMaxLat,
                sinMinLat, sinMaxLat, cosMinLat, cosMaxLat, sinLatMinSq, sinLatMaxSq) <= threshold;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static double MeridianHaversineMin(
            double centerLatRad,
            double sinCenterLat,
            double cosCenterLat,
            double qLngDeg,
            double edgeLngDeg,
            double cellMinLat,
            double cellMaxLat,
            double sinMinLat,
            double sinMaxLat,
            double cosMinLat,
            double cosMaxLat,
            double sinLatMinSq,
            double sinLatMaxSq)
        {
            double deltaLngDeg = qLngDeg - edgeLngDeg;
            double sinHalfLng = Math.Sin(deltaLngDeg * (DegToRad * 0.5));
            double sinLngSq = sinHalfLng * sinHalfLng;

            double atMinLat = Clamp(sinLatMinSq + cosCenterLat * cosMinLat * sinLngSq, 0.0, 1.0);
            double atMaxLat = Clamp(sinLatMaxSq + cosCenterLat * cosMaxLat * sinLngSq, 0.0, 1.0);
            double best = atMinLat < atMaxLat ? atMinLat : atMaxLat;

            // Derivative of spherical dot product along meridian:
            // f'(phi) = sinCenterLat * cos(phi) - b * sin(phi), where b = cosCenterLat * cos(deltaLng).
            // An interior minimum-distance stationary point exists iff f'(cellMinLat) > 0 && f'(cellMaxLat) < 0.
            double b = cosCenterLat * (1.0 - 2.0 * sinLngSq);
            double derivMin = sinCenterLat * cosMinLat - b * sinMinLat;
            double derivMax = sinCenterLat * cosMaxLat - b * sinMaxLat;

            if (derivMin > 0.0 && derivMax < 0.0)
            {
                double stationaryLatDeg = Math.Atan2(sinCenterLat, b) * RadToDeg;
                if (stationaryLatDeg >= cellMinLat && stationaryLatDeg <= cellMaxLat)
                {
                    double stationaryTerm = HaversineTerm(
                        centerLatRad, cosCenterLat, stationaryLatDeg, deltaLngDeg);
                    if (stationaryTerm < best) best = stationaryTerm;
                }
            }

            return best;
        }

        private static double FarthestHaversineTerm(
            double centerLatRad,
            double sinCenterLat,
            double cosCenterLat,
            double centerLatDeg,
            double qLngDeg,
            double cellMinLat,
            double cellMaxLat,
            double sinMinLat,
            double sinMaxLat,
            double cosMinLat,
            double cosMaxLat,
            double sinLatMinSq,
            double sinLatMaxSq,
            double cellMinLng,
            double cellMaxLng)
        {
            double best = Math.Max(
                MeridianHaversineMax(
                    centerLatRad, sinCenterLat, cosCenterLat,
                    qLngDeg, cellMinLng, cellMinLat, cellMaxLat,
                    sinMinLat, sinMaxLat, cosMinLat, cosMaxLat, sinLatMinSq, sinLatMaxSq),
                MeridianHaversineMax(
                    centerLatRad, sinCenterLat, cosCenterLat,
                    qLngDeg, cellMaxLng, cellMinLat, cellMaxLat,
                    sinMinLat, sinMaxLat, cosMinLat, cosMaxLat, sinLatMinSq, sinLatMaxSq));

            double antipodeLng = ShiftLongitudeToCell(
                qLngDeg + 180.0, cellMinLng, cellMaxLng);

            if (antipodeLng >= cellMinLng && antipodeLng <= cellMaxLng)
            {
                if (-centerLatDeg >= cellMinLat &&
                    -centerLatDeg <= cellMaxLat)
                {
                    return 1.0;
                }

                best = Math.Max(best, MeridianHaversineMax(
                    centerLatRad, sinCenterLat, cosCenterLat,
                    qLngDeg, antipodeLng, cellMinLat, cellMaxLat,
                    sinMinLat, sinMaxLat, cosMinLat, cosMaxLat, sinLatMinSq, sinLatMaxSq));
            }

            return best;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static double MeridianHaversineMax(
            double centerLatRad,
            double sinCenterLat,
            double cosCenterLat,
            double qLngDeg,
            double edgeLngDeg,
            double cellMinLat,
            double cellMaxLat,
            double sinMinLat,
            double sinMaxLat,
            double cosMinLat,
            double cosMaxLat,
            double sinLatMinSq,
            double sinLatMaxSq)
        {
            double deltaLngDeg = qLngDeg - edgeLngDeg;
            double sinHalfLng = Math.Sin(deltaLngDeg * (DegToRad * 0.5));
            double sinLngSq = sinHalfLng * sinHalfLng;

            double atMinLat = Clamp(sinLatMinSq + cosCenterLat * cosMinLat * sinLngSq, 0.0, 1.0);
            double atMaxLat = Clamp(sinLatMaxSq + cosCenterLat * cosMaxLat * sinLngSq, 0.0, 1.0);
            double best = atMinLat > atMaxLat ? atMinLat : atMaxLat;

            // Interior maximum-distance stationary point minimizes dot product:
            // f'(cellMinLat) < 0 && f'(cellMaxLat) > 0.
            double b = cosCenterLat * (1.0 - 2.0 * sinLngSq);
            double derivMin = sinCenterLat * cosMinLat - b * sinMinLat;
            double derivMax = sinCenterLat * cosMaxLat - b * sinMaxLat;

            if (derivMin < 0.0 && derivMax > 0.0)
            {
                double stationaryLatDeg = Math.Atan2(-sinCenterLat, -b) * RadToDeg;
                if (stationaryLatDeg >= cellMinLat && stationaryLatDeg <= cellMaxLat)
                {
                    double stationaryTerm = HaversineTerm(
                        centerLatRad, cosCenterLat, stationaryLatDeg, deltaLngDeg);
                    if (stationaryTerm > best) best = stationaryTerm;
                }
            }

            return best;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static double ShiftLongitudeToCell(
            double longitude,
            double cellMinLng,
            double cellMaxLng)
        {
            double cellCenterLng = (cellMinLng + cellMaxLng) * 0.5;
            double diff = cellCenterLng - longitude;
            if (diff >= -180.0 && diff <= 180.0)
                return longitude;

            double revolutions = Math.Round(diff * (1.0 / 360.0));
            return longitude + revolutions * 360.0;
        }

        /// <summary>
        /// Returns the smallest precision whose larger cell side (at the given latitude) is at most half the radius,
        /// or 12 if there is none.
        /// </summary>
        /// <remarks>
        /// The number of cells varies a lot, because one more character makes a cell 4 to 8 times smaller per side. Up to
        /// latitude 70, circles from 100 m to 100 km are touched by about 20 to 1,300 cells, typically by 130 to 180.
        /// </remarks>
        public static int GetPrecisionForRadius(double radiusMeters, double latitude = 0)
        {
            ValidateRadius(radiusMeters);
            ValidateLatitude(latitude);

            for (int p = 1; p <= Geohasher.MaxPrecision; p++)
            {
                var (width, height) = GetCellSizeMeters(p, latitude);
                if (Math.Max(width, height) <= radiusMeters * 0.5)
                    return p;
            }
            return Geohasher.MaxPrecision;
        }

        /// <summary>
        /// Approximate physical size of a geohash cell at a given latitude.
        /// Width shrinks toward the poles by cos(latitude); height is constant.
        /// </summary>
        public static (double widthMeters, double heightMeters) GetCellSizeMeters(
            int precision, double latitude = 0)
        {
            if (precision < 1 || precision > Geohasher.MaxPrecision)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(precision), precision,
                    $"Precision must be between 1 and {Geohasher.MaxPrecision}.");
            }

            ValidateLatitude(latitude);

            int totalBits = 5 * precision;
            double latStep = 180.0 / (1L << (totalBits >> 1));
            double lngStep = 360.0 / (1L << ((totalBits + 1) >> 1));

            double height = latStep * MetersPerDegree;
            double width = lngStep * MetersPerDegree * CosLatitude(latitude);
            return (width, height);
        }

        /// <summary>
        /// Selects precision from the radius and latitude, then generates coverage.
        /// The candidate-cell safety limit still applies.
        /// </summary>
        public HashSet<string> GetHashes(
            double latitude,
            double longitude,
            double radiusMeters,
            GeohashInclusionCriteria criteria = GeohashInclusionCriteria.Intersects,
            CancellationToken cancellationToken = default)
        {
            int precision = GetPrecisionForRadius(radiusMeters, latitude);

            return GetHashes(
                latitude: latitude,
                longitude: longitude,
                radiusMeters: radiusMeters,
                geohashPrecision: precision,
                criteria: criteria,
                cancellationToken: cancellationToken);
        }

        /// <summary>Great-circle (haversine) distance between two points in meters.</summary>
        public static double GetDistanceMeters(
            double lat1,
            double lng1,
            double lat2,
            double lng2)
        {
            if (!GeographicMath.IsFinite(lat1) || lat1 < -90.0 || lat1 > 90.0)
                throw new ArgumentOutOfRangeException(
                    nameof(lat1), lat1, "Latitude must be finite and between -90 and 90.");

            if (!GeographicMath.IsFinite(lat2) || lat2 < -90.0 || lat2 > 90.0)
                throw new ArgumentOutOfRangeException(
                    nameof(lat2), lat2, "Latitude must be finite and between -90 and 90.");

            if (!GeographicMath.IsFinite(lng1))
                throw new ArgumentOutOfRangeException(
                    nameof(lng1), lng1, "Longitude must be finite.");

            if (!GeographicMath.IsFinite(lng2))
                throw new ArgumentOutOfRangeException(
                    nameof(lng2), lng2, "Longitude must be finite.");

            double normalizedLng1 = GeographicMath.NormalizeLongitude(lng1);
            double normalizedLng2 = GeographicMath.NormalizeLongitude(lng2);

            double deltaLng = GeographicMath.NormalizeLongitude(
                normalizedLng1 - normalizedLng2);

            double a = HaversineTerm(
                lat1 * DegToRad,
                CosLatitude(lat1),
                lat2,
                deltaLng);

            return 2.0 * EarthRadiusMeters * Math.Asin(Math.Sqrt(a));
        }

        /// <summary>Great-circle distance between the centers of two geohash cells in meters.</summary>
        public static double GetDistanceMeters(string geohashA, string geohashB)
        {
            var (latA, lngA) = Hasher.Decode(geohashA);
            var (latB, lngB) = Hasher.Decode(geohashB);
            return GetDistanceMeters(latA, lngA, latB, lngB);
        }

        // --- Internals ---

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static double HaversineTerm(
            double lat1Rad,
            double cosLat1,
            double lat2Deg,
            double dLngDeg)
        {
            double lat2Rad = lat2Deg * DegToRad;

            double sinLat = Math.Sin((lat2Rad - lat1Rad) * 0.5);
            double sinLng = Math.Sin(dLngDeg * (DegToRad * 0.5));

            double term =
                sinLat * sinLat +
                cosLat1 * CosLatitude(lat2Deg) * sinLng * sinLng;

            return Clamp(term, 0.0, 1.0);
        }

        private static void ValidateLatitude(double latitude)
        {
            if (!GeographicMath.IsFinite(latitude) ||
                latitude < -90.0 ||
                latitude > 90.0)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(latitude), latitude,
                    "Latitude must be finite and between -90 and 90.");
            }
        }

        private static void ValidateRadius(double radiusMeters)
        {
            if (!GeographicMath.IsFinite(radiusMeters) || radiusMeters < 0.0)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(radiusMeters), radiusMeters,
                    "Radius must be finite and non-negative.");
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static double CosLatitude(double latitude)
        {
            if (latitude == -90.0 || latitude == 90.0)
                return 0.0;

            return Math.Cos(latitude * DegToRad);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static double Clamp(double value, double min, double max) =>
            value < min ? min : (value > max ? max : value);
    }
}

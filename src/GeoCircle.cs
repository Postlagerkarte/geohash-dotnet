using System;

namespace Geohash
{
    /// <summary>An immutable circle on the same spherical Earth model as <see cref="RadiusHasher"/>.</summary>
    /// <remarks>Coordinates are latitude first, in degrees; the radius is in meters. Instances are thread-safe.</remarks>
    public sealed class GeoCircle : GeoShape
    {
        private const double DegToRad = Math.PI / 180.0;
        private readonly double _centerLatRad, _cosCenterLat, _threshold;
        private readonly bool _wholeEarth;
        private readonly BoundingBox _bounds;

        /// <summary>Creates a circle with a validated center and radius.</summary>
        /// <param name="center">Finite latitude in [-90, 90] and finite longitude, which is wrapped to [-180, 180).</param>
        /// <param name="radiusMeters">Finite, non-negative radius in meters. At least half the Earth's circumference covers the whole Earth.</param>
        /// <exception cref="ArgumentOutOfRangeException">The center or radius is invalid.</exception>
        public GeoCircle(GeoPoint center, double radiusMeters)
        {
            if (!GeographicMath.IsFinite(center.Latitude) || center.Latitude < -90 || center.Latitude > 90 ||
                !GeographicMath.IsFinite(center.Longitude))
                throw new ArgumentOutOfRangeException(nameof(center), center, "Center coordinates must be finite and latitude between -90 and 90.");
            if (!GeographicMath.IsFinite(radiusMeters) || radiusMeters < 0)
                throw new ArgumentOutOfRangeException(nameof(radiusMeters), radiusMeters, "Radius must be finite and non-negative.");

            Center = new GeoPoint(center.Latitude, GeographicMath.NormalizeLongitude(center.Longitude));
            RadiusMeters = radiusMeters;
            _centerLatRad = Center.Latitude * DegToRad;
            _cosCenterLat = GeographicMath.CosLatitude(Center.Latitude);
            double angularRadius = Math.Min(radiusMeters / RadiusHasher.EarthRadiusMeters, Math.PI);
            _wholeEarth = radiusMeters >= Math.PI * RadiusHasher.EarthRadiusMeters;
            double s = Math.Sin(angularRadius * 0.5);
            _threshold = s * s;

            // Outward padding protects the tree filter from rounding at the spherical extrema.
            const double padding = 1e-10;
            double boundingRadius = Math.Min(Math.PI, angularRadius + padding * DegToRad);
            double radiusDegrees = boundingRadius / DegToRad;
            double minLat = Math.Max(-90, Center.Latitude - radiusDegrees);
            double maxLat = Math.Min(90, Center.Latitude + radiusDegrees);
            double minLng = -180, maxLng = 180;
            if (!_wholeEarth && minLat > -90 && maxLat < 90)
            {
                double delta = Math.Asin(Math.Min(1, Math.Sin(boundingRadius) / _cosCenterLat)) / DegToRad + padding;
                minLng = Center.Longitude - delta;
                maxLng = Center.Longitude + delta;
            }
            _bounds = new BoundingBox(minLat, minLng, maxLat, maxLng);
        }

        /// <summary>The center, with longitude normalized to [-180, 180).</summary>
        public GeoPoint Center { get; }

        /// <summary>The radius as given, in meters.</summary>
        public double RadiusMeters { get; }

        internal override BoundingBox Bounds => _bounds;

        /// <inheritdoc/>
        public override bool Contains(double latitude, double longitude)
        {
            if (!GeographicMath.IsFinite(latitude))
                throw new ArgumentOutOfRangeException(nameof(latitude), latitude, "Latitude must be finite.");
            if (!GeographicMath.IsFinite(longitude))
                throw new ArgumentOutOfRangeException(nameof(longitude), longitude, "Longitude must be finite.");
            if (latitude < -90 || latitude > 90) return false;
            if (_wholeEarth) return true;
            longitude = GeographicMath.NormalizeLongitude(longitude);
            if (RadiusMeters == 0)
                return latitude == Center.Latitude && (Math.Abs(latitude) == 90 || longitude == Center.Longitude);

            double deltaLng = GeographicMath.NormalizeLongitude(longitude - Center.Longitude);
            return GeographicMath.HaversineTerm(_centerLatRad, _cosCenterLat, latitude, deltaLng) <= _threshold;
        }
    }
}

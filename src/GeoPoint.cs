namespace Geohash
{
    /// <summary>A point in degrees. Latitude comes first, as everywhere in this library.</summary>
    /// <param name="Latitude">-90 to 90.</param>
    /// <param name="Longitude">-180 to 180.</param>
    public readonly record struct GeoPoint(double Latitude, double Longitude);
}

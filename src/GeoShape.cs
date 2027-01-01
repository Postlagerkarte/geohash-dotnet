namespace Geohash
{
    /// <summary>An immutable zone shape: a <see cref="GeoPolygon"/> or a <see cref="GeoCircle"/>.</summary>
    public abstract class GeoShape
    {
        internal GeoShape() { }

        internal abstract BoundingBox Bounds { get; }
        internal virtual bool IsEmptyShape => false;

        /// <summary>Tests a point for containment, including the boundary.</summary>
        /// <param name="latitude">Outside ±90 the result is false.</param>
        /// <param name="longitude">Outside ±180 the value is wrapped.</param>
        /// <exception cref="System.ArgumentOutOfRangeException">A coordinate is not finite.</exception>
        public abstract bool Contains(double latitude, double longitude);
    }
}

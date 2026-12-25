using System;
using System.Buffers;
using System.Collections.Generic;

namespace Geohash
{
    /// <summary>Finds the polygons that contain a point, without a test of every polygon.</summary>
    /// <typeparam name="TKey">What identifies a zone, for example a name or a database id.</typeparam>
    /// <remarks>
    /// <para>
    /// Coordinates are in <c>(latitude, longitude)</c> order. The result is always the same as with
    /// <see cref="GeoPolygon.Contains"/> for each polygon: borders are included, and zones can have holes, cross the
    /// date line or go around a pole. For a zone with several parts, add the same key once per part. Instances are
    /// immutable and thread-safe.
    /// </para>
    /// <para>
    /// For full API documentation, common pitfalls, and recipes, see
    /// <see href="https://github.com/postlagerkarte/geohash-dotnet/blob/master/skills/geohash-dotnet/references/api.md">api.md</see>
    /// (and the bundled <c>skills/geohash-dotnet/SKILL.md</c>).
    /// </para>
    /// </remarks>
    public sealed class ZoneIndex<TKey> where TKey : notnull
    {
        private readonly TKey[] _keys;
        private readonly int[]? _firstPart; // the first zone with an equal key; null if all keys are different
        private readonly ZoneTree _tree;

        /// <summary>Creates an index. Later changes to the collection have no effect.</summary>
        /// <param name="zones">Keys and polygons. Empty polygons are allowed and never match.</param>
        /// <exception cref="ArgumentNullException"><paramref name="zones"/> is null.</exception>
        /// <exception cref="ArgumentException">A key or a polygon is null.</exception>
        public ZoneIndex(IEnumerable<(TKey key, GeoPolygon polygon)> zones)
        {
            if (zones == null) throw new ArgumentNullException(nameof(zones));

            var keys = new List<TKey>();
            var polygons = new List<GeoPolygon>();
            foreach (var (key, polygon) in zones)
            {
                if (key == null) throw new ArgumentException("A key must not be null.", nameof(zones));
                if (polygon == null) throw new ArgumentException("A polygon must not be null.", nameof(zones));
                keys.Add(key);
                polygons.Add(polygon);
            }

            _keys = keys.ToArray();
            _firstPart = FindFirstParts(_keys);
            _tree = new ZoneTree(polygons.ToArray());
        }

        /// <summary>Number of polygons in the index. Empty polygons and all parts of a zone count.</summary>
        public int Count => _keys.Length;

        /// <summary>Returns the keys of all zones that contain a point. Points on a border are included.</summary>
        /// <param name="latitude">Outside ±90 the result is empty.</param>
        /// <param name="longitude">Outside ±180 the value is wrapped.</param>
        /// <returns>
        /// The keys in the order in which the zones were given. A key with several matching parts is returned once, at the
        /// position of the first matching part.
        /// </returns>
        /// <exception cref="ArgumentOutOfRangeException">A value is not finite.</exception>
        public IReadOnlyList<TKey> Find(double latitude, double longitude)
        {
            longitude = CheckPoint(latitude, longitude);
            int position = 0;
            int zone = _tree.FindNext(ref position, latitude, longitude);
            if (zone < 0) return Array.Empty<TKey>();

            long[] hits = ArrayPool<long>.Shared.Rent(64);
            try
            {
                int count = 0;
                do
                {
                    if (count == hits.Length) Grow(ref hits);
                    hits[count++] = zone;
                    zone = _tree.FindNext(ref position, latitude, longitude);
                }
                while (zone >= 0);

                if (_firstPart != null && count > 1) count = RemoveRepeatedKeys(_firstPart, hits, count);
                Array.Sort(hits, 0, count);
                var result = new TKey[count];
                for (int i = 0; i < count; i++) result[i] = _keys[hits[i]];
                return result;
            }
            finally
            {
                ArrayPool<long>.Shared.Return(hits);
            }
        }

        /// <summary>True if at least one zone contains the point. Points on a border are included.</summary>
        /// <param name="latitude">Outside ±90 the result is false.</param>
        /// <param name="longitude">Outside ±180 the value is wrapped.</param>
        /// <exception cref="ArgumentOutOfRangeException">A value is not finite.</exception>
        public bool Contains(double latitude, double longitude)
        {
            longitude = CheckPoint(latitude, longitude);
            int position = 0;
            return _tree.FindNext(ref position, latitude, longitude) >= 0;
        }

        // Returns the longitude that GeoPolygon.Contains uses.
        private static double CheckPoint(double latitude, double longitude)
        {
            if (!GeographicMath.IsFinite(latitude))
                throw new ArgumentOutOfRangeException(nameof(latitude), latitude, "Latitude must be finite.");
            if (!GeographicMath.IsFinite(longitude))
                throw new ArgumentOutOfRangeException(nameof(longitude), longitude, "Longitude must be finite.");
            return longitude < -180.0 || longitude > 180.0 ? GeographicMath.NormalizeLongitude(longitude) : longitude;
        }

        private static int[]? FindFirstParts(TKey[] keys)
        {
            var first = new Dictionary<TKey, int>(keys.Length);
            var result = new int[keys.Length];
            for (int i = 0; i < keys.Length; i++)
            {
                if (first.TryGetValue(keys[i], out int zone)) result[i] = zone;
                else first.Add(keys[i], result[i] = i);
            }

            return first.Count == keys.Length ? null : result;
        }

        // Keeps the first hit of each key. A sort by key and then by position puts it in front of the others.
        private static int RemoveRepeatedKeys(int[] firstPart, long[] hits, int count)
        {
            for (int i = 0; i < count; i++) hits[i] |= (long)firstPart[hits[i]] << 32;
            Array.Sort(hits, 0, count);

            int write = 0;
            long previous = -1;
            for (int i = 0; i < count; i++)
            {
                long key = hits[i] >> 32;
                if (key != previous) hits[write++] = (int)hits[i];
                previous = key;
            }

            return write;
        }

        private static void Grow(ref long[] hits)
        {
            long[] larger = ArrayPool<long>.Shared.Rent(hits.Length * 2);
            Array.Copy(hits, larger, hits.Length);
            ArrayPool<long>.Shared.Return(hits);
            hits = larger;
        }
    }

    /// <summary>A static tree over the bounding boxes of polygons.</summary>
    /// <remarks>
    /// The nodes are in depth-first order, and each one knows where the nodes below it end. A search is one loop that goes
    /// to the next node or jumps to that end. The box test compares the same values as <see cref="GeoPolygon.Contains"/>,
    /// so it needs no margin for rounding.
    /// </remarks>
    internal sealed class ZoneTree
    {
        private const int LeafSize = 4;

        private struct Node
        {
            internal double MinX, MinY, MaxX, MaxY;
            internal int End;  // the first node that is not below this one
            internal int Zone; // -1 if the node is a group
        }

        private readonly GeoPolygon[] _polygons;
        private readonly Node[] _nodes;

        internal ZoneTree(GeoPolygon[] polygons)
        {
            _polygons = polygons;
            var zones = new List<int>(polygons.Length);
            for (int i = 0; i < polygons.Length; i++)
                if (!polygons[i].IsEmpty) zones.Add(i);

            var nodes = new List<Node>(zones.Count * 2);
            if (zones.Count > 0) AddGroup(nodes, zones.ToArray(), new double[zones.Count], 0, zones.Count);
            _nodes = nodes.ToArray();
        }

        // Returns the next polygon that contains the point, or -1. The first call starts at position 0. The order is not
        // the order of the polygons. The longitude must be from -180 to 180.
        internal int FindNext(ref int position, double latitude, double longitude)
        {
            double west = longitude - 360.0, east = longitude + 360.0;
            Node[] nodes = _nodes;
            int i = position;
            while (i < nodes.Length)
            {
                ref readonly Node node = ref nodes[i];
                if (latitude >= node.MinY && latitude <= node.MaxY &&
                    ((longitude >= node.MinX && longitude <= node.MaxX) ||
                     (east >= node.MinX && east <= node.MaxX) || (west >= node.MinX && west <= node.MaxX)))
                {
                    i++;
                    if (node.Zone < 0 || !_polygons[node.Zone].Contains(latitude, longitude)) continue;
                    position = i;
                    return node.Zone;
                }

                i = node.End;
            }

            position = i;
            return -1;
        }

        // Splits at the median of the longer side, so the depth is limited also if all boxes are equal.
        private void AddGroup(List<Node> nodes, int[] zones, double[] centers, int from, int to)
        {
            int index = nodes.Count;
            var group = new Node
            {
                MinX = double.PositiveInfinity, MinY = double.PositiveInfinity,
                MaxX = double.NegativeInfinity, MaxY = double.NegativeInfinity,
                Zone = -1,
            };
            double minX = double.PositiveInfinity, minY = minX, maxX = double.NegativeInfinity, maxY = maxX;
            for (int i = from; i < to; i++)
            {
                GeoPolygon polygon = _polygons[zones[i]];
                group.MinX = Math.Min(group.MinX, polygon.MinX);
                group.MinY = Math.Min(group.MinY, polygon.MinY);
                group.MaxX = Math.Max(group.MaxX, polygon.MaxX);
                group.MaxY = Math.Max(group.MaxY, polygon.MaxY);
                double x = polygon.MinX + polygon.MaxX, y = polygon.MinY + polygon.MaxY;
                minX = Math.Min(minX, x);
                minY = Math.Min(minY, y);
                maxX = Math.Max(maxX, x);
                maxY = Math.Max(maxY, y);
            }

            nodes.Add(group);
            if (to - from <= LeafSize)
            {
                for (int i = from; i < to; i++)
                {
                    GeoPolygon polygon = _polygons[zones[i]];
                    nodes.Add(new Node
                    {
                        MinX = polygon.MinX, MinY = polygon.MinY, MaxX = polygon.MaxX, MaxY = polygon.MaxY,
                        End = nodes.Count + 1, Zone = zones[i],
                    });
                }
            }
            else
            {
                bool splitX = maxX - minX > maxY - minY;
                for (int i = from; i < to; i++)
                {
                    GeoPolygon polygon = _polygons[zones[i]];
                    centers[i] = splitX ? polygon.MinX + polygon.MaxX : polygon.MinY + polygon.MaxY;
                }

                Array.Sort(centers, zones, from, to - from);
                int middle = from + (to - from) / 2;
                AddGroup(nodes, zones, centers, from, middle);
                AddGroup(nodes, zones, centers, middle, to);
            }

            group.End = nodes.Count;
            nodes[index] = group;
        }
    }
}

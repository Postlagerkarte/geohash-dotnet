using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using NetTopologySuite.Geometries;
using NetTopologySuite.Geometries.Prepared;
using NetTopologySuite.Index.Strtree;

namespace Geohash.Benchmarks;

[MemoryDiagnoser]
[GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory)]
[CategoriesColumn]
public class SpatialBenchmarks
{
    private const int LookupPoints = 10_000;

    private static readonly List<int> EmptyMatches = new(0);

    private readonly Geohasher _geohasher = new();
    private readonly RadiusHasher _radiusHasher = new();
    private readonly PolygonHasher _polygonHasher = new();
    private readonly GeohashCompressor _compressor = new();
    private readonly GeometryFactory _geometryFactory = new();

    private string _sampleHashP9 = string.Empty;

    private (int Id, GeoPolygon Polygon)[] _geoZones1k = Array.Empty<(int, GeoPolygon)>();
    private (int Id, GeoPolygon Polygon)[] _geoZones10k = Array.Empty<(int, GeoPolygon)>();
    private (int Id, Polygon Polygon)[] _ntsZones1k = Array.Empty<(int, Polygon)>();
    private (int Id, Polygon Polygon)[] _ntsZones10k = Array.Empty<(int, Polygon)>();

    private ZoneIndex<int> _zoneIndex1k = null!;
    private ZoneIndex<int> _zoneIndex10k = null!;
    private STRtree<(int Id, IPreparedGeometry Prepared)> _ntsTree1k = null!;
    private STRtree<(int Id, IPreparedGeometry Prepared)> _ntsTree10k = null!;

    // Many different points: the same point again and again stays in the CPU caches and looks several times faster than real use.
    private (double Lat, double Lng)[] _queries = Array.Empty<(double, double)>();

    private GeoPolygon _cityPolygon300 = null!;
    private GeoPolygon _countryPolygon2000 = null!;
    private HashSet<string> _cityCellsP7 = null!;

    [GlobalSetup]
    public void Setup()
    {
        _sampleHashP9 = _geohasher.Encode(51.4779, -0.0015, 9);

        // Deterministic synthetic European geofence zones (30..300 vertices).
        var rng = new Random(42);
        const int totalZones = 10_000;
        _geoZones10k = new (int Id, GeoPolygon Polygon)[totalZones];
        _ntsZones10k = new (int Id, Polygon Polygon)[totalZones];

        for (int i = 0; i < totalZones; i++)
        {
            int vertices = rng.Next(30, 301);
            double centerLat = 36.5 + rng.NextDouble() * 27.0;  // [36.5, 63.5]
            double centerLng = -8.5 + rng.NextDouble() * 38.0;  // [-8.5, 29.5]
            double baseRadius = 0.03 + rng.NextDouble() * 0.17; // ~3.3 km to ~22 km
            double lngScale = 1.0 / Math.Cos(centerLat * (Math.PI / 180.0));

            Polygon ntsPolygon = CreateStarNtsPolygon(
                rng, centerLat, centerLng, baseRadius, baseRadius * lngScale, vertices);
            GeoPolygon geoPolygon = ToGeoPolygon(ntsPolygon);

            _ntsZones10k[i] = (i, ntsPolygon);
            _geoZones10k[i] = (i, geoPolygon);
        }

        // Evenly spread over the area of the zone centers. An own seed, so that the zones do not depend on the points.
        var queryRng = new Random(43);
        _queries = new (double Lat, double Lng)[LookupPoints];
        for (int i = 0; i < _queries.Length; i++)
            _queries[i] = (36.5 + queryRng.NextDouble() * 27.0, -8.5 + queryRng.NextDouble() * 38.0);

        _geoZones1k = _geoZones10k[..1_000];
        _ntsZones1k = _ntsZones10k[..1_000];

        _zoneIndex1k = new ZoneIndex<int>(_geoZones1k);
        _zoneIndex10k = new ZoneIndex<int>(_geoZones10k);
        _ntsTree1k = BuildNtsTree(_ntsZones1k);
        _ntsTree10k = BuildNtsTree(_ntsZones10k);

        // Warm up NTS PreparedPolygon internal locators and verify identical lookup results across all 3 methods.
        VerifyAgreement(_zoneIndex1k, _ntsTree1k, _geoZones1k);
        VerifyAgreement(_zoneIndex10k, _ntsTree10k, _geoZones10k);

        // 300-vertex city polygon (~30 km across around Berlin, ~39k cells at precision 7).
        _cityPolygon300 = ToGeoPolygon(CreateStarNtsPolygon(
            rng, centerLat: 52.52, centerLng: 13.40, latRadius: 0.137, lngRadius: 0.225, vertices: 300));

        // 2,000-vertex country polygon (~700 km across in Central Europe, ~18k cells at precision 5).
        _countryPolygon2000 = ToGeoPolygon(CreateStarNtsPolygon(
            rng, centerLat: 48.0, centerLng: 10.0, latRadius: 3.15, lngRadius: 4.70, vertices: 2_000));

        _cityCellsP7 = _polygonHasher.GetHashes(_cityPolygon300, 7, GeohashInclusionCriteria.Intersects);
    }

    // ---------- a. Geofencing: Single Lookup (1,000 zones) ----------

    [BenchmarkCategory("GeofenceFind1k")]
    [Benchmark(Baseline = true, OperationsPerInvoke = LookupPoints)]
    public int ZoneIndex_Find_1k()
    {
        int hits = 0;
        foreach (var (lat, lng) in _queries) hits += _zoneIndex1k.Find(lat, lng).Count;
        return hits;
    }

    [BenchmarkCategory("GeofenceFind1k")]
    [Benchmark(OperationsPerInvoke = LookupPoints)]
    public int NtsStrTreePrepared_Find_1k()
    {
        int hits = 0;
        foreach (var (lat, lng) in _queries) hits += FindWithNts(_ntsTree1k, lat, lng).Count;
        return hits;
    }

    [BenchmarkCategory("GeofenceFind1k")]
    [Benchmark(OperationsPerInvoke = LookupPoints)]
    public int NaiveGeoPolygonLoop_Find_1k()
    {
        int hits = 0;
        foreach (var (lat, lng) in _queries) hits += FindWithLoop(_geoZones1k, lat, lng).Count;
        return hits;
    }

    // ---------- a. Geofencing: Single Lookup (10,000 zones) ----------

    [BenchmarkCategory("GeofenceFind10k")]
    [Benchmark(Baseline = true, OperationsPerInvoke = LookupPoints)]
    public int ZoneIndex_Find_10k()
    {
        int hits = 0;
        foreach (var (lat, lng) in _queries) hits += _zoneIndex10k.Find(lat, lng).Count;
        return hits;
    }

    [BenchmarkCategory("GeofenceFind10k")]
    [Benchmark(OperationsPerInvoke = LookupPoints)]
    public int NtsStrTreePrepared_Find_10k()
    {
        int hits = 0;
        foreach (var (lat, lng) in _queries) hits += FindWithNts(_ntsTree10k, lat, lng).Count;
        return hits;
    }

    [BenchmarkCategory("GeofenceFind10k")]
    [Benchmark(OperationsPerInvoke = LookupPoints)]
    public int NaiveGeoPolygonLoop_Find_10k()
    {
        int hits = 0;
        foreach (var (lat, lng) in _queries) hits += FindWithLoop(_geoZones10k, lat, lng).Count;
        return hits;
    }

    // ---------- a. Geofencing: Index Build (1,000 & 10,000 zones) ----------

    [BenchmarkCategory("GeofenceBuild1k")]
    [Benchmark(Baseline = true)]
    public ZoneIndex<int> ZoneIndex_Build_1k() =>
        new(_geoZones1k);

    [BenchmarkCategory("GeofenceBuild1k")]
    [Benchmark]
    public STRtree<(int Id, IPreparedGeometry Prepared)> NtsStrTreePrepared_Build_1k() =>
        BuildNtsTree(_ntsZones1k);

    [BenchmarkCategory("GeofenceBuild10k")]
    [Benchmark(Baseline = true)]
    public ZoneIndex<int> ZoneIndex_Build_10k() =>
        new(_geoZones10k);

    [BenchmarkCategory("GeofenceBuild10k")]
    [Benchmark]
    public STRtree<(int Id, IPreparedGeometry Prepared)> NtsStrTreePrepared_Build_10k() =>
        BuildNtsTree(_ntsZones10k);

    // ---------- b. Geohash Primitives ----------

    [BenchmarkCategory("Primitives")]
    [Benchmark]
    public string Geohasher_Encode_P9() =>
        _geohasher.Encode(51.4779, -0.0015, 9);

    [BenchmarkCategory("Primitives")]
    [Benchmark]
    public (double Latitude, double Longitude) Geohasher_Decode_P9() =>
        _geohasher.Decode(_sampleHashP9);

    [BenchmarkCategory("Primitives")]
    [Benchmark]
    public Dictionary<Direction, string> Geohasher_GetNeighbors_P9() =>
        _geohasher.GetNeighbors(_sampleHashP9);

    // ---------- c. Radius Covering ----------

    [BenchmarkCategory("RadiusCovering")]
    [Benchmark]
    public HashSet<string> RadiusHasher_2km_P7() =>
        _radiusHasher.GetHashes(52.5200, 13.4050, 2_000, 7);

    [BenchmarkCategory("RadiusCovering")]
    [Benchmark]
    public HashSet<string> RadiusHasher_5km_P8() =>
        _radiusHasher.GetHashes(52.5200, 13.4050, 5_000, 8);

    // ---------- d. Polygon Covering & Compression ----------

    [BenchmarkCategory("PolygonCovering")]
    [Benchmark]
    public HashSet<string> PolygonHasher_City300v_P7() =>
        _polygonHasher.GetHashes(_cityPolygon300, 7, GeohashInclusionCriteria.Intersects);

    [BenchmarkCategory("PolygonCovering")]
    [Benchmark]
    public HashSet<string> PolygonHasher_Country2000v_P5() =>
        _polygonHasher.GetHashes(_countryPolygon2000, 5, GeohashInclusionCriteria.Intersects);

    [BenchmarkCategory("PolygonCovering")]
    [Benchmark]
    public List<string> GeohashCompressor_City300v_P7() =>
        _compressor.Compress(_cityCellsP7);

    // ---------- Helpers ----------

    private static STRtree<(int Id, IPreparedGeometry Prepared)> BuildNtsTree((int Id, Polygon Polygon)[] zones)
    {
        var tree = new STRtree<(int Id, IPreparedGeometry Prepared)>();
        for (int i = 0; i < zones.Length; i++)
        {
            var (id, polygon) = zones[i];
            tree.Insert(polygon.EnvelopeInternal, (id, PreparedGeometryFactory.Prepare(polygon)));
        }

        tree.Build();
        return tree;
    }

    private List<int> FindWithNts(STRtree<(int Id, IPreparedGeometry Prepared)> tree, double lat, double lng)
    {
        Point point = _geometryFactory.CreatePoint(new Coordinate(lng, lat));
        IList<(int Id, IPreparedGeometry Prepared)> candidates = tree.Query(point.EnvelopeInternal);
        if (candidates.Count == 0)
            return EmptyMatches;

        var matches = new List<int>(candidates.Count);
        for (int i = 0; i < candidates.Count; i++)
        {
            var candidate = candidates[i];
            if (candidate.Prepared.Covers(point))
                matches.Add(candidate.Id);
        }

        return matches;
    }

    private static List<int> FindWithLoop((int Id, GeoPolygon Polygon)[] zones, double lat, double lng)
    {
        var matches = new List<int>();
        for (int i = 0; i < zones.Length; i++)
        {
            if (zones[i].Polygon.Contains(lat, lng))
                matches.Add(zones[i].Id);
        }

        return matches;
    }

    private static GeoPolygon ToGeoPolygon(Polygon polygon)
    {
        static GeoPoint[] ToPoints(LineString ring)
        {
            CoordinateSequence seq = ring.CoordinateSequence;
            var points = new GeoPoint[seq.Count];
            for (int i = 0; i < points.Length; i++)
                points[i] = new GeoPoint(seq.GetY(i), seq.GetX(i));
            return points;
        }

        return new GeoPolygon(ToPoints(polygon.ExteriorRing), polygon.InteriorRings.Select(ToPoints));
    }

    private static Polygon CreateStarNtsPolygon(
        Random rng,
        double centerLat,
        double centerLng,
        double latRadius,
        double lngRadius,
        int vertices)
    {
        double phase = 2.0 * Math.PI * rng.NextDouble();
        var coords = new Coordinate[vertices + 1];

        for (int v = 0; v < vertices; v++)
        {
            double angle = phase + 2.0 * Math.PI * (v + 0.15 + 0.70 * rng.NextDouble()) / vertices;
            double scale = 0.70 + 0.30 * rng.NextDouble();
            double lat = centerLat + latRadius * scale * Math.Sin(angle);
            double lng = centerLng + lngRadius * scale * Math.Cos(angle);
            coords[v] = new Coordinate(lng, lat);
        }

        coords[vertices] = new Coordinate(coords[0].X, coords[0].Y);
        return new Polygon(new LinearRing(coords));
    }

    private void VerifyAgreement(
        ZoneIndex<int> zoneIndex,
        STRtree<(int Id, IPreparedGeometry Prepared)> ntsTree,
        (int Id, GeoPolygon Polygon)[] geoZones)
    {
        int hits = 0;
        foreach (var (lat, lng) in _queries)
        {
            IReadOnlyList<int> zoneHits = zoneIndex.Find(lat, lng);
            List<int> loopHits = FindWithLoop(geoZones, lat, lng);
            List<int> ntsHits = FindWithNts(ntsTree, lat, lng);
            hits += zoneHits.Count;

            if (!zoneHits.SequenceEqual(loopHits) ||
                !ntsHits.OrderBy(id => id).SequenceEqual(zoneHits))
            {
                throw new InvalidOperationException(
                    $"Geofence benchmark mismatch at ({lat}, {lng}): " +
                    $"ZoneIndex=[{string.Join(",", zoneHits)}], " +
                    $"NTS=[{string.Join(",", ntsHits)}], " +
                    $"Loop=[{string.Join(",", loopHits)}].");
            }
        }

        if (hits == 0) throw new InvalidOperationException("Geofence benchmark: no lookup point is in a zone.");
        Console.WriteLine($"// {geoZones.Length} zones: {(double)hits / _queries.Length:0.00} zones per lookup point");
    }
}

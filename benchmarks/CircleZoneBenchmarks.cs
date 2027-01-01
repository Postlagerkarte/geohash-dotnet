using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;

namespace Geohash.Benchmarks;

[MemoryDiagnoser]
[GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory)]
[CategoriesColumn]
public class CircleZoneBenchmarks
{
    private const int ZoneCount = 1_000;
    private const int QueryCount = 1_000;
    private const double Radius = 1_000;
    private GeoPoint[] _centers = null!;
    private GeoPoint[] _queries = null!;
    private GeoPoint[] _singleQueries = null!;
    private GeoCircle _circle = null!;
    private GeoPolygon _polygon = null!;
    private ZoneIndex<int> _circles = null!;
    private ZoneIndex<int> _polygons = null!;

    [Params(16, 32, 64, 128, 256, 512)]
    public int Vertices { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        var random = new Random(42);
        _centers = Enumerable.Range(0, ZoneCount).Select(_ =>
            new GeoPoint(52.5 + random.NextDouble() * 0.4, 13.2 + random.NextDouble() * 0.6)).ToArray();
        var circles = _centers.Select((p, i) => (i, new GeoCircle(p, Radius))).ToArray();
        var polygons = _centers.Select((p, i) => (i, MakePolygon(p))).ToArray();
        _circles = new ZoneIndex<int>(circles);
        _polygons = new ZoneIndex<int>(polygons);
        _circle = circles[0].Item2;
        _polygon = polygons[0].Item2;

        var queries = new List<GeoPoint>();
        int discarded = 0, hits = 0;
        while (queries.Count < QueryCount)
        {
            var p = new GeoPoint(52.49 + random.NextDouble() * 0.42, 13.19 + random.NextDouble() * 0.62);
            var expected = circles.Where(z => RadiusHasher.GetDistanceMeters(z.Item2.Center.Latitude,
                z.Item2.Center.Longitude, p.Latitude, p.Longitude) <= Radius).Select(z => z.i).ToArray();
            if (!expected.SequenceEqual(_circles.Find(p.Latitude, p.Longitude)))
                throw new InvalidOperationException("Circle index disagrees with brute-force distance.");
            var polygonExpected = polygons.Where(z => z.Item2.Contains(p.Latitude, p.Longitude)).Select(z => z.i).ToArray();
            if (!polygonExpected.SequenceEqual(_polygons.Find(p.Latitude, p.Longitude)))
                throw new InvalidOperationException("Polygon index disagrees with brute-force containment.");
            if (!expected.SequenceEqual(polygonExpected)) { discarded++; continue; }
            queries.Add(p);
            hits += expected.Length;
        }
        _queries = queries.ToArray();

        var single = new List<GeoPoint>();
        while (single.Count < QueryCount)
        {
            // Include interior points and bounding-box corner misses, not just far-away tree misses.
            var p = new GeoPoint(_circle.Center.Latitude + (random.NextDouble() - 0.5) * 0.018,
                _circle.Center.Longitude + (random.NextDouble() - 0.5) * 0.030);
            if (_circle.Contains(p.Latitude, p.Longitude) == _polygon.Contains(p.Latitude, p.Longitude)) single.Add(p);
        }
        _singleQueries = single.ToArray();
        Console.WriteLine($"Verified {Vertices} vertices: {hits} hits in {QueryCount} indexed queries; discarded {discarded} inconsistent points.");
    }

    [BenchmarkCategory("Containment"), Benchmark(Baseline = true, OperationsPerInvoke = QueryCount)]
    public int PolygonContains()
    {
        int hits = 0;
        foreach (var p in _singleQueries) if (_polygon.Contains(p.Latitude, p.Longitude)) hits++;
        return hits;
    }

    [BenchmarkCategory("Containment"), Benchmark(OperationsPerInvoke = QueryCount)]
    public int CircleContains()
    {
        int hits = 0;
        foreach (var p in _singleQueries) if (_circle.Contains(p.Latitude, p.Longitude)) hits++;
        return hits;
    }

    [BenchmarkCategory("IndexFind"), Benchmark(Baseline = true, OperationsPerInvoke = QueryCount)]
    public int PolygonFind()
    {
        int hits = 0;
        foreach (var p in _queries) hits += _polygons.Find(p.Latitude, p.Longitude).Count;
        return hits;
    }

    [BenchmarkCategory("IndexFind"), Benchmark(OperationsPerInvoke = QueryCount)]
    public int CircleFind()
    {
        int hits = 0;
        foreach (var p in _queries) hits += _circles.Find(p.Latitude, p.Longitude).Count;
        return hits;
    }

    // Include geometry construction: an index-only build would hide the retained polygon vertex storage.
    [BenchmarkCategory("GeometryAndIndexBuild"), Benchmark(Baseline = true)]
    public ZoneIndex<int> PolygonBuild() => new(_centers.Select((p, i) => (i, MakePolygon(p))));

    [BenchmarkCategory("GeometryAndIndexBuild"), Benchmark]
    public ZoneIndex<int> CircleBuild() => new(_centers.Select((p, i) => (i, new GeoCircle(p, Radius))));

    private GeoPolygon MakePolygon(GeoPoint center)
    {
        double phi = center.Latitude * Math.PI / 180, lambda = center.Longitude * Math.PI / 180;
        double d = Radius / RadiusHasher.EarthRadiusMeters;
        var ring = new GeoPoint[Vertices];
        for (int i = 0; i < ring.Length; i++)
        {
            double bearing = 2 * Math.PI * i / Vertices;
            double lat = Math.Asin(Math.Sin(phi) * Math.Cos(d) + Math.Cos(phi) * Math.Sin(d) * Math.Cos(bearing));
            double lng = lambda + Math.Atan2(Math.Sin(bearing) * Math.Sin(d) * Math.Cos(phi), Math.Cos(d) - Math.Sin(phi) * Math.Sin(lat));
            ring[i] = new GeoPoint(lat * 180 / Math.PI, lng * 180 / Math.PI);
        }
        return new GeoPolygon(ring);
    }
}

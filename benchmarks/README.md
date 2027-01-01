# geohash-dotnet Benchmarks

Reproducible [BenchmarkDotNet](https://benchmarkdotnet.org/) suite for `geohash-dotnet` (`net9.0`, `[MemoryDiagnoser]`).

## What is measured

- **Geofencing (`GeofenceFind1k`, `GeofenceFind10k`, `GeofenceBuild1k`, `GeofenceBuild10k`)** — `ZoneIndex<int>` vs. NetTopologySuite `STRtree` + `PreparedGeometryFactory` vs. a naive `GeoPolygon.Contains` loop across 1,000 and 10,000 deterministic European polygons (30–300 vertices, `Random(42)`), covering both lookup (`Find`) and index construction. The lookups go over 10,000 different points: with one repeated point the data stays in the CPU caches, and the time says little about real use.
- **Geohash primitives (`Primitives`)** — `Geohasher.Encode` (precision 9), `Geohasher.Decode`, and `Geohasher.GetNeighbors`.
- **Radius covering (`RadiusCovering`)** — `RadiusHasher.GetHashes` for 2 km at precision 7 and 5 km at precision 8.
- **Polygon covering & compression (`PolygonCovering`)** — `PolygonHasher.GetHashes` (`Intersects`) for a 300-vertex city polygon at precision 7 and a 2,000-vertex country polygon at precision 5, plus `GeohashCompressor.Compress` on the city covering.
- **Circle zones (`CircleZoneBenchmarks`)** — 1 km `GeoCircle` zones versus polygons with 16, 32, 64, 128, 256 and 512 vertices placed
  on the spherical circle. Measures direct containment, `ZoneIndex.Find` over 1,000 zones near Berlin, and geometry-plus-index
  construction. Each lookup batch uses 1,000 different points, including hits and misses. Setup verifies both indexes against
  brute-force scans and discards query points where the circle and polygon results differ near the boundary.

## Results

BenchmarkDotNet v0.14.0, .NET 9, European polygons of 30 to 300 vertices:

| Benchmark | Mean | Allocated |
|---|---:|---:|
| `ZoneIndex<int>.Find` (1,000 zones) | 0.13 µs | 2 B |
| NetTopologySuite `STRtree` + `PreparedGeometry` (same 1,000 zones) | 0.60 µs | 329 B |
| `GeoPolygon.Contains` loop (same 1,000 zones) | 4.5 µs | 34 B |
| `ZoneIndex<int>.Find` (10,000 zones) | 0.86 µs | 14 B |
| NetTopologySuite `STRtree` + `PreparedGeometry` (same 10,000 zones) | 2.9 µs | 564 B |
| `GeoPolygon.Contains` loop (same 10,000 zones) | 136 µs | 49 B |
| `ZoneIndex<int>` build (10,000 zones) | 9.2 ms | 2.4 MB |
| `Geohasher.Encode` / `Decode` (precision 9) | 24 ns / 12 ns | 40 B / 0 B |
| `RadiusHasher.GetHashes` (2 km, precision 7) | 43 µs | 60 KB |
| `PolygonHasher.GetHashes` (300-vertex city, precision 7) | 5.4 ms | 4.0 MB |

Lookup time depends on how much the zones overlap. The zones above overlap little: on average, a random point is in fewer than one of
them. In a separate stopwatch run with 10,000 larger zones, a lookup took about 4 µs when a point was in 1.5 zones on average, and
about 14 µs when it was in 6.

### Circle-zone memory

An independent retained-memory check (`GC.GetTotalMemory(true)` before and after geometry-plus-index construction, keeping the
index alive; median of three trials) gave approximately 0.18 MB for 1,000 circles, regardless of vertex parameter. The polygon
equivalents retained 0.89, 1.44, 2.54, 4.75, 9.17 and 18.00 MB respectively for 16 through 512 vertices. These are approximate
managed retained sizes, not BenchmarkDotNet's allocation totals. Both include the tree and keys; polygon sizes include the
original rings and prepared edge data.

### Circle-zone timings

BenchmarkDotNet short run, .NET 9, tiered compilation disabled, five measured iterations. Times below are per point;
indexed lookups use 1,000 zones and return identical keys for each retained query. These are indicative measurements, not
latency guarantees.

| Polygon vertices | Polygon `Contains` | Circle `Contains` | Polygon index `Find` | Circle index `Find` |
|---:|---:|---:|---:|---:|
| 16 | 36.8 ns | 28.0 ns | 203 ns | 138 ns |
| 32 | 52.8 ns | 28.2 ns | 322 ns | 138 ns |
| 64 | 51.1 ns | 29.3 ns | 331 ns | 134 ns |
| 128 | 46.9 ns | 28.0 ns | 295 ns | 135 ns |
| 256 | 51.2 ns | 28.5 ns | 352 ns | 137 ns |
| 512 | 69.1 ns | 28.8 ns | 456 ns | 134 ns |

Circles were about 1.3–2.4 times faster for direct containment and 1.5–3.4 times faster for indexed lookup in this workload.
Polygon block skipping remains effective even at 512 vertices, so direct containment does not scale linearly with vertex count.
Lookup allocation was the same (26–27 B per point on average, from the result arrays).

Building geometry and the index for 1,000 circles took 0.22–0.24 ms and allocated 0.324 MB. Polygon equivalents took 2.69–48.04 ms
and allocated 1.76–28.85 MB from 16 through 512 vertices. These allocations include temporary construction data and should not
be confused with the retained-memory figures above.

## Commands

Run the full suite from the repository root:

```bash
dotnet run -c Release --project benchmarks -- --filter "*"
```

Run a quick smoke benchmark (`--job short`):

```bash
dotnet run -c Release --project benchmarks -- --filter "*" --job short
```

Run only the geofencing comparison (`ZoneIndex` vs. NetTopologySuite `STRtree` + `PreparedGeometry` vs. loop):

```bash
dotnet run -c Release --project benchmarks -- --anyCategories GeofenceFind1k GeofenceFind10k GeofenceBuild1k GeofenceBuild10k
```

Run a specific benchmark method pattern (for example, `ZoneIndex` or `PolygonHasher`):

```bash
dotnet run -c Release --project benchmarks -- --filter "*ZoneIndex*"
dotnet run -c Release --project benchmarks -- --filter "*PolygonHasher*"
```

Run the circle comparison (all six vertex counts and three categories):

```bash
DOTNET_TieredCompilation=0 dotnet run -c Release --project benchmarks -- --filter "*CircleZoneBenchmarks*" --job short --iterationCount 5
```

Tiered compilation is disabled for this comparison so short iterations do not mix different JIT tiers. For publishable timing
numbers, use the default job without `--job short` on an otherwise idle machine. Construction benchmarks deliberately include
geometry creation; index-only allocation would hide most of the memory difference. Lookup result allocations should be identical
because only points with identical match sets are timed.

Note: in PowerShell, quote wildcard arguments (`"*"` or `"*ZoneIndex*"`). Results and Markdown tables are written to `BenchmarkDotNet.Artifacts/results/`.

# geohash-dotnet Benchmarks

Reproducible [BenchmarkDotNet](https://benchmarkdotnet.org/) suite for `geohash-dotnet` (`net9.0`, `[MemoryDiagnoser]`).

## What is measured

- **Geofencing (`GeofenceFind1k`, `GeofenceFind10k`, `GeofenceBuild1k`, `GeofenceBuild10k`)** — `ZoneIndex<int>` vs. NetTopologySuite `STRtree` + `PreparedGeometryFactory` vs. a naive `GeoPolygon.Contains` loop across 1,000 and 10,000 deterministic European polygons (30–300 vertices, `Random(42)`), covering both single point lookup (`Find`) and index construction.
- **Geohash primitives (`Primitives`)** — `Geohasher.Encode` (precision 9), `Geohasher.Decode`, and `Geohasher.GetNeighbors`.
- **Radius covering (`RadiusCovering`)** — `RadiusHasher.GetHashes` for 2 km at precision 7 and 5 km at precision 8.
- **Polygon covering & compression (`PolygonCovering`)** — `PolygonHasher.GetHashes` (`Intersects`) for a 300-vertex city polygon at precision 7 and a 2,000-vertex country polygon at precision 5, plus `GeohashCompressor.Compress` on the city covering.

## Results

BenchmarkDotNet v0.14.0, .NET 9, European polygons of 30 to 300 vertices:

| Benchmark | Mean | Allocated |
|---|---:|---:|
| `ZoneIndex<int>.Find` (10,000 zones) | 0.76 µs | 32 B |
| NetTopologySuite `STRtree` + `PreparedGeometry` (same 10,000 zones) | 1.73 µs | 1,224 B |
| `GeoPolygon.Contains` loop (same 10,000 zones) | 105 µs | 72 B |
| `ZoneIndex<int>` build (10,000 zones) | 9.2 ms | 2.4 MB |
| `Geohasher.Encode` / `Decode` (precision 9) | 24 ns / 12 ns | 40 B / 0 B |
| `RadiusHasher.GetHashes` (2 km, precision 7) | 43 µs | 60 KB |
| `PolygonHasher.GetHashes` (300-vertex city, precision 7) | 5.4 ms | 4.0 MB |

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

Note: in PowerShell, quote wildcard arguments (`"*"` or `"*ZoneIndex*"`). Results and Markdown tables are written to `BenchmarkDotNet.Artifacts/results/`.

# geohash-dotnet

[![NuGet version](https://img.shields.io/nuget/v/geohash-dotnet.svg)](https://www.nuget.org/packages/geohash-dotnet)
[![NuGet downloads](https://img.shields.io/nuget/dt/geohash-dotnet)](https://www.nuget.org/packages/geohash-dotnet)
[![CI](https://github.com/postlagerkarte/geohash-dotnet/actions/workflows/ci.yml/badge.svg)](https://github.com/postlagerkarte/geohash-dotnet/actions/workflows/ci.yml)

**Nearby search, polygon queries, and in-memory geofencing for .NET.** Zero dependencies, no spatial database required.

Cover circles and polygons with geohashes so any database can query locations through a plain string index, or load your own circles and polygons into memory to check which delivery zones, neighborhoods, or countries contain a GPS point in under a microsecond. Works with holes, overlapping zones, the date line, and the poles out of the box.

```bash
dotnet add package geohash-dotnet
```

![A map of Greenwich with a 1 km circle, the geohash cells it touches, and places inside and outside the circle](https://raw.githubusercontent.com/postlagerkarte/geohash-dotnet/master/docs/playground-nearby.png)

*Nearby search in action: your database only scans the outlined cells with a normal index, then an exact distance check keeps the green places and drops the yellow ones.*

## Start in 10 seconds

**Using a coding agent?** Copy this prompt and swap the first line for your task:

```text
Add a "stores within 1 km" search to this project using the NuGet package geohash-dotnet.
First read https://postlagerkarte.github.io/geohash-dotnet/llms.txt
```

That short skill guide (also bundled in the NuGet package at `skills/geohash-dotnet/SKILL.md`) gives your agent the v4 API, decision rules, and silent traps to avoid. The full API reference is also available in plain text at [llms-full.txt](https://postlagerkarte.github.io/geohash-dotnet/llms-full.txt).

**Writing it yourself?** Here is a complete delivery-zone lookup — build the index once at startup, then check any customer's coordinates in memory without hitting a database:

```csharp
using Geohash;

// Polygons use GeoPoint(latitude, longitude); closing point is optional
var standardArea = new GeoPolygon(new GeoPoint[]
{
    new(52.48, 13.30), new(52.48, 13.45), new(52.56, 13.45), new(52.56, 13.30),
});
var expressArea = new GeoPolygon(new GeoPoint[]
{
    new(52.50, 13.36), new(52.50, 13.41), new(52.53, 13.41), new(52.53, 13.36),
});

var deliveryZones = new ZoneIndex<string>(new[]
{
    ("standard", standardArea),
    ("express-30min", expressArea),
});

// Check available delivery options at checkout (< 1 µs, even across 10,000 zones)
var downtown = deliveryZones.Find(52.5163, 13.3777); // ["standard", "express-30min"]
var outer    = deliveryZones.Find(52.4900, 13.3200); // ["standard"]
var outside  = deliveryZones.Find(52.3906, 13.0645); // [] (not deliverable)
```

Keys can be any non-null type (`int`, `Guid`, or your own record). Loading polygons from GeoJSON? See the short [`System.Text.Json` loader](https://github.com/postlagerkarte/geohash-dotnet/blob/master/docs/zones-from-geojson.md).

For radius-based zones, use `GeoCircle(GeoPoint center, double radiusMeters)` instead of approximating a circle with polygon vertices.
`ZoneIndex<TKey>` accepts circles alone or mixed `(key, GeoShape)` pairs. Circles use spherical distances; polygon edges remain straight in latitude/longitude degrees.

**Performance:** Across 10,000 European polygons (30–300 vertices, .NET 9), `ZoneIndex.Find` averages **0.86 µs** (14 B allocated) — vs. **2.9 µs** (564 B) for NetTopologySuite `STRtree` + `PreparedGeometry` and **136 µs** for a plain loop ([benchmarks](https://github.com/postlagerkarte/geohash-dotnet/blob/master/benchmarks/README.md)).

## Common use cases

- **Find stores or drivers within a radius** (`Geohasher`, `RadiusHasher`) — Index a geohash column in any database, query the cells touching the search circle (`WHERE Geohash IN (...)`), and filter by exact distance. [Guide](https://github.com/postlagerkarte/geohash-dotnet/blob/master/skills/geohash-dotnet/references/api.md#guide-1-nearby-search)
- **Check which delivery zone, neighborhood, or country a point is in** (`ZoneIndex<TKey>`, `GeoPolygon`, `GeoCircle`) — In-memory lookup with overlapping zones, holes, radius-based zones, and multi-part shapes (or `shape.Contains` for a single area). [Guide](https://github.com/postlagerkarte/geohash-dotnet/blob/master/skills/geohash-dotnet/references/api.md#guide-2-geofencing-and-region-lookup-zoneindex)
- **Find listings inside a district or drawn map area** (`PolygonHasher`, `GeoPolygon`) — Cover the shape with geohash cells, query your database index, and confirm edge points with `polygon.Contains`. [Guide](https://github.com/postlagerkarte/geohash-dotnet/blob/master/skills/geohash-dotnet/references/api.md#guide-3-search-database-rows-inside-a-polygon)
- **Encode, decode, or compress geohashes** (`Geohasher`, `GeohashCompressor`) — Work directly with hashes, bounding boxes, and neighbors, or merge large coverings into shorter prefixes for compact storage. [Geohashes](https://github.com/postlagerkarte/geohash-dotnet/blob/master/skills/geohash-dotnet/references/api.md#guide-5-work-directly-with-geohashes-and-bounding-boxes) · [Compression](https://github.com/postlagerkarte/geohash-dotnet/blob/master/skills/geohash-dotnet/references/api.md#guide-4-compress-and-query-large-coverings)

## Why not just have an AI write it?

An AI can write geohash nearby search in seconds, and your first test will pass. The problem is that geospatial bugs rarely throw — they quietly drop results.

A common shortcut checks your cell plus its 8 neighbors. On a 5 km search in Berlin, that misses the pink 13% of the circle, and the failure rate grows further north as cells narrow toward the poles ([full analysis](https://github.com/postlagerkarte/geohash-dotnet/blob/master/docs/nearby-search-misses-results.md)):

![A 5 km circle in Berlin where the 9 neighboring cells miss the western 13% of the circle](https://raw.githubusercontent.com/postlagerkarte/geohash-dotnet/master/docs/playground-nine-cells.png)

`geohash-dotnet` handles those edge cases (high latitudes, prime meridian borders, the date line, poles, and polygon holes) and verifies its results against brute-force scans and NetTopologySuite.

**Already have a nearby search or zone check?** Test it with [check-search.cs](https://github.com/postlagerkarte/geohash-dotnet/blob/master/skills/geohash-dotnet/scripts/check-search.cs) — a standalone, zero-dependency file that compares your code against a brute-force scan in Greenwich, Berlin, Tromsø, and Fiji and flags any dropped results.

## Quick reference & guardrails

- **Argument order is `(latitude, longitude)`**, as in Google Maps and Leaflet. GeoJSON, WKT, and NetTopologySuite put longitude first, so swap when you convert.
- **Version 4 has no NetTopologySuite dependency:** polygons use `GeoPolygon` ([upgrading from v1–v3](https://github.com/postlagerkarte/geohash-dotnet/blob/master/docs/upgrading-to-4.md)).
- **Thread-safe & stateless:** share `Geohasher`, `RadiusHasher`, `PolygonHasher`, `GeohashCompressor`, `GeoPolygon`, `GeoCircle`, and `ZoneIndex<TKey>` as singletons.
- **Already using a spatial database?** Prefer PostGIS, SQL Server `geography`, MongoDB `2dsphere`, or Redis GEO for database queries; `ZoneIndex<TKey>` still complements them for in-memory geofencing.
- **Runtime:** targets `netstandard2.1` and `net8.0` (.NET Core 3.0+ and .NET 8+, not .NET Framework). Trim and AOT compatible on .NET 8+, no `unsafe` code, no async methods, no built-in GeoJSON/WKT parser.

## Docs & links

- [API reference](https://github.com/postlagerkarte/geohash-dotnet/blob/master/skills/geohash-dotnet/references/api.md) — signatures, exceptions, traps, and runnable recipes
- [Agent skill](https://github.com/postlagerkarte/geohash-dotnet/tree/master/skills/geohash-dotnet) — bundled in the NuGet package, or read online as [llms.txt](https://postlagerkarte.github.io/geohash-dotnet/llms.txt) / [llms-full.txt](https://postlagerkarte.github.io/geohash-dotnet/llms-full.txt)
- [Verify your search (`check-search.cs`)](https://github.com/postlagerkarte/geohash-dotnet/blob/master/skills/geohash-dotnet/scripts/check-search.cs) — zero-dependency script that checks any nearby search or zone check for missed results
- [Load zones from GeoJSON](https://github.com/postlagerkarte/geohash-dotnet/blob/master/docs/zones-from-geojson.md) — short `System.Text.Json` helper for `Polygon` and `MultiPolygon`
- [Why 9-cell nearby search misses results](https://github.com/postlagerkarte/geohash-dotnet/blob/master/docs/nearby-search-misses-results.md)
- [Polygons across the date line and poles](https://github.com/postlagerkarte/geohash-dotnet/blob/master/docs/exact-polygons-dateline-poles.md)
- [Upgrading to version 4](https://github.com/postlagerkarte/geohash-dotnet/blob/master/docs/upgrading-to-4.md)
- [Benchmarks](https://github.com/postlagerkarte/geohash-dotnet/blob/master/benchmarks/README.md)

Questions and bugs: [GitHub issues](https://github.com/postlagerkarte/geohash-dotnet/issues). License: [MIT](https://github.com/postlagerkarte/geohash-dotnet/blob/master/LICENSE).

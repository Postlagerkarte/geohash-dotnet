# geohash-dotnet

[![NuGet version](https://img.shields.io/nuget/v/geohash-dotnet.svg)](https://www.nuget.org/packages/geohash-dotnet)
[![NuGet downloads](https://img.shields.io/nuget/dt/geohash-dotnet)](https://www.nuget.org/packages/geohash-dotnet)
[![CI](https://github.com/postlagerkarte/geohash-dotnet/actions/workflows/ci.yml/badge.svg)](https://github.com/postlagerkarte/geohash-dotnet/actions/workflows/ci.yml)

**Nearby search, geofencing, and offline region lookup for .NET — no spatial database, no API keys, zero dependencies.**

Find stores within 1 km using a plain database index. Check which delivery zone, neighborhood, or country a GPS point falls in — from your own polygons, offline, in under a microsecond. `geohash-dotnet` handles the tricky geometry inside your app.

```bash
dotnet add package geohash-dotnet
```

![A map of Greenwich with a 1 km circle, the geohash cells it touches, and places inside and outside the circle](https://raw.githubusercontent.com/postlagerkarte/geohash-dotnet/master/docs/playground-nearby.png)

*Nearby search in action: your database only scans the outlined cells with a normal index, then an exact distance check keeps the green places and drops the yellow ones.*

## Start in 10 seconds

**Using a coding agent?** Copy this prompt and swap the first line for your task:

```text
Add a "stores within 1 km" search to this project using the NuGet package geohash-dotnet.
First read https://raw.githubusercontent.com/postlagerkarte/geohash-dotnet/master/skills/geohash-dotnet/SKILL.md
```

That short skill guide (also bundled inside the NuGet package at `skills/geohash-dotnet/SKILL.md`) gives your agent the v4 API, decision rules, and silent traps to avoid.

**Writing it yourself?** Here is offline geofencing / region lookup in two lines:

```csharp
var zones = new ZoneIndex<string>(deliveryAreas); // zone names and their GeoPolygons
var matches = zones.Find(latitude, longitude);    // exact, in-memory, < 1 µs
```

Jump straight to the [API reference](https://github.com/postlagerkarte/geohash-dotnet/blob/master/skills/geohash-dotnet/references/api.md) for complete signatures and runnable recipes.

## Pick the right tool

| What you're building | Use | How it works |
|---|---|---|
| **Nearby search** *(store finders, nearby drivers)* | `Geohasher` + `RadiusHasher` | Store a fixed-length geohash column; query `WHERE Geohash IN (...)`, then filter with `RadiusHasher.GetDistanceMeters`. |
| **Geofencing & offline reverse geocoding** *(delivery areas, neighborhoods, countries)* | `ZoneIndex<TKey>` | Exact in-memory lookup with no precision tuning. Supports overlapping zones, holes, and multi-part shapes (< 1 µs across 10,000 zones). |
| **Search inside a custom shape** *(listings in a district or user-drawn area)* | `PolygonHasher` + `GeoPolygon` | Cover the shape with cells (`Intersects`), query your database index, then confirm edge points with `polygon.Contains(lat, lng)`. |
| **Single-polygon check** | `GeoPolygon.Contains` | Exact point-in-polygon check, borders included, date-line and pole aware. |
| **Compact cell storage** | `GeohashCompressor` | Merges sibling cells into shorter prefixes (query by matching all prefixes of a point's hash). |

## Why use a library instead of letting an AI write it?

An AI can write geohash nearby search in seconds, and your first test will pass. The problem is that geospatial bugs rarely throw — they silently drop results.

A classic shortcut takes the cell you are in plus its 8 neighbors. Here is that method on a 5 km search in Berlin — everything in the pink area is silently missed (13% of the circle):

![A 5 km circle in Berlin where the 9 neighboring cells miss the western 13% of the circle](https://raw.githubusercontent.com/postlagerkarte/geohash-dotnet/master/docs/playground-nine-cells.png)

Because cells shrink toward the poles and break across the prime meridian, the failure rate changes with location ([full analysis](https://github.com/postlagerkarte/geohash-dotnet/blob/master/docs/nearby-search-misses-results.md)). With `geohash-dotnet`:

- **The hard geometry is already solved:** high latitudes, prime meridian borders, date line crossings (like Fiji), poles, and polygons with holes.
- **Verified against ground truth:** results are tested against brute-force scans and NetTopologySuite.
- **Less code to review and maintain:** a few calls to a zero-dependency package instead of custom geometry logic in every repo.

**When *not* to use it:** If you truly only need a one-off `Encode`/`Decode` and nothing else, 20 lines of code is fine — though the moment you add neighbors, radius search, or boundary checks, a tested package pays for itself. And if your database already has a spatial index (PostGIS, SQL Server `geography`, MongoDB `2dsphere`, Redis GEO), use it for database queries — **but `ZoneIndex<TKey>` is still a strong reason to add `geohash-dotnet` anyway**: it gives you sub-microsecond, zero-round-trip geofencing and region lookups right in memory, keeping hot paths off your database.

## Quick reference & guardrails

- **Argument order is `(latitude, longitude)`**, as in Google Maps and Leaflet. GeoJSON, WKT, and NetTopologySuite put longitude first, so swap when you convert.
- **Version 4 has no NetTopologySuite dependency:** polygons use `GeoPolygon` ([upgrading from v1–v3](https://github.com/postlagerkarte/geohash-dotnet/blob/master/docs/upgrading-to-4.md)).
- **Thread-safe & stateless:** share `Geohasher`, `RadiusHasher`, `PolygonHasher`, `GeohashCompressor`, `GeoPolygon`, and `ZoneIndex<TKey>` as singletons.
- **Runtime:** targets `netstandard2.1` and `net8.0` (.NET Core 3.0+ and .NET 8+, not .NET Framework). Trim and AOT compatible on .NET 8+, no `unsafe` code, no async methods, no built-in GeoJSON/WKT parser.

## Docs & links

- [API reference](https://github.com/postlagerkarte/geohash-dotnet/blob/master/skills/geohash-dotnet/references/api.md) — signatures, exceptions, traps, and runnable recipes
- [Agent skill](https://github.com/postlagerkarte/geohash-dotnet/tree/master/skills/geohash-dotnet) — copy into your project's skills folder or read from the NuGet package
- [Load zones from GeoJSON](https://github.com/postlagerkarte/geohash-dotnet/blob/master/docs/zones-from-geojson.md) — short `System.Text.Json` helper for `Polygon` and `MultiPolygon`
- [Why 9-cell nearby search misses results](https://github.com/postlagerkarte/geohash-dotnet/blob/master/docs/nearby-search-misses-results.md)
- [Polygons across the date line and poles](https://github.com/postlagerkarte/geohash-dotnet/blob/master/docs/exact-polygons-dateline-poles.md)
- [Upgrading to version 4](https://github.com/postlagerkarte/geohash-dotnet/blob/master/docs/upgrading-to-4.md)
- [Benchmarks](https://github.com/postlagerkarte/geohash-dotnet/tree/master/benchmarks)

Questions and bugs: [GitHub issues](https://github.com/postlagerkarte/geohash-dotnet/issues). License: [MIT](https://github.com/postlagerkarte/geohash-dotnet/blob/master/LICENSE).

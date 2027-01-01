---
name: geohash-dotnet
description: Use when writing or reviewing C# / .NET code that uses the NuGet package geohash-dotnet (namespace Geohash), or when solving a geofence, delivery zone, service area, point in polygon, nearby search, radius search, store locator or geohash task in .NET without a spatial database. Lists the breaking changes of version 4, which class fits which task, and the mistakes that give wrong results without an error.
---

# geohash-dotnet 4

## Changes since versions 1 to 3

Code written from memory is often for an older version. In version 4:

- Polygons are `GeoPolygon`, built from `GeoPoint(latitude, longitude)`. They are not NetTopologySuite polygons.
- `GeohashInclusionCriteria` is a top-level enum, not nested in `PolygonHasher`.
- `PolygonHasher.GetHashes` requires the criteria argument. The old default was `Contains`.
- `RadiusHasher.GetHashes` requires a precision.
- There are no async methods. `GetHashesAsync` is gone.
- `ZoneIndex<TKey>` is new.
- Since 4.1, `GeoCircle(new GeoPoint(lat, lng), radiusMeters)` is a spherical zone. `GeoPolygon` and `GeoCircle` derive from `GeoShape`;
  use an explicit `(TKey key, GeoShape shape)[]` for a mixed `ZoneIndex<TKey>`. Circle-only and polygon-only arrays work directly.
- Version 1 read NetTopologySuite polygons as (X = latitude, Y = longitude). Since 2.0.0 it is (X = longitude, Y = latitude). Code from
  version 1 compiles after small changes and then returns cells in the wrong place: swap the points.

## Choose the tool

| Task | Use |
|---|---|
| Which zones contain this point? (geofence, delivery zone) | `ZoneIndex<TKey>`: in memory, exact, no geohashes and no precision |
| Is a point in this one polygon? | `polygon.Contains(lat, lng)`: exact |
| Is a point within a fixed center/radius zone? | `GeoCircle.Contains(lat, lng)`: spherical distance, constant-size storage |
| Which database rows are within a radius? | If a box is enough (see below), a box. Otherwise a column with `Encode(lat, lng, P)`, cells from `RadiusHasher` in an `IN` list, then `RadiusHasher.GetDistanceMeters` |
| Which database rows are in a polygon? | The same column, cells from `PolygonHasher` with `Intersects`, then `polygon.Contains` |
| Which of a few thousand points in memory are nearby? | A loop with `RadiusHasher.GetDistanceMeters`, no geohashes |

The usual ray casting loop is right for one simple polygon in Berlin, but gives wrong answers for a polygon across the date line, for
example in Fiji. `GeoPolygon`, `PolygonHasher`, `RadiusHasher` and `ZoneIndex` handle the date line, the poles and holes.

Do not use this library when:

- a box is enough: a radius search in a SQL table with latitude and longitude columns, and no data near the date line or the poles.
  Select `lat ± meters / 111_000` and `lng ± meters / 111_000 / cos(lat)` (`Math.Cos` takes radians), then check the exact distance. Do not use 111,320: that box
  is smaller than the circle. For very large tables, or stores that only look up keys, consider the geohash column.
- you are running database spatial queries and the database already has a spatial index (PostGIS, SQL Server `geography`, MongoDB `2dsphere`, Redis GEO). Use that index for database queries (`ZoneIndex<TKey>` still works well for in-memory geofencing without a DB round-trip).
- you need only a plain encode and do not want a dependency. The algorithm is about 20 lines.
- you need the k nearest neighbors, WKT or GeoJSON parsing, or .NET Framework. It has none of these.

## Zones that contain a point

Build the index once and share it: it is immutable and thread-safe. If the zones change, build a new one. For a zone with several
parts (`MultiPolygon`), add the same key once per part.
Circle zones use the same mean Earth radius as `RadiusHasher`, not an ellipsoid or a polygon approximation. Their boundary is included
subject to floating-point rounding; a radius of zero matches only the center (all longitudes at a pole).

```csharp
using Geohash;

var zones = new ZoneIndex<string>(new[]
{
    // latitude first, longitude second
    ("center", new GeoPolygon(new GeoPoint[] { new(52.50, 13.36), new(52.50, 13.43), new(52.54, 13.43), new(52.54, 13.36) })),
    ("west", new GeoPolygon(new GeoPoint[] { new(52.49, 13.28), new(52.49, 13.38), new(52.53, 13.38), new(52.53, 13.28) })),
});

Console.WriteLine(string.Join(", ", zones.Find(52.5163, 13.3777))); // center, west
Console.WriteLine(zones.Contains(52.60, 13.40));                    // False
```

## Database rows within a radius

```csharp
using Geohash;

const int P = 6; // length of the hashes in the column: one constant for writing and searching
var geohasher = new Geohasher();
var radiusHasher = new RadiusHasher();

Place NewPlace(string name, double lat, double lng) => new(name, lat, lng, geohasher.Encode(lat, lng, P));

List<Place> Nearby(IQueryable<Place> places, double lat, double lng, double meters)
{
    List<string> cells = radiusHasher.GetHashes(lat, lng, meters, P).ToList();
    return places.Where(p => cells.Contains(p.Geohash)) // WHERE Geohash IN (...), normal index
        .AsEnumerable()
        .Where(p => RadiusHasher.GetDistanceMeters(lat, lng, p.Lat, p.Lng) <= meters) // exact check
        .ToList();
}

var table = new[]
{
    NewPlace("Ranger's House", 51.4737, 0.0027), NewPlace("Cutty Sark", 51.4829, -0.0096), NewPlace("Blackheath", 51.4660, 0.0089),
};
Console.WriteLine(string.Join(", ", Nearby(table.AsQueryable(), 51.4779, -0.0015, 1_000).Select(p => p.Name)));
// Ranger's House, Cutty Sark

record Place(string Name, double Lat, double Lng, string Geohash);
```

For a polygon, replace two lines: `polygonHasher.GetHashes(polygon, P, GeohashInclusionCriteria.Intersects)` and
`polygon.Contains(p.Lat, p.Lng)`.

Choose `P` once, when you design the column. `RadiusHasher.GetPrecisionForRadius(typicalRadius, latitude)` is a start. Use one
less if the `IN` list is too long. One more character means about 32 times more cells. Both `RadiusHasher.GetHashes` and
`PolygonHasher.GetHashes` cap the bounding grid at `maxCandidateCells = 10_000_000` by default and throw `ArgumentException` if
exceeded (pass a higher value only if you intentionally need a larger covering).

## Mistakes that give wrong results without an error

- Prefix match (`LIKE 'gcpuz%'`) as "nearby". Two points 69 m apart in Greenwich have the hashes `gcpuzgr8s` and `u10hb522e`.
- Different hash lengths. A six-character column never equals a seven-character cell. Do not call `GetPrecisionForRadius` per
  query: for 1,500 m it returns 7 at the equator and 6 in Berlin.
- `GeohashCompressor` output in an `IN` list. Its hashes have mixed lengths: compare them with every prefix of the point's hash.
- Longitude first. GeoJSON, WKT and NetTopologySuite use that order, this library does not. A swapped polygon is usually accepted
  and lies somewhere else.
- `GeohashInclusionCriteria.Contains` for a shape smaller than a cell: the result is empty. With larger shapes it leaves out the
  points near the edge. Use `Intersects` if no point may be missed.
- No exact check after `Intersects`. The cells extend beyond the shape.
- A polygon edge longer than 180 degrees of longitude. It is read as crossing the date line, so a rectangle from -100 to 100 covers
  the Pacific side. Add corners at longitude 0. Polygons that do cross the date line only need longitudes within ±180.

## Check a search or zone check, with or without this library

Copy [scripts/check-search.cs](scripts/check-search.cs) and put a call to the code into `YourSearch` or `YourZoneCheck`. It compares the
code with a scan over all places in Greenwich, Berlin, Tromsø and Fiji, and prints examples of lost results. It needs no package. If only
Fiji fails and there is no data near longitude 180, the code is fine. If that file was not copied with this one:
https://raw.githubusercontent.com/postlagerkarte/geohash-dotnet/master/skills/geohash-dotnet/scripts/check-search.cs

Signatures, exceptions, poles and more recipes: [references/api.md](references/api.md). If that file was not copied with this one:
https://github.com/postlagerkarte/geohash-dotnet/blob/master/skills/geohash-dotnet/references/api.md

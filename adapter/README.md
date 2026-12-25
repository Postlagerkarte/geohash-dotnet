# geohash-dotnet.NetTopologySuite

Use [NetTopologySuite](https://github.com/NetTopologySuite/NetTopologySuite) polygons with
[geohash-dotnet](https://www.nuget.org/packages/geohash-dotnet).

```csharp
using Geohash;
using NetTopologySuite.Geometries;

var zone = new Polygon(new LinearRing(new[]
{
    // x = longitude first, y = latitude second
    new Coordinate(13.31, 52.49), new Coordinate(13.43, 52.48), new Coordinate(13.46, 52.53),
    new Coordinate(13.33, 52.55), new Coordinate(13.31, 52.49),
}));

HashSet<string> cells = new PolygonHasher().GetHashes(zone, 6, GeohashInclusionCriteria.Intersects);
GeoPolygon converted = zone.ToGeoPolygon(); // convert once if you use the polygon several times
```

## Antimeridian and poles

NetTopologySuite treats coordinates as planar and its `IsValid` and `Covers` methods fail on polygons that cross the date line
(±180° longitude). `ToGeoPolygon()` unwraps consecutive longitudes across the antimeridian without splitting the geometry, so
crossing polygons (including non-convex outlines, holes, and polar rings) work directly in `PolygonHasher` and `ZoneIndex`. See
[Exact polygons across the date line and poles](https://github.com/postlagerkarte/geohash-dotnet/blob/master/docs/exact-polygons-dateline-poles.md).

## Safety limit

`GetHashes` accepts the same optional `maxCandidateCells` parameter as `PolygonHasher.GetHashes` (default `10_000_000`
bounding-grid cells; throws `ArgumentException` if exceeded). Pass a larger value only when you intentionally want a bigger
covering.

## Upgrading from version 3

Since version 4, `geohash-dotnet` itself has no dependencies. If you pass NetTopologySuite polygons to `PolygonHasher`, install
this package (`dotnet add package geohash-dotnet.NetTopologySuite`) and recompile. Two things in your code can need a change:
the enum is now top-level `GeohashInclusionCriteria` (no longer nested in `PolygonHasher`), and `GetHashes` requires it
explicitly (the old default was `GeohashInclusionCriteria.Contains`). See
[upgrading-to-4.md](https://github.com/postlagerkarte/geohash-dotnet/blob/master/docs/upgrading-to-4.md) for full details.

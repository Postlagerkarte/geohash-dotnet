# Upgrading to version 4

Find the version that you use now, and read from there to the end.

## Changes without an error

**Coming from 2.3.0 or 3.0.0? Your stored geohashes and neighbors do NOT change—you do not need to re-index your database.**

These change results, and neither the compiler nor an exception tells you.

| You come from | What is different |
|---|---|
| 1.0.4 | **Polygon points were (X = latitude, Y = longitude).** Since 2.0.0 a NetTopologySuite polygon is (X = longitude, Y = latitude), as in GeoJSON and in most other tools. Swap your points, or the cells are in another part of the world |
| 1.0.4 | A point exactly on a cell border got the southern or western cell. Now it gets the northern or eastern one, for example at 45.0, 90.0. GPS positions are almost never on a border, round numbers often are. If you store such points, calculate the column again |
| 1.0.4 to 2.2.0 | A point at exactly longitude 180 gets another hash, because 180 is now the same as -180 |
| 1.0.4 to 2.2.0 | `GetNeighbors` gives other cells next to a pole. There is no step over the pole any more: north of the top row is the cell itself |
| 2.3.0, 3.0.0 | Hashes and neighbors are the same |

This comes from a comparison of 1.0.4, 2.0.0, 2.1.0, 2.2.0, 2.3.0, 3.0.0 and 4.0.0 with 276,072 points: random ones, points on cell
borders, the poles and longitude 180. All 240,000 random points had the same hash in every version.

One more thing to check, although it is not new: if your nearby search takes a cell and its neighbors, it is only correct for a
radius up to the smaller side of the cell. With 7 characters that is 153 m at the equator and 93 m in Berlin.
[The article](https://github.com/postlagerkarte/geohash-dotnet/blob/master/docs/nearby-search-misses-results.md) explains it, and `RadiusHasher` solves it.

## From 1.0.4

1.0.4 also runs on .NET Framework. Version 4 does not: it needs .NET Core 3.0 or later. On .NET Framework, stay on 1.0.4.

| 1.0.4 | 4.0.0 |
|---|---|
| `await geohasher.GetHashesAsync(polygon, 6)` | `new PolygonHasher().GetHashes(polygon, 6, GeohashInclusionCriteria.Contains)`. It is not async |
| `Mode.Contains`, `Mode.Intersect` | `GeohashInclusionCriteria.Contains`, `GeohashInclusionCriteria.Intersects` |
| `IProgress<HashingProgress>` | `IProgress<double>`, from 0 to 1 |
| `double[] box = geohasher.GetBoundingBox(hash)`, in the order minimum latitude, maximum latitude, minimum longitude, maximum longitude | `BoundingBox` with `MinLat`, `MinLng`, `MaxLat`, `MaxLng` |
| `Tuple<double, double> center = geohasher.Decode(hash)` | `(double latitude, double longitude)`. `Item1` and `Item2` still work |

Then continue with the next section.

## From 2.x

- `PolygonHasher.GetHashes` has no default for the criteria any more. If your code does not pass one, add
  `GeohashInclusionCriteria.Contains` to get the same cells as before. Only in 2.0.0 the default was `Intersects`.
- `BoundingBox` is an immutable struct, not a class.
- New since 3.0.0: `RadiusHasher` and `Geohasher.IsValid`.

Then continue with the next section.

## From 3.0.0

- `PolygonHasher` takes a `GeoPolygon`, and NetTopologySuite is no longer a dependency. Convert a NetTopologySuite `Polygon`
  with named arguments, because it has longitude first (X) and `GeoPoint` has latitude first:
  ```cs
  static GeoPoint[] ToPoints(NetTopologySuite.Geometries.LineString ring) =>
      ring.Coordinates.Select(c => new GeoPoint(Longitude: c.X, Latitude: c.Y)).ToArray();

  static GeoPolygon ToGeoPolygon(NetTopologySuite.Geometries.Polygon polygon) =>
      new(ToPoints(polygon.ExteriorRing), polygon.InteriorRings.Select(ToPoints));
  ```
- Replace `PolygonHasher.GeohashInclusionCriteria` with `GeohashInclusionCriteria`. The values are the same.
- The criteria are required, as described for 2.x.
- `RadiusHasher.GetHashes` always needs a precision. The old automatic choice is
  `RadiusHasher.GetPrecisionForRadius(radius, latitude)`.
- Input checks are stricter. A polygon with coordinates outside ±90 / ±180, or one that is not valid, throws `ArgumentException`.
  Before deploying, you can dry-run your stored polygons against v4 validation:
  ```cs
  foreach (var (id, ntsPolygon) in LoadStoredPolygons())
  {
      try { _ = ToGeoPolygon(ntsPolygon); }
      catch (ArgumentException ex) { logger.LogWarning("Zone {Id}: {Message}", id, ex.Message); }
  }
  ```
- `PolygonHasher.GetHashes` now caps the bounding grid at `maxCandidateCells = 10_000_000` by default (matching `RadiusHasher`)
  and throws `ArgumentException` if exceeded. Pass a higher `maxCandidateCells` if you intentionally need a larger covering.
- Polygons that cross the date line work with holes and with any outline.
- Uppercase geohashes are accepted, and results are always lowercase.
- `ZoneIndex` is new. It finds the zones that contain a point, in memory. If you loop over your zones, it can replace the loop.

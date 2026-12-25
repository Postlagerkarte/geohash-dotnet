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

Since version 4, geohash-dotnet itself has no dependencies. If you pass NetTopologySuite polygons to `PolygonHasher`, add this
package and your code compiles as before.

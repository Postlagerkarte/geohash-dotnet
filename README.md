# geohash-dotnet

[![NuGet version](https://img.shields.io/nuget/v/geohash-dotnet.svg)](https://www.nuget.org/packages/geohash-dotnet)
[![NuGet downloads](https://img.shields.io/nuget/dt/geohash-dotnet)](https://www.nuget.org/packages/geohash-dotnet)

Which shops are within 1 km? Which delivery zone contains this address? This .NET library answers such questions without a
spatial database: with a normal index on a string column, or in memory.

```
dotnet add package geohash-dotnet
```

.NET Core 3.0 and later, not .NET Framework. No dependencies. MIT license. On NuGet since 2019.
For NetTopologySuite polygons, which EF Core uses too, add the small package `geohash-dotnet.NetTopologySuite`.

[Try it on a map](https://postlagerkarte.github.io/geohash-dotnet/) |
[Upgrade from an older version](https://github.com/postlagerkarte/geohash-dotnet/blob/master/docs/upgrading-to-4.md) |
[Reference for coding agents](https://github.com/postlagerkarte/geohash-dotnet/blob/master/skills/geohash-dotnet/references/api.md)

```csharp
using Geohash;

// Which zones contain a point? In memory and exact. Latitude first, longitude second.
var square = new GeoPolygon(new GeoPoint[] { new(51.47, -0.02), new(51.47, 0.01), new(51.49, 0.01), new(51.49, -0.02) });
var delivery = new ZoneIndex<string>(new[] { ("bakery", square) });
Console.WriteLine(string.Join(", ", delivery.Find(51.4829, -0.0096)));

// Which places are within 1 km? For a few thousand, loop over them with GetDistanceMeters (see below).
// For a large table, save a geohash with every row, in an indexed column.
string key = new Geohasher().Encode(51.4811, -0.0037, 6);

// Search with WHERE geohash6 IN (these cells). They must be as long as the saved hashes, or you find nothing.
HashSet<string> nearby = new RadiusHasher().GetHashes(51.4779, -0.0015, 1_000, geohashPrecision: 6);

// Then drop the rows that are too far away.
double meters = RadiusHasher.GetDistanceMeters(51.4779, -0.0015, 51.4811, -0.0037);
Console.WriteLine($"{key}, {nearby.Count} cells, {meters:F0} m");
```

```text
bakery
gcpuzg, 14 cells, 387 m
```

A geohash is a short string that names a rectangle on the Earth. `gcpuzg` is a piece of Greenwich, about 760 by 610 meters.
Add a character and you get one of the 32 smaller rectangles inside it. Because it is only a string, any database can store it
and index it.

## What do you need?

| You have | Use |
|---|---|
| Zones, and you want to know which ones contain a point | `ZoneIndex`, next to any database ([step 8](https://github.com/postlagerkarte/geohash-dotnet/blob/master/README.md#8-many-zones-one-point)) |
| Up to a few thousand places | A loop with `RadiusHasher.GetDistanceMeters`. You need no geohashes |
| A large table in a database with a spatial index (PostGIS, SQL Server, MySQL, MongoDB, Redis GEO) | That index, not this library |
| A large table without one (DynamoDB, Cassandra, SQL without spatial functions) | A geohash column. The example below builds one |
| A search for the k nearest places, WKT, or .NET Framework | Something else. The library has none of these |

## Why not write it yourself?

A plain encode is about 20 lines and needs no library. The search is harder. The usual way by hand takes the cell of the point
and its 8 neighbors, then filters by distance. That is correct only if the radius is not longer than the smaller side of a cell,
and cells get narrower away from the equator. For 1 km in Berlin:

| Method | Places missed | Area loaded, compared with the circle |
|---|---:|---:|
| 9 cells, 6 characters | 9%, without an error | 1.3 times |
| 9 cells, 5 characters | none | 41 times |
| 25 cells, 6 characters | none | 3.6 times |
| `RadiusHasher`, 6 characters | none | 2.0 times |

`RadiusHasher` finds the right cells for any radius and latitude. In Helsinki the first row misses 15%. The numbers are
averages of 400 random searches with evenly spread places.
[This article](https://github.com/postlagerkarte/geohash-dotnet/blob/master/docs/nearby-search-misses-results.md) has a program to try, and two fixes that do
not need this library.

## One problem, start to finish

A visitor stands at the Royal Observatory in Greenwich and asks what is within 1 km. We have a table of places and an
ordinary database without spatial functions. All C# blocks on this page are one program, starting with the one at the top:
paste them one after another into an empty console project (.NET 8 or later). Each output block shows what that step prints.

### 1. Give every place a cell

```csharp
var geohasher = new Geohasher();

var places = new (string Name, double Lat, double Lng)[]
{
    ("Queen's House",      51.4811, -0.0037),
    ("Cutty Sark",         51.4829, -0.0096),
    ("Greenwich Market",   51.4816, -0.0090),
    ("Greenwich station",  51.4781, -0.0149),
    ("Ranger's House",     51.4737,  0.0027),
    ("Maze Hill station",  51.4826,  0.0029),
    ("Blackheath station", 51.4660,  0.0089),
    ("The O2",             51.5030,  0.0032),
};

foreach (var p in places)
    Console.WriteLine($"{geohasher.Encode(p.Lat, p.Lng, 6)}  {p.Name}");
```

```text
gcpuzg  Queen's House
gcpuzu  Cutty Sark
gcpuzg  Greenwich Market
gcpuze  Greenwich station
u10hb4  Ranger's House
u10hbh  Maze Hill station
u10hb1  Blackheath station
u10hbp  The O2
```

In a real table this string is a column, `geohash6`, with a normal index. You calculate it once, when you save the row.

### 2. The obvious query, and why it fails

Places in the same area often share the first characters, so `WHERE geohash6 LIKE 'gcpuz%'` looks like a nearby
search. But look at the list: Ranger's House starts with `u`, not `g`. The prime meridian runs through the Observatory,
and it is also a border between two of the largest cells.

```csharp
Console.WriteLine(geohasher.Encode(51.4779, -0.0005, 9));
Console.WriteLine(geohasher.Encode(51.4779,  0.0005, 9));
Console.WriteLine($"{RadiusHasher.GetDistanceMeters(51.4779, -0.0005, 51.4779, 0.0005):F0} m apart");
```

```text
gcpuzgr8s
u10hb522e
69 m apart
```

Greenwich is an extreme case, but every cell has a border, and two neighbors can stand on different sides of it. A long
shared prefix proves that two points are close. A missing one proves nothing.

### 3. Ask for all cells that the circle touches

`RadiusHasher` returns every cell that the circle touches, on both sides of any border.

```csharp
var radiusHasher = new RadiusHasher();
const double lat = 51.4779, lng = -0.0015, radius = 1_000; // meters

HashSet<string> cells = radiusHasher.GetHashes(lat, lng, radius, geohashPrecision: 6);
Console.WriteLine($"{cells.Count} cells: {string.Join(" ", cells.Order())}");
```

```text
14 cells: gcpuzc gcpuzd gcpuze gcpuzf gcpuzg gcpuzs gcpuzu u10hb1 u10hb4 u10hb5 u10hb6 u10hb7 u10hbh u10hbk
```

These go into an `IN` list, and the normal index does the rest:

```sql
SELECT name, lat, lng FROM places
WHERE geohash6 IN ('gcpuzc', 'gcpuzd', 'gcpuze', 'gcpuzf', 'gcpuzg', 'gcpuzs', 'gcpuzu',
                   'u10hb1', 'u10hb4', 'u10hb5', 'u10hb6', 'u10hb7', 'u10hbh', 'u10hbk');
```

In a key-value store such as DynamoDB, make the geohash the partition key of the table or of an index, and run one query per
cell: 14 queries here.

![A circle near the date line, covered by geohash cells](https://raw.githubusercontent.com/postlagerkarte/geohash-dotnet/master/docs/playground-arctic.png)

*`RadiusHasher` in the playground: 150 km around a point in the Arctic, across the date line. The cells stick out over the
circle, which is why the next step is needed.*

### 4. Measure the few that are left

Together the cells cover about twice the area of the circle. Calculate the real distance for the rows that came back, and
drop the ones that are too far. Here a lookup stands in for the database.

```csharp
var table = places.ToLookup(p => geohasher.Encode(p.Lat, p.Lng, 6));

var candidates = cells.SelectMany(cell => table[cell])
    .Select(p => (p.Name, Meters: RadiusHasher.GetDistanceMeters(lat, lng, p.Lat, p.Lng)))
    .OrderBy(p => p.Meters);

foreach (var p in candidates)
    Console.WriteLine($"{p.Meters,5:F0} m  {p.Name}{(p.Meters > radius ? "  (too far, drop it)" : "")}");
```

```text
  387 m  Queen's House
  550 m  Ranger's House
  605 m  Maze Hill station
  663 m  Greenwich Market
  790 m  Cutty Sark
  928 m  Greenwich station
 1507 m  Blackheath station  (too far, drop it)
```

The index removed The O2. The distance check removed Blackheath station. Ranger's House and Maze Hill, which the prefix
query would have lost, are in the result.

### 5. Choose the precision

Longer hashes fit the circle better, but there are more of them. For this 1 km circle:

| Precision | Cells in the `IN` list | Area searched, compared with the circle |
|---:|---:|---:|
| 5 | 2 | 9.5 times |
| 6 | 14 | 2.1 times |
| 7 | 254 | 1.2 times |
| 8 | 7,110 | 1.03 times |

A few unnecessary rows are usually cheaper than thousands of cells (SQL Server, for example, stops at 2,100
parameters), so 6 is a good choice here. For 5 km at the same place, 5 characters give 12 cells and 6 give 199.

**The stored hashes and the search cells must have the same length.** `RadiusHasher.GetPrecisionForRadius` suggests a
precision for a radius and a latitude, and here it returns 7. That is fine for cells that you only use in memory. But none
of them would ever equal a value in our six-character column, and you would get an empty result, not an error.

If you need several search sizes, store a longer hash and use one prefix match per cell, for example
`LIKE 'gcpuzg%'`, with an index that supports prefix search. And do not go finer than your data: an 8-character cell
(38 x 19 m) does not make a GPS position with a 30 m error more exact.

### 6. When the area is not a circle

A Greenwich café delivers inside a polygon. `PolygonHasher` takes a `GeoPolygon` and has two modes: `Contains` returns the
cells that are completely inside, `Intersects` also returns the cells on the edge.

```csharp
var zone = new GeoPolygon(new GeoPoint[]
{
    // latitude first, longitude second
    new(51.4850, -0.0200), new(51.4870, 0.0060), new(51.4760, 0.0180), new(51.4660, 0.0040), new(51.4700, -0.0180),
});

var polygonHasher = new PolygonHasher();
var inside = polygonHasher.GetHashes(zone, 7, GeohashInclusionCriteria.Contains);
var touched = polygonHasher.GetHashes(zone, 7, GeohashInclusionCriteria.Intersects);
Console.WriteLine($"{inside.Count} cells inside, {touched.Count - inside.Count} on the edge");

string Check(double lat, double lng)
{
    string cell = geohasher.Encode(lat, lng, 7);
    if (inside.Contains(cell)) return "yes";
    if (!touched.Contains(cell)) return "no";
    return zone.Contains(lat, lng) ? "yes, after an exact check" : "no, after an exact check";
}

Console.WriteLine($"Cutty Sark:   {Check(51.4829, -0.0096)}");
Console.WriteLine($"The O2:       {Check(51.5030, 0.0032)}");
Console.WriteLine($"Riverside, A: {Check(51.4856, -0.0096)}");
Console.WriteLine($"Riverside, B: {Check(51.4860, -0.0096)}");
```

```text
261 cells inside, 85 on the edge
Cutty Sark:   yes
The O2:       no
Riverside, A: yes, after an exact check
Riverside, B: no, after an exact check
```

Most addresses need one set lookup. Only those in an edge cell need the exact polygon test.

### 7. Store the zone in fewer rows

If all 32 children of a cell are in the set, the parent alone says the same. `GeohashCompressor` makes that replacement
wherever it can. The 346 cells above become 222. A large zone gains more: a synthetic city outline with 39,449 cells became
3,365. The result has hashes of different lengths, so an equality test is no longer enough: test every prefix of a point's
hash. [The reference has the code](https://github.com/postlagerkarte/geohash-dotnet/blob/master/skills/geohash-dotnet/references/api.md#2-polygon-with-exact-edge-handling-and-compressed-storage).

### 8. Many zones, one point

Cells are for the database. If your zones fit in memory and you only want to know which of them contain a point, you need
no cells and no precision. Give the polygons to a `ZoneIndex` and ask:

```csharp
var shops = new ZoneIndex<string>(new[]
{
    ("café", zone),
    ("pizza", new GeoPolygon(new GeoPoint[] { new(51.479, 0.000), new(51.479, 0.012), new(51.506, 0.012), new(51.506, 0.000) })),
});

foreach (var p in places.Skip(5).Append(places[1]))
{
    IReadOnlyList<string> found = shops.Find(p.Lat, p.Lng);
    Console.WriteLine($"{p.Name}: {(found.Count == 0 ? "nobody delivers" : string.Join(" and ", found))}");
}
```

```text
Maze Hill station: café and pizza
Blackheath station: nobody delivers
The O2: pizza
Cutty Sark: café
```

The answer is exact, also on borders, across the date line and at the poles. The key can be any type, for example a database
id. A key with several polygons is returned once. Build the index once and share it, for example as a singleton. It cannot be
changed: if a zone changes, build a new one from the same polygons.

Zones often come from a table, as GeoJSON. GeoJSON puts longitude first, so swap the numbers. This reads a `Polygon` or a
`MultiPolygon`, with holes:

```csharp
static IEnumerable<GeoPolygon> FromGeoJson(string geometry)
{
    var json = System.Text.Json.JsonDocument.Parse(geometry).RootElement;
    string parts = json.GetProperty("coordinates").GetRawText();
    if (json.GetProperty("type").GetString() == "Polygon") parts = $"[{parts}]"; // like a MultiPolygon with one part

    foreach (var part in System.Text.Json.JsonSerializer.Deserialize<double[][][][]>(parts)!)
    {
        var rings = part.Select(ring => ring.Select(position => new GeoPoint(position[1], position[0])));
        yield return new GeoPolygon(rings.First(), rings.Skip(1)); // the outline, then the holes
    }
}

var rows = new[]
{
    (Id: 7, Geometry: """
        {"type": "Polygon", "coordinates": [[[0, 51], [1, 51], [1, 52], [0, 52], [0, 51]],
                                            [[0.4, 51.4], [0.6, 51.4], [0.6, 51.6], [0.4, 51.6], [0.4, 51.4]]]}
        """),
};
var fromTable = new ZoneIndex<int>(rows.SelectMany(row => FromGeoJson(row.Geometry).Select(polygon => (row.Id, polygon))));
Console.WriteLine($"{fromTable.Contains(51.2, 0.2)}, in the hole: {fromTable.Contains(51.5, 0.5)}");
```

```text
True, in the hole: False
```

With 10,000 zones of 30 to 300 corners across Europe, building the index took 15 ms on a laptop, and one lookup took 0.3 µs.
Asking each polygon in a loop took 113 µs. The index helps if most zones are far away from the point. If half of them contain
it, a loop is as fast.

## The rest of the API

```csharp
var (centerLat, centerLng) = geohasher.Decode("gcpuzg");      // center of the cell
BoundingBox box = geohasher.GetBoundingBox("gcpuzg");         // MinLat, MinLng, MaxLat, MaxLng
string east = geohasher.GetNeighbor("gcpuzg", Direction.East);
var around = geohasher.GetNeighbors("gcpuzg");                // Dictionary<Direction, string>, 8 entries
string parent = geohasher.GetParent("gcpuzg");                // one character shorter
string[] children = geohasher.GetSubhashes("gcpuzg");         // the 32 cells inside
bool valid = geohasher.IsValid("gcpuza");                     // the letters a, i, l and o are never used
var (width, height) = RadiusHasher.GetCellSizeMeters(6, 51.48);

Console.WriteLine($"{east} {parent} {children[0]} {valid} {width:F0} x {height:F0} m");
```

```text
u10hb5 gcpuz gcpuzg0 False 761 x 611 m
```

| Length | Cell at the equator | Length | Cell at the equator |
|---:|---|---:|---|
| 1 | 5,004 x 5,004 km | 7 | 153 x 153 m |
| 2 | 1,251 x 625 km | 8 | 38.2 x 19.1 m |
| 3 | 156 x 156 km | 9 | 4.77 x 4.77 m |
| 4 | 39.1 x 19.5 km | 10 | 1.19 x 0.60 m |
| 5 | 4.89 x 4.89 km | 11 | 149 x 149 mm |
| 6 | 1.22 x 0.61 km | 12 | 37 x 19 mm |

Sizes are width x height. The width shrinks towards the poles.

For a heatmap, count the points per cell. To zoom out, add up the counts by `GetParent`; you do not need the points again.

All classes can be shared between threads. `PolygonHasher.GetHashes` also accepts an `IProgress<double>` and a
`CancellationToken`; `RadiusHasher.GetHashes` accepts a `CancellationToken`.

## What can surprise you

- **`Contains` can return nothing.** If the shape is smaller than a cell, no cell is completely inside. Use `Intersects` if
  you must not miss a point.
- **Argument order.** This library takes latitude first. GeoJSON, WKT and NetTopologySuite put longitude first. Swap them in
  a polygon for Greenwich and you get cells in the Indian Ocean, without an error.
- **Polygons are checked when you create them.** `new GeoPolygon` throws if the outline crosses itself or a hole is outside.
- **`Encode` corrects its input.** Latitude 95 becomes 90, and longitude 190 becomes -170. NaN and infinity throw.
- **Polygons and the date line.** If two consecutive corners are more than 180 degrees of longitude apart, the library
  assumes that the edge crosses the date line. So for a rectangle from -100 to 100, add corners at longitude 0.
- **Polygons around a pole.** Just list the corners around it, for example the coast of Antarctica. The pole on the same side
  of the equator is inside. If the outline crosses the equator, or has one edge from longitude 180 to -180 that could also mean
  a line around the world, the library cannot know what you mean and throws. The message says which corners to add.
- **One polygon at a time.** For an area in several parts, call `GetHashes` for each part and combine the sets.
- **Memory.** One more character means about 32 times more cells. `RadiusHasher` refuses to examine more than 10 million
  cells unless you raise the limit. `PolygonHasher` has no limit.
- **Distances** use a sphere, not an ellipsoid. That is fine for "within 1 km", but not for land surveying.

## Tests and speed

Version 4 was written with the help of AI agents. The tests do not take their word for it: they compare searches with a loop
over all points, and polygons with NetTopologySuite.

| | Time |
|---|---:|
| `Encode`, 9 characters | 0.08 µs |
| Circle, 2 km, precision 7, 953 cells | 0.10 ms |
| Circle, 5 km, precision 8, 178,071 cells | 52 ms |
| City polygon, 300 corners, 39,449 cells | 12 ms |
| Country-size polygon, 2,000 corners, 16,872 cells | 12 ms |

Medians on one laptop (Intel Core Ultra 5 125U, .NET 9), with synthetic polygons and a simple stopwatch program. Use them for a
rough idea and measure your own case.

## Upgrading to version 4

Most changes give a compile error or an exception, and
[the upgrade notes](https://github.com/postlagerkarte/geohash-dotnet/blob/master/docs/upgrading-to-4.md) list them for each old
version. These give neither:

- **Polygons, from 1.0.4.** Their points were (latitude, longitude). Since 2.0.0, NetTopologySuite polygons are (longitude,
  latitude). Swap them, or you usually get cells in another part of the world.
- **Stored hashes, from 1.0.4 to 2.2.0.** A few special points get another hash: at exactly longitude 180, and from 1.0.4 also
  exactly on a cell border. From 2.3.0 and 3.0.0 all hashes stay the same.
- **Your own nearby search.** If it uses `GetNeighbors`, check that the radius is not longer than the smaller side of a cell.

## Coding agents

The package contains a short skill, `skills/geohash-dotnet/SKILL.md`, and next to it the
[full reference](https://github.com/postlagerkarte/geohash-dotnet/blob/master/skills/geohash-dotnet/references/api.md). Agents do not
find them on their own. Copy the folder to your repository, for example with the tool
[dotnet-package-skills](https://www.nuget.org/packages/dotnet-package-skills), or point the agent to the reference.
[AGENTS.md](https://github.com/postlagerkarte/geohash-dotnet/blob/master/AGENTS.md) is only for work on this repository.

## License

[MIT](https://github.com/postlagerkarte/geohash-dotnet/blob/master/LICENSE). Bugs and questions:
[GitHub issues](https://github.com/postlagerkarte/geohash-dotnet/issues).

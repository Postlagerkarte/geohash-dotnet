# geohash-dotnet

[![NuGet version](https://img.shields.io/nuget/v/geohash-dotnet.svg)](https://www.nuget.org/packages/geohash-dotnet)
[![NuGet downloads](https://img.shields.io/nuget/dt/geohash-dotnet)](https://www.nuget.org/packages/geohash-dotnet)

A geohash is a short string that names a rectangle on the Earth. `gcpuzg` is a piece of Greenwich, about 760 by 610
meters. Add a character and you get one of the 32 smaller rectangles inside it. Because it is only a string, any database
can store it and index it.

This library converts points, circles and polygons to geohashes in .NET, for location searches in a database without
spatial functions. It also does geofencing in memory: give it thousands of zones, and it tells you which ones contain a
point ([step 8](https://github.com/postlagerkarte/geohash-dotnet/blob/master/README.md#8-many-zones-one-point)). You can try the geohash part on a map in the
[browser playground](https://postlagerkarte.github.io/geohash-dotnet/).

```
dotnet add package geohash-dotnet
```

It targets .NET Standard 2.1, so it runs on .NET Core 3.0 and later, but not on .NET Framework. It has no dependencies. If you
already work with [NetTopologySuite](https://github.com/NetTopologySuite/NetTopologySuite) polygons, add the small package
`geohash-dotnet.NetTopologySuite` too.

If a coding agent writes your code: the package contains a short skill for it, `skills/geohash-dotnet/SKILL.md`. Agents do not
find it on their own. Copy it to your repository, for example with the tool
[dotnet-package-skills](https://www.nuget.org/packages/dotnet-package-skills), or point the agent to
[AGENTS.md](https://github.com/postlagerkarte/geohash-dotnet/blob/master/AGENTS.md).

## One problem, start to finish

A visitor stands at the Royal Observatory in Greenwich and asks what is within 1 km. We have a table of places and an
ordinary database without spatial functions. The C# blocks below are one program: paste them one after another into an
empty console project (.NET 8 or later). Each output block shows what that step prints.

### 1. Give every place a cell

```csharp
using Geohash;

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
parameters), so 6 is a good choice here.

The stored hashes and the search cells must have the same length. `RadiusHasher.GetPrecisionForRadius` suggests a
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
wherever it can, and repeats it upwards.

```csharp
List<string> compact = new GeohashCompressor().Compress(touched);
Console.WriteLine($"{touched.Count} cells become {compact.Count}");
```

```text
346 cells become 222
```

The result has hashes of different lengths, so an equality test with a seven-character hash is no longer enough. Test
every prefix of the hash:

```csharp
var compactSet = compact.ToHashSet();
bool IsCovered(string hash) => Enumerable.Range(1, hash.Length).Any(n => compactSet.Contains(hash[..n]));

Console.WriteLine(places.All(p =>
{
    string hash = geohasher.Encode(p.Lat, p.Lng, 7);
    return IsCovered(hash) == touched.Contains(hash);
}));
```

```text
True
```

Small zones gain little, because the edge cells cannot merge. A large zone gains more: a synthetic city outline with 39,449
cells became 3,365.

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
id. The index cannot be changed: if a zone changes, build a new one from the same polygons.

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

## Speed

A fair amount of time and AI tokens went into version 4. Five versions of the internals were written and one was kept, and
new tests check typical searches against a brute-force answer.

| | Before the rewrite | Version 4 |
|---|---:|---:|
| `Encode`, 9 characters | 0.73 µs | 0.08 µs |
| Circle, 2 km, 953 cells | 0.91 ms | 0.10 ms |
| Circle, 5 km, 178,071 cells | 200 ms | 52 ms |
| City polygon, 300 corners, 39,449 cells | 94 ms | 12 ms |
| Country-size polygon, 2,000 corners, 16,872 cells | 29 ms | 12 ms |

Medians on one laptop (Intel Core Ultra 5 125U, .NET 9), with synthetic polygons and a simple stopwatch program.
"Before" is the development code just before the rewrite, not a published package. Use the numbers for a rough idea
and measure your own case.

## Upgrading to version 4

- `PolygonHasher` takes a `GeoPolygon`, and NetTopologySuite is no longer installed with this package. To keep your
  NetTopologySuite polygons, run `dotnet add package geohash-dotnet.NetTopologySuite` and recompile.
- Replace `PolygonHasher.GeohashInclusionCriteria` with `GeohashInclusionCriteria`. The values are the same.
- `PolygonHasher.GetHashes` has no default for the criteria any more. If your code does not pass one, add
  `GeohashInclusionCriteria.Contains` to get the same cells as before.
- `RadiusHasher.GetHashes` always needs a precision. The old automatic choice is
  `RadiusHasher.GetPrecisionForRadius(radius, latitude)`.
- Polygons that cross the date line now work with holes and with any outline.
- Input checks are stricter. For example, a polygon with coordinates outside ±90 / ±180 now throws `ArgumentException`.
- Uppercase geohashes are accepted, and results are always lowercase.

`ZoneIndex` is new. From 2.3.0 there is more: `BoundingBox` is now an immutable struct, not a class, and `RadiusHasher` and
`Geohasher.IsValid` are new.

## License

[MIT](https://github.com/postlagerkarte/geohash-dotnet/blob/master/LICENSE). Bugs and questions:
[GitHub issues](https://github.com/postlagerkarte/geohash-dotnet/issues).

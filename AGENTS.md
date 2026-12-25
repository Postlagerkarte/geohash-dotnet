# AGENTS.md: geohash-dotnet

Instructions for coding agents. Part 1: writing code that uses the NuGet package. Part 2: changing this repository.
Human introduction: [README.md](https://github.com/postlagerkarte/geohash-dotnet/blob/master/README.md).
Describes version 4.0.0. If this file and `src/` disagree, `src/` is right.

# Part 1: using the package

- Package `geohash-dotnet`; namespace `Geohash`; assembly `Geohash.dll`; target `netstandard2.1` (no .NET Framework).
- No dependencies, no configuration, no I/O. Polygons are `Geohash.GeoPolygon`.
- For NetTopologySuite (NTS) polygons add the package `geohash-dotnet.NetTopologySuite`. Same namespace `Geohash`, two extension methods.
- `Geohasher`, `RadiusHasher`, `PolygonHasher` and `GeohashCompressor` have a parameterless constructor and no instance state. Share one
  instance (DI: singleton) across threads. `GeoPolygon` and `ZoneIndex` are immutable and can be shared too.
- Units: degrees (`double`) for coordinates, meters for radius and distance. "Precision" = hash length, 1 to 12.
- Static methods: `RadiusHasher.GetDistanceMeters`, `GetPrecisionForRadius`, `GetCellSizeMeters`. All others are instance methods.
- Does not exist: async methods, a multi-polygon type, WKT or GeoJSON parsing, nearest-neighbor search, a decompress method, database integration.
- Alphabet: `0123456789bcdefghjkmnpqrstuvwxyz` (no a, i, l, o). Input may be uppercase; output is always lowercase.

## Decision table

| Task | Use |
|---|---|
| Index key for a point | `Geohasher.Encode(lat, lng, P)` with one constant `P` for the whole column |
| Points within a radius | `RadiusHasher.GetHashes(lat, lng, meters, P)`, query `IN`, then filter by `GetDistanceMeters` |
| Which zones contain a point (geofence, delivery zone) | `ZoneIndex<TKey>.Find(lat, lng)`: in memory, exact, no cells and no precision |
| Points in a polygon, from a database | `PolygonHasher.GetHashes(polygon, P, GeohashInclusionCriteria.Intersects)`, then `polygon.Contains(lat, lng)` for edge cells |
| Cells that need no exact check | `GeohashInclusionCriteria.Contains` |
| Store or send a large covering | `GeohashCompressor.Compress`; lookups must then test prefixes |
| Count per coarser cell | `GetParent`, or cut the string: `hash[..n]` |
| Cells around one cell | `GetNeighbors` (8, not including the cell itself); for a distance in meters use `RadiusHasher` |
| Check untrusted hash text | `IsValid` (never throws) |

Do not implement "nearby" as a prefix match. Adjacent points can have no common prefix (see `gcpuzgr8s` / `u10hb522e`, 69 m
apart at the prime meridian).

## Signatures

```cs
public sealed class Geohasher
{
    public const int MaxPrecision = 12;
    public string Encode(double latitude, double longitude, int precision = 6);
    public (double latitude, double longitude) Decode(string geohash);      // cell center
    public BoundingBox GetBoundingBox(string geohash);
    public string GetNeighbor(string geohash, Direction direction);
    public Dictionary<Direction, string> GetNeighbors(string geohash);      // always 8 entries
    public string GetParent(string geohash);                                // length - 1
    public string[] GetSubhashes(string geohash);                           // 32 items, length + 1, ordinal order
    public bool IsValid(string? geohash);
}

public class RadiusHasher
{
    public const double EarthRadiusMeters = 6_371_008.8;                    // sphere, not WGS84 ellipsoid
    public HashSet<string> GetHashes(double latitude, double longitude, double radiusMeters, int geohashPrecision,
        GeohashInclusionCriteria criteria = GeohashInclusionCriteria.Intersects,
        long maxCandidateCells = 10_000_000, CancellationToken cancellationToken = default);
    public static double GetDistanceMeters(double lat1, double lng1, double lat2, double lng2);
    public static double GetDistanceMeters(string geohashA, string geohashB);                  // center to center
    public static int GetPrecisionForRadius(double radiusMeters, double latitude = 0);
    public static (double widthMeters, double heightMeters) GetCellSizeMeters(int precision, double latitude = 0);
}

public class PolygonHasher
{
    public HashSet<string> GetHashes(GeoPolygon polygon, int geohashPrecision,
        GeohashInclusionCriteria geohashInclusionCriteria,                  // required
        IProgress<double>? progress = null, CancellationToken cancellationToken = default);
}

public readonly record struct GeoPoint(double Latitude, double Longitude);

public sealed class GeoPolygon                                              // immutable, always valid
{
    public GeoPolygon(IEnumerable<GeoPoint> exteriorRing, IEnumerable<IEnumerable<GeoPoint>>? holes = null);
    public static GeoPolygon Empty { get; }
    public IReadOnlyList<GeoPoint> ExteriorRing { get; }                    // closed: last point = first point
    public IReadOnlyList<IReadOnlyList<GeoPoint>> Holes { get; }
    public bool IsEmpty { get; }
    public bool Contains(double latitude, double longitude);                // exact, borders included, knows the date line
}

public sealed class ZoneIndex<TKey> where TKey : notnull                    // immutable, in memory
{
    public ZoneIndex(IEnumerable<(TKey key, GeoPolygon polygon)> zones);
    public int Count { get; }                                               // polygons, not different keys
    public IReadOnlyList<TKey> Find(double latitude, double longitude);     // same result as GeoPolygon.Contains; input order
    public bool Contains(double latitude, double longitude);                // in at least one zone; faster than Find
}

public class GeohashCompressor
{
    public List<string> Compress(IEnumerable<string?> geohashes, int minLevel = 1, int maxLevel = 12);   // sorted ordinally
}

public enum GeohashInclusionCriteria { Contains, Intersects }
public enum Direction { North, NorthEast, East, SouthEast, South, SouthWest, West, NorthWest }

public readonly record struct BoundingBox(double MinLat, double MinLng, double MaxLat, double MaxLng)
{
    public double CenterLat { get; }  public double CenterLng { get; }
    public double Height { get; }     public double Width { get; }          // degrees
    public bool Contains(double latitude, double longitude);                // borders included
    public bool Intersects(in BoundingBox other);                           // touching counts
}

// Package geohash-dotnet.NetTopologySuite
public static class NetTopologySuiteExtensions
{
    public static GeoPolygon ToGeoPolygon(this NetTopologySuite.Geometries.Polygon polygon);
    public static HashSet<string> GetHashes(this PolygonHasher hasher, NetTopologySuite.Geometries.Polygon polygon,
        /* then the same parameters as PolygonHasher.GetHashes */);
}
```

`Precision` is a static class with `int` constants named by approximate cell size: `Size_km_5000x5000` = 1, `Size_km_1250x625` = 2,
`Size_km_156x156` = 3, `Size_km_39x20` = 4, `Size_km_5x5` = 5, `Size_km_1x1` = 6 (really 1.22 x 0.61 km),
`Size_m_153x153` = 7, `Size_m_38x19` = 8, `Size_m_5x5` = 9, `Size_m_1x1` = 10 (really 1.19 x 0.60 m),
`Size_mm_149x149` = 11, `Size_mm_37x19` = 12.

Cell size, width x height at the equator; multiply the width by cos(latitude):
1: 5004x5004 km, 2: 1251x625 km, 3: 156x156 km, 4: 39.1x19.5 km, 5: 4.89x4.89 km, 6: 1.22x0.61 km, 7: 153x153 m,
8: 38.2x19.1 m, 9: 4.77x4.77 m, 10: 1.19x0.60 m, 11: 149x149 mm, 12: 37x19 mm.

## Input handling and exceptions

`AOORE` = `ArgumentOutOfRangeException`. It derives from `ArgumentException`.

| Input | Result |
|---|---|
| Hash null, empty, longer than 12, or with an invalid character | `ArgumentException` (null is not `ArgumentNullException`) |
| `GetParent` on length 1; `GetSubhashes` on length 12 | `ArgumentException` |
| Precision outside 1 to 12; undefined enum value | AOORE |
| `Encode`: NaN or infinity | AOORE |
| `Encode`: latitude outside ±90 | No error: clamped to ±90 |
| `Encode`, `RadiusHasher`, `GetDistanceMeters`: longitude outside ±180 | No error: wrapped; 180 is treated as -180 |
| `RadiusHasher` methods: latitude outside ±90, not finite, or radius negative or not finite | AOORE |
| `RadiusHasher.GetHashes`: more grid cells to examine than `maxCandidateCells` | `ArgumentException` |
| `RadiusHasher.GetHashes`: radius 0 | `Contains`: empty set. `Intersects`: the cell of the point (up to 4 cells if it is on a border) |
| `PolygonHasher`: polygon null | `ArgumentNullException` |
| `new GeoPolygon`: exterior ring null | `ArgumentNullException` |
| `new GeoPolygon`: coordinate not finite or outside ±90 / ±180 | `ArgumentException` |
| `new GeoPolygon`: rings cross, overlap or touch themselves; hole outside, nested, or cutting the interior in two (OGC rules) | `ArgumentException` |
| `new GeoPolygon`: ring around a pole, all points on one side of the equator (or on it) | Accepted, the pole on that side is inside |
| `new GeoPolygon`: ring around the Earth with points on both sides of the equator and no edge along a pole | `ArgumentException` |
| `new GeoPolygon`: one edge between -180 and 180, valid as a line around the world and also as a ring around the pole | `ArgumentException` |
| `new GeoPolygon`: hole around a pole, but the exterior ring is not a ring around it or has an edge along the pole | `ArgumentException` |
| `new GeoPolygon`: ring wider than 360 degrees that is not around a pole | `ArgumentException` |
| `new GeoPolygon`: ring open, clockwise or counterclockwise, repeated points | Accepted |
| `GeoPolygon.Contains`: NaN or infinity | AOORE |
| `GeoPolygon.Contains`: latitude outside ±90; longitude outside ±180 | `false`; wrapped |
| `new ZoneIndex`: collection null | `ArgumentNullException` |
| `new ZoneIndex`: a key or a polygon null | `ArgumentException` |
| `ZoneIndex`: empty polygon | Counts, but never matches |
| `ZoneIndex`: the same key several times | Allowed, for zones with several parts. `Find` returns it once |
| `ZoneIndex.Find` and `Contains`: coordinates | Like `GeoPolygon.Contains`; no match is an empty list |
| `ToGeoPolygon` and `GetHashes` for NTS polygons: polygon not valid | `ArgumentException` for `polygon` |
| `PolygonHasher`: empty polygon | Empty set |
| `Compress`: collection null | `ArgumentNullException` |
| `Compress`: null or empty items | Skipped |
| `Compress`: invalid item, also when the bad character is after `maxLevel` | `ArgumentException` |
| `Compress`: level outside 1 to 12, or `maxLevel < minLevel` | AOORE |
| Canceled token | `OperationCanceledException`; no partial result |

## Traps

1. `Contains` returns an empty set when the shape is smaller than a cell. Use `Intersects` when no point may be missed.
2. `Intersects` counts touching. A polygon equal to one cell returns 9 cells.
3. Argument order: this library, also `GeoPoint`, is (lat, lng). GeoJSON, WKT and NTS are (x = lng, y = lat). A swapped polygon
   throws only if a longitude lands outside ±90 in the latitude position; otherwise the cells are in the wrong place.
4. `GetPrecisionForRadius` returns the first precision whose larger cell side is at most half the radius (12 if there is none).
   The result changes with the radius and the latitude: 1,500 m gives 7 at latitude 0 and 6 at 52.5. Never call it per query
   against a stored fixed-length column. The number of cells varies a lot: about 20 to 1,300 for circles from 100 m to 100 km up
   to latitude 70, typically 130 to 180.
5. Cell count grows about 32 times per level. `PolygonHasher` has no limit: estimate `area / cell area` before you call it.
   `maxCandidateCells` counts the bounding grid, not the result. With the precision from `GetPrecisionForRadius`, `GetHashes` can
   throw next to a pole (latitude 90, radius 10 m). Use a coarser precision there.
6. `Compress` output has mixed lengths. Equality or `IN` against a fixed-length column misses rows. Test all prefixes.
7. `Compress` with `maxLevel` below the input length cuts hashes and can enlarge the area. `minLevel` stops merging at that
   level; it does not split shorter input.
8. `GetNeighbors` in the top or bottom row of cells: there is no step over the pole. North (or south) returns the cell itself,
   and diagonals repeat east and west. Use a set if you need distinct cells.
9. Date line, polygons: give coordinates within ±180. An edge that spans more than 180 degrees of longitude is read as crossing
    the date line. A rectangle from -100 to 100 therefore covers the Pacific side; add corners at longitude 0. An edge from exactly
    -180 to 180 goes around the world only if the ring is not valid otherwise. If both are valid, as in (0, -180), (0, 180), (60, 0),
    the constructor throws: add a point at longitude 0 on the edge for the line around the world, or use trap 11 for the pole.
10. Date line, polygons: `GeoPolygon` handles crossing polygons, also non-convex ones and ones with holes (recipe 4). NTS does
    not: `IsValid` and `Covers` of an NTS polygon can be wrong for the same shape, so use `ToGeoPolygon().Contains`. A polygon that
    only touches the date line does not get the touching cells on the other side. A polygon around the whole world cannot have a hole
    across the longitude where it starts and ends: use two polygons.
11. Poles: a ring around a pole needs no points on the pole: (-70, -120), (-70, 0), (-70, 120) contains the South Pole. The pole on the
    ring's own side of the equator is inside, never the larger rest of the Earth. Holes can cross the date line or go around the pole.
    The form with an edge along the pole also works: ..., (-70, 180), (-90, 180), (-90, -180), (-70, -180). You need it if the ring
    crosses the equator, but it cannot have a hole around the pole.
12. Polygon edges are straight in degrees (planar), not great circles. Circles are exact on the sphere.
13. One polygon per call. For several parts (GeoJSON or NTS `MultiPolygon`), call once per part and union the sets. The `GeoPolygon`
    constructor does the validity check, which costs time for many vertices: create it once and reuse it.
14. `BoundingBox` methods do not wrap at the date line. Borders are included, so a border point is in two boxes, but `Encode`
    gives it to one cell (the northern or eastern one).
15. `HashSet<string>` results have no useful order. Sort before you compare or store them.
16. `progress` gets strictly increasing values and ends with exactly one 1.0, or never reaches 1.0 if canceled. Calls may come
    from worker threads, while a lock is held: keep the handler short. `Progress<T>` without a synchronization context (console,
    server) can deliver the values out of order, or after `GetHashes` has returned.
17. Older versions: up to 3.0.0 `PolygonHasher` takes an NTS `Polygon` and its enum is nested, `PolygonHasher.GeohashInclusionCriteria`;
    `GeoPolygon` and `GeoPoint` do not exist, and `PolygonHasher.GetHashes` without a criteria means `Contains`. In 2.3.0
    `BoundingBox` is a class, and `RadiusHasher` and `IsValid` do not exist.

## Recipes

The `csharp` blocks form one program (.NET 8 or later, implicit usings). The `text` block after each is its real output.

### 1. Radius search on a fixed-length column

```csharp
using Geohash;

const int P = 6; // must equal the length of the stored column
var geohasher = new Geohasher();
var radiusHasher = new RadiusHasher();

// Taxis on Taveuni, Fiji. The date line crosses the island.
var taxis = new (int Id, double Lat, double Lng)[] { (1, -16.80, 179.97), (2, -16.81, -179.98), (3, -16.99, 179.90) };
ILookup<string, (int Id, double Lat, double Lng)> index = taxis.ToLookup(t => geohasher.Encode(t.Lat, t.Lng, P));

List<int> Nearby(double lat, double lng, double meters) =>
    radiusHasher.GetHashes(lat, lng, meters, P, GeohashInclusionCriteria.Intersects)
        .SelectMany(cell => index[cell])                                     // SQL: WHERE geohash6 IN (...)
        .Select(t => (t.Id, Meters: RadiusHasher.GetDistanceMeters(lat, lng, t.Lat, t.Lng)))
        .Where(t => t.Meters <= meters)
        .OrderBy(t => t.Meters).Select(t => t.Id).ToList();

Console.WriteLine(string.Join(",", Nearby(-16.80, 179.99, 5_000)));
```

```text
1,2
```

Choosing `P`: `GetPrecisionForRadius` for the most common radius and latitude is a start; go one shorter if the `IN` list is too
long for the database. Decide once. Changing `P` means recalculating the column.

### 2. Polygon with exact edge handling and compressed storage

```csharp
var zone = new GeoPolygon(new GeoPoint[]   // latitude, longitude
{
    new(52.49, 13.31), new(52.48, 13.43), new(52.53, 13.46), new(52.55, 13.33),
});
var polygonHasher = new PolygonHasher();
var compressor = new GeohashCompressor();

HashSet<string> touched = polygonHasher.GetHashes(zone, 7, GeohashInclusionCriteria.Intersects);
HashSet<string> inside = polygonHasher.GetHashes(zone, 7, GeohashInclusionCriteria.Contains);
HashSet<string> touchedC = compressor.Compress(touched).ToHashSet();
HashSet<string> insideC = compressor.Compress(inside).ToHashSet();
Console.WriteLine($"{touched.Count} -> {touchedC.Count}, {inside.Count} -> {insideC.Count}");

static bool Covers(HashSet<string> cells, string hash)
{
    for (int n = 1; n <= hash.Length; n++)
        if (cells.Contains(hash[..n])) return true;
    return false;
}

bool InZone(double lat, double lng)
{
    string hash = geohasher.Encode(lat, lng, 7);          // same length as the covering
    if (Covers(insideC, hash)) return true;
    return Covers(touchedC, hash) && zone.Contains(lat, lng);
}

Console.WriteLine($"{InZone(52.5163, 13.3777)} {InZone(52.60, 13.40)}");
```

```text
3997 -> 711, 3677 -> 732
True False
```

SQL for a table with one row per compressed cell: send the prefixes of the point's hash,
`WHERE cell IN ('u', 'u3', 'u33', 'u33d', 'u33db', 'u33db2', 'u33db2m')`.

### 3. Expand a compressed covering

```csharp
IEnumerable<string> Expand(string h, int length) =>
    h.Length >= length ? new[] { h } : geohasher.GetSubhashes(h).SelectMany(c => Expand(c, length));

Console.WriteLine(touched.SetEquals(touchedC.SelectMany(h => Expand(h, 7))));
```

```text
True
```

### 4. Polygon across the date line

Give every longitude within ±180. There is nothing else to do.

```csharp
var pacific = new GeoPolygon(new GeoPoint[]
{
    new(-19, 178), new(-19, -178), new(-16, -178), new(-18, -179.5), new(-15, 179),
});
HashSet<string> pacificCells = polygonHasher.GetHashes(pacific, 4, GeohashInclusionCriteria.Intersects);

Console.WriteLine($"{pacificCells.Count} {pacific.Contains(-18.5, -179)} {pacific.Contains(-16, -179.5)}");
```

```text
189 True False
```

### 5. Which zones contain this point

```csharp
var zoneIndex = new ZoneIndex<int>(new[]
{
    (1, zone), (2, pacific),
    (3, new GeoPolygon(new GeoPoint[] { new(52.50, 13.35), new(52.50, 13.40), new(52.53, 13.40), new(52.53, 13.35) })),
    (3, new GeoPolygon(new GeoPoint[] { new(48.80, 2.25), new(48.80, 2.42), new(48.91, 2.42), new(48.91, 2.25) })), // second part
});

string berlin = string.Join(",", zoneIndex.Find(52.5163, 13.3777)), paris = string.Join(",", zoneIndex.Find(48.8584, 2.2945));
Console.WriteLine($"{berlin} | {paris} | {zoneIndex.Contains(0, 0)}");
```

```text
1,3 | 3 | False
```

If the zones change, build a new index from the same `GeoPolygon` objects and replace the reference: that is cheap, creating the
polygons is not. Do not use cells from `PolygonHasher` for this task: they are for databases. If the zones do not fit in memory, use
recipe 2. For a single polygon call `GeoPolygon.Contains`; it is fast also with thousands of vertices.

# Part 2: changing this repository

## Layout

| Path | Content |
|---|---|
| `src/` | The library: `Geohasher`, `RadiusHasher`, `PolygonHasher`, `GeoPolygon`, `ZoneIndex`, `GeohashCompressor`, `BoundingBox`, `Precision`, enums |
| `src/PolygonPlane.cs` | Lays out the rings of a `GeoPolygon` with continuous longitudes; date line, poles, copies of holes |
| `src/PolygonTopology.cs` | Validity check for `GeoPolygon` and the exact orientation test |
| `src/Geohash.csproj` | Package metadata and version. Packs `README.md`, `icon.png` and the skill |
| `skills/geohash-dotnet/SKILL.md` | Short instructions for coding agents, shipped in the package. Tools look for this folder name |
| `adapter/` | Package `geohash-dotnet.NetTopologySuite`: the only place outside the tests that uses NTS. Own version and README |
| `tests/` | xUnit, `net9.0`. `TypicalUsageTests.cs` compares whole use cases with brute-force answers. NTS is the reference for `GeoPolygon`; older polygon tests go through the adapter |
| `playground/` | Blazor WebAssembly demo, `net10.0`, uses `src/` by project reference |
| `.github/workflows/playground.yml` | Deploys the playground on a push to `master` that touches `playground/` or `src/` |
| `azure-pipelines.yml` | Azure Pipelines: builds the solution and runs the tests on `master` and on pull requests |

## Commands

```
dotnet build src/Geohash.csproj -c Release
dotnet test tests/Geohash.Tests.csproj -c Release
dotnet test tests/Geohash.Tests.csproj --filter "FullyQualifiedName~PolygonHasher"
dotnet pack src/Geohash.csproj -c Release
dotnet pack adapter/Geohash.NetTopologySuite.csproj -c Release
dotnet run --project playground
```

Running the tests needs the .NET 9 runtime. The playground, and so the whole solution, needs the .NET 10 SDK.

## Invariants

- Grid: precision `p` has `5p` bits; longitude gets `(5p + 1) / 2`, latitude `5p / 2`. Cell borders are `index * step`, which is exact in
  `double`. Compute borders that way; do not add steps in a loop.
- Cells are half-open for `Encode` (south and west border included); the last row and column are clamped. A longitude already in
  [-180, 180) must not be changed by normalization, or points jump over a cell border (`GeographicMath`, regression tests).
- `Geohasher.EncodeFromGrid` takes unsigned, zero-based indexes and does not validate. `RadiusHasher` and `PolygonHasher` work with signed
  indexes around zero and add `halfLat` / `halfLng`.
- All public entry points validate before any work. Keep parameter names in exceptions.
- `RadiusHasher`: fast row scan for normal circles, general path for poles, radius 0 and very large circles. The fast scan
  only skips the exact test for cells well inside a row. Both paths must return the same set.
- `PolygonHasher`: `Contains` tests edges against the open cell, `Intersects` against the closed cell. A block without edges is all
  inside or all outside. Bounding grids of 32,768 cells or more run in parallel; result and progress rules must not depend on that.
- `GeoPolygon`, date line: `PolygonPlane` makes the longitudes continuous (182 instead of -178) and checks validity on that form. Nothing is
  cut. `PolygonHasher` scans grid columns past ±180 and wraps the column index only when it encodes. If the polygon stays within ±180,
  the grid ends there. `PolygonHasherDateLineTests` compares with the same shape at longitude 0.
- `GeoPolygon`, poles: a ring around a pole is repeated every 360 degrees until it covers -180 to 180, and closed at latitude ±100 (a hole:
  ±95), outside the grid. Other holes are repeated too. So `X`, `Y` and `RingStart` can have more rings and a larger range than the
  polygon; only the part inside `MinX`..`MaxX` and `MinY`..`MaxY` counts. A closing edge must never be inside that part, or `Contains` loses
  cells. `PolygonAroundPoleTests` compares with the form that has an edge along the pole.
- `GeoPolygon.Contains` goes over blocks of up to 16 edges. It may leave out a block only if the test of a single edge leaves out each edge
  in it. The values of a block include the vertex before its first one.
- `ZoneIndex` must return exactly the zones for which `GeoPolygon.Contains` is true, in input order. Its box test compares the same rounded
  longitudes (x, x - 360, x + 360), so it needs no margin. `ZoneIndexTests` compares with a loop, `GeoPolygonTests` with NTS.
- `PolygonTopology`: decide with the exact `Orientation`, never with a rounded area or distance. It must agree with NTS `IsValid`. It skips
  edge pairs only in a part of a ring that never turns back (`IsSimplePath`).
- Long loops check the cancellation token, also while filling an edge-free block.
- Progress is strictly increasing and sends 1.0 exactly once on every successful path, also for an empty polygon.
- Rented arrays go back to `ArrayPool` in `finally`.
- `GeohashCompressor` packs a hash into a `ulong`: 5 bits per character from the top, length in the low 4 bits. Numeric order equals ordinal
  string order; pruning and merging depend on it.
- Public classes stay stateless and thread-safe. Static tables are read-only after initialization.

## Known problems

- Holes that touch each other in a closed chain around a pole split the interior in two. `GeoPolygon` accepts them; the cells are right.
- The playground map comes from OpenFreeMap: no key, but also no uptime guarantee. Its dark style names a few icons that do not exist, which
  gives harmless console warnings. Without WebGL 2 the playground shows the cells without a map.

## Working rules

- `src/` must compile for `netstandard2.1`: no newer runtime APIs. Nullable is on and unsafe code is allowed.
- Do not weaken a test to make a change pass. Compare results with brute force or geometry, not with stored output of the new code.
- For a performance change, first show that the result sets are identical, then measure time and allocation before and after.
- Public API change: update the XML comments, this file, `SKILL.md`, `README.md`, the C# text generated in `playground/Pages/Home.razor`, and the version.
- `src/Geohash.csproj` stays without package references. Change its version together with the version of the adapter, and publish both.
- `README.md` is shown on nuget.org: use absolute URLs and no inline HTML.
- In both documents the `csharp` blocks must compile as one program and match their `text` blocks. Run them after an edit.
- `SKILL.md`: each `csharp` block is a program of its own, with the results in comments. Keep the file short. It is for what a model
  gets wrong or cannot know, not for a complete reference.

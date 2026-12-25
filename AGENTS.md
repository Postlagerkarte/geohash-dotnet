# AGENTS.md: geohash-dotnet

Instructions for coding agents. Part 1: writing code that uses the NuGet package. Part 2: changing this repository.
Human introduction: [README.md](https://github.com/postlagerkarte/geohash-dotnet/blob/master/README.md).
Describes version 3.0.0. If this file and `src/` disagree, `src/` is right.

# Part 1: using the package

- Package `geohash-dotnet`; namespace `Geohash`; assembly `Geohash.dll`; target `netstandard2.1` (no .NET Framework).
- Dependency: `NetTopologySuite` 2.6.0 (NTS). `PolygonHasher` takes its `Polygon`. No configuration, no I/O.
- All classes have a parameterless constructor and no instance state. Share one instance (DI: singleton) across threads.
- Units: degrees (`double`) for coordinates, meters for radius and distance. "Precision" = hash length, 1 to 12.
- Static methods: `RadiusHasher.GetDistanceMeters`, `GetPrecisionForRadius`, `GetCellSizeMeters`. All others are instance methods.
- Does not exist: async methods, a `MultiPolygon` overload, nearest-neighbor search, a decompress method, database integration.
- Alphabet: `0123456789bcdefghjkmnpqrstuvwxyz` (no a, i, l, o). Input may be uppercase; output is always lowercase.

## Decision table

| Task | Use |
|---|---|
| Index key for a point | `Geohasher.Encode(lat, lng, P)` with one constant `P` for the whole column |
| Points within a radius | `RadiusHasher.GetHashes(lat, lng, meters, P)`, query `IN`, then filter by `GetDistanceMeters` |
| Points in a polygon | `PolygonHasher.GetHashes(polygon, P, GeohashInclusionCriteria.Intersects)`, then `polygon.Covers(point)` for edge cells |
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
    public HashSet<string> GetHashes(double latitude, double longitude, double radiusMeters,   // precision chosen for you
        GeohashInclusionCriteria criteria = GeohashInclusionCriteria.Intersects,
        CancellationToken cancellationToken = default);
    public static double GetDistanceMeters(double lat1, double lng1, double lat2, double lng2);
    public static double GetDistanceMeters(string geohashA, string geohashB);                  // center to center
    public static int GetPrecisionForRadius(double radiusMeters, double latitude = 0);
    public static (double widthMeters, double heightMeters) GetCellSizeMeters(int precision, double latitude = 0);
}

public class PolygonHasher
{
    public HashSet<string> GetHashes(NetTopologySuite.Geometries.Polygon polygon, int geohashPrecision,
        GeohashInclusionCriteria geohashInclusionCriteria = GeohashInclusionCriteria.Contains,
        IProgress<double>? progress = null, CancellationToken cancellationToken = default);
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
| `PolygonHasher`: NTS `IsValid` false, or a coordinate not finite or outside ±90 / ±180 | `ArgumentException` |
| `PolygonHasher`: empty polygon | Empty set |
| `Compress`: collection null | `ArgumentNullException` |
| `Compress`: null or empty items | Skipped |
| `Compress`: invalid item, also when the bad character is after `maxLevel` | `ArgumentException` |
| `Compress`: level outside 1 to 12, or `maxLevel < minLevel` | AOORE |
| Canceled token | `OperationCanceledException`; no partial result |

## Traps

1. Defaults differ: `RadiusHasher` = `Intersects`, `PolygonHasher` = `Contains`. Always pass the criteria explicitly. `Contains`
   returns an empty set when the shape is smaller than a cell.
2. `Intersects` counts touching. A polygon equal to one cell returns 9 cells.
3. Argument order: this library is (lat, lng). NTS `Coordinate` and `Point` are (x = lng, y = lat). A swapped polygon throws
   only if a longitude lands outside ±90 in the latitude position; otherwise the cells are in the wrong place.
4. The `GetHashes` overload without precision uses `GetPrecisionForRadius(radius, latitude)`, so the hash length changes with
   the input. Never use it against a stored fixed-length column. 1,500 m gives length 7 at latitude 0 and 6 at 52.5.
5. `GetPrecisionForRadius` returns the first precision whose larger cell side is at most half the radius (12 if there is none).
   Its XML comment says this gives 15 to 60 cells. Do not rely on that: measured 189 cells for 150 m and 204 for 5 km in Berlin.
6. Cell count grows about 32 times per level. `PolygonHasher` has no limit: estimate `area / cell area` before you call it.
   `maxCandidateCells` counts the bounding grid, not the result. The overload without precision always uses the default limit,
   so it can throw next to a pole (latitude 90, radius 10 m). Pass a coarser precision there.
7. `Compress` output has mixed lengths. Equality or `IN` against a fixed-length column misses rows. Test all prefixes.
8. `Compress` with `maxLevel` below the input length cuts hashes and can enlarge the area. `minLevel` stops merging at that
   level; it does not split shorter input.
9. `GetNeighbors` in the top or bottom row of cells: there is no step over the pole. North (or south) returns the cell itself,
   and diagonals repeat east and west. Use a set if you need distinct cells.
10. Date line, polygons: give coordinates within ±180. An edge that spans more than 180 degrees of longitude is read as crossing
    the date line. A rectangle from -100 to 100 therefore covers the Pacific side; add corners at longitude 0.
11. Date line, polygons: `IsValid` is checked on the raw coordinates before the split, so some correct polygons that cross the
    date line (with holes, or not convex) throw "Polygon must be valid." Split them first (recipe 4). `polygon.Covers` on such an
    unsplit polygon is wrong too: test the point against the two parts. Circles have no such problem.
12. Polygon edges are straight in degrees (planar), not great circles. Circles are exact on the sphere.
13. Only `Polygon` is accepted. For a `MultiPolygon`, call once per part and union the sets. Holes are supported.
14. `BoundingBox` methods do not wrap at the date line. Borders are included, so a border point is in two boxes, but `Encode`
    gives it to one cell (the northern or eastern one).
15. `HashSet<string>` results have no useful order. Sort before you compare or store them.
16. `progress` gets strictly increasing values and ends with exactly one 1.0, or never reaches 1.0 if canceled. Calls may come
    from worker threads, while a lock is held: keep the handler short. `Progress<T>` without a synchronization context (console,
    server) can deliver the values out of order, or after `GetHashes` has returned.
17. Version 2.3.0 had the enum nested as `PolygonHasher.GeohashInclusionCriteria`. It is now `Geohash.GeohashInclusionCriteria`.
    `BoundingBox` changed from class to struct. `RadiusHasher` and `IsValid` do not exist in 2.3.0.
18. `GetHashes(lat, lng, meters, 0)` binds to precision 0 and throws. Name the argument if you mean a criterion.

## Recipes

The `csharp` blocks form one program (.NET 8 or later, implicit usings). The `text` block after each is its real output.

### 1. Radius search on a fixed-length column

```csharp
using Geohash;
using NetTopologySuite.Geometries;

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
var zone = new Polygon(new LinearRing(new[]   // first corner = last corner
{
    new Coordinate(13.31, 52.49), new Coordinate(13.43, 52.48), new Coordinate(13.46, 52.53),
    new Coordinate(13.33, 52.55), new Coordinate(13.31, 52.49),
}));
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
    return Covers(touchedC, hash) && zone.Covers(new Point(lng, lat));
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

### 4. Non-convex polygon across the date line

Build the ring with longitudes that continue past 180 (182, not -178), cut it at 180, and shift the eastern part.

```csharp
var wide = new Polygon(new LinearRing(new[]
{
    new Coordinate(178, -19), new Coordinate(182, -19), new Coordinate(182, -16),
    new Coordinate(180.5, -18), new Coordinate(179, -15), new Coordinate(178, -19),
}));

HashSet<string> HashAcrossDateLine(Polygon p, int precision, GeohashInclusionCriteria criteria)
{
    var result = new HashSet<string>();
    foreach (double shift in new[] { 0.0, -360.0 })
    {
        var half = p.Factory.ToGeometry(shift == 0 ? new Envelope(0, 180, -90, 90) : new Envelope(180, 360, -90, 90));
        Geometry part = p.Intersection(half);
        for (int i = 0; i < part.NumGeometries; i++)
        {
            if (part.GetGeometryN(i) is not Polygon piece) continue;
            var ring = (LinearRing r) => new LinearRing(
                r.Coordinates.Select(c => new Coordinate(c.X + shift, c.Y)).ToArray());
            var moved = new Polygon(ring((LinearRing)piece.ExteriorRing),
                piece.Holes.Select(ring).ToArray());
            result.UnionWith(polygonHasher.GetHashes(moved, precision, criteria));
        }
    }
    return result;
}

Console.WriteLine(HashAcrossDateLine(wide, 4, GeohashInclusionCriteria.Intersects).Count);

var raw = new Polygon(new LinearRing(wide.Coordinates
    .Select(c => new Coordinate(c.X > 180 ? c.X - 360 : c.X, c.Y)).ToArray()));
try { polygonHasher.GetHashes(raw, 4, GeohashInclusionCriteria.Intersects); }
catch (ArgumentException e) { Console.WriteLine(e.Message); }
```

```text
189
Polygon must be valid. (Parameter 'polygon')
```

# Part 2: changing this repository

## Layout

| Path | Content |
|---|---|
| `src/` | The library: `Geohasher`, `RadiusHasher`, `PolygonHasher`, `GeohashCompressor`, `BoundingBox`, `Precision`, enums |
| `src/Geohash.csproj` | Package metadata and version. Packs `README.md` and `icon.png` from the root |
| `tests/` | xUnit, `net9.0`. `TypicalUsageTests.cs` compares whole use cases with brute-force answers |
| `playground/` | Blazor WebAssembly demo, `net10.0`, uses `src/` by project reference |
| `.github/workflows/playground.yml` | Deploys the playground on a push to `master` that touches `playground/` or `src/` |
| `azure-pipelines.yml` | Not valid YAML (no `steps:`). Do not assume that CI runs the tests |

## Commands

```
dotnet build src/Geohash.csproj -c Release
dotnet test tests/Geohash.Tests.csproj -c Release
dotnet test tests/Geohash.Tests.csproj --filter "FullyQualifiedName~PolygonHasher"
dotnet pack src/Geohash.csproj -c Release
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
- Long loops check the cancellation token, also while filling an edge-free block.
- Progress is strictly increasing and sends 1.0 exactly once on every successful path, also for an empty polygon.
- Rented arrays go back to `ArrayPool` in `finally`.
- `GeohashCompressor` packs a hash into a `ulong`: 5 bits per character from the top, length in the low 4 bits. Numeric order equals ordinal
  string order; pruning and merging depend on it.
- Public classes stay stateless and thread-safe. Static tables are read-only after initialization.

## Known problems

- `PolygonHasher` checks `IsValid` before the date line split (trap 11).
- `PolygonHasher.SplitAntimeridian` has a `catch` that continues with the unsplit polygon and does not report the failure.
- The XML comment of `GetPrecisionForRadius` promises 15 to 60 cells (trap 5).
- `azure-pipelines.yml` has no `steps:` key. No CI runs the tests, so run them yourself.
- `docs/playground-heart.png` shows the enum name from 2.x.

## Working rules

- `src/` must compile for `netstandard2.1`: no newer runtime APIs. Nullable is on and unsafe code is allowed.
- Do not weaken a test to make a change pass. Compare results with brute force or geometry, not with stored output of the new code.
- For a performance change, first show that the result sets are identical, then measure time and allocation before and after.
- Public API change: update the XML comments, this file, `README.md`, the C# text generated in `playground/Pages/Home.razor`, and the version.
- `README.md` is shown on nuget.org: use absolute URLs and no inline HTML.
- In both documents the `csharp` blocks must compile as one program and match their `text` blocks. Run them after an edit.

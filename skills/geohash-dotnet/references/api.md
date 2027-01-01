# geohash-dotnet Guide and API Reference

Use `geohash-dotnet` 4.1.0 to find nearby places, check geofences, and query polygons in .NET. Install the package from NuGet:

```bash
dotnet add package geohash-dotnet
```

All coordinates use `(latitude, longitude)` in degrees, and distances use meters. Register `Geohasher`, `RadiusHasher`, `PolygonHasher`, and `GeohashCompressor` as singletons — they are stateless and thread-safe.

## Contents

**Guides**

1. [Nearby search](#guide-1-nearby-search)
2. [Geofencing and region lookup (`ZoneIndex`)](#guide-2-geofencing-and-region-lookup-zoneindex)
3. [Search database rows inside a polygon](#guide-3-search-database-rows-inside-a-polygon)
4. [Compress and query large coverings](#guide-4-compress-and-query-large-coverings)
5. [Work directly with geohashes and bounding boxes](#guide-5-work-directly-with-geohashes-and-bounding-boxes)
6. [Date line, poles, and polygon validity](#guide-6-date-line-poles-and-polygon-validity)

**Reference:** [Choosing a precision](#choosing-a-precision) · [API reference](#api-reference) · [Not included](#what-this-library-does-not-include) · [Upgrading](#upgrading-from-earlier-versions)

---

## Guide 1: Nearby search

A geohash maps a latitude and longitude to a short text code, such as `u33db2`. Each code names a rectangular cell on a world grid. Store that code in an indexed column to search nearby rows in any database.

### How nearby search works

1. **Store a geohash for each row.** Encode each place with `Geohasher.Encode` at one fixed precision, such as `6`. Index that column.
2. **Find candidate cells.** Call `RadiusHasher.GetHashes` with the center point, radius in meters, and the same precision. It returns every cell that touches the search circle.
3. **Filter by exact distance.** Read the rows in those cells, measure each distance with `RadiusHasher.GetDistanceMeters`, and keep only rows inside the radius.

### Example: Find cafes within 1 km

This program indexes four cafes at precision `6` and finds the cafes within 1,000 m.

```csharp
using Geohash;

const int precision = 6;
var geohasher = new Geohasher();
var radiusHasher = new RadiusHasher();

// 1. Encode each cafe at one fixed precision (save Geohash in an indexed column)
Cafe CreateCafe(string name, double lat, double lng) =>
    new(name, lat, lng, geohasher.Encode(lat, lng, precision));

var cafes = new[]
{
    CreateCafe("Corner Cafe", 52.5175, 13.3805), // u33db2
    CreateCafe("River Cafe",  52.5180, 13.3880), // u33db8
    CreateCafe("Park Cafe",   52.5180, 13.3960), // u33dbb
    CreateCafe("West Cafe",   52.5000, 13.3300), // u336xm
};

// 2. Find every cell that touches the 1,000 m search circle
double lat = 52.5163, lng = 13.3777, radiusMeters = 1_000;
HashSet<string> cells = radiusHasher.GetHashes(lat, lng, radiusMeters, precision);

// 3. Query the indexed column, then filter by exact distance
var candidates = cafes
    .Where(c => cells.Contains(c.Geohash)) // SQL: WHERE Geohash IN (...)
    .ToList();

var nearby = candidates
    .Select(c => (c.Name, Meters: RadiusHasher.GetDistanceMeters(lat, lng, c.Latitude, c.Longitude)))
    .Where(x => x.Meters <= radiusMeters)
    .OrderBy(x => x.Meters)
    .ToList();

Console.WriteLine($"Cells covering 1000 m: {cells.Count}");
Console.WriteLine($"Candidates from cells: {string.Join(", ", candidates.Select(c => c.Name))}");
foreach (var cafe in nearby)
    Console.WriteLine($"  {cafe.Name} ({cafe.Meters:0} m)");

record Cafe(string Name, double Latitude, double Longitude, string Geohash);
```

```text
Cells covering 1000 m: 13
Candidates from cells: Corner Cafe, River Cafe, Park Cafe
  Corner Cafe (232 m)
  River Cafe (722 m)
```

### What just happened

- **Cells skip far places.** `13` cells cover the 1,000 m circle. `West Cafe` (`u336xm`) is outside those cells, so the query skips it.
- **Outer cells extend past the circle.** Grid cells are rectangles. Cell `u33dbb` touches the circle edge, so `Park Cafe` (1,253 m away) enters the candidate list.
- **Distance filtering makes results exact.** `RadiusHasher.GetDistanceMeters` checks only the 3 candidates, drops `Park Cafe`, and sorts the matches nearest first.

In EF Core, replace `cafes` with `dbContext.Cafes`. In Dapper, query `SELECT * FROM Cafes WHERE Geohash IN @cells`. Use the same precision when you save rows and when you search — see [Choosing a precision](#choosing-a-precision) to pick a cell size for your search radius.

---

## Guide 2: Geofencing and region lookup (`ZoneIndex`)

`ZoneIndex<TKey>` checks which polygons or circles contain a point in memory, directly from coordinates, without geohashes or precision. Use it for delivery zones, geofences, or regional rules.

For a radius-based zone, use `new GeoCircle(new GeoPoint(lat, lng), radiusMeters)`. It stores a center and precomputed spherical
distance terms rather than polygon vertices. Circle-only `(key, GeoCircle)` arrays work directly; for mixed zones, use an explicit
`(TKey key, GeoShape shape)[]`. `GeoPolygon` and `GeoCircle` both derive from `GeoShape`.
Circle edges are not polygon edges: a circle uses the same mean spherical Earth as `RadiusHasher`, while polygon edges are straight
in latitude/longitude degrees. An approximating polygon may disagree near the circular boundary.

```csharp
using Geohash;

var zones = new ZoneIndex<string>(new (string key, GeoShape shape)[]
{
    ("nearby", new GeoCircle(new GeoPoint(52.52, 13.405), 1_000)),
    ("district", new GeoPolygon(new GeoPoint[]
    {
        new(52.50, 13.38), new(52.50, 13.43), new(52.54, 13.43), new(52.54, 13.38),
    })),
});
Console.WriteLine(string.Join(", ", zones.Find(52.52, 13.405)));
```

```text
nearby, district
```

### How `ZoneIndex` works

1. **Define each zone as a `GeoPolygon` or `GeoCircle`.** Pass polygon vertices or a circle center as `GeoPoint(latitude, longitude)` values. Add the same key more than once for a zone with several parts.
2. **Build one `ZoneIndex<TKey>`.** Pass your `(key, polygon)` pairs to the constructor. The index is immutable and thread-safe, so share one instance across requests.
3. **Query points with `Find` or `Contains`.** Call `Find(lat, lng)` to get every matching key in input order. Call `Contains(lat, lng)` when you only need `true` or `false`.

### Example: Check delivery zones

This program builds an index with overlapping and multi-part zones, then checks three locations.

```csharp
using Geohash;

// 1. Define polygons in (latitude, longitude) order
var standard = new GeoPolygon(new GeoPoint[]
{
    new(52.49, 13.31), new(52.49, 13.40), new(52.55, 13.40), new(52.55, 13.31),
});

var expressWest = new GeoPolygon(new GeoPoint[]
{
    new(52.50, 13.35), new(52.50, 13.39), new(52.53, 13.39), new(52.53, 13.35),
});

var expressEast = new GeoPolygon(new GeoPoint[]
{
    new(52.50, 13.37), new(52.50, 13.43), new(52.53, 13.43), new(52.53, 13.37),
});

// 2. Build the index ("express" has two parts with the same key)
var zones = new ZoneIndex<string>(new[]
{
    ("standard", standard),
    ("express",  expressWest),
    ("express",  expressEast),
});

// 3. Find matching zones or test membership
IReadOnlyList<string> gateMatches  = zones.Find(52.5163, 13.3777); // inside all three polygons
IReadOnlyList<string> plazaMatches = zones.Find(52.5219, 13.4132); // inside expressEast only
bool inAnyZoneAtGate    = zones.Contains(52.5163, 13.3777);
bool inAnyZoneAtPotsdam = zones.Contains(52.3906, 13.0645);

Console.WriteLine($"Brandenburg Gate: {string.Join(", ", gateMatches)}");
Console.WriteLine($"Alexanderplatz:   {string.Join(", ", plazaMatches)}");
Console.WriteLine($"Any zone at Gate:    {inAnyZoneAtGate}");
Console.WriteLine($"Any zone at Potsdam: {inAnyZoneAtPotsdam}");
```

```text
Brandenburg Gate: standard, express
Alexanderplatz:   express
Any zone at Gate:    True
Any zone at Potsdam: False
```

### What just happened

- **Overlapping zones keep input order.** Brandenburg Gate lies inside `standard` and `express`. `Find` returns both keys in the order you added them.
- **Multi-part zones return each key once.** Both `expressWest` and `expressEast` contain Brandenburg Gate, but `express` appears once. Alexanderplatz lies in `expressEast` alone and still matches `express`.
- **`Contains` stops at the first match.** Use `Contains` when you only need a yes-or-no check. It skips building a result list and allocates nothing.

When zones change, reuse existing `GeoPolygon` instances to build a new `ZoneIndex<TKey>` without validating them again. For a single polygon, call `polygon.Contains(lat, lng)` directly. To load zones from GeoJSON, see [docs/zones-from-geojson.md](https://github.com/postlagerkarte/geohash-dotnet/blob/master/docs/zones-from-geojson.md).

---

## Guide 3: Search database rows inside a polygon

Use `GeoPolygon` and `PolygonHasher` to find every database row inside a drawn area or district. This pattern uses the same indexed geohash column as nearby search.

### How polygon search works

1. **Store a geohash for each row.** Encode each place with `Geohasher.Encode` at one fixed precision, such as `6`. Index that column.
2. **Find candidate cells.** Build a `GeoPolygon` from the outer ring and any holes. Call `PolygonHasher.GetHashes` with `GeohashInclusionCriteria.Intersects` and the same precision.
3. **Filter with the polygon.** Read the rows in those cells. Keep only rows where `GeoPolygon.Contains` returns `true`.

### Example: Find stores inside a delivery area

This program indexes four stores at precision `6`. It finds the stores inside a delivery area that excludes a park.

```csharp
using Geohash;

const int precision = 6;
var geohasher = new Geohasher();
var polygonHasher = new PolygonHasher();

// 1. Encode each store at one fixed precision (save Geohash in an indexed column)
Store CreateStore(string name, double lat, double lng) =>
    new(name, lat, lng, geohasher.Encode(lat, lng, precision));

var stores = new[]
{
    CreateStore("North Store", 52.54, 13.37),  // u33dbh
    CreateStore("East Store",  52.54, 13.431), // u33dcs
    CreateStore("Park Kiosk",  52.52, 13.37),  // u33db0
    CreateStore("West Store",  52.52, 13.25),  // u336v8
};

// 2. Define a delivery area with an excluded park (hole) and find touching cells
var outer = new GeoPoint[]
{
    new(52.49, 13.31), new(52.49, 13.43), new(52.55, 13.43), new(52.55, 13.31),
};
var park = new GeoPoint[]
{
    new(52.51, 13.35), new(52.51, 13.39), new(52.53, 13.39), new(52.53, 13.35),
};
var deliveryArea = new GeoPolygon(outer, new[] { park });

HashSet<string> cells = polygonHasher.GetHashes(
    deliveryArea, precision, GeohashInclusionCriteria.Intersects);
HashSet<string> insideCells = polygonHasher.GetHashes(
    deliveryArea, precision, GeohashInclusionCriteria.Contains);

// 3. Query the indexed column, then filter with the exact polygon check
var candidates = stores
    .Where(s => cells.Contains(s.Geohash)) // SQL: WHERE Geohash IN (...)
    .ToList();

var matches = candidates
    .Where(s => deliveryArea.Contains(s.Latitude, s.Longitude))
    .ToList();

Console.WriteLine($"Cells (Intersects): {cells.Count}");
Console.WriteLine($"Cells (Contains):   {insideCells.Count}");
Console.WriteLine($"Candidates from cells: {string.Join(", ", candidates.Select(s => s.Name))}");
Console.WriteLine($"Matches inside area:   {string.Join(", ", matches.Select(s => s.Name))}");

record Store(string Name, double Latitude, double Longitude, string Geohash);
```

```text
Cells (Intersects): 140
Cells (Contains):   84
Candidates from cells: North Store, East Store
Matches inside area:   North Store
```

### What just happened

- **Cells skip outside places and holes.** `PolygonHasher.GetHashes` omits cells outside the polygon and inside the park. The query skips `West Store` (`u336v8`) and `Park Kiosk` (`u33db0`).
- **Border cells extend past the edge.** Cell `u33dcs` crosses the east border, so `East Store` enters `candidates`.
- **The exact check confirms each match.** `deliveryArea.Contains` checks only the 2 candidates, drops `East Store`, and keeps `North Store`.

### `Intersects` vs. `Contains`

- **`GeohashInclusionCriteria.Intersects`** returns every cell that touches or overlaps the polygon (`140` cells above). Use `Intersects` for search so every row inside the polygon enters the candidate list.
- **`GeohashInclusionCriteria.Contains`** returns only cells that lie completely inside the polygon (`84` cells above). Use `Contains` when you want cells that need no exact check, such as in [Guide 4](#guide-4-compress-and-query-large-coverings).

For a multi-part polygon, call `GetHashes` once per `GeoPolygon` part and merge the sets with `UnionWith`. Use the same precision when you save rows and when you search. See [Choosing a precision](#choosing-a-precision) to pick a cell size for your area.

---

## Guide 4: Compress and query large coverings

A high-precision covering can contain thousands of geohash cells. `GeohashCompressor.Compress` merges every complete group of 32 sibling cells into one parent prefix. The compressed set covers the same area with far fewer cells to store and index.

### How compression and prefix lookup work

1. **Compress the covering.** Pass the cells from `PolygonHasher` or `RadiusHasher` to `GeohashCompressor.Compress`. It removes duplicates and drops redundant child cells. It also merges every complete group of 32 sibling cells into their parent prefix.
2. **Check every prefix of a point.** Compressed cells have different lengths, so check every prefix of the point's hash (`hash[..1]` through `hash[..precision]`). Confirm a match with `zone.Contains` when the covering uses `Intersects`.
3. **Expand cells back to fixed length.** Call `Geohasher.GetSubhashes` recursively to split shorter cells into 32 children until every cell reaches the original precision.

### Example: Compress, query, and expand a covering

This program compresses a precision-7 covering of Berlin, checks two points, and expands the cells back to precision `7`.

```csharp
using Geohash;

const int precision = 7;
var geohasher = new Geohasher();
var polygonHasher = new PolygonHasher();
var compressor = new GeohashCompressor();

var zone = new GeoPolygon(new GeoPoint[]
{
    new(52.49, 13.31), new(52.48, 13.43), new(52.53, 13.46), new(52.55, 13.33),
});

// 1. Build a precision-7 covering and compress complete groups of 32 sibling cells
HashSet<string> cells = polygonHasher.GetHashes(
    zone, precision, GeohashInclusionCriteria.Intersects);
HashSet<string> compressed = compressor.Compress(cells).ToHashSet();

// 2. Check every prefix of a point's hash against the compressed set
static bool MatchesCompressed(HashSet<string> compressedCells, string hash)
{
    for (int len = 1; len <= hash.Length; len++)
        if (compressedCells.Contains(hash[..len]))
            return true;
    return false;
}

bool IsInZone(double lat, double lng)
{
    string hash = geohasher.Encode(lat, lng, precision);
    return MatchesCompressed(compressed, hash) && zone.Contains(lat, lng);
}

// 3. Expand compressed cells back to precision 7 with GetSubhashes
IEnumerable<string> Expand(string hash, int targetPrecision) =>
    hash.Length >= targetPrecision
        ? new[] { hash }
        : geohasher.GetSubhashes(hash).SelectMany(child => Expand(child, targetPrecision));

bool exactMatch = cells.SetEquals(compressed.SelectMany(h => Expand(h, precision)));

Console.WriteLine($"Cells: {cells.Count} -> {compressed.Count}");
Console.WriteLine($"Brandenburg Gate: {IsInZone(52.5163, 13.3777)}");
Console.WriteLine($"North of Berlin:  {IsInZone(52.60, 13.40)}");
Console.WriteLine($"Round-trip match: {exactMatch}");
```

```text
Cells: 3997 -> 711
Brandenburg Gate: True
North of Berlin:  False
Round-trip match: True
```

### What just happened

- **Merging shrinks the cell set.** `GeohashCompressor.Compress` reduces `3,997` precision-7 cells to `711` sorted cells. Each complete group of 32 sibling cells becomes one shorter parent prefix.
- **Prefix lookup matches any cell length.** Brandenburg Gate encodes to `u33db2m`, so `MatchesCompressed` checks `u`, `u3`, `u33`, `u33d`, `u33db`, `u33db2`, and `u33db2m`. When a prefix matches, `zone.Contains` confirms the point is inside the polygon.
- **Expansion restores the original cells.** `Expand` calls `Geohasher.GetSubhashes` until every cell has length `7`. The expanded cells match all `3,997` original cells.

In SQL, store one row per compressed cell in an indexed `Cell` column. Query a point by passing all of its prefixes in an `IN` clause:

```sql
SELECT ZoneId
FROM ZoneCells
WHERE Cell IN ('u', 'u3', 'u33', 'u33d', 'u33db', 'u33db2', 'u33db2m');
```

Pass `minLevel` to stop merging at a minimum length, or `maxLevel` to cap cell length.

---

## Guide 5: Work directly with geohashes and bounding boxes

Use `Geohasher` to encode coordinates, decode cell centers, and get a cell's `BoundingBox`. You can also move to parent, child, and neighbor cells, or validate text input.

### Example: Encode, inspect, and validate a cell

This program encodes a point in Berlin, inspects its cell and neighbors, and validates two strings.

```csharp
using Geohash;

var geohasher = new Geohasher();

// 1. Encode a point, decode the cell center, and check its bounding box
double lat = 52.5163, lng = 13.3777;
string hash = geohasher.Encode(lat, lng, precision: 6);
var (centerLat, centerLng) = geohasher.Decode(hash);
BoundingBox box = geohasher.GetBoundingBox(hash);

// 2. Move up to the parent cell or down to all 32 child cells
string parent = geohasher.GetParent(hash);
string[] children = geohasher.GetSubhashes(hash);

// 3. Get one neighbor or all 8 surrounding cells
string east = geohasher.GetNeighbor(hash, Direction.East);
Dictionary<Direction, string> neighbors = geohasher.GetNeighbors(hash);

// 4. Validate untrusted input (never throws)
bool validUpper = geohasher.IsValid("U33DB2"); // uppercase is valid
bool invalidChar = geohasher.IsValid("u33da2"); // 'a' is not in base-32

Console.WriteLine($"Hash: {hash}");
Console.WriteLine(FormattableString.Invariant(
    $"Center: ({centerLat:F4}, {centerLng:F4}) | Box contains point: {box.Contains(lat, lng)}"));
Console.WriteLine($"Parent: {parent} | Children: {children.Length} ({children[0]}..{children[^1]})");
Console.WriteLine($"East neighbor: {east} | All neighbors: {neighbors.Count}");
Console.WriteLine($"Valid 'U33DB2': {validUpper} | Valid 'u33da2': {invalidChar}");
```

```text
Hash: u33db2
Center: (52.5174, 13.3759) | Box contains point: True
Parent: u33db | Children: 32 (u33db20..u33db2z)
East neighbor: u33db8 | All neighbors: 8
Valid 'U33DB2': True | Valid 'u33da2': False
```

### How cells work

- **Base-32 alphabet.** Geohashes use `0123456789bcdefghjkmnpqrstuvwxyz` (no `a`, `i`, `l`, or `o`). All methods accept uppercase input and return lowercase output.
- **Cell borders.** `Encode` assigns a point on a border to one cell. `BoundingBox.Contains` includes all four borders, so adjacent boxes both return `true` on a shared edge.
- **Pole rows.** Top and bottom rows clamp north and south neighbors at the poles. In the top row, `Direction.North` returns the cell itself. In the bottom row, `Direction.South` returns the cell itself.

---

## Guide 6: Date line, poles, and polygon validity

`GeoPolygon` handles shapes across the 180° date line and around both poles. Pass normal `(latitude, longitude)` coordinates in degrees. Keep each ring as one piece, even when it crosses `±180°`.

### How `GeoPolygon` reads coordinates

1. **Cross the date line with normal longitudes.** Keep longitudes in `[-180, 180]`. An edge wider than `180°` crosses the date line along the shorter path.
2. **Add a point at longitude `0` for wide polygons.** A rectangle from `-100` to `100` spans `200°`, so its edges cross the date line. Add a point at longitude `0` on each wide edge to cover the Atlantic side instead.
3. **Circle a pole with no point on the pole.** Put every point on one side of the equator, such as `(-70, -120), (-70, 0), (-70, 120)`. That ring encloses the South Pole.
4. **Pass rings in either order.** `GeoPolygon` accepts open or closed rings, clockwise or counterclockwise. The constructor checks the shape once, so every `GeoPolygon` is valid.

### Example: Date line, Atlantic box, and South Pole

This program tests a date-line polygon, a wide Atlantic box, and a ring around the South Pole.

```csharp
using Geohash;

var polygonHasher = new PolygonHasher();

// 1. Polygon across the 180° date line (Fiji)
var pacific = new GeoPolygon(new GeoPoint[]
{
    new(-19, 178), new(-19, -178), new(-16, -178), new(-18, -179.5), new(-15, 179),
});
HashSet<string> pacificCells = polygonHasher.GetHashes(pacific, 4, GeohashInclusionCriteria.Intersects);

// 2. Wide box across the Atlantic (points at longitude 0 keep every edge <= 180°)
var atlantic = new GeoPolygon(new GeoPoint[]
{
    new(10, -100), new(10, 0), new(10, 100),
    new(40, 100),  new(40, 0), new(40, -100),
});

// 3. Ring around the South Pole (no point on the pole itself)
var southPole = new GeoPolygon(new GeoPoint[]
{
    new(-70, -120), new(-70, 0), new(-70, 120),
});

Console.WriteLine($"Pacific cells: {pacificCells.Count}");
Console.WriteLine($"Pacific inside: {pacific.Contains(-18.5, -179)} | Bay: {pacific.Contains(-16, -179.5)}");
Console.WriteLine($"Atlantic (25, 0): {atlantic.Contains(25, 0)} | Pacific (25, 180): {atlantic.Contains(25, 180)}");
Console.WriteLine($"South Pole: {southPole.Contains(-90, 0)} | Equator: {southPole.Contains(0, 0)}");
```

```text
Pacific cells: 189
Pacific inside: True | Bay: False
Atlantic (25, 0): True | Pacific (25, 180): False
South Pole: True | Equator: False
```

### What just happened

- **Date-line edges take the short path.** The edge from `178` to `-178` crosses `180°` as a `4°` step. `PolygonHasher` finds `189` cells, and `Contains` excludes the bay at `(-16, -179.5)`.
- **Longitude `0` keeps wide boxes on the Atlantic side.** In `atlantic`, each horizontal edge spans `100°`. So `(25, 0)` is inside and `(25, 180)` is outside.
- **Polar rings enclose the pole automatically.** The three points in `southPole` sit at latitude `-70` and enclose the South Pole at `(-90, 0)`. The equator stays outside.
- **Polygons use degrees; circles use a sphere.** `GeoPolygon` edges are straight lines in latitude and longitude degrees. `RadiusHasher` circles use exact distances on a sphere.

For full details on date-line unrolling and polar rings, read [Exact polygons across the date line and poles](https://github.com/postlagerkarte/geohash-dotnet/blob/master/docs/exact-polygons-dateline-poles.md). For all constructor rules and exceptions, see [`GeoPolygon` and `GeoPoint`](#geopolygon-and-geopoint).

---

## Choosing a precision

Each precision level adds 5 bits (`1` character) and splits each cell into 32 children. Cell height stays constant at every latitude. Cell width shrinks toward the poles by `cos(latitude)`.

| Precision | `Precision` constant | Equatorial width × height | Typical use |
|---:|---|---|---|
| `1` | `Precision.Size_km_5000x5000` | 5,004 × 5,004 km | Continental bucketing |
| `2` | `Precision.Size_km_1250x625` | 1,251 × 625 km | Large regions |
| `3` | `Precision.Size_km_156x156` | 156 × 156 km | States / provinces |
| `4` | `Precision.Size_km_39x20` | 39.1 × 19.5 km | Metro areas (20–100 km search) |
| `5` | `Precision.Size_km_5x5` | 4.89 × 4.89 km | City-wide search (5–20 km) |
| `6` | `Precision.Size_km_1x1` | 1.22 × 0.61 km | Neighborhoods (1–5 km search) |
| `7` | `Precision.Size_m_153x153` | 153 × 153 m | City blocks (100 m–1 km search) |
| `8` | `Precision.Size_m_38x19` | 38.2 × 19.1 m | Buildings / venues |
| `9` | `Precision.Size_m_5x5` | 4.77 × 4.77 m | Parking spots / precise pins |
| `10` | `Precision.Size_m_1x1` | 1.19 × 0.60 m | Sub-meter accuracy |
| `11` | `Precision.Size_mm_149x149` | 149 × 149 mm | Survey / robotics |
| `12` | `Precision.Size_mm_37x19` | 37 × 19 mm | Maximum precision |

Call `RadiusHasher.GetPrecisionForRadius(radiusMeters, latitude)` to pick a starting precision when you design your index. It returns the smallest precision whose larger cell side is at most half the radius (or `12` if none fits).

---

## API reference

Every public type in the `Geohash` namespace, with exact signatures, defaults, and exception contracts.
Note that `ArgumentOutOfRangeException` derives from `ArgumentException`.

### `Geohasher`

```cs
public sealed class Geohasher
{
    public const int MaxPrecision = 12;

    public string Encode(double latitude, double longitude, int precision = 6);
    public (double latitude, double longitude) Decode(string geohash);       // cell center
    public BoundingBox GetBoundingBox(string geohash);
    public string GetNeighbor(string geohash, Direction direction);
    public Dictionary<Direction, string> GetNeighbors(string geohash);       // always 8 entries
    public string GetParent(string geohash);                                 // length - 1
    public string[] GetSubhashes(string geohash);                            // 32 items, length + 1, ordinal order
    public bool IsValid(string? geohash);                                    // never throws
}
```

| Condition | Behavior / Exception |
|---|---|
| `geohash` is `null`, empty, longer than `12`, or has an invalid character | Throws `ArgumentException` (`null` is **not** `ArgumentNullException`) |
| `GetParent` on length `1`, or `GetSubhashes` on length `12` | Throws `ArgumentException` |
| `precision` outside `1`–`12`, or undefined `Direction` value | Throws `ArgumentOutOfRangeException` |
| `Encode`: `latitude` or `longitude` is `NaN` or infinity | Throws `ArgumentOutOfRangeException` |
| `Encode`: `latitude` outside `[-90, 90]` | Clamped to `±90` (no error) |
| `Encode`: `longitude` outside `[-180, 180)` | Wrapped into `[-180, 180)`; `180` is treated as `-180` (no error) |

### `RadiusHasher`

```cs
public class RadiusHasher
{
    public const double EarthRadiusMeters = 6_371_008.8;                     // mean sphere, not WGS84 ellipsoid

    public HashSet<string> GetHashes(
        double latitude,
        double longitude,
        double radiusMeters,
        int geohashPrecision,
        GeohashInclusionCriteria criteria = GeohashInclusionCriteria.Intersects,
        long maxCandidateCells = 10_000_000,
        CancellationToken cancellationToken = default);

    public static double GetDistanceMeters(double lat1, double lng1, double lat2, double lng2);
    public static double GetDistanceMeters(string geohashA, string geohashB); // center to center
    public static int GetPrecisionForRadius(double radiusMeters, double latitude = 0);
    public static (double widthMeters, double heightMeters) GetCellSizeMeters(int precision, double latitude = 0);
}
```

| Condition | Behavior / Exception |
|---|---|
| `latitude` outside `[-90, 90]` or not finite; `longitude` not finite | Throws `ArgumentOutOfRangeException` |
| `radiusMeters` negative or not finite | Throws `ArgumentOutOfRangeException` |
| `geohashPrecision` / `precision` outside `1`–`12`, undefined `criteria`, or `maxCandidateCells <= 0` | Throws `ArgumentOutOfRangeException` |
| `longitude` outside `[-180, 180)` | Wrapped; `180` is treated as `-180` (no error) |
| `geohashA` or `geohashB` is `null`, empty, `> 12`, or invalid | Throws `ArgumentException` |
| Bounding grid exceeds `maxCandidateCells` | Throws `ArgumentException` |
| `radiusMeters == 0` | `Contains`: empty set. `Intersects`: cell of the point (up to 4 cells if on a border) |
| `cancellationToken` canceled | Throws `OperationCanceledException` (no partial result) |

### `PolygonHasher`

```cs
public class PolygonHasher
{
    public HashSet<string> GetHashes(
        GeoPolygon polygon,
        int geohashPrecision,
        GeohashInclusionCriteria geohashInclusionCriteria,                   // required
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default,
        long maxCandidateCells = 10_000_000);
}
```

| Condition | Behavior / Exception |
|---|---|
| `polygon` is `null` | Throws `ArgumentNullException` |
| `geohashPrecision` outside `1`–`12`, undefined `geohashInclusionCriteria`, or `maxCandidateCells <= 0` | Throws `ArgumentOutOfRangeException` |
| Bounding grid exceeds `maxCandidateCells` | Throws `ArgumentException` |
| `polygon.IsEmpty` is `true` | Returns empty set (and reports `1.0` to `progress`) |
| `progress` | Reports strictly increasing values ending with one `1.0` on success (never `1.0` if canceled). May run on worker threads under a lock for grids of 32,768+ cells |
| `cancellationToken` canceled | Throws `OperationCanceledException` (no partial result) |

### `GeoPolygon` and `GeoPoint`

```cs
public readonly record struct GeoPoint(double Latitude, double Longitude);

public sealed class GeoPolygon : GeoShape                                    // immutable, always valid
{
    public static GeoPolygon Empty { get; }

    public GeoPolygon(
        IEnumerable<GeoPoint> exteriorRing,
        IEnumerable<IEnumerable<GeoPoint>>? holes = null);

    public IReadOnlyList<GeoPoint> ExteriorRing { get; }                     // closed: last point == first point
    public IReadOnlyList<IReadOnlyList<GeoPoint>> Holes { get; }             // each closed
    public bool IsEmpty { get; }

    public override bool Contains(double latitude, double longitude);        // exact, borders included, date-line & pole aware
}
```

| Condition | Behavior / Exception |
|---|---|
| `new GeoPolygon`: `exteriorRing` is `null` | Throws `ArgumentNullException` |
| `new GeoPolygon`: any hole is `null`, or holes provided for an empty exterior ring | Throws `ArgumentException` |
| `new GeoPolygon`: coordinate not finite or outside `[-90, 90]` / `[-180, 180]` | Throws `ArgumentException` |
| `new GeoPolygon`: invalid OGC topology (self-crossing/overlapping/touching rings; hole outside, nested, or splitting interior) | Throws `ArgumentException` |
| `new GeoPolygon`: ring around the Earth on both sides of the equator without an edge along a pole | Throws `ArgumentException` |
| `new GeoPolygon`: ambiguous single edge from `-180` to `180` (valid both around the world and around a pole) | Throws `ArgumentException` |
| `new GeoPolygon`: hole around a pole when the exterior ring is not a pole ring or has an edge along the pole | Throws `ArgumentException` |
| `new GeoPolygon`: ring wider than `360°` that does not enclose a pole | Throws `ArgumentException` |
| `new GeoPolygon`: open ring, clockwise or counterclockwise winding, repeated consecutive points, or pole ring on one side of the equator | Accepted |
| `GeoPolygon.Contains`: `latitude` or `longitude` is `NaN` or infinity | Throws `ArgumentOutOfRangeException` |
| `GeoPolygon.Contains`: `latitude` outside `[-90, 90]` | Returns `false` |
| `GeoPolygon.Contains`: `longitude` outside `[-180, 180)` | Wrapped |

### `GeoShape` and `GeoCircle`

```cs
public abstract class GeoShape                                              // only library-defined shapes
{
    public abstract bool Contains(double latitude, double longitude);
}

public sealed class GeoCircle : GeoShape                                    // immutable, thread-safe
{
    public GeoCircle(GeoPoint center, double radiusMeters);
    public GeoPoint Center { get; }                                         // longitude normalized to [-180, 180)
    public double RadiusMeters { get; }
    public override bool Contains(double latitude, double longitude);
}
```

`GeoPolygon` also derives from `GeoShape`; its containment behavior is unchanged.
Circle containment compares the haversine term to a precomputed squared sine threshold, without a square root or inverse sine
per query. This is a spherical test, not an ellipsoidal one. Boundaries are included subject to floating-point rounding; results
within rounding distance of the boundary can differ from `RadiusHasher.GetDistanceMeters(...) <= radiusMeters`.

| Condition | Behavior / Exception |
|---|---|
| `center`: latitude outside `[-90, 90]`, or either coordinate not finite | Throws `ArgumentOutOfRangeException` (`center`) |
| `radiusMeters` negative or not finite | Throws `ArgumentOutOfRangeException` (`radiusMeters`) |
| Center longitude outside `[-180, 180)` | Wrapped |
| Radius zero | Matches only the center, including equivalent longitudes; at a pole, any longitude matches |
| Radius at least `Math.PI * RadiusHasher.EarthRadiusMeters` | Contains every valid geographic point |
| `Contains`: coordinates not finite | Throws `ArgumentOutOfRangeException` (`latitude` / `longitude`) |
| `Contains`: latitude outside `[-90, 90]` | Returns `false` |
| `Contains`: longitude outside `[-180, 180)` | Wrapped |

### `ZoneIndex<TKey>`

```cs
public sealed class ZoneIndex<TKey> where TKey : notnull                     // immutable, in memory
{
    public ZoneIndex(IEnumerable<(TKey key, GeoPolygon polygon)> zones);
    public ZoneIndex(IEnumerable<(TKey key, GeoCircle circle)> zones);
    public ZoneIndex(IEnumerable<(TKey key, GeoShape shape)> zones);         // mixed circles and polygons

    public int Count { get; }                                                // total shapes, not distinct keys
    public IReadOnlyList<TKey> Find(double latitude, double longitude);      // exact; input order; deduplicated keys
    public bool Contains(double latitude, double longitude);                 // faster than Find when you only need a bool
}
```

| Condition | Behavior / Exception |
|---|---|
| `new ZoneIndex`: `zones` is `null` | Throws `ArgumentNullException` |
| `new ZoneIndex`: any `key` or shape is `null` | Throws `ArgumentException` |
| Empty polygon in `zones` | Included in `Count`, never matches |
| Duplicate `key` (multi-part zones) | Allowed; `Find` returns the key once, at the position of the first matching part |
| `Find` / `Contains`: coordinates | Same rules as `GeoPolygon.Contains` (`NaN`/infinity throws `ArgumentOutOfRangeException`; lat outside `±90` returns empty/`false`; lng wrapped) |

The index returns the same matches as calling each shape's `Contains`. Circle bounding boxes are rounded outward to avoid
losing hits at spherical extrema, including the date line and poles. The overloads mean a literal `null` constructor argument
needs an explicit collection type to select an overload.

### `GeohashCompressor`

```cs
public class GeohashCompressor
{
    public List<string> Compress(
        IEnumerable<string?> geohashes,
        int minLevel = 1,
        int maxLevel = 12);                                                  // sorted ordinally
}
```

| Condition | Behavior / Exception |
|---|---|
| `geohashes` is `null` | Throws `ArgumentNullException` |
| `null` or empty string items | Skipped |
| Invalid geohash item (even if the bad character appears after `maxLevel`) | Throws `ArgumentException` |
| `minLevel` or `maxLevel` outside `1`–`12`, or `maxLevel < minLevel` | Throws `ArgumentOutOfRangeException` |

### `BoundingBox`, enums, and `Precision`

```cs
public readonly record struct BoundingBox(double MinLat, double MinLng, double MaxLat, double MaxLng)
{
    public double CenterLat { get; }
    public double CenterLng { get; }
    public double Height { get; }                                            // degrees
    public double Width { get; }                                             // degrees

    public bool Contains(double latitude, double longitude);                 // borders included; no date-line wrap
    public bool Intersects(in BoundingBox other);                            // touching counts; no date-line wrap
}

public enum GeohashInclusionCriteria
{
    Contains,
    Intersects
}

public enum Direction
{
    North = 0,
    NorthEast = 1,
    East = 2,
    SouthEast = 3,
    South = 4,
    SouthWest = 5,
    West = 6,
    NorthWest = 7
}
```

`Precision` exposes 12 `public const int` fields (`Size_km_5000x5000 = 1` through `Size_mm_37x19 = 12`) — see [Choosing a precision](#choosing-a-precision).

---

## What this library does not include

- Async methods (`GetHashesAsync` was removed in v4; use `CancellationToken` on the synchronous methods)
- A `MultiPolygon` type (pass each part separately — `ZoneIndex` deduplicates shared keys, and `PolygonHasher` results can be unioned)
- WKT or GeoJSON parsers (see [docs/zones-from-geojson.md](https://github.com/postlagerkarte/geohash-dotnet/blob/master/docs/zones-from-geojson.md) for a 15-line `System.Text.Json` helper)
- k-nearest-neighbor search
- A decompress method (see `Expand` in [Guide 4](#guide-4-compress-and-query-large-coverings))
- Database or ORM integrations
- .NET Framework support (requires .NET Core 3.0+ / .NET 5+ via `netstandard2.1` or `net8.0`)

---

## Upgrading from earlier versions

- **From 3.0.0:** NetTopologySuite is no longer a dependency — polygons use `GeoPolygon` instead of NTS `Polygon`, `GeohashInclusionCriteria` is now top-level (not nested in `PolygonHasher`), `PolygonHasher.GetHashes` requires the criteria argument, and `RadiusHasher.GetHashes` requires a precision.
- **From 2.3.0:** `BoundingBox` is now an immutable `readonly record struct` instead of a class; `RadiusHasher`, `ZoneIndex<TKey>`, and `Geohasher.IsValid` were added.
- **From 1.0.4:** Version 1 read polygon coordinates as `(X = latitude, Y = longitude)` (swapped relative to v2–v3 NTS polygons), had `GetHashesAsync`, and returned `double[]` / `Tuple` instead of `BoundingBox` / value tuples.

See the complete migration checklist in [docs/upgrading-to-4.md](https://github.com/postlagerkarte/geohash-dotnet/blob/master/docs/upgrading-to-4.md).

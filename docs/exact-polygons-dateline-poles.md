# Exact point-in-polygon across the date line and poles in C#

*I maintain [geohash-dotnet](https://github.com/postlagerkarte/geohash-dotnet), the library described below.*

Most polygon code in .NET works fine in London or Berlin and silently breaks in Fiji. The moment a ring crosses longitude ±180°,
planar geometry sees an edge jump from `178` to `-178` and treats it as a 356° line across the entire planet. A polygon around
the South Pole has the same problem from a different angle: in raw `(latitude, longitude)` coordinates it never closes.

This post walks through four small, concrete pieces of `geohash-dotnet` that solve both problems without cutting polygons along
±180°, without epsilon tolerances, and with fast in-memory lookups:

1. **Continuous-longitude unrolling and polar caps** (`PolygonPlane`)
2. **Exact orientation with zero-allocation fallback** (`PolygonTopology`)
3. **Immutable flat-array BVH for sub-microsecond geofencing** (`ZoneIndex`)
4. **Honest trade-offs**—when not to use this model

You can try the date-line and Arctic cases in the interactive playground:
[Fiji across the date line](https://postlagerkarte.github.io/geohash-dotnet/#p/fiji) and the
[Arctic date line](https://postlagerkarte.github.io/geohash-dotnet/) radius demo.

## 1. Why antimeridian polygons break naive code (and NetTopologySuite)

Take a small non-convex polygon straddling ±180° (adapted from `NonConvexPolygon_IsAccepted` in
[`tests/PolygonHasherDateLineTests.cs`](https://github.com/postlagerkarte/geohash-dotnet/blob/master/tests/PolygonHasherDateLineTests.cs)):

```csharp
using Geohash;
using NetTopologySuite.Geometries;

// A 4-degree-wide shape around longitude 180, latitude -17.
// Note argument order: GeoPolygon takes (lat, lng); NetTopologySuite takes (lng, lat).
var corners = new (double Lat, double Lng)[]
{
    (-19, 178), (-19, -178), (-16, -178), (-18, -179.5), (-15, 179),
};

var ntsRing = new LinearRing(corners.Append(corners[0])
    .Select(p => new Coordinate(p.Lng, p.Lat)).ToArray());
var ntsPolygon = new Polygon(ntsRing);

var geoPolygon = new GeoPolygon(corners.Select(p => new GeoPoint(p.Lat, p.Lng)));

Console.WriteLine($"NTS IsValid: {ntsPolygon.IsValid}");
Console.WriteLine($"GeoPolygon contains (-17, 180): {geoPolygon.Contains(-17, 180)}");
Console.WriteLine($"GeoPolygon contains (-17, 0):   {geoPolygon.Contains(-17, 0)}");
```

NetTopologySuite is a 2D planar library. It connects `(178, -19)` to `(-178, -19)` by going west across Europe and the Atlantic.
When the next edges cross back over the date line, the raw coordinates look self-intersecting, so `ntsPolygon.IsValid` returns
`false`.

The usual workaround is to split the polygon at ±180° into two pieces (east and west of the antimeridian), run your checks on
each half, and glue the results back together. That works for simple cases, but it duplicates geometry, invents synthetic edges
at ±180°, complicates hole handling, and still leaves polar rings broken.

## 2. Unrolling without cutting (`PolygonPlane`)

[`src/PolygonPlane.cs`](https://github.com/postlagerkarte/geohash-dotnet/blob/master/src/PolygonPlane.cs) takes a simpler route:
never cut the polygon. Instead, keep longitudes continuous along each ring so `X` is allowed to leave `[-180, 180]`—for example,
`182` instead of `-178`.

As `Unroll` walks consecutive vertices, any jump larger than 180° shifts the running turn counter:

```csharp
double longitude = ring[i].Longitude, diff = longitude - previous;
previous = longitude;
if (diff > 180.0 || diff < -180.0)
{
    bool isFullTurn = Math.Abs(diff) >= 360.0;
    hasFullTurn |= isFullTurn;
    if (fullTurnIsStep || !isFullTurn) turn -= Math.Sign(diff);
}
double x = longitude + 360.0 * turn;
```

Once a ring is unrolled, its edges sit in one contiguous band of `X`, and every standard planar algorithm—validity checking,
point-in-polygon, geohash cell coverage—works unchanged. The user-facing `GeoPolygon.ExteriorRing` keeps the original `[-180, 180]`
coordinates; `X` and `Y` are strictly internal.

### Ambiguous edges throw instead of guessing

Unrolling has one genuinely ambiguous case: a single edge from longitude `-180` to `180` (`Math.Abs(diff) >= 360.0`). It could
mean a zero-length step across the date line (leaving the ring wrapped around a pole), or it could mean a line going all the way
around the world (like the southern edge of a world band).

`IsAroundPole` tests both interpretations against the topology checker. Usually only one produces a valid ring. If *both* are
valid, the two shapes describe completely different areas of the Earth, so the constructor refuses to guess and throws an
`ArgumentException` telling you how to disambiguate:

> A ring has one edge between longitude -180 and 180, and it is not clear if that edge goes around the Earth. If it does, add a
> point at longitude 0 on it. If the ring goes around a pole instead, add points at longitude -180 and 180 on the latitude of the
> pole.

Similarly, if a ring wraps around the Earth while crossing the equator, the library cannot tell whether you meant the north pole
or the south pole and throws with the same kind of hint.

### Closing polar rings outside the grid

A coastline like Antarctica goes around the Earth once: in continuous longitudes it starts at `x` and ends at `x + 360`. It does
not close in the plane.

`CreateAroundPole` handles this with three steps:

1. `StartAtPole` rotates the ring so it starts at the vertex closest to the pole, going east. Nothing in the ring lies between
   that vertex and the pole.
2. It repeats copies of the ring every 360° until the chain spans at least `[-180, 180]` (and wider if holes stick out past
   ±180°). Non-polar holes are repeated in the same way.
3. It closes the exterior ring along latitude `±100.0` (`ExteriorCap = 100.0`), and any polar hole along `±95.0` (`HoleCap = 95.0`).

Because valid points and geohash cells only live inside `[-90, 90]`, those synthetic closing edges sit strictly outside the
query domain. They never appear as false borders in `Contains`, and they never lose edge cells in `PolygonHasher`.

## 3. Exact orientation without epsilon guesses (`PolygonTopology`)

Every geometric predicate in polygon validation—crossing edges, collinear overlaps, spikes, ray casting—reduces to one
question: is point `c` to the left of, to the right of, or exactly on the directed line `a → b`?

In IEEE 754 `double`, the naive cross-product `(ax - cx) * (by - cy) - (ay - cy) * (bx - cx)` suffers from catastrophic
cancellation on nearly collinear vertices. Adding a fixed epsilon like `1e-12` just trades one bug for another: thin triangles
get rejected as zero-area, and near-misses get merged into false touches.

[`src/PolygonTopology.cs`](https://github.com/postlagerkarte/geohash-dotnet/blob/master/src/PolygonTopology.cs) uses Shewchuk's
adaptive-precision filter instead:

```csharp
internal static int Orientation(double ax, double ay, double bx, double by, double cx, double cy)
{
    double left = (ax - cx) * (by - cy);
    double right = (ay - cy) * (bx - cx);
    double det = left - right;
    // Error bound of Shewchuk, "Adaptive Precision Floating-Point Arithmetic", ccwerrboundA.
    if (Math.Abs(det) > 3.3306690738754716e-16 * (Math.Abs(left) + Math.Abs(right)))
        return det > 0.0 ? 1 : -1;
    return OrientationExact(ax, ay, bx, by, cx, cy);
}
```

Almost every call returns on the fast path. Only when `|det|` falls inside the rigorous error bound does it drop into
`OrientationExact`, which computes the six cross-term products (`ax*by`, `-ay*bx`, `bx*cy`, `-by*cx`, `cx*ay`, `-cy*ax`) into a
`stackalloc double[12]` non-overlapping expansion:

- Zero heap allocations.
- Each product uses Dekker splitting (`Splitter = 134217729.0`, i.e. `2^27 + 1`) to recover the exact rounding error.
- Terms are accumulated with Knuth's error-free two-sum.
- The sign of the highest non-zero component is the exact geometric answer (except for underflow).

That handles the thin-triangle cases in `GeoPolygonTests.VeryThinTriangles_AreDecidedExactly`, where the rounded area is `0`
but the vertices are not actually collinear.

### Pruning and OGC interior connectivity

To keep validation fast on larger rings, `PolygonTopology` builds a binary tree over edges in ring order (`LeafSize = 16`). Each
node stores a bounding box and a direction bitmask (`West`, `East`, `SameX`, `South`, `North`, `SameY`, `NotOnePath`).

- **Monotone-path pruning (`IsSimplePath`):** A contiguous run of edges within a single ring that never turns back (for example,
  always heading east, or confined to one quadrant) cannot intersect itself. `SelfJoin` skips all internal edge pairs under such
  a node, and `Join` skips adjacent nodes whose combined directions remain simple.
- **Disconnected interiors via union-find:** Under OGC polygon rules, holes may touch the exterior ring or each other at single
  points, but they must not form a cycle that splits the interior into two separate pieces. `FindHoleError` models rings and shared
  touch points as a bipartite graph using union-find with path compression. If adding a touch connects two nodes that are already
  in the same component, it rejects the polygon immediately (`"a hole touches other rings so that the interior is not connected."`).
  It then casts an even-odd ray from two vertices of each hole (since no single ring can touch both) to confirm every hole lies
  inside the exterior ring and outside all other holes.

## 4. From valid polygons to sub-microsecond geofencing (`ZoneIndex`)

If your zones fit in memory and you only need to know which polygons contain a point, you do not need geohashes or a precision
choice at all. [`ZoneIndex<TKey>`](https://github.com/postlagerkarte/geohash-dotnet/blob/master/src/ZoneIndex.cs) wraps any
number of `GeoPolygon` instances into an immutable, thread-safe bounding-volume hierarchy (`ZoneTree`).

A few implementation details keep lookups small and fast:

- **Flat DFS-preorder array:** Each node is a `struct` holding `MinX`, `MinY`, `MaxX`, `MaxY`, a `Zone` index (`-1` for internal
  groups), and a skip pointer `End` pointing to the first node outside that subtree.
- **Median split on the longer axis:** Built recursively by sorting bounding-box centers along whichever axis is wider and
  splitting at the median (`LeafSize = 4`), so tree depth stays bounded even if every box is identical.
- **Single-loop traversal:** `FindNext` is a flat `while (i < nodes.Length)` loop—no recursion, no heap pointers. On a box hit it
  advances `i++`; on a miss it jumps straight to `i = node.End`.
- **Zero-margin box test:** Because `ZoneTree` checks `longitude`, `longitude - 360.0`, and `longitude + 360.0` against the exact
  same unrolled `MinX`/`MaxX` values used by `GeoPolygon.Contains`, it needs no floating-point epsilon margin.
- **`ArrayPool` hit buffer:** `Find` rents a `long[]` buffer (starting at 64 entries) from `ArrayPool<long>.Shared` and returns it
  in `finally`. For multi-polygon zones that share a key, it packs the first-part index into the upper 32 bits, sorts to
  deduplicate, and restores input order.

On the polygon side, `GeoPolygon.Contains` groups consecutive edges into `EdgeBlock` chunks of `BlockSize = 16` and skips a block
only when every edge inside it would be skipped by the single-edge test.

In the [benchmarks](https://github.com/postlagerkarte/geohash-dotnet/tree/master/benchmarks) (.NET 9, 10,000 zones of 30 to 300
corners across Europe):

- Building the `ZoneIndex`: **9.2 ms**
- One lookup: **0.76 µs**
- Looping over every polygon: **105 µs**

## 5. Honest trade-offs

This design optimizes for simplicity, zero dependencies, and exact planar arithmetic in `(latitude, longitude)`. It is not the
right tool for everything:

- **Planar edges, not great circles.** Straight segments in `(latitude, longitude)` degrees follow rhumb-like curves on a map,
  not shortest paths on a sphere. For maritime corridors or transoceanic aviation zones, use a spherical library such as S2.
- **Spherical distances, not WGS84.** `RadiusHasher.GetDistanceMeters` uses a sphere, not an ellipsoid. Good enough for "within
  1 km", not for land surveying.
- **Static index.** `ZoneIndex` is immutable. If a zone changes, you rebuild the index from the polygons. For high-churn dynamic
  geometries or spatial joins in SQL, use PostGIS or SQL Server `geography`.
- **Known edge case with touching polar holes.** Holes that touch each other in a closed chain around a pole split the interior
  in two; `GeoPolygon` accepts them (the computed cells are still correct).
- **No k-NN, WKT, or .NET Framework.** If you need those, look elsewhere.

For API details, exceptions, and more examples, see the
[`geohash-dotnet` README](https://github.com/postlagerkarte/geohash-dotnet/blob/master/README.md) and the
[API reference](https://github.com/postlagerkarte/geohash-dotnet/blob/master/skills/geohash-dotnet/references/api.md).

# AGENTS.md: changing geohash-dotnet

This file is for changing this repository. If you only use the NuGet package, read
[skills/geohash-dotnet/references/api.md](skills/geohash-dotnet/references/api.md) instead.
That file also describes the public behavior that a change must keep: signatures, exceptions, date line, poles.
If a document and `src/` disagree, `src/` is right.

## Layout

| Path | Content |
|---|---|
| `src/` | The library: `Geohasher`, `RadiusHasher`, `PolygonHasher`, `GeoShape`, `GeoPolygon`, `GeoCircle`, `ZoneIndex`, `GeohashCompressor`, `BoundingBox`, `Precision`, enums |
| `src/PolygonPlane.cs` | Lays out the rings of a `GeoPolygon` with continuous longitudes; date line, poles, copies of holes |
| `src/PolygonTopology.cs` | Validity check for `GeoPolygon` and the exact orientation test |
| `src/Geohash.csproj` | Package metadata and version. Packs `README.md`, `icon.png`, `SKILL.md`, `references/api.md` and `scripts/check-search.cs`; a new skill file needs its own line there |
| `skills/geohash-dotnet/SKILL.md` | Short instructions for coding agents, shipped in the package. Tools look for this folder name |
| `skills/geohash-dotnet/references/api.md` | Human-first guide and complete API reference for users of the package: walkthroughs, pitfalls, signatures, and exceptions. Shipped next to `SKILL.md` |
| `skills/geohash-dotnet/scripts/check-search.cs` | Compares any nearby search or zone check with a scan over all places. Must stay one file without a package, and compile with C# 12 on .NET 8 without implicit usings. Not part of the build: run it after an edit, also with a correct and a wrong implementation |
| `docs/` | Images for the README, articles (`nearby-search-misses-results.md`, `exact-polygons-dateline-poles.md`), `zones-from-geojson.md` (GeoJSON recipe linked from the README), and `upgrading-to-4.md`: what changed for users of each older version. Not in the package |
| `tests/` | xUnit, `net8.0;net9.0` (482 tests on each target). `TypicalUsageTests.cs` compares whole use cases with brute-force answers. NTS is the reference for `GeoPolygon`; older polygon tests convert NTS polygons with `NetTopologySuiteTestExtensions` |
| `benchmarks/` | BenchmarkDotNet v0.14.0 suite (`net9.0`, `[MemoryDiagnoser]`) comparing `ZoneIndex` with NetTopologySuite `STRtree` + `PreparedGeometry` and naive loops, plus primitives and coverings |
| `site/` | Static page for GitHub Pages: one HTML file, no build. The package page of 4.0.0 links to its root and to `llms.txt`, so both addresses must keep working |
| `.github/workflows/ci.yml` | GitHub Actions CI: builds, runs tests (`net8.0` and `net9.0`), and packs the NuGet package on pushes and pull requests |
| `.github/workflows/pages.yml` | Deploys `site/` and publishes `llms.txt` (`SKILL.md`) / `llms-full.txt` (`api.md`) on a push to `master` that touches `site/` or `skills/` |
| `azure-pipelines.yml` | Azure Pipelines: builds the solution and runs the tests on `master` and on pull requests |
| `SECURITY.md` | Security and vulnerability reporting policy |
| `context7.json` | Context7 documentation indexing configuration |

## Commands

```
dotnet build src/Geohash.csproj -c Release
dotnet test tests/Geohash.Tests.csproj -c Release
dotnet test tests/Geohash.Tests.csproj --filter "FullyQualifiedName~PolygonHasher"
dotnet pack src/Geohash.csproj -c Release
dotnet run -c Release --project benchmarks -- --filter "*" --job short
```

Running the tests on all target frameworks needs the .NET 8 and .NET 9 runtimes (or pass `-f net8.0` / `-f net9.0`). The solution builds with the .NET 9 SDK.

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
  inside or all outside. Bounding grids exceeding `maxCandidateCells` (default `10_000_000`) throw `ArgumentException` before work or
  progress reporting; `maxCandidateCells <= 0` throws `ArgumentOutOfRangeException`. Bounding grids of 32,768 cells or more run in
  parallel; result and progress rules must not depend on that.
- `GeoPolygon`, date line: `PolygonPlane` makes the longitudes continuous (182 instead of -178) and checks validity on that form. Nothing is
  cut. `PolygonHasher` scans grid columns past ±180 and wraps the column index only when it encodes. If the polygon stays within ±180,
  the grid ends there. `PolygonHasherDateLineTests` compares with the same shape at longitude 0.
- `GeoPolygon`, poles: a ring around a pole is repeated every 360 degrees until it covers -180 to 180, and closed at latitude ±100 (a hole:
  ±95), outside the grid. Other holes are repeated too. So `X`, `Y` and `RingStart` can have more rings and a larger range than the
  polygon; only the part inside `MinX`..`MaxX` and `MinY`..`MaxY` counts. A closing edge must never be inside that part, or `Contains` loses
  cells. `PolygonAroundPoleTests` compares with the form that has an edge along the pole.
- `GeoPolygon.Contains` goes over blocks of up to 16 edges. It may leave out a block only if the test of a single edge leaves out each edge
  in it. The values of a block include the vertex before its first one.
- `ZoneIndex` must return exactly the zones for which `GeoShape.Contains` is true, in input order. Its box test compares the same rounded
  longitudes (x, x - 360, x + 360). Polygon bounds need no margin; circle bounds are padded outward for spherical extrema.
  `ZoneIndexTests` compares with a loop, `GeoPolygonTests` with NTS, and `GeoCircleTests` with spherical distance.
- `GeoCircle` uses `RadiusHasher.EarthRadiusMeters` and a precomputed haversine threshold, with no sqrt/asin per query.
  Radius zero matches only the center (any longitude at a pole); radius at least half the circumference matches the whole Earth.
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
- `docs/playground-area.png`, `docs/playground-nearby.png` and `docs/playground-nine-cells.png` are pictures of a retired demo. The package
  page of 4.0.0 loads them from `master`: do not delete or rename them.

## Working rules

- `src/` multi-targets `netstandard2.1;net8.0`: it must still compile for `netstandard2.1` (no newer runtime APIs without `#if`).
  `Nullable` is on, `AllowUnsafeBlocks` is off (no `unsafe` code), and `IsTrimmable` + `IsAotCompatible` are enabled on `net8.0`.
- Do not weaken a test to make a change pass. Compare results with brute force or geometry, not with stored output of the new code.
- For a performance change, first show that the result sets are identical, then measure time and allocation before and after.
- Public API change: update the XML comments, `api.md`, `SKILL.md`, `README.md`, and the version. A change of behavior, limits or exceptions belongs in `api.md` too. Update this file if the layout or an invariant changes.
- `src/Geohash.csproj` stays without package references. `api.md` names the version too.
- `README.md` is shown on nuget.org: use absolute URLs and no inline HTML.
- `README.md` explains use cases to people and has only one short code example, on purpose. Do not add more: code belongs in `SKILL.md`, `api.md` and `docs/`.
- In `api.md`, each `csharp` block must compile and run as a standalone program (.NET 8+, implicit usings) and match its following `text` block (non-runnable snippets and signatures use `cs`). Run them after an edit.
- `api.md` is read outside this repository: use absolute URLs for external/repo files and verify internal heading anchors.
- `SKILL.md`: each `csharp` block is a program of its own, with the results in comments. Keep the file short. It is for what a model
  gets wrong or cannot know, not for a complete reference.

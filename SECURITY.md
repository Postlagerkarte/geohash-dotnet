# Security Policy

## Supported versions

| Version | Supported |
|---|---|
| `4.x` | Yes |
| `1.0.4` – `3.x` | No (end of life; upgrade to `4.x`) |

## Reporting a vulnerability

Do not open a public GitHub issue for a suspected security vulnerability.

Report it privately through [GitHub Security Advisories](https://github.com/postlagerkarte/geohash-dotnet/security/advisories/new). Include a minimal C# reproduction (inputs, precision, expected vs. actual behavior, and target runtime). You can expect an initial response within 7 days.

## Scope and resource limits

`geohash-dotnet` is a pure in-memory geometry and indexing library:

- **Zero dependencies and no `unsafe` code.** The core `geohash-dotnet` package targets `netstandard2.1`, `net8.0`, `net9.0`, `net10.0`, and `net11.0` with no runtime NuGet dependencies, no `unsafe` pointer blocks, no reflection, no serialization, and no file or network I/O.
- **Bounded grid scans (`maxCandidateCells`).** Each additional geohash character multiplies cell count by 32. When radius, polygon coordinates, or precision come from untrusted user input, `RadiusHasher.GetHashes` and `PolygonHasher.GetHashes` enforce `maxCandidateCells` (default `10,000,000`) on the bounding grid before allocating or scanning cells, and throw `ArgumentException` when exceeded. Lower `maxCandidateCells` or clamp precision at your API boundary if you need stricter per-request memory limits.
- **Cooperative cancellation.** `RadiusHasher.GetHashes` and `PolygonHasher.GetHashes` check their `CancellationToken` throughout grid scans, including inside large edge-free interior blocks.
- **Strict input validation.** Public entry points validate coordinates, precisions, hash strings, and OGC polygon topology before doing work. Use `Geohasher.IsValid` to check untrusted geohash text without throwing exceptions.

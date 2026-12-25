using NetTopologySuite.Geometries;
using System;
using System.Buffers;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace Geohash
{
    /// <summary>
    /// Generates geohashes covering a polygon. Handles antimeridian-crossing polygons
    /// by splitting them into valid longitude ranges before processing.
    /// </summary>
    public class PolygonHasher
    {
        // Oriented so Y1 <= Y2 (Dy >= 0) for branch-minimal ray-cast and SAT box intersection.
        private readonly struct Edge
        {
            public readonly double X1;
            public readonly double Y1;
            public readonly double Dx; // X2 - X1
            public readonly double Dy; // Y2 - Y1 (>= 0)
            public readonly double MinX;
            public readonly double MaxX;
            public readonly double MinY; // == Y1
            public readonly double MaxY; // == Y2

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public Edge(double ax, double ay, double bx, double by)
            {
                if (ay <= by)
                {
                    X1 = ax; Y1 = ay;
                    Dx = bx - ax; Dy = by - ay;
                    MinY = ay; MaxY = by;
                }
                else
                {
                    X1 = bx; Y1 = by;
                    Dx = ax - bx; Dy = ay - by;
                    MinY = by; MaxY = ay;
                }

                if (ax <= bx) { MinX = ax; MaxX = bx; }
                else { MinX = bx; MaxX = ax; }
            }
        }

        private readonly struct PolygonGridInfo
        {
            public int PolyIndex { get; init; }
            public int StartLatIdx { get; init; }
            public int EndLatIdx { get; init; }
            public int StartLngIdx { get; init; }
            public int EndLngIdx { get; init; }
        }

        private readonly struct Block
        {
            public readonly int Lat0, Lat1, Lng0, Lng1;
            public readonly int EdgeOffset, EdgeCount;

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public Block(int lat0, int lat1, int lng0, int lng1, int edgeOffset, int edgeCount)
            {
                Lat0 = lat0; Lat1 = lat1;
                Lng0 = lng0; Lng1 = lng1;
                EdgeOffset = edgeOffset; EdgeCount = edgeCount;
            }
        }

        /// <summary>
        /// Generates geohashes covering the specified polygon.
        /// </summary>
        /// <param name="polygon">Must be valid; antimeridian-crossing polygons are automatically split.</param>
        /// <param name="geohashPrecision">1–12; each level multiplies the cell count by 32.</param>
        /// <param name="geohashInclusionCriteria">Whether cells must be fully contained or just intersecting.</param>
        /// <param name="progress">Reports 0.0 to 1.0; updates throttled to 1% increments.</param>
        /// <param name="cancellationToken">Token to cancel the operation.</param>
        /// <returns>Set of geohash strings covering the polygon.</returns>
        public HashSet<string> GetHashes(
            Polygon polygon,
            int geohashPrecision,
            GeohashInclusionCriteria geohashInclusionCriteria = GeohashInclusionCriteria.Contains,
            IProgress<double>? progress = null,
            CancellationToken cancellationToken = default)
        {
            if (polygon == null) throw new ArgumentNullException(nameof(polygon));
            if (geohashPrecision < 1 || geohashPrecision > Geohasher.MaxPrecision)
                throw new ArgumentOutOfRangeException(nameof(geohashPrecision),
                    $"Precision must be between 1 and {Geohasher.MaxPrecision}.");

            if (geohashInclusionCriteria != GeohashInclusionCriteria.Contains &&
                geohashInclusionCriteria != GeohashInclusionCriteria.Intersects)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(geohashInclusionCriteria),
                    geohashInclusionCriteria,
                    "Unknown inclusion criterion.");
            }

            cancellationToken.ThrowIfCancellationRequested();

            if (polygon.IsEmpty)
            {
                progress?.Report(1.0);
                return new HashSet<string>(StringComparer.Ordinal);
            }

            if (!polygon.IsValid)
                throw new ArgumentException("Polygon must be valid.", nameof(polygon));

            bool hasJump = ValidateGeographicCoordinatesAndDetectJump(polygon);

            List<Polygon>? splitPolys = null;
            Polygon? singlePoly = null;

            var origEnv = polygon.EnvelopeInternal;
            if (!hasJump && origEnv.MinX >= -180.0 && origEnv.MaxX <= 180.0)
            {
                singlePoly = polygon;
            }
            else if (origEnv.Width >= 360.0)
            {
                singlePoly = polygon;
            }
            else
            {
                splitPolys = SplitAntimeridian(polygon);
                if (splitPolys.Count == 0)
                {
                    progress?.Report(1.0);
                    return new HashSet<string>(StringComparer.Ordinal);
                }
            }

            int totalBits = 5 * geohashPrecision;
            int latBits = totalBits >> 1;
            int lngBits = (totalBits + 1) >> 1;
            int halfLat = 1 << (latBits - 1);
            int halfLng = 1 << (lngBits - 1);
            double latStep = 180.0 / (1L << latBits);
            double lngStep = 360.0 / (1L << lngBits);

            int polyCount = singlePoly != null ? 1 : splitPolys!.Count;
            Span<PolygonGridInfo> infosStack = polyCount <= 4 ? stackalloc PolygonGridInfo[polyCount] : default;
            PolygonGridInfo[]? infosHeap = polyCount > 4 ? new PolygonGridInfo[polyCount] : null;
            Span<PolygonGridInfo> polyInfos = polyCount <= 4 ? infosStack : infosHeap;
            int infoCount = 0;
            long totalCells = 0;

            for (int pIdx = 0; pIdx < polyCount; pIdx++)
            {
                Polygon poly = singlePoly ?? splitPolys![pIdx];
                var env = poly.EnvelopeInternal;

                double minLng = Math.Max(env.MinX - lngStep * 0.5, -180.0);
                double maxLng = Math.Min(env.MaxX + lngStep * 0.5, 180.0);
                double minLat = Math.Max(env.MinY - latStep * 0.5, -90.0);
                double maxLat = Math.Min(env.MaxY + latStep * 0.5, 90.0);

                if (minLng > maxLng || minLat > maxLat)
                    continue;

                int startLatIdx = Math.Max(-halfLat, (int)Math.Floor(minLat / latStep));
                int endLatIdx = Math.Min(halfLat, (int)Math.Ceiling(maxLat / latStep));
                int startLngIdx = Math.Max(-halfLng, (int)Math.Floor(minLng / lngStep));
                int endLngIdx = Math.Min(halfLng, (int)Math.Ceiling(maxLng / lngStep));

                if (endLatIdx <= startLatIdx || endLngIdx <= startLngIdx)
                    continue;

                totalCells += (long)(endLatIdx - startLatIdx) * (endLngIdx - startLngIdx);
                polyInfos[infoCount++] = new PolygonGridInfo
                {
                    PolyIndex = pIdx,
                    StartLatIdx = startLatIdx,
                    EndLatIdx = endLatIdx,
                    StartLngIdx = startLngIdx,
                    EndLngIdx = endLngIdx
                };
            }

            if (totalCells == 0)
            {
                progress?.Report(1.0);
                return new HashSet<string>(StringComparer.Ordinal);
            }

            int estCap = totalCells > 1_500_000 ? 1_000_000 : (int)Math.Max(16, totalCells);
            var results = new HashSet<string>(estCap, StringComparer.Ordinal);

            long completedCells = 0;
            int lastReportedPercent = -1;
            object? progressSync = progress != null ? new object() : null;
            bool checkContains = geohashInclusionCriteria == GeohashInclusionCriteria.Contains;

            for (int i = 0; i < infoCount; i++)
            {
                ref readonly PolygonGridInfo info = ref polyInfos[i];
                cancellationToken.ThrowIfCancellationRequested();

                Polygon poly = singlePoly ?? splitPolys![info.PolyIndex];
                Edge[] allEdges = ExtractEdges(poly, out int edgeCount);
                try
                {
                    if (edgeCount == 0)
                    {
                        if (progress != null)
                        {
                            long area = (long)(info.EndLatIdx - info.StartLatIdx) * (info.EndLngIdx - info.StartLngIdx);
                            ReportProgressCells(progress, progressSync!, ref completedCells, ref lastReportedPercent, totalCells, area);
                        }
                        continue;
                    }

                    long polyCells = (long)(info.EndLatIdx - info.StartLatIdx) * (info.EndLngIdx - info.StartLngIdx);

                    if (polyCells >= 32_768 && Environment.ProcessorCount > 1)
                    {
                        ProcessPolygonParallel(
                            in info, allEdges, edgeCount, geohashPrecision, checkContains,
                            latStep, lngStep, halfLat, halfLng, results,
                            progress, progressSync, ref completedCells, ref lastReportedPercent, totalCells,
                            cancellationToken);
                    }
                    else
                    {
                        ProcessSubtree(
                            info.StartLatIdx, info.EndLatIdx, info.StartLngIdx, info.EndLngIdx,
                            allEdges, edgeCount, geohashPrecision, checkContains,
                            latStep, lngStep, halfLat, halfLng, results, null,
                            progress, progressSync, ref completedCells, ref lastReportedPercent, totalCells,
                            cancellationToken);
                    }
                }
                finally
                {
                    ArrayPool<Edge>.Shared.Return(allEdges);
                }
            }

            if (progress != null && lastReportedPercent < 100)
            {
                lastReportedPercent = 100;
                progress.Report(1.0);
            }

            return results;
        }

        private static void ProcessPolygonParallel(
            in PolygonGridInfo info,
            Edge[] allEdges,
            int edgeCount,
            int precision,
            bool checkContains,
            double latStep,
            double lngStep,
            int halfLat,
            int halfLng,
            HashSet<string> results,
            IProgress<double>? progress,
            object? progressSync,
            ref long completedCells,
            ref int lastReportedPercent,
            long totalCells,
            CancellationToken cancellationToken)
        {
            int totalRows = info.EndLatIdx - info.StartLatIdx;
            int stripCount = Math.Min(totalRows, Math.Max(Environment.ProcessorCount * 4, 16));
            int rowsPerStrip = (totalRows + stripCount - 1) / stripCount;

            var sync = new object();
            long sharedCompleted = completedCells;
            int sharedLastPercent = lastReportedPercent;
            var parallelOptions = new ParallelOptions { CancellationToken = cancellationToken };

            int startLat = info.StartLatIdx;
            int endLat = info.EndLatIdx;
            int startLng = info.StartLngIdx;
            int endLng = info.EndLngIdx;

            Parallel.For(0, stripCount, parallelOptions,
                static () => new List<string>(256),
                (stripIdx, _, local) =>
                {
                    int sLat0 = startLat + stripIdx * rowsPerStrip;
                    if (sLat0 >= endLat) return local;
                    int sLat1 = Math.Min(endLat, sLat0 + rowsPerStrip);

                    ProcessSubtree(
                        sLat0, sLat1, startLng, endLng,
                        allEdges, edgeCount, precision, checkContains,
                        latStep, lngStep, halfLat, halfLng, null, local,
                        progress, progressSync, ref sharedCompleted, ref sharedLastPercent, totalCells,
                        cancellationToken);

                    return local;
                },
                local =>
                {
                    if (local.Count == 0) return;
                    lock (sync) results.UnionWith(local);
                });

            completedCells = sharedCompleted;
            lastReportedPercent = sharedLastPercent;
        }

        private static void ProcessSubtree(
            int lat0, int lat1, int lng0, int lng1,
            Edge[] allEdges, int allEdgeCount,
            int precision, bool checkContains,
            double latStep, double lngStep, int halfLat, int halfLng,
            HashSet<string>? resultSet, List<string>? resultList,
            IProgress<double>? progress, object? progressSync,
            ref long completedCells, ref int lastReportedPercent, long totalCells,
            CancellationToken cancellationToken)
        {
            // Zero-allocation stack-resident quadtree stack (max depth for p=12 is 30 => <= 91 entries).
            Span<Block> stack = stackalloc Block[128];
            int sp = 0;

            Span<int> smallEdgeBuf = stackalloc int[512];
            int[]? rentedEdgePool = null;
            Span<int> edgePool = smallEdgeBuf;

            try
            {
                if (allEdgeCount > 128)
                {
                    rentedEdgePool = ArrayPool<int>.Shared.Rent(allEdgeCount * 4);
                    edgePool = rentedEdgePool;
                }

                double rMinY = lat0 * latStep, rMaxY = lat1 * latStep;
                double rMinX = lng0 * lngStep, rMaxX = lng1 * lngStep;

                int rootEdges = 0;
                for (int e = 0; e < allEdgeCount; e++)
                {
                    bool hit = checkContains
                        ? SegmentIntersectsOpenBox(in allEdges[e], rMinX, rMinY, rMaxX, rMaxY)
                        : SegmentIntersectsClosedBox(in allEdges[e], rMinX, rMinY, rMaxX, rMaxY);
                    if (hit) edgePool[rootEdges++] = e;
                }

                stack[sp++] = new Block(lat0, lat1, lng0, lng1, 0, rootEdges);
                int checkCounter = 0;

                while (sp > 0)
                {
                    if ((++checkCounter & 255) == 0)
                        cancellationToken.ThrowIfCancellationRequested();

                    Block b = stack[--sp];
                    int rows = b.Lat1 - b.Lat0;
                    int cols = b.Lng1 - b.Lng0;

                    if (b.EdgeCount == 0)
                    {
                        double cx = (b.Lng0 + b.Lng1) * (lngStep * 0.5);
                        double cy = (b.Lat0 + b.Lat1) * (latStep * 0.5);

                        if (PointInPolygon(cx, cy, allEdges, allEdgeCount))
                        {
                            if (resultSet != null)
                            {
                                for (int la = b.Lat0; la < b.Lat1; la++)
                                {
                                    uint uLat = (uint)(la + halfLat);
                                    for (int ln = b.Lng0; ln < b.Lng1; ln++)
                                    {
                                        // One edge-free block can hold many millions of cells.
                                        if (((ln - b.Lng0) & 1023) == 0)
                                            cancellationToken.ThrowIfCancellationRequested();

                                        resultSet.Add(Geohasher.EncodeFromGrid(uLat, (uint)(ln + halfLng), precision));
                                    }
                                }
                            }
                            else
                            {
                                for (int la = b.Lat0; la < b.Lat1; la++)
                                {
                                    uint uLat = (uint)(la + halfLat);
                                    for (int ln = b.Lng0; ln < b.Lng1; ln++)
                                    {
                                        // One edge-free block can hold many millions of cells.
                                        if (((ln - b.Lng0) & 1023) == 0)
                                            cancellationToken.ThrowIfCancellationRequested();

                                        resultList!.Add(Geohasher.EncodeFromGrid(uLat, (uint)(ln + halfLng), precision));
                                    }
                                }
                            }
                        }

                        if (progress != null)
                            ReportProgressCells(progress, progressSync!, ref completedCells, ref lastReportedPercent, totalCells, (long)rows * cols);
                        continue;
                    }

                    if (rows == 1 && cols == 1)
                    {
                        if (!checkContains)
                        {
                            string h = Geohasher.EncodeFromGrid(
                                (uint)(b.Lat0 + halfLat),
                                (uint)(b.Lng0 + halfLng),
                                precision);
                            if (resultSet != null) resultSet.Add(h);
                            else resultList!.Add(h);
                        }

                        if (progress != null)
                            ReportProgressCells(progress, progressSync!, ref completedCells, ref lastReportedPercent, totalCells, 1);
                        continue;
                    }

                    // Small leaf block: evaluate cells directly without further quadtree splits.
                    if (rows <= 4 && cols <= 4 && b.EdgeCount <= 8)
                    {
                        for (int la = b.Lat0; la < b.Lat1; la++)
                        {
                            double cMinY = la * latStep;
                            double cMaxY = cMinY + latStep;
                            double cy = cMinY + latStep * 0.5;
                            uint uLat = (uint)(la + halfLat);

                            for (int ln = b.Lng0; ln < b.Lng1; ln++)
                            {
                                double cMinX = ln * lngStep;
                                double cMaxX = cMinX + lngStep;

                                bool hit = false;
                                for (int k = 0; k < b.EdgeCount; k++)
                                {
                                    ref readonly Edge edge = ref allEdges[edgePool[b.EdgeOffset + k]];
                                    if (checkContains
                                        ? SegmentIntersectsOpenBox(in edge, cMinX, cMinY, cMaxX, cMaxY)
                                        : SegmentIntersectsClosedBox(in edge, cMinX, cMinY, cMaxX, cMaxY))
                                    {
                                        hit = true;
                                        break;
                                    }
                                }

                                bool include = checkContains
                                    ? (!hit && PointInPolygon(cMinX + lngStep * 0.5, cy, allEdges, allEdgeCount))
                                    : (hit || PointInPolygon(cMinX + lngStep * 0.5, cy, allEdges, allEdgeCount));

                                if (include)
                                {
                                    string h = Geohasher.EncodeFromGrid(uLat, (uint)(ln + halfLng), precision);
                                    if (resultSet != null) resultSet.Add(h);
                                    else resultList!.Add(h);
                                }
                            }
                        }

                        if (progress != null)
                            ReportProgressCells(progress, progressSync!, ref completedCells, ref lastReportedPercent, totalCells, (long)rows * cols);
                        continue;
                    }

                    int latMid = rows > 1 ? b.Lat0 + (rows >> 1) : b.Lat0;
                    int lngMid = cols > 1 ? b.Lng0 + (cols >> 1) : b.Lng0;

                    int needed = b.EdgeOffset + b.EdgeCount * 5;
                    if (needed > edgePool.Length)
                    {
                        int newSize = Math.Max(edgePool.Length * 2, needed);
                        int[] next = ArrayPool<int>.Shared.Rent(newSize);
                        edgePool.Slice(0, b.EdgeOffset + b.EdgeCount).CopyTo(next);
                        if (rentedEdgePool != null)
                            ArrayPool<int>.Shared.Return(rentedEdgePool);
                        rentedEdgePool = next;
                        edgePool = next;
                    }

                    int writePos = b.EdgeOffset + b.EdgeCount;

                    if (rows > 1 && cols > 1)
                    {
                        writePos = PushChild(stack, ref sp, b.Lat0, latMid, b.Lng0, lngMid, b.EdgeOffset, b.EdgeCount, writePos, allEdges, edgePool, checkContains, latStep, lngStep);
                        writePos = PushChild(stack, ref sp, b.Lat0, latMid, lngMid, b.Lng1, b.EdgeOffset, b.EdgeCount, writePos, allEdges, edgePool, checkContains, latStep, lngStep);
                        writePos = PushChild(stack, ref sp, latMid, b.Lat1, b.Lng0, lngMid, b.EdgeOffset, b.EdgeCount, writePos, allEdges, edgePool, checkContains, latStep, lngStep);
                        PushChild(stack, ref sp, latMid, b.Lat1, lngMid, b.Lng1, b.EdgeOffset, b.EdgeCount, writePos, allEdges, edgePool, checkContains, latStep, lngStep);
                    }
                    else if (rows > 1)
                    {
                        writePos = PushChild(stack, ref sp, b.Lat0, latMid, b.Lng0, b.Lng1, b.EdgeOffset, b.EdgeCount, writePos, allEdges, edgePool, checkContains, latStep, lngStep);
                        PushChild(stack, ref sp, latMid, b.Lat1, b.Lng0, b.Lng1, b.EdgeOffset, b.EdgeCount, writePos, allEdges, edgePool, checkContains, latStep, lngStep);
                    }
                    else
                    {
                        writePos = PushChild(stack, ref sp, b.Lat0, b.Lat1, b.Lng0, lngMid, b.EdgeOffset, b.EdgeCount, writePos, allEdges, edgePool, checkContains, latStep, lngStep);
                        PushChild(stack, ref sp, b.Lat0, b.Lat1, lngMid, b.Lng1, b.EdgeOffset, b.EdgeCount, writePos, allEdges, edgePool, checkContains, latStep, lngStep);
                    }
                }
            }
            finally
            {
                if (rentedEdgePool != null)
                    ArrayPool<int>.Shared.Return(rentedEdgePool);
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static int PushChild(
            Span<Block> stack, ref int sp,
            int lat0, int lat1, int lng0, int lng1,
            int parentOffset, int parentCount, int writePos,
            Edge[] allEdges, Span<int> edgePool,
            bool checkContains, double latStep, double lngStep)
        {
            double minY = lat0 * latStep, maxY = lat1 * latStep;
            double minX = lng0 * lngStep, maxX = lng1 * lngStep;

            int start = writePos;
            for (int k = 0; k < parentCount; k++)
            {
                int idx = edgePool[parentOffset + k];
                ref readonly Edge e = ref allEdges[idx];
                bool hit = checkContains
                    ? SegmentIntersectsOpenBox(in e, minX, minY, maxX, maxY)
                    : SegmentIntersectsClosedBox(in e, minX, minY, maxX, maxY);
                if (hit)
                    edgePool[writePos++] = idx;
            }

            stack[sp++] = new Block(lat0, lat1, lng0, lng1, start, writePos - start);
            return writePos;
        }

        /// <summary>
        /// Exact SAT intersection test between a closed segment (oriented with Dy >= 0)
        /// and a closed AABB [minX, maxX] x [minY, maxY].
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static bool SegmentIntersectsClosedBox(in Edge e, double minX, double minY, double maxX, double maxY)
        {
            if (e.MaxX < minX || e.MinX > maxX || e.MaxY < minY || e.MinY > maxY)
                return false;

            double dx = e.Dx;
            double dy = e.Dy;
            double yForMax = dx >= 0.0 ? maxY : minY;
            double yForMin = dx >= 0.0 ? minY : maxY;

            double fMax = dx * (yForMax - e.Y1) - dy * (minX - e.X1);
            if (fMax < 0.0) return false;

            double fMin = dx * (yForMin - e.Y1) - dy * (maxX - e.X1);
            return fMin <= 0.0;
        }

        /// <summary>
        /// Exact SAT intersection test between a closed segment (oriented with Dy >= 0)
        /// and an open AABB (minX, maxX) x (minY, maxY).
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static bool SegmentIntersectsOpenBox(in Edge e, double minX, double minY, double maxX, double maxY)
        {
            if (e.MaxX <= minX || e.MinX >= maxX || e.MaxY <= minY || e.MinY >= maxY)
                return false;

            double dx = e.Dx;
            double dy = e.Dy;
            double yForMax = dx >= 0.0 ? maxY : minY;
            double yForMin = dx >= 0.0 ? minY : maxY;

            double fMax = dx * (yForMax - e.Y1) - dy * (minX - e.X1);
            if (fMax <= 0.0) return false;

            double fMin = dx * (yForMin - e.Y1) - dy * (maxX - e.X1);
            return fMin < 0.0;
        }

        /// <summary>
        /// Even-odd horizontal ray cast for a point strictly off the polygon boundary.
        /// Works across exterior ring + all interior holes simultaneously for any valid polygon.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static bool PointInPolygon(double px, double py, Edge[] edges, int edgeCount)
        {
            bool inside = false;
            for (int i = 0; i < edgeCount; i++)
            {
                ref readonly Edge e = ref edges[i];
                if (py >= e.MinY && py < e.MaxY)
                {
                    if (px < e.MinX)
                    {
                        inside = !inside;
                    }
                    else if (px < e.MaxX)
                    {
                        if ((px - e.X1) * e.Dy < (py - e.Y1) * e.Dx)
                            inside = !inside;
                    }
                }
            }
            return inside;
        }

        private static Edge[] ExtractEdges(Polygon polygon, out int edgeCount)
        {
            int totalVertices = polygon.ExteriorRing.CoordinateSequence.Count;
            int holeCount = polygon.NumInteriorRings;
            for (int h = 0; h < holeCount; h++)
                totalVertices += polygon.GetInteriorRingN(h).CoordinateSequence.Count;

            Edge[] edges = ArrayPool<Edge>.Shared.Rent(Math.Max(totalVertices, 16));
            int count = 0;

            AppendRingEdges(polygon.ExteriorRing.CoordinateSequence, edges, ref count);
            for (int h = 0; h < holeCount; h++)
                AppendRingEdges(polygon.GetInteriorRingN(h).CoordinateSequence, edges, ref count);

            edgeCount = count;
            return edges;
        }

        private static void AppendRingEdges(CoordinateSequence seq, Edge[] edges, ref int count)
        {
            int n = seq.Count;
            if (n < 2) return;

            double prevX = seq.GetX(0);
            double prevY = seq.GetY(0);

            for (int i = 1; i < n; i++)
            {
                double x = seq.GetX(i);
                double y = seq.GetY(i);
                if (x != prevX || y != prevY)
                    edges[count++] = new Edge(prevX, prevY, x, y);
                prevX = x;
                prevY = y;
            }
        }

        private static void ReportProgressCells(
            IProgress<double> progress,
            object progressSync,
            ref long completedCells,
            ref int lastReportedPercent,
            long totalCells,
            long delta)
        {
            long completed = Interlocked.Add(ref completedCells, delta);
            int percent = (int)(completed * 100 / totalCells);
            if (percent > 100) percent = 100;

            if (percent <= Volatile.Read(ref lastReportedPercent))
                return;

            lock (progressSync)
            {
                if (percent > lastReportedPercent)
                {
                    Volatile.Write(ref lastReportedPercent, percent);
                    progress.Report(percent / 100.0);
                }
            }
        }

        private static bool ValidateGeographicCoordinatesAndDetectJump(Polygon polygon)
        {
            bool hasJump = ValidateRing(polygon.ExteriorRing.CoordinateSequence, polygon);
            int holeCount = polygon.NumInteriorRings;
            for (int h = 0; h < holeCount; h++)
                hasJump |= ValidateRing(polygon.GetInteriorRingN(h).CoordinateSequence, polygon);
            return hasJump;

            static bool ValidateRing(CoordinateSequence seq, Polygon poly)
            {
                bool jump = false;
                int n = seq.Count;
                double prevX = 0;
                for (int i = 0; i < n; i++)
                {
                    double x = seq.GetX(i);
                    double y = seq.GetY(i);

                    if (!GeographicMath.IsFinite(x) || !GeographicMath.IsFinite(y))
                        throw new ArgumentException("Polygon coordinates must be finite.", nameof(polygon));

                    if (y < -90.0 || y > 90.0)
                        throw new ArgumentException("Polygon latitude must be between -90 and 90.", nameof(polygon));

                    if (x < -180.0 || x > 180.0)
                        throw new ArgumentException(
                            "Polygon longitude must be between -180 and 180. " +
                            "Represent antimeridian crossings using coordinates within that range.",
                            nameof(polygon));

                    if (i > 0 && Math.Abs(x - prevX) > 180.0)
                        jump = true;

                    prevX = x;
                }
                return jump;
            }
        }

        // ---------- Antimeridian handling ----------

        private static List<Polygon> SplitAntimeridian(Polygon original)
        {
            var factory = original.Factory ?? GeometryFactory.Default;

            try
            {
                var unwrappedShell = UnwrapRing(original.ExteriorRing.Coordinates);
                var unwrappedHoles = original.InteriorRings
                    .Select(h => UnwrapRing(h.Coordinates))
                    .ToArray();

                double shellMinX = unwrappedShell.Min(c => c.X);
                double shellMaxX = unwrappedShell.Max(c => c.X);

                for (int i = 0; i < unwrappedHoles.Length; i++)
                    unwrappedHoles[i] = AlignHoleToShell(unwrappedHoles[i], shellMinX, shellMaxX);

                var unwrappedPoly = factory.CreatePolygon(
                    factory.CreateLinearRing(unwrappedShell),
                    unwrappedHoles.Select(factory.CreateLinearRing).ToArray());

                var results = new List<Polygon>();

                if (shellMinX < -180 || shellMaxX > 180)
                {
                    double splitLon = shellMaxX > 180 ? 180 : -180;

                    var leftHalf = CreateHalfPlane(factory, -1000, splitLon);
                    var rightHalf = CreateHalfPlane(factory, splitLon, 1000);

                    foreach (var poly in ExtractPolygons(SafeIntersection(unwrappedPoly, leftHalf)))
                    {
                        if (NormalizePolygon(poly, factory) is { } normalized)
                            results.Add(normalized);
                    }
                    foreach (var poly in ExtractPolygons(SafeIntersection(unwrappedPoly, rightHalf)))
                    {
                        if (NormalizePolygon(poly, factory) is { } normalized)
                            results.Add(normalized);
                    }
                }
                else
                {
                    if (NormalizePolygon(unwrappedPoly, factory) is { } normalized)
                        results.Add(normalized);
                }

                return results.Where(p => !p.IsEmpty && p.IsValid).ToList();
            }
            catch
            {
                return new List<Polygon> { original };
            }
        }

        private static Polygon CreateHalfPlane(GeometryFactory factory, double minX, double maxX)
        {
            return factory.CreatePolygon(new[]
            {
                new Coordinate(minX, -90),
                new Coordinate(minX, 90),
                new Coordinate(maxX, 90),
                new Coordinate(maxX, -90),
                new Coordinate(minX, -90)
            });
        }

        private static Coordinate[] UnwrapRing(Coordinate[] coords)
        {
            if (coords.Length == 0) return coords;

            var result = new Coordinate[coords.Length];
            result[0] = new Coordinate(coords[0]);
            double offset = 0;

            for (int i = 1; i < coords.Length; i++)
            {
                double diff = coords[i].X - coords[i - 1].X;
                if (diff > 180) offset -= 360;
                else if (diff < -180) offset += 360;
                result[i] = new Coordinate(coords[i].X + offset, coords[i].Y);
            }

            return result;
        }

        private static Coordinate[] AlignHoleToShell(Coordinate[] holeCoords, double shellMinX, double shellMaxX)
        {
            double holeMinX = holeCoords.Min(c => c.X);
            double holeMaxX = holeCoords.Max(c => c.X);

            double shift = 0;
            if (holeMinX < shellMinX - 180) shift = 360;
            else if (holeMaxX > shellMaxX + 180) shift = -360;

            return shift == 0
                ? holeCoords
                : holeCoords.Select(c => new Coordinate(c.X + shift, c.Y)).ToArray();
        }

        private static Geometry? SafeIntersection(Geometry? a, Geometry? b)
        {
            try
            {
                if (a == null || b == null || a.IsEmpty || b.IsEmpty) return null;
                var cleanA = a.IsValid ? a : a.Buffer(0);
                var cleanB = b.IsValid ? b : b.Buffer(0);
                return cleanA.Intersection(cleanB);
            }
            catch
            {
                return null;
            }
        }

        private static Polygon? NormalizePolygon(Polygon? poly, GeometryFactory factory)
        {
            if (poly == null || poly.IsEmpty) return null;

            try
            {
                var env = poly.EnvelopeInternal;
                double shift = 0;
                if (env.MinX < -180) shift = 360;
                else if (env.MaxX > 180) shift = -360;
                if (shift == 0) return poly;

                var shellCoords = poly.ExteriorRing.Coordinates
                    .Select(c => new Coordinate(c.X + shift, c.Y))
                    .ToArray();

                var holes = poly.InteriorRings
                    .Select(h => factory.CreateLinearRing(
                        h.Coordinates.Select(c => new Coordinate(c.X + shift, c.Y)).ToArray()))
                    .ToArray();

                return factory.CreatePolygon(factory.CreateLinearRing(shellCoords), holes);
            }
            catch
            {
                return null;
            }
        }

        private static IEnumerable<Polygon> ExtractPolygons(Geometry? geometry)
        {
            if (geometry == null || geometry.IsEmpty)
                yield break;

            switch (geometry)
            {
                case Polygon poly:
                    yield return poly;
                    break;

                case GeometryCollection collection:
                    for (int i = 0; i < collection.NumGeometries; i++)
                        foreach (var p in ExtractPolygons(collection.GetGeometryN(i)))
                            yield return p;
                    break;
            }
        }
    }
}

using System;
using System.Buffers;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace Geohash
{
    /// <summary>
    /// Generates geohashes covering a polygon. The grid continues past the date line, so a polygon that crosses it
    /// needs no split.
    /// </summary>
    /// <remarks>
    /// Polygon coordinates use <see cref="GeoPoint"/> in <c>(latitude, longitude)</c> order. Instances are stateless and thread-safe.
    /// For full API documentation, common pitfalls, and recipes, see
    /// <see href="https://github.com/postlagerkarte/geohash-dotnet/blob/master/skills/geohash-dotnet/references/api.md">api.md</see>
    /// (and the bundled <c>skills/geohash-dotnet/SKILL.md</c>).
    /// </remarks>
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
        /// <param name="polygon">The area to cover. It can cross the date line.</param>
        /// <param name="geohashPrecision">1–12; each level multiplies the cell count by 32.</param>
        /// <param name="geohashInclusionCriteria">
        /// <see cref="GeohashInclusionCriteria.Intersects"/> returns every cell that the polygon touches, so no point of the
        /// polygon is missed. <see cref="GeohashInclusionCriteria.Contains"/> returns only cells that are completely inside,
        /// and nothing if the polygon is smaller than a cell.
        /// </param>
        /// <param name="progress">Reports 0.0 to 1.0; updates throttled to 1% increments.</param>
        /// <param name="cancellationToken">Token to cancel the operation.</param>
        /// <param name="maxCandidateCells">Safety limit on the number of bounding-grid cells examined (must be positive).</param>
        /// <returns>Set of geohash strings covering the polygon.</returns>
        public HashSet<string> GetHashes(
            GeoPolygon polygon,
            int geohashPrecision,
            GeohashInclusionCriteria geohashInclusionCriteria,
            IProgress<double>? progress = null,
            CancellationToken cancellationToken = default,
            long maxCandidateCells = 10_000_000)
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

            if (maxCandidateCells <= 0)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(maxCandidateCells), maxCandidateCells,
                    "The candidate-cell limit must be positive.");
            }

            cancellationToken.ThrowIfCancellationRequested();

            if (polygon.IsEmpty)
            {
                progress?.Report(1.0);
                return new HashSet<string>(StringComparer.Ordinal);
            }

            int totalBits = 5 * geohashPrecision;
            int latBits = totalBits >> 1;
            int lngBits = (totalBits + 1) >> 1;
            int halfLat = 1 << (latBits - 1);
            int halfLng = 1 << (lngBits - 1);
            double latStep = 180.0 / (1L << latBits);
            double lngStep = 360.0 / (1L << lngBits);

            double minLng = polygon.MinX - lngStep * 0.5;
            double maxLng = polygon.MaxX + lngStep * 0.5;
            if (polygon.MinX >= -180.0 && polygon.MaxX <= 180.0)
            {
                minLng = Math.Max(minLng, -180.0);
                maxLng = Math.Min(maxLng, 180.0);
            }

            double minLat = Math.Max(polygon.MinY - latStep * 0.5, -90.0);
            double maxLat = Math.Min(polygon.MaxY + latStep * 0.5, 90.0);

            int startLatIdx = (int)Math.Floor(minLat / latStep);
            int endLatIdx = (int)Math.Ceiling(maxLat / latStep);
            int startLngIdx = (int)Math.Floor(minLng / lngStep);
            int endLngIdx = (int)Math.Ceiling(maxLng / lngStep);
            long totalCells = ((long)endLatIdx - startLatIdx) * ((long)endLngIdx - startLngIdx);
            if (totalCells > maxCandidateCells)
            {
                throw new ArgumentException(
                    $"Search would examine {totalCells:N0} cells " +
                    $"(limit {maxCandidateCells:N0}). " +
                    $"Reduce precision (currently {geohashPrecision}) or polygon size, " +
                    $"or raise {nameof(maxCandidateCells)}.",
                    nameof(maxCandidateCells));
            }

            int estCap = totalCells > 1_500_000 ? 1_000_000 : (int)Math.Max(16, totalCells);
            var results = new HashSet<string>(estCap, StringComparer.Ordinal);

            long completedCells = 0;
            int lastReportedPercent = -1;
            object? progressSync = progress != null ? new object() : null;
            bool checkContains = geohashInclusionCriteria == GeohashInclusionCriteria.Contains;

            Edge[] allEdges = ExtractEdges(polygon, out int edgeCount);
            try
            {
                if (totalCells >= 32_768 && Environment.ProcessorCount > 1)
                {
                    ProcessPolygonParallel(
                        startLatIdx, endLatIdx, startLngIdx, endLngIdx,
                        allEdges, edgeCount, geohashPrecision, checkContains,
                        latStep, lngStep, halfLat, halfLng, results,
                        progress, progressSync, ref completedCells, ref lastReportedPercent, totalCells,
                        cancellationToken);
                }
                else
                {
                    ProcessSubtree(
                        startLatIdx, endLatIdx, startLngIdx, endLngIdx,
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

            if (progress != null && lastReportedPercent < 100)
            {
                lastReportedPercent = 100;
                progress.Report(1.0);
            }

            return results;
        }

        private static void ProcessPolygonParallel(
            int startLat, int endLat, int startLng, int endLng,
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
            int totalRows = endLat - startLat;
            int stripCount = Math.Min(totalRows, Math.Max(Environment.ProcessorCount * 4, 16));
            int rowsPerStrip = (totalRows + stripCount - 1) / stripCount;

            var sync = new object();
            long sharedCompleted = completedCells;
            int sharedLastPercent = lastReportedPercent;
            var parallelOptions = new ParallelOptions { CancellationToken = cancellationToken };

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
                    if (local.Count == 0 || cancellationToken.IsCancellationRequested) return;
                    lock (sync)
                    {
                        if (cancellationToken.IsCancellationRequested) return;
                        results.UnionWith(local);
                    }
                });

            cancellationToken.ThrowIfCancellationRequested();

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
            uint lngMask = (uint)halfLng * 2 - 1; // columns past the date line continue on the other side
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
                        double cx = ((double)b.Lng0 + b.Lng1) * (lngStep * 0.5);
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

                                        resultSet.Add(Geohasher.EncodeFromGrid(uLat, (uint)(ln + halfLng) & lngMask, precision));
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

                                        resultList!.Add(Geohasher.EncodeFromGrid(uLat, (uint)(ln + halfLng) & lngMask, precision));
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
                                (uint)(b.Lng0 + halfLng) & lngMask,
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
                                    string h = Geohasher.EncodeFromGrid(uLat, (uint)(ln + halfLng) & lngMask, precision);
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

        private static Edge[] ExtractEdges(GeoPolygon polygon, out int edgeCount)
        {
            double[] x = polygon.X, y = polygon.Y;
            Edge[] edges = ArrayPool<Edge>.Shared.Rent(x.Length);
            edgeCount = 0;
            for (int r = 0; r + 1 < polygon.RingStart.Length; r++)
            {
                int end = polygon.RingStart[r + 1];
                for (int i = polygon.RingStart[r], j = end - 1; i < end; j = i++)
                    edges[edgeCount++] = new Edge(x[j], y[j], x[i], y[i]);
            }

            return edges;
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
    }
}

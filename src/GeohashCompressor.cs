using System;
using System.Buffers;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace Geohash
{
    /// <summary>
    /// Removes redundant geohash cells and merges complete sibling groups
    /// after truncating inputs to the requested maximum level.
    /// Truncation can expand the covered area; subsequent compression preserves it.
    /// </summary>
    /// <remarks>
    /// Instances are stateless and thread-safe.
    /// For full API documentation, common pitfalls, and recipes, see
    /// <see href="https://github.com/postlagerkarte/geohash-dotnet/blob/master/skills/geohash-dotnet/references/api.md">api.md</see>
    /// (and the bundled <c>skills/geohash-dotnet/SKILL.md</c>).
    /// </remarks>
    public class GeohashCompressor
    {
        // PrefixMasks[len] has the top (5 * len) bits set and the remaining bits 0.
        // Key layout: [char0 (5b) ... char11 (5b) | len (4b)]
        // Because Base32 characters are strictly ordered by ASCII value,
        // unsigned ulong ordering of keys is identical to StringComparer.Ordinal.
        private static readonly ulong[] PrefixMasks = BuildPrefixMasks();

        // Packs two Base32 UTF-16 chars for a 10-bit chunk: low 16 = high 5b char, high 16 = low 5b char.
        private static readonly uint[] PairBase32 = BuildPairBase32();
        private static readonly char[] SingleBase32 = Geohasher.Base32.ToCharArray();

        private static ulong[] BuildPrefixMasks()
        {
            var masks = new ulong[Geohasher.MaxPrecision + 1];
            masks[0] = 0UL;
            for (int len = 1; len <= Geohasher.MaxPrecision; len++)
                masks[len] = ~0UL << (64 - 5 * len);
            return masks;
        }

        private static uint[] BuildPairBase32()
        {
            var tbl = new uint[1024];
            for (int hi = 0; hi < 32; hi++)
            {
                uint c0 = Geohasher.Base32[hi];
                for (int lo = 0; lo < 32; lo++)
                {
                    uint c1 = Geohasher.Base32[lo];
                    tbl[(hi << 5) | lo] = c0 | (c1 << 16);
                }
            }
            return tbl;
        }

        /// <summary>
        /// Compresses the input geohashes:
        /// 1. Truncates hashes longer than <paramref name="maxLevel"/> and removes duplicates.
        /// 2. Prunes redundancies (if "a" and "ab" both exist, "ab" is removed).
        /// 3. Merges complete sibling groups bottom-up (all 32 children of "a" → "a"),
        ///    cascading until no merge is possible or <paramref name="minLevel"/> is reached.
        /// </summary>
        /// <returns>The compressed set, sorted ordinally.</returns>
        public List<string> Compress(IEnumerable<string?> geohashes, int minLevel = 1, int maxLevel = 12)
        {
            if (geohashes == null) throw new ArgumentNullException(nameof(geohashes));
            if (minLevel < 1 || minLevel > Geohasher.MaxPrecision)
                throw new ArgumentOutOfRangeException(nameof(minLevel));
            if (maxLevel < minLevel || maxLevel > Geohasher.MaxPrecision)
                throw new ArgumentOutOfRangeException(nameof(maxLevel));

            int initialCap = geohashes is ICollection<string?> col ? col.Count
                : geohashes is IReadOnlyCollection<string?> roCol ? roCol.Count
                : 64;

            if (initialCap == 0)
                return new List<string>();

            ulong[] keys = ArrayPool<ulong>.Shared.Rent(Math.Max(initialCap, 16));
            int count = 0;
            int maxInputLen = 0;

            try
            {
                sbyte[] decodeMap = Geohasher.DecodeMap;

                // 1. Validate full hash + truncate to maxLevel + pack into sortable 64-bit key.
                //    Specialize common concrete collections to avoid interface/boxing and growth checks.
                if (geohashes is HashSet<string> hs)
                {
                    foreach (string hash in hs)
                    {
                        if (hash is null || hash.Length == 0) continue;
                        ulong key = PackAndValidate(hash, maxLevel, decodeMap);
                        int l = (int)(key & 0xFu);
                        if (l > maxInputLen) maxInputLen = l;
                        keys[count++] = key;
                    }
                }
                else if (geohashes is string?[] arr)
                {
                    for (int i = 0; i < arr.Length; i++)
                    {
                        string? hash = arr[i];
                        if (hash is null || hash.Length == 0) continue;
                        ulong key = PackAndValidate(hash, maxLevel, decodeMap);
                        int l = (int)(key & 0xFu);
                        if (l > maxInputLen) maxInputLen = l;
                        keys[count++] = key;
                    }
                }
                else if (geohashes is List<string?> list)
                {
                    for (int i = 0; i < list.Count; i++)
                    {
                        string? hash = list[i];
                        if (hash is null || hash.Length == 0) continue;
                        ulong key = PackAndValidate(hash, maxLevel, decodeMap);
                        int l = (int)(key & 0xFu);
                        if (l > maxInputLen) maxInputLen = l;
                        keys[count++] = key;
                    }
                }
                else
                {
                    foreach (string? hash in geohashes)
                    {
                        if (hash is null || hash.Length == 0) continue;
                        if (count == keys.Length) keys = Grow(keys, count);
                        ulong key = PackAndValidate(hash, maxLevel, decodeMap);
                        int l = (int)(key & 0xFu);
                        if (l > maxInputLen) maxInputLen = l;
                        keys[count++] = key;
                    }
                }

                if (count == 0)
                    return new List<string>();

                // 2. Sort packed 64-bit keys in exact ordinal order.
                if (count > 1)
                    Array.Sort(keys, 0, count);

                // 3. Single-pass in-place sorted-stack dedupe + prefix-pruning + cascading 32-sibling merge.
                int top = 0;
                ulong[] masks = PrefixMasks;

                for (int i = 0; i < count; i++)
                {
                    ulong cur = keys[i];

                    if (top > 0)
                    {
                        ulong prev = keys[top - 1];
                        ulong prevMask = masks[(int)(prev & 0xFu)];
                        if ((cur & prevMask) == (prev & prevMask))
                            continue; // exact duplicate or covered by ancestor prev
                    }

                    keys[top++] = cur;

                    // Cascading bottom-up merge: a complete 32-sibling group only completes
                    // when sibling 31 ('z') is pushed on top of the stack.
                    while (top >= 32)
                    {
                        ulong last = keys[top - 1];
                        int len = (int)(last & 0xFu);
                        if (len <= minLevel)
                            break;

                        int shift = 64 - 5 * len;
                        if (((last >> shift) & 31UL) != 31UL)
                            break;

                        ulong parentBits = last & masks[len - 1];
                        ulong firstSibling = parentBits | (uint)len;
                        int baseIdx = top - 32;

                        if (keys[baseIdx] != firstSibling)
                            break;

                        // When len == maxInputLen, no element on the stack can have length > len,
                        // and no element in (firstSibling, last) can have length < len, so O(1) suffices!
                        if (len < maxInputLen)
                        {
                            bool complete = true;
                            ulong expectedLen = (uint)len;
                            for (int k = 1; k < 31; k++)
                            {
                                if ((keys[baseIdx + k] & 0xFu) != expectedLen)
                                {
                                    complete = false;
                                    break;
                                }
                            }

                            if (!complete)
                                break;
                        }

                        top = baseIdx;
                        keys[top++] = parentBits | (uint)(len - 1);
                    }
                }

                // 4. Materialize already-sorted strings directly from surviving keys.
                var result = new List<string>(top);
                for (int i = 0; i < top; i++)
                {
                    result.Add(UnpackKey(keys[i]));
                }
                return result;
            }
            finally
            {
                ArrayPool<ulong>.Shared.Return(keys);
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static ulong PackAndValidate(string hash, int maxLevel, sbyte[] map)
        {
            int fullLen = hash.Length;
            if (fullLen > Geohasher.MaxPrecision)
                Geohasher.ValidateGeohash(hash);

            int keepLen = fullLen <= maxLevel ? fullLen : maxLevel;
            ulong bits = 0;
            uint badChars = 0;
            int err = 0;

            for (int i = 0; i < keepLen; i++)
            {
                uint c = hash[i];
                badChars |= c;
                int v = map[c & 127u];
                err |= v;
                bits = (bits << 5) | (uint)v;
            }

            if (keepLen < fullLen)
            {
                for (int i = keepLen; i < fullLen; i++)
                {
                    uint c = hash[i];
                    badChars |= c;
                    err |= (int)map[c & 127u];
                }
            }

            if ((badChars >= 128u) | (err < 0))
                Geohasher.ValidateGeohash(hash);

            return (bits << (64 - 5 * keepLen)) | (uint)keepLen;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static string UnpackKey(ulong key)
        {
            int len = (int)(key & 0xFu);
            return string.Create(len, key, static (span, k) =>
            {
                uint[] pairTbl = PairBase32;
                int pairEnd = span.Length & ~1;
                int i = 0;

                while (i < pairEnd)
                {
                    uint pair = pairTbl[(int)(k >> 54)];
                    span[i + 1] = (char)(pair >> 16);
                    span[i] = (char)pair;
                    k <<= 10;
                    i += 2;
                }

                if (i < span.Length)
                {
                    span[i] = SingleBase32[(int)(k >> 59)];
                }
            });
        }

        private static ulong[] Grow(ulong[] current, int count)
        {
            ulong[] next = ArrayPool<ulong>.Shared.Rent(current.Length * 2);
            Array.Copy(current, 0, next, 0, count);
            ArrayPool<ulong>.Shared.Return(current);
            return next;
        }
    }
}

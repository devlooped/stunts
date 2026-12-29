using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Stunts
{
    /// <summary>What the generator needs from a stunt besides its text.</summary>
    [Flags]
    enum StuntCacheFlags
    {
        None = 0,
        /// <summary>The processors left the scaffold unchanged, so nothing is emitted.</summary>
        Unchanged = 1,
        /// <summary>The stunt has no instance constructor (ST006).</summary>
        NoConstructor = 2,
        /// <summary>Generated dispatch still calls MakeGenericMethod after fixups (ST015).</summary>
        RuntimeGenericMethod = 4,
        AotQueryable = 8,
    }

    /// <summary>A cached generation result.</summary>
    sealed class StuntCacheEntry
    {
        const string Header = "stunts-cache 1";
        const byte EncodingRaw = 0;
        const byte EncodingDeflate = 1;
        const byte EncodingNull = 2;
        const int CompressionThreshold = 256;
        static readonly Encoding Utf8 = new UTF8Encoding(false);

        public StuntCacheEntry(StuntCacheFlags flags, IReadOnlyList<string> defaults, string? code)
            => (Flags, Defaults, Code) = (flags, defaults, code);

        public StuntCacheFlags Flags { get; }

        /// <summary>Interfaces whose default implementation class the stunt calls, as <see cref="StuntFingerprint.Name"/>.</summary>
        public IReadOnlyList<string> Defaults { get; }

        /// <summary>The source added for the stunt, before registration nests forwarders in it.</summary>
        public string? Code { get; }

        internal string Write()
        {
            var builder = new StringBuilder()
                .Append(Header).Append('\n')
                .Append("flags ").Append(((int)Flags).ToString(CultureInfo.InvariantCulture)).Append('\n');
            foreach (var name in Defaults)
                builder.Append("default ").Append(name).Append('\n');

            var code = Code ?? "";
            return builder.Append("code ").Append(code.Length.ToString(CultureInfo.InvariantCulture)).Append('\n')
                .Append(code).ToString();
        }

        internal static StuntCacheEntry? Read(string text)
        {
            var position = 0;
            if (Line(text, ref position) != Header)
                return null;

            var flags = StuntCacheFlags.None;
            var defaults = new List<string>();
            while (Line(text, ref position) is string line)
            {
                if (line.StartsWith("flags ", StringComparison.Ordinal) &&
                    int.TryParse(line.Substring(6), NumberStyles.None, CultureInfo.InvariantCulture, out var value))
                    flags = (StuntCacheFlags)value;
                else if (line.StartsWith("default ", StringComparison.Ordinal))
                    defaults.Add(line.Substring(8));
                else if (line.StartsWith("code ", StringComparison.Ordinal) &&
                    int.TryParse(line.Substring(5), NumberStyles.None, CultureInfo.InvariantCulture, out var length))
                    // A length mismatch is a damaged or foreign file: regenerate.
                    return text.Length - position == length
                        ? new StuntCacheEntry(flags, defaults, (flags & (StuntCacheFlags.Unchanged | StuntCacheFlags.NoConstructor)) != 0 ? null : text.Substring(position))
                        : null;
                else
                    return null;
            }

            return null;
        }

        internal byte[] EncodeBinary()
        {
            var hasCode = Code != null && (Flags & (StuntCacheFlags.Unchanged | StuntCacheFlags.NoConstructor)) == 0;
            byte[]? rawBytes = null;
            byte[]? payload = null;
            var encoding = EncodingNull;
            if (hasCode)
            {
                rawBytes = Utf8.GetBytes(Code!);
                if (rawBytes.Length >= CompressionThreshold)
                {
                    using var compressed = new MemoryStream(rawBytes.Length / 2);
                    using (var deflate = new DeflateStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
                        deflate.Write(rawBytes, 0, rawBytes.Length);
                    if (compressed.Length < rawBytes.Length)
                    {
                        payload = compressed.ToArray();
                        encoding = EncodingDeflate;
                    }
                    else
                    {
                        payload = rawBytes;
                        encoding = EncodingRaw;
                    }
                }
                else
                {
                    payload = rawBytes;
                    encoding = EncodingRaw;
                }
            }

            using var stream = new MemoryStream((payload?.Length ?? 0) + 32);
            using var writer = new BinaryWriter(stream, Utf8, leaveOpen: true);
            writer.Write((byte)Flags);
            writer.Write(encoding);
            writer.Write((ushort)Defaults.Count);
            for (var i = 0; i < Defaults.Count; i++)
            {
                var nameBytes = Utf8.GetBytes(Defaults[i]);
                writer.Write((ushort)nameBytes.Length);
                writer.Write(nameBytes);
            }

            if (encoding != EncodingNull)
            {
                writer.Write(rawBytes!.Length);
                writer.Write(payload!.Length);
                writer.Write(payload);
            }

            writer.Flush();
            return stream.ToArray();
        }

        internal static StuntCacheEntry? DecodeBinary(byte[] buffer, int offset, int count)
        {
            if (count < 4 || offset < 0 || offset + count > buffer.Length)
                return null;

            try
            {
                var pos = offset;
                var end = offset + count;

                var flags = (StuntCacheFlags)buffer[pos++];
                var encoding = buffer[pos++];
                var defaultsCount = BitConverter.ToUInt16(buffer, pos);
                pos += 2;

                string[] defaults = defaultsCount == 0 ? Array.Empty<string>() : new string[defaultsCount];
                for (var i = 0; i < defaultsCount; i++)
                {
                    if (pos + 2 > end)
                        return null;
                    var len = BitConverter.ToUInt16(buffer, pos);
                    pos += 2;
                    if (pos + len > end)
                        return null;
                    defaults[i] = Utf8.GetString(buffer, pos, len);
                    pos += len;
                }

                string? code;
                if (encoding == EncodingNull)
                {
                    if (pos != end)
                        return null;
                    code = null;
                }
                else if (encoding == EncodingRaw || encoding == EncodingDeflate)
                {
                    if (pos + 8 > end)
                        return null;
                    var rawLen = BitConverter.ToInt32(buffer, pos);
                    var payloadLen = BitConverter.ToInt32(buffer, pos + 4);
                    pos += 8;
                    if (rawLen < 0 || payloadLen < 0 || pos + payloadLen != end)
                        return null;

                    if (encoding == EncodingRaw)
                    {
                        if (payloadLen != rawLen)
                            return null;
                        code = Utf8.GetString(buffer, pos, rawLen);
                    }
                    else
                    {
                        var inflated = new byte[rawLen];
                        using var input = new MemoryStream(buffer, pos, payloadLen, writable: false);
                        using var deflate = new DeflateStream(input, CompressionMode.Decompress);
                        var totalRead = 0;
                        while (totalRead < rawLen)
                        {
                            var read = deflate.Read(inflated, totalRead, rawLen - totalRead);
                            if (read == 0)
                                return null;
                            totalRead += read;
                        }

                        if (deflate.ReadByte() != -1)
                            return null;

                        code = Utf8.GetString(inflated, 0, rawLen);
                    }

                    if ((flags & (StuntCacheFlags.Unchanged | StuntCacheFlags.NoConstructor)) != 0)
                        code = null;
                }
                else
                {
                    return null;
                }

                return new StuntCacheEntry(flags, defaults, code);
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or ArgumentException or IndexOutOfRangeException)
            {
                return null;
            }
        }

        static string? Line(string text, ref int position)
        {
            var end = text.IndexOf('\n', position);
            if (end < 0)
                return null;

            var line = text.Substring(position, end - position);
            position = end + 1;
            return line;
        }
    }

    /// <summary>
    /// Generation results shared by builds and projects, keyed by <see cref="StuntFingerprint"/>.
    /// Entries are stored in lock-free compressed binary pack files (<c>.spack</c>) under a folder
    /// per generator version in <c>StuntsCacheDir</c>, plus a process-wide in-memory LRU cache
    /// shared across compilations in the same compiler server process.
    /// </summary>
    sealed class StuntCache
    {
        internal const string PackExtension = ".spack";
        const uint PackMagic = 0x314B5053; // "SPK1" little-endian
        const int TrailerSize = 16;
        const int MaxPacksBeforeCompact = 64;

        // Characters of cached code kept in memory before least-recently-used entries are evicted.
        internal const long DefaultMemoryBudget = 256L * 1024 * 1024;
        internal static long MemoryBudget = DefaultMemoryBudget;
        static readonly TimeSpan PruneInterval = TimeSpan.FromDays(1);
        static readonly TimeSpan TouchAge = TimeSpan.FromDays(7);
        static readonly TimeSpan EntryAge = TimeSpan.FromDays(30);
        static readonly TimeSpan VersionAge = TimeSpan.FromDays(7);
        static readonly Encoding Utf8 = new UTF8Encoding(false);

        static readonly ConcurrentDictionary<string, CachedEntry> memory = new(StringComparer.Ordinal);
        static readonly ConcurrentDictionary<string, PackCatalog> catalogs = new(StringComparer.OrdinalIgnoreCase);
        static long memorySize;
        static long accessSequence;
        static int evicting;

        readonly string root;
        readonly string directory;
        readonly PackCatalog catalog;
        int hits;
        int misses;

        readonly struct PackLocation
        {
            public PackLocation(string path, long offset, int length)
                => (Path, Offset, Length) = (path, offset, length);

            public string Path { get; }
            public long Offset { get; }
            public int Length { get; }
        }

        sealed class PackCatalog
        {
            readonly string directory;
            readonly ConcurrentDictionary<string, byte> loadedFiles = new(StringComparer.OrdinalIgnoreCase);
            readonly ConcurrentDictionary<string, PackLocation> locations = new(StringComparer.Ordinal);

            public PackCatalog(string directory) => this.directory = directory;

            public bool TryGetLocation(string key, out PackLocation location)
                => locations.TryGetValue(key, out location);

            public void Register(string packPath, IReadOnlyList<(string Key, long Offset, int Length)> entries, bool overwrite = false)
            {
                for (var i = 0; i < entries.Count; i++)
                {
                    var (key, offset, length) = entries[i];
                    var loc = new PackLocation(packPath, offset, length);
                    if (overwrite)
                        locations[key] = loc;
                    else
                        locations.TryAdd(key, loc);
                }

                loadedFiles.TryAdd(packPath, 0);
            }

            public void RemoveLocation(string key, string packPath)
            {
                if (locations.TryGetValue(key, out var loc) && string.Equals(loc.Path, packPath, StringComparison.OrdinalIgnoreCase))
                    locations.TryRemove(key, out _);
            }

            public void Refresh()
            {
                IEnumerable<string> files;
                try
                {
                    files = Directory.EnumerateFiles(directory, "*" + PackExtension);
                }
                catch (Exception ex) when (IsIOException(ex))
                {
                    return;
                }

                foreach (var file in files)
                {
                    if (loadedFiles.ContainsKey(file))
                        continue;

                    if (TryReadPackIndex(file, out var entries))
                    {
                        for (var i = 0; i < entries.Count; i++)
                        {
                            var (key, offset, length) = entries[i];
                            locations.TryAdd(key, new PackLocation(file, offset, length));
                        }
                    }

                    loadedFiles.TryAdd(file, 0);
                }
            }
        }

        sealed class CachedEntry
        {
            public CachedEntry(StuntCacheEntry entry, long size, long accessOrder, long nowTicks)
            {
                Entry = entry;
                Size = size;
                LastAccessOrder = accessOrder;
                LastDiskTouchTicks = nowTicks;
            }

            public StuntCacheEntry Entry { get; }
            public long Size { get; }
            public long LastAccessOrder;
            public long LastDiskTouchTicks;
        }

        StuntCache(string root, string directory)
        {
            this.root = root;
            this.directory = directory;
            catalog = catalogs.GetOrAdd(directory, static dir => new PackCatalog(dir));
        }

        /// <summary>Opens the cache under <c>StuntsCacheDir</c>, or returns null when it is not set.</summary>
        public static StuntCache? Create(AnalyzerConfigOptions options, string version)
        {
            if (BuildProperties.StuntsCacheDir(options) is not string root)
                return null;

            try
            {
                root = Path.GetFullPath(root);
                var directory = Path.Combine(root, version);
                Directory.CreateDirectory(directory);
                var cache = new StuntCache(root, directory);
                try
                {
                    cache.Prune();
                }
                catch (Exception ex) when (IsIOException(ex))
                {
                }
                return cache;
            }
            catch (Exception ex) when (IsIOException(ex))
            {
                return null;
            }
        }

        public int Hits => hits;

        public int Misses => misses;

        static string MemoryKey(string directory, string key) => directory + "\0" + key;

        /// <summary>
        /// Checks only the in-memory cache without touching disk. Useful inside parallel generation
        /// to pick up stunts finished moments earlier by another project in the same compiler server.
        /// </summary>
        public StuntCacheEntry? TryGetMemory(string key)
        {
            if (memory.TryGetValue(MemoryKey(directory, key), out var cached))
            {
                Volatile.Write(ref cached.LastAccessOrder, Interlocked.Increment(ref accessSequence));
                return cached.Entry;
            }

            return null;
        }

        /// <summary>Converts an earlier batch miss into a hit when another concurrent compilation just cached the key in RAM.</summary>
        public void RecordLiveHit()
        {
            Interlocked.Increment(ref hits);
            Interlocked.Decrement(ref misses);
        }

        /// <summary>Stores an entry in the process-wide in-memory cache immediately.</summary>
        public void Remember(string key, StuntCacheEntry entry)
            => RememberInternal(MemoryKey(directory, key), entry);

        public StuntCacheEntry? Get(string key)
        {
            var memKey = MemoryKey(directory, key);
            if (memory.TryGetValue(memKey, out var cached))
            {
                Volatile.Write(ref cached.LastAccessOrder, Interlocked.Increment(ref accessSequence));
                Interlocked.Increment(ref hits);
                return cached.Entry;
            }

            if (!catalog.TryGetLocation(key, out var location))
            {
                catalog.Refresh();
                if (!catalog.TryGetLocation(key, out location))
                {
                    Interlocked.Increment(ref misses);
                    return null;
                }
            }

            StuntCacheEntry? entry = null;
            try
            {
                using var stream = new FileStream(location.Path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 4096);
                if (location.Offset + location.Length <= stream.Length)
                {
                    var buffer = new byte[location.Length];
                    stream.Position = location.Offset;
                    if (ReadExact(stream, buffer, 0, location.Length))
                        entry = StuntCacheEntry.DecodeBinary(buffer, 0, location.Length);
                }

                TouchPack(location.Path);
            }
            catch (Exception ex) when (IsIOException(ex))
            {
                catalog.RemoveLocation(key, location.Path);
                Interlocked.Increment(ref misses);
                return null;
            }

            if (entry == null)
            {
                catalog.RemoveLocation(key, location.Path);
                Interlocked.Increment(ref misses);
                return null;
            }

            RememberInternal(memKey, entry);
            Interlocked.Increment(ref hits);
            return entry;
        }

        /// <summary>
        /// Reads many keys at once: resolves RAM hits first, then opens each referenced pack file
        /// once in ascending offset order and decodes entries in parallel.
        /// </summary>
        public StuntCacheEntry?[] GetBatch(IReadOnlyList<string> keys, CancellationToken cancellationToken)
        {
            var count = keys.Count;
            var results = new StuntCacheEntry?[count];
            if (count == 0)
                return results;

            List<int>? missing = null;
            var memHits = 0;
            for (var i = 0; i < count; i++)
            {
                var memKey = MemoryKey(directory, keys[i]);
                if (memory.TryGetValue(memKey, out var cached))
                {
                    Volatile.Write(ref cached.LastAccessOrder, Interlocked.Increment(ref accessSequence));
                    results[i] = cached.Entry;
                    memHits++;
                }
                else
                {
                    (missing ??= new List<int>()).Add(i);
                }
            }

            if (memHits > 0)
                Interlocked.Add(ref hits, memHits);

            if (missing == null)
                return results;

            // Check catalog; refresh once if any key isn't indexed yet.
            var needsRefresh = false;
            for (var i = 0; i < missing.Count; i++)
            {
                if (!catalog.TryGetLocation(keys[missing[i]], out _))
                {
                    needsRefresh = true;
                    break;
                }
            }

            if (needsRefresh)
                catalog.Refresh();

            Dictionary<string, List<(int Index, string Key, long Offset, int Length)>>? byPack = null;
            var diskMisses = 0;
            for (var i = 0; i < missing.Count; i++)
            {
                var idx = missing[i];
                var key = keys[idx];
                if (catalog.TryGetLocation(key, out var loc))
                {
                    byPack ??= new Dictionary<string, List<(int, string, long, int)>>(StringComparer.OrdinalIgnoreCase);
                    if (!byPack.TryGetValue(loc.Path, out var list))
                        byPack.Add(loc.Path, list = new List<(int, string, long, int)>());
                    list.Add((idx, key, loc.Offset, loc.Length));
                }
                else
                {
                    diskMisses++;
                }
            }

            if (byPack == null)
            {
                if (diskMisses > 0)
                    Interlocked.Add(ref misses, diskMisses);
                return results;
            }

            var rawRecords = new List<(int Index, string Key, string PackPath, byte[] Data, int Offset, int Length)>(missing.Count - diskMisses);
            foreach (var pair in byPack)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var packPath = pair.Key;
                var items = pair.Value;
                items.Sort(static (a, b) => a.Offset.CompareTo(b.Offset));

                try
                {
                    using var stream = new FileStream(packPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 131072, FileOptions.SequentialScan);
                    var fileLen = stream.Length;

                    // Coalesce nearby reads (gap <= 64 KB) into larger sequential chunks.
                    var i = 0;
                    while (i < items.Count)
                    {
                        var startOffset = items[i].Offset;
                        var endOffset = startOffset + items[i].Length;
                        if (endOffset > fileLen)
                        {
                            catalog.RemoveLocation(items[i].Key, packPath);
                            diskMisses++;
                            i++;
                            continue;
                        }

                        var j = i + 1;
                        while (j < items.Count)
                        {
                            var nextStart = items[j].Offset;
                            var nextEnd = nextStart + items[j].Length;
                            if (nextEnd > fileLen || nextStart - endOffset > 65536 || nextEnd - startOffset > 4 * 1024 * 1024)
                                break;
                            endOffset = Math.Max(endOffset, nextEnd);
                            j++;
                        }

                        var chunkLen = (int)(endOffset - startOffset);
                        var chunk = new byte[chunkLen];
                        stream.Position = startOffset;
                        if (!ReadExact(stream, chunk, 0, chunkLen))
                        {
                            for (var k = i; k < j; k++)
                            {
                                catalog.RemoveLocation(items[k].Key, packPath);
                                diskMisses++;
                            }
                        }
                        else
                        {
                            for (var k = i; k < j; k++)
                            {
                                var item = items[k];
                                rawRecords.Add((item.Index, item.Key, packPath, chunk, (int)(item.Offset - startOffset), item.Length));
                            }
                        }

                        i = j;
                    }

                    TouchPack(packPath);
                }
                catch (Exception ex) when (IsIOException(ex))
                {
                    for (var k = 0; k < items.Count; k++)
                        catalog.RemoveLocation(items[k].Key, packPath);
                    diskMisses += items.Count;
                }
            }

            if (rawRecords.Count > 0)
            {
                var decodedHits = 0;
                var decodedMisses = 0;
                if (rawRecords.Count >= 16)
                {
                    var parallel = new ParallelOptions { CancellationToken = cancellationToken };
                    Parallel.For(0, rawRecords.Count, parallel, i =>
                    {
                        var rec = rawRecords[i];
                        var entry = StuntCacheEntry.DecodeBinary(rec.Data, rec.Offset, rec.Length);
                        if (entry != null)
                        {
                            results[rec.Index] = entry;
                            RememberInternal(MemoryKey(directory, rec.Key), entry);
                            Interlocked.Increment(ref decodedHits);
                        }
                        else
                        {
                            catalog.RemoveLocation(rec.Key, rec.PackPath);
                            Interlocked.Increment(ref decodedMisses);
                        }
                    });
                }
                else
                {
                    for (var i = 0; i < rawRecords.Count; i++)
                    {
                        var rec = rawRecords[i];
                        var entry = StuntCacheEntry.DecodeBinary(rec.Data, rec.Offset, rec.Length);
                        if (entry != null)
                        {
                            results[rec.Index] = entry;
                            RememberInternal(MemoryKey(directory, rec.Key), entry);
                            decodedHits++;
                        }
                        else
                        {
                            catalog.RemoveLocation(rec.Key, rec.PackPath);
                            decodedMisses++;
                        }
                    }
                }

                if (decodedHits > 0)
                    Interlocked.Add(ref hits, decodedHits);
                diskMisses += decodedMisses;
            }

            if (diskMisses > 0)
                Interlocked.Add(ref misses, diskMisses);

            return results;
        }

        public void Add(string key, StuntCacheEntry entry)
            => AddBatch(new[] { new KeyValuePair<string, StuntCacheEntry>(key, entry) }, CancellationToken.None);

        /// <summary>
        /// Persists all <paramref name="entries"/> into a single atomic <c>.spack</c> file
        /// and updates both the in-memory cache and pack catalog.
        /// </summary>
        public void AddBatch(IReadOnlyList<KeyValuePair<string, StuntCacheEntry>> entries, CancellationToken cancellationToken)
        {
            if (entries.Count == 0)
                return;

            // Deduplicate keys and ensure every entry is remembered in memory.
            var unique = new List<KeyValuePair<string, StuntCacheEntry>>(entries.Count);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 0; i < entries.Count; i++)
            {
                var pair = entries[i];
                RememberInternal(MemoryKey(directory, pair.Key), pair.Value);
                if (seen.Add(pair.Key) && !catalog.TryGetLocation(pair.Key, out _))
                    unique.Add(pair);
            }

            if (unique.Count == 0)
                return;

            var encoded = new byte[unique.Count][];
            if (unique.Count >= 16)
            {
                var parallel = new ParallelOptions { CancellationToken = cancellationToken };
                Parallel.For(0, unique.Count, parallel, i => encoded[i] = unique[i].Value.EncodeBinary());
            }
            else
            {
                for (var i = 0; i < unique.Count; i++)
                    encoded[i] = unique[i].Value.EncodeBinary();
            }

            var packName = Guid.NewGuid().ToString("N") + PackExtension;
            var packPath = Path.Combine(directory, packName);
            WritePackFile(packPath, unique, encoded, catalog);
        }

        static bool WritePackFile(
            string packPath,
            IReadOnlyList<KeyValuePair<string, StuntCacheEntry>> entries,
            byte[][] encoded,
            PackCatalog? catalog,
            bool overwriteCatalog = false)
        {
            var tempPath = packPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                var indexEntries = new List<(string Key, long Offset, int Length)>(entries.Count);
                using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 131072))
                using (var writer = new BinaryWriter(stream, Utf8, leaveOpen: true))
                {
                    writer.Write(PackMagic);
                    long offset = 4;
                    for (var i = 0; i < entries.Count; i++)
                    {
                        var data = encoded[i];
                        writer.Write(data);
                        indexEntries.Add((entries[i].Key, offset, data.Length));
                        offset += data.Length;
                    }

                    var indexOffset = offset;
                    for (var i = 0; i < indexEntries.Count; i++)
                    {
                        var (key, entryOffset, entryLength) = indexEntries[i];
                        var keyBytes = Utf8.GetBytes(key);
                        writer.Write((ushort)keyBytes.Length);
                        writer.Write(keyBytes);
                        writer.Write(entryOffset);
                        writer.Write(entryLength);
                    }

                    writer.Write(indexOffset);
                    writer.Write(indexEntries.Count);
                    writer.Write(PackMagic);
                    writer.Flush();
                }

                try
                {
                    File.Move(tempPath, packPath);
                }
                catch (IOException)
                {
                    try { File.Delete(tempPath); } catch (Exception e) when (IsIOException(e)) { }
                    return false;
                }

                catalog?.Register(packPath, indexEntries, overwriteCatalog);
                return true;
            }
            catch (Exception ex) when (IsIOException(ex))
            {
                try { File.Delete(tempPath); } catch (Exception e) when (IsIOException(e)) { }
                return false;
            }
        }

        internal static bool TryReadPackIndex(string packPath, out List<(string Key, long Offset, int Length)> entries)
        {
            entries = new List<(string, long, int)>();
            try
            {
                using var stream = new FileStream(packPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 4096);
                var fileLen = stream.Length;
                if (fileLen < 4 + TrailerSize)
                    return false;

                var header = new byte[4];
                if (!ReadExact(stream, header, 0, 4) || BitConverter.ToUInt32(header, 0) != PackMagic)
                    return false;

                var trailer = new byte[TrailerSize];
                stream.Position = fileLen - TrailerSize;
                if (!ReadExact(stream, trailer, 0, TrailerSize))
                    return false;

                var indexOffset = BitConverter.ToInt64(trailer, 0);
                var entryCount = BitConverter.ToInt32(trailer, 8);
                var trailerMagic = BitConverter.ToUInt32(trailer, 12);
                if (trailerMagic != PackMagic || entryCount < 0 || indexOffset < 4 || indexOffset > fileLen - TrailerSize)
                    return false;

                var indexLen = (int)(fileLen - TrailerSize - indexOffset);
                var indexBuf = new byte[indexLen];
                stream.Position = indexOffset;
                if (!ReadExact(stream, indexBuf, 0, indexLen))
                    return false;

                entries = new List<(string, long, int)>(entryCount);
                var pos = 0;
                for (var i = 0; i < entryCount; i++)
                {
                    if (pos + 2 > indexLen)
                        return false;
                    var keyLen = BitConverter.ToUInt16(indexBuf, pos);
                    pos += 2;
                    if (pos + keyLen + 12 > indexLen)
                        return false;
                    var key = Utf8.GetString(indexBuf, pos, keyLen);
                    pos += keyLen;
                    var offset = BitConverter.ToInt64(indexBuf, pos);
                    var length = BitConverter.ToInt32(indexBuf, pos + 8);
                    pos += 12;

                    if (offset < 4 || length <= 0 || offset + length > indexOffset)
                        return false;

                    entries.Add((key, offset, length));
                }

                return pos == indexLen;
            }
            catch (Exception ex) when (IsIOException(ex))
            {
                return false;
            }
        }

        /// <summary>Reads all entries from a single <c>.spack</c> file. Used by compaction and tests.</summary>
        internal static Dictionary<string, StuntCacheEntry> ReadAllEntries(string packPath)
        {
            var result = new Dictionary<string, StuntCacheEntry>(StringComparer.Ordinal);
            if (!TryReadPackIndex(packPath, out var index))
                return result;

            try
            {
                using var stream = new FileStream(packPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 131072, FileOptions.SequentialScan);
                foreach (var (key, offset, length) in index)
                {
                    var buffer = new byte[length];
                    stream.Position = offset;
                    if (ReadExact(stream, buffer, 0, length) &&
                        StuntCacheEntry.DecodeBinary(buffer, 0, length) is StuntCacheEntry entry)
                        result[key] = entry;
                }
            }
            catch (Exception ex) when (IsIOException(ex))
            {
            }

            return result;
        }

        /// <summary>Rewrites a <c>.spack</c> file with the given entries. Used by tests.</summary>
        internal static void RewritePack(string packPath, IReadOnlyList<KeyValuePair<string, StuntCacheEntry>> entries)
        {
            var encoded = new byte[entries.Count][];
            for (var i = 0; i < entries.Count; i++)
                encoded[i] = entries[i].Value.EncodeBinary();

            var tempPath = packPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            if (WritePackFile(tempPath, entries, encoded, null))
            {
                File.Delete(packPath);
                File.Move(tempPath, packPath);
            }
        }

        /// <summary>Drops the in-memory entries and pack catalog, so the next reads come from disk.</summary>
        internal static void ClearMemory()
        {
            memory.Clear();
            catalogs.Clear();
            Interlocked.Exchange(ref memorySize, 0);
        }

        internal static bool IsInMemory(string directory, string key)
            => memory.ContainsKey(MemoryKey(Path.GetFullPath(directory), key));

        static void RememberInternal(string memKey, StuntCacheEntry entry)
        {
            var size = entry.Code?.Length ?? 0;
            var cached = new CachedEntry(entry, size, Interlocked.Increment(ref accessSequence), DateTime.UtcNow.Ticks);
            if (memory.TryAdd(memKey, cached) &&
                Interlocked.Add(ref memorySize, size) > Volatile.Read(ref MemoryBudget))
                Evict();
        }

        static void Evict()
        {
            if (Interlocked.CompareExchange(ref evicting, 1, 0) != 0)
                return;

            try
            {
                var budget = Volatile.Read(ref MemoryBudget);
                if (Volatile.Read(ref memorySize) <= budget)
                    return;

                var target = (budget * 3) / 4;
                var entries = memory.ToArray();
                Array.Sort(entries, static (a, b) =>
                    Volatile.Read(ref a.Value.LastAccessOrder).CompareTo(Volatile.Read(ref b.Value.LastAccessOrder)));

                foreach (var pair in entries)
                {
                    if (Volatile.Read(ref memorySize) <= target)
                        break;

                    if (memory.TryRemove(pair.Key, out var removed))
                        Interlocked.Add(ref memorySize, -removed.Size);
                }
            }
            finally
            {
                Volatile.Write(ref evicting, 0);
            }
        }

        static void TouchPack(string packPath)
        {
            try
            {
                var now = DateTime.UtcNow;
                if (now - File.GetLastWriteTimeUtc(packPath) > TouchAge)
                    File.SetLastWriteTimeUtc(packPath, now);
            }
            catch (Exception ex) when (IsIOException(ex))
            {
            }
        }

        static bool ReadExact(Stream stream, byte[] buffer, int offset, int count)
        {
            var total = 0;
            while (total < count)
            {
                var read = stream.Read(buffer, offset + total, count - total);
                if (read == 0)
                    return false;
                total += read;
            }

            return true;
        }

        // At most once a day: entries not read for a month, temporary files, old version folders,
        // and pack compaction when many small pack files accumulate.
        void Prune()
        {
            var marker = Path.Combine(root, ".pruned");
            var now = DateTime.UtcNow;
            if (File.Exists(marker) && now - File.GetLastWriteTimeUtc(marker) < PruneInterval)
                return;

            var tempMarker = marker + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(tempMarker, now.ToString("o", CultureInfo.InvariantCulture));
                try { File.Delete(marker); } catch (Exception ex) when (IsIOException(ex)) { }
                File.Move(tempMarker, marker);
            }
            catch (Exception ex) when (IsIOException(ex))
            {
                try { File.Delete(tempMarker); } catch (Exception e) when (IsIOException(e)) { }
                return;
            }

            foreach (var version in Directory.EnumerateDirectories(root))
            {
                try
                {
                    if (!string.Equals(version, directory, StringComparison.OrdinalIgnoreCase) &&
                        now - Directory.GetLastWriteTimeUtc(version) > VersionAge)
                    {
                        Directory.Delete(version, true);
                        continue;
                    }

                    foreach (var file in Directory.EnumerateFiles(version))
                    {
                        var age = now - File.GetLastWriteTimeUtc(file);
                        if (file.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) ? age > PruneInterval : age > EntryAge)
                            File.Delete(file);
                    }
                }
                catch (Exception ex) when (IsIOException(ex))
                {
                }
            }

            CompactIfNeeded();
        }

        internal void CompactIfNeeded(int threshold = MaxPacksBeforeCompact)
        {
            string[] packs;
            try
            {
                packs = Directory.GetFiles(directory, "*" + PackExtension);
            }
            catch (Exception ex) when (IsIOException(ex))
            {
                return;
            }

            if (packs.Length <= threshold)
                return;

            var merged = new Dictionary<string, StuntCacheEntry>(StringComparer.Ordinal);
            foreach (var pack in packs)
            {
                foreach (var pair in ReadAllEntries(pack))
                    merged[pair.Key] = pair.Value;
            }

            if (merged.Count > 0)
            {
                var list = new List<KeyValuePair<string, StuntCacheEntry>>(merged);
                var encoded = new byte[list.Count][];
                for (var i = 0; i < list.Count; i++)
                    encoded[i] = list[i].Value.EncodeBinary();

                var compactedPath = Path.Combine(directory, Guid.NewGuid().ToString("N") + PackExtension);
                if (!WritePackFile(compactedPath, list, encoded, catalog, overwriteCatalog: true))
                    return;
            }

            foreach (var pack in packs)
            {
                try { File.Delete(pack); } catch (Exception ex) when (IsIOException(ex)) { }
            }
        }

        static bool IsIOException(Exception ex)
            => ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or NotSupportedException or ArgumentException;
    }
}

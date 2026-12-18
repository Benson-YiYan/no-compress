using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using System.Text;

namespace NoCompress.Core;

public static class ZipExtractor
{
    private const int BufferSize = 1024 * 1024;

    private enum EntryKind
    {
        Directory,
        RegularFile,
        SymbolicLink,
    }

    private sealed record CentralEntry(
        string Name,
        string NormalizedPath,
        ushort Flags,
        ushort Method,
        uint Crc,
        ulong CompressedSize,
        ulong UncompressedSize,
        ulong LocalOffset,
        uint ExternalAttributes,
        ushort DosTime,
        ushort DosDate,
        EntryKind Kind)
    {
        public string TopLevelName => NormalizedPath.Split('/', 2)[0];
    }

    private sealed class ZipReader : IDisposable
    {
        private readonly FileStream _stream;
        public string Path { get; }
        public long Length => _stream.Length;
        public ulong ArchiveSize => (ulong)_stream.Length;
        public IReadOnlyList<CentralEntry> Entries { get; }

        public ZipReader(string path)
        {
            Path = path;
            _stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 1024);
            if (_stream.Length < 22) throw new NoCompressException("不是完整的 ZIP 文件。");

            var tailSize = (int)Math.Min(_stream.Length, 65_557);
            var tailStart = _stream.Length - tailSize;
            var tail = ReadAt((ulong)tailStart, tailSize);
            var eocdIndex = -1;
            for (var index = tail.Length - 22; index >= 0; index--)
            {
                if (U32(tail, index) != 0x06054b50) continue;
                var commentLength = U16(tail, index + 20);
                if (index + 22 + commentLength == tail.Length)
                {
                    eocdIndex = index;
                    break;
                }
            }
            if (eocdIndex < 0)
                throw new NoCompressException("找不到 ZIP 目录结尾；文件可能已损坏。");

            var eocdAbsolute = tailStart + eocdIndex;
            ulong entryCount = U16(tail, eocdIndex + 10);
            ulong directorySize = U32(tail, eocdIndex + 12);
            ulong directoryOffset = U32(tail, eocdIndex + 16);

            if (eocdAbsolute >= 20)
            {
                var locator = ReadAt((ulong)(eocdAbsolute - 20), 20);
                if (U32(locator, 0) == 0x07064b50)
                {
                    var z64Offset = U64(locator, 8);
                    var record = ReadAt(z64Offset, 56);
                    if (U32(record, 0) != 0x06064b50)
                        throw new NoCompressException("ZIP64 目录记录损坏。");
                    if (U64(record, 4) < 44)
                        throw new NoCompressException("ZIP64 目录记录长度异常。");
                    entryCount = U64(record, 32);
                    directorySize = U64(record, 40);
                    directoryOffset = U64(record, 48);
                }
            }

            if (directoryOffset > (ulong)_stream.Length
                || directorySize > (ulong)_stream.Length - directoryOffset
                || entryCount > int.MaxValue)
                throw new NoCompressException("ZIP 中央目录位置异常。");

            var entries = new List<CentralEntry>((int)Math.Min(entryCount, 100_000));
            var position = directoryOffset;
            var directoryEnd = directoryOffset + directorySize;
            for (ulong index = 0; index < entryCount; index++)
            {
                if (position + 46 > directoryEnd)
                    throw new NoCompressException("ZIP 中央目录提前结束。");
                var fixedRecord = ReadAt(position, 46);
                if (U32(fixedRecord, 0) != 0x02014b50)
                    throw new NoCompressException($"ZIP 中央目录签名异常（第 {index + 1} 项）。");

                var flags = U16(fixedRecord, 8);
                var method = U16(fixedRecord, 10);
                var dosTime = U16(fixedRecord, 12);
                var dosDate = U16(fixedRecord, 14);
                var crc = U32(fixedRecord, 16);
                var compressed32 = U32(fixedRecord, 20);
                var uncompressed32 = U32(fixedRecord, 24);
                var nameLength = U16(fixedRecord, 28);
                var extraLength = U16(fixedRecord, 30);
                var commentLength = U16(fixedRecord, 32);
                var external = U32(fixedRecord, 38);
                var local32 = U32(fixedRecord, 42);
                var variable = ReadAt(position + 46, nameLength + extraLength + commentLength);
                var name = Encoding.UTF8.GetString(variable, 0, nameLength);
                if (string.IsNullOrEmpty(name) || name.Contains('\0'))
                    throw new NoCompressException("ZIP 里有空文件名或非法文件名。");
                var extra = variable.AsSpan(nameLength, extraLength).ToArray();

                ulong compressed = compressed32;
                ulong uncompressed = uncompressed32;
                ulong localOffset = local32;
                if (compressed32 == uint.MaxValue || uncompressed32 == uint.MaxValue || local32 == uint.MaxValue)
                {
                    var fields = ReadZip64Extra(
                        extra,
                        uncompressed32 == uint.MaxValue,
                        compressed32 == uint.MaxValue,
                        local32 == uint.MaxValue);
                    var cursor = 0;
                    if (uncompressed32 == uint.MaxValue) uncompressed = fields[cursor++];
                    if (compressed32 == uint.MaxValue) compressed = fields[cursor++];
                    if (local32 == uint.MaxValue) localOffset = fields[cursor];
                }

                var normalized = NormalizeArchivePath(name);
                var unixMode = (ushort)((external >> 16) & 0xFFFF);
                var type = (ushort)(unixMode & 0o170000);
                EntryKind kind;
                if (name.EndsWith('/') || type == 0o040000 || ((external & 0x10) != 0 && type == 0))
                    kind = EntryKind.Directory;
                else if (type == 0o120000)
                    kind = EntryKind.SymbolicLink;
                else
                    kind = EntryKind.RegularFile;

                entries.Add(new CentralEntry(
                    name,
                    normalized,
                    flags,
                    method,
                    crc,
                    compressed,
                    uncompressed,
                    localOffset,
                    external,
                    dosTime,
                    dosDate,
                    kind));
                position += 46UL + (ulong)(nameLength + extraLength + commentLength);
            }
            Entries = entries;
        }

        public byte[] ReadAt(ulong position, int count)
        {
            if (count < 0 || position > (ulong)_stream.Length || (ulong)count > (ulong)_stream.Length - position)
                throw new NoCompressException("ZIP 被截断了。");
            var data = new byte[count];
            _stream.Position = (long)position;
            var received = 0;
            while (received < count)
            {
                var read = _stream.Read(data, received, count - received);
                if (read <= 0) throw new NoCompressException("ZIP 意外结束。");
                received += read;
            }
            return data;
        }

        public void Dispose() => _stream.Dispose();
    }

    private static IReadOnlyList<ulong> ReadZip64Extra(
        ReadOnlySpan<byte> extra,
        bool needsUncompressed,
        bool needsCompressed,
        bool needsOffset)
    {
        var cursor = 0;
        while (cursor + 4 <= extra.Length)
        {
            var identifier = BinaryPrimitives.ReadUInt16LittleEndian(extra.Slice(cursor, 2));
            var size = BinaryPrimitives.ReadUInt16LittleEndian(extra.Slice(cursor + 2, 2));
            cursor += 4;
            if (cursor + size > extra.Length) break;
            if (identifier == 0x0001)
            {
                var valueCursor = cursor;
                var values = new List<ulong>();
                foreach (var needed in new[] { needsUncompressed, needsCompressed, needsOffset })
                {
                    if (!needed) continue;
                    if (valueCursor + 8 > cursor + size)
                        throw new NoCompressException("ZIP64 扩展字段长度不足。");
                    values.Add(BinaryPrimitives.ReadUInt64LittleEndian(extra.Slice(valueCursor, 8)));
                    valueCursor += 8;
                }
                return values;
            }
            cursor += size;
        }
        throw new NoCompressException("ZIP64 条目缺少扩展字段。");
    }

    public static ExtractionResult Extract(
        string archivePath,
        string? destinationDirectory = null,
        OperationControl? control = null,
        IProgress<OperationProgress>? progress = null)
    {
        var started = Stopwatch.StartNew();
        var meter = new ProgressMeter();
        var archive = Path.GetFullPath(archivePath);
        var destination = Path.GetFullPath(destinationDirectory ?? Path.GetDirectoryName(archive)
            ?? throw new NoCompressException("找不到解膨位置。"));
        if (!File.Exists(archive)) throw new NoCompressException($"找不到：{archive}");
        if (!Directory.Exists(destination)) throw new NoCompressException($"找不到解膨文件夹：{destination}");

        control?.Checkpoint();
        progress?.Report(meter.Snapshot(0, 0, "正在读取膨胀包的 ZIP 目录…", 0, 0, null, 0.01));

        using var reader = new ZipReader(archive);
        if (reader.Entries.Count == 0)
            throw new NoCompressException("这个 ZIP 里没有可解膨的项目。");
        if (reader.Entries.Any(entry => entry.Kind == EntryKind.SymbolicLink))
            throw new NoCompressException("Windows 版暂不恢复 ZIP 中的 Unix 符号链接。");
        if (reader.Entries.Any(entry => (entry.Flags & 1) != 0))
            throw new NoCompressException("ZIP 已加密，请先用 Windows 资源管理器或 7-Zip 输入密码解压。");
        if (reader.Entries.Any(entry => entry.Method is not (0 or 8)))
            throw new NoCompressException("暂不支持该 ZIP 的压缩算法，请用 Windows 自带解压或 7-Zip。");

        ulong totalBytes = 0;
        foreach (var entry in reader.Entries.Where(entry => entry.Kind != EntryKind.Directory))
            totalBytes = checked(totalBytes + entry.UncompressedSize);
        var ratio = totalBytes > 0 ? (double)reader.ArchiveSize / totalBytes * 100.0 : (double?)null;
        var totalItems = reader.Entries.Count;
        CheckFreeSpace(destination, totalBytes);

        var staging = Path.Combine(destination, $".nocompress-extract-{Guid.NewGuid():N}.tmp");
        var stagingCreated = false;
        var moved = new List<(string From, string To)>();
        var dirs = new List<(string Relative, DateTime Modified)>();

        try
        {
            Directory.CreateDirectory(staging);
            stagingCreated = true;
            var stagingFull = Path.GetFullPath(staging);
            var stagingRoot = stagingFull.EndsWith(Path.DirectorySeparatorChar)
                ? stagingFull
                : stagingFull + Path.DirectorySeparatorChar;
            var topLevelOrder = reader.Entries
                .Select(entry => entry.TopLevelName)
                .Distinct()
                .ToList();

            ulong completedBytes = 0;
            var completedItems = 0;
            var buffer = new byte[BufferSize];
            progress?.Report(meter.Snapshot(
                0,
                totalBytes,
                $"目录读完：共 {totalItems} 项，开始解膨…",
                0,
                totalItems,
                ratio,
                0.05));

            for (var index = 0; index < reader.Entries.Count; index++)
            {
                control?.Checkpoint();
                var entry = reader.Entries[index];
                var relative = entry.NormalizedPath.Replace('/', Path.DirectorySeparatorChar);
                var target = Path.GetFullPath(Path.Combine(stagingFull, relative));
                if (!target.StartsWith(stagingRoot, StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(target, stagingFull, StringComparison.OrdinalIgnoreCase))
                    throw new NoCompressException($"ZIP 里有越界路径：{entry.Name}");

                if (entry.Kind == EntryKind.Directory)
                {
                    Directory.CreateDirectory(target);
                    dirs.Add((entry.NormalizedPath, FromDos(entry.DosTime, entry.DosDate)));
                }
                else
                {
                    var parent = Path.GetDirectoryName(target);
                    if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                    using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, BufferSize);
                    var local = reader.ReadAt(entry.LocalOffset, 30);
                    if (U32(local, 0) != 0x04034b50)
                        throw new NoCompressException($"本文件头签名异常：{entry.NormalizedPath}");
                    var nameLength = U16(local, 26);
                    var extraLength = U16(local, 28);
                    var dataStart = entry.LocalOffset + 30UL + (ulong)nameLength + extraLength;
                    if (dataStart > (ulong)reader.Length
                        || entry.CompressedSize > (ulong)reader.Length - dataStart)
                        throw new NoCompressException($"压缩数据超出 ZIP 范围：{entry.NormalizedPath}");

                    var crc = CopyEntry(
                        entry,
                        reader,
                        dataStart,
                        output,
                        buffer,
                        control,
                        added =>
                        {
                            var done = completedBytes + added;
                            progress?.Report(meter.Snapshot(
                                done,
                                totalBytes,
                                $"正在解膨 {entry.NormalizedPath} · {index + 1}/{totalItems}",
                                completedItems,
                                totalItems,
                                ratio));
                        });
                    if (crc != entry.Crc)
                        throw new NoCompressException($"CRC 校验失败：{entry.NormalizedPath}");
                    output.Flush(flushToDisk: true);
                    File.SetLastWriteTime(target, FromDos(entry.DosTime, entry.DosDate));
                }

                completedItems++;
                if (entry.Kind != EntryKind.Directory)
                    completedBytes += entry.UncompressedSize;
                progress?.Report(meter.Snapshot(
                    completedBytes,
                    totalBytes,
                    $"已解膨 {completedItems}/{totalItems} 项 · {entry.NormalizedPath}",
                    completedItems,
                    totalItems,
                    ratio));
            }

            var mapping = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var top in topLevelOrder)
            {
                control?.Checkpoint();
                var relative = top.Replace('/', Path.DirectorySeparatorChar);
                var source = Path.Combine(stagingFull, relative);
                if (!File.Exists(source) && !Directory.Exists(source)) continue;
                var target = UniqueExtractedPath(destination, top, Directory.Exists(source));
                if (Directory.Exists(source)) Directory.Move(source, target);
                else File.Move(source, target, overwrite: false);
                mapping[top] = target;
                moved.Add((source, target));
            }

            foreach (var directory in dirs)
            {
                if (!mapping.TryGetValue(directory.Relative.Split('/', 2)[0], out var basePath)) continue;
                var remainder = directory.Relative.Contains('/')
                    ? directory.Relative[(directory.Relative.IndexOf('/') + 1)..].Replace('/', Path.DirectorySeparatorChar)
                    : "";
                var finalPath = string.IsNullOrEmpty(remainder) ? basePath : Path.Combine(basePath, remainder);
                if (Directory.Exists(finalPath)) Directory.SetLastWriteTime(finalPath, directory.Modified);
            }

            TryDeleteDirectory(staging);
            stagingCreated = false;
            var outputs = topLevelOrder.Where(mapping.ContainsKey).Select(key => mapping[key]).ToList();
            progress?.Report(meter.Snapshot(
                totalBytes,
                totalBytes,
                $"解膨完成：{outputs.Count} 项，全部回到原来的样子。",
                totalItems,
                totalItems,
                ratio,
                1.0));
            return new ExtractionResult(
                archive,
                outputs,
                reader.ArchiveSize,
                totalBytes,
                totalItems,
                started.Elapsed);
        }
        catch
        {
            foreach (var pair in moved.AsEnumerable().Reverse())
            {
                try
                {
                    if (Directory.Exists(pair.To)) Directory.Move(pair.To, pair.From);
                    else if (File.Exists(pair.To)) File.Move(pair.To, pair.From, overwrite: false);
                }
                catch { /* best effort rollback */ }
            }
            if (stagingCreated) TryDeleteDirectory(staging);
            throw;
        }
    }

    private static uint CopyEntry(
        CentralEntry entry,
        ZipReader reader,
        ulong dataStart,
        Stream output,
        byte[] buffer,
        OperationControl? control,
        Action<ulong>? progress)
    {
        uint crc = 0;
        if (entry.Method == 0)
        {
            if (entry.CompressedSize != entry.UncompressedSize)
                throw new NoCompressException($"存储条目大小不一致：{entry.NormalizedPath}");
            ulong copied = 0;
            while (copied < entry.CompressedSize)
            {
                control?.Checkpoint();
                var amount = (int)Math.Min((ulong)buffer.Length, entry.CompressedSize - copied);
                var chunk = reader.ReadAt(dataStart + copied, amount);
                output.Write(chunk, 0, chunk.Length);
                crc = Crc32.Update(crc, chunk);
                copied += (ulong)chunk.Length;
                progress?.Invoke((ulong)chunk.Length);
            }
            return crc;
        }

        if (entry.Method == 8)
        {
            using var bounded = new BoundedReadStream(reader, dataStart, entry.CompressedSize);
            using var deflate = new DeflateStream(bounded, CompressionMode.Decompress);
            ulong totalOut = 0;
            while (true)
            {
                control?.Checkpoint();
                var read = deflate.Read(buffer, 0, buffer.Length);
                if (read <= 0) break;
                if (totalOut + (ulong)read > entry.UncompressedSize)
                    throw new NoCompressException($"Deflate 数据超过声明大小：{entry.NormalizedPath}");
                output.Write(buffer, 0, read);
                crc = Crc32.Update(crc, buffer.AsSpan(0, read));
                totalOut += (ulong)read;
                progress?.Invoke((ulong)read);
            }
            if (totalOut != entry.UncompressedSize)
                throw new NoCompressException($"解压后大小不符：{entry.NormalizedPath}");
            return crc;
        }

        throw new NoCompressException($"不支持压缩算法 {entry.Method}：{entry.NormalizedPath}");
    }

    private sealed class BoundedReadStream : Stream
    {
        private readonly ZipReader _reader;
        private readonly ulong _start;
        private readonly ulong _length;
        private ulong _position;

        public BoundedReadStream(ZipReader reader, ulong start, ulong length)
        {
            _reader = reader;
            _start = start;
            _length = length;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => (long)_length;
        public override long Position { get => (long)_position; set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_position >= _length) return 0;
            var amount = (int)Math.Min((ulong)count, _length - _position);
            var chunk = _reader.ReadAt(_start + _position, amount);
            Buffer.BlockCopy(chunk, 0, buffer, offset, chunk.Length);
            _position += (ulong)chunk.Length;
            return chunk.Length;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private static string NormalizeArchivePath(string raw)
    {
        var normalized = raw.Replace('\\', '/');
        if (normalized.EndsWith('/')) normalized = normalized[..^1];
        if (string.IsNullOrEmpty(normalized) || normalized.StartsWith('/'))
            throw new NoCompressException($"ZIP 里有不安全的绝对路径：{raw}");
        var parts = normalized.Split('/', StringSplitOptions.None);
        foreach (var part in parts)
        {
            if (string.IsNullOrEmpty(part) || part is "." or "..")
                throw new NoCompressException($"ZIP 里有越界路径：{raw}");
            if (part.IndexOfAny([':', '*', '?', '"', '<', '>', '|']) >= 0 || part.Any(char.IsControl))
                throw new NoCompressException($"ZIP 路径不适合 Windows：{raw}");
        }
        return string.Join('/', parts);
    }

    private static string UniqueExtractedPath(string directory, string name, bool isDirectory)
    {
        var first = Path.Combine(directory, name.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(first) && !Directory.Exists(first)) return first;
        var extension = isDirectory ? "" : Path.GetExtension(name);
        var stem = string.IsNullOrEmpty(extension) ? name : name[..^extension.Length];
        for (var index = 2; index <= 9999; index++)
        {
            var candidate = Path.Combine(directory, $"{stem} ({index}){extension}");
            if (!File.Exists(candidate) && !Directory.Exists(candidate)) return candidate;
        }
        return Path.Combine(directory, $"{stem} ({Guid.NewGuid():N}){extension}");
    }

    private static DateTime FromDos(ushort time, ushort date)
    {
        try
        {
            var year = (date >> 9 & 0x7F) + 1980;
            var month = Math.Clamp((date >> 5) & 0x0F, 1, 12);
            var day = Math.Clamp(date & 0x1F, 1, 28);
            var hour = (time >> 11) & 0x1F;
            var minute = (time >> 5) & 0x3F;
            var second = (time & 0x1F) * 2;
            return new DateTime(year, month, day, Math.Clamp(hour, 0, 23), Math.Clamp(minute, 0, 59), Math.Clamp(second, 0, 59));
        }
        catch
        {
            return DateTime.Now;
        }
    }

    private static void CheckFreeSpace(string directory, ulong needed)
    {
        try
        {
            var root = Path.GetPathRoot(directory);
            if (string.IsNullOrEmpty(root)) return;
            var available = (ulong)Math.Max(0, new DriveInfo(root).AvailableFreeSpace);
            const ulong reserve = 16UL * 1024 * 1024;
            if (needed > available || available - needed < reserve)
                throw new NoCompressException(
                    $"磁盘空间不够：需要 {ByteFormat.Bytes(needed)}，可用 {ByteFormat.Bytes(available)}");
        }
        catch (NoCompressException) { throw; }
        catch { /* continue */ }
    }

    private static void TryDeleteDirectory(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); }
        catch { /* best effort */ }
    }

    private static ushort U16(byte[] data, int offset) =>
        BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset, 2));

    private static uint U32(byte[] data, int offset) =>
        BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset, 4));

    private static ulong U64(byte[] data, int offset) =>
        BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(offset, 8));
}

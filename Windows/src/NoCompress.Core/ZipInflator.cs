using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;

namespace NoCompress.Core;

public static class ZipInflator
{
    private const int CopyChunkSize = 4 * 1024 * 1024;
    private const ulong Max32 = uint.MaxValue;
    private static readonly byte[] ArchiveComment =
        Encoding.UTF8.GetBytes("不压缩包：只膨胀，不添菜。解压后 100% 是原来的它。");
    private static readonly byte[] PaddingPattern =
        Encoding.UTF8.GetBytes("不压缩包·只膨胀·不添菜·这里没有多塞文件·");

    private enum EntryKind
    {
        Directory,
        RegularFile,
    }

    private sealed record ArchiveEntry(
        string SourcePath,
        string ArchiveName,
        EntryKind Kind,
        ulong Size,
        uint Mode,
        DateTime Modified);

    private sealed class PlannedEntry
    {
        public required ArchiveEntry Entry { get; init; }
        public required byte[] NameBytes { get; init; }
        public required ulong Size { get; init; }
        public required ulong LocalOffset { get; init; }
        public required bool LocalZip64 { get; init; }
        public required IReadOnlyList<ulong> CentralZip64Fields { get; init; }
        public uint Crc { get; set; }

        public int LocalExtraLength => LocalZip64 ? 20 : 0;
        public int CentralExtraLength => CentralZip64Fields.Count == 0
            ? 0
            : 4 + CentralZip64Fields.Count * 8;
    }

    private sealed record ArchivePlan(
        IReadOnlyList<PlannedEntry> Planned,
        ulong PayloadBytes,
        ulong CentralOffset,
        ulong CentralSize,
        ulong BaseBeforeTail);

    public static InflationResult Inflate(
        string sourcePath,
        string? destinationDirectory = null,
        int standardPercent = 500,
        double jitterPercentagePoints = 25.0,
        OperationControl? control = null,
        IProgress<OperationProgress>? progress = null)
    {
        var started = Stopwatch.StartNew();
        var meter = new ProgressMeter();
        var source = Path.GetFullPath(sourcePath);
        var destination = Path.GetFullPath(destinationDirectory ?? Path.GetDirectoryName(source)
            ?? throw new NoCompressException("找不到输出文件夹。"));
        if (!File.Exists(source) && !Directory.Exists(source))
            throw new NoCompressException($"找不到：{source}");
        if (!Directory.Exists(destination))
            throw new NoCompressException($"找不到输出文件夹：{destination}");

        control?.Checkpoint();
        progress?.Report(meter.Snapshot(0, 0, "正在清点要膨胀的东西…", 0, 0, null, 0.01));

        var rootName = Path.GetFileName(Path.TrimEndingDirectorySeparator(source));
        if (string.IsNullOrEmpty(rootName))
            throw new NoCompressException("不能直接选择磁盘根目录。");

        var entries = new List<ArchiveEntry>();
        ulong payloadBytes = 0;
        Collect(source, rootName, entries, ref payloadBytes, control);

        control?.Checkpoint();
        var plan = MakePlan(entries, payloadBytes);
        var fixedTail = (ulong)(56 + 20 + 22 + ArchiveComment.Length);
        var minimumPadding = (ulong)(42 + ArchiveComment.Length);
        var jitter = Math.Max(0.0, jitterPercentagePoints);
        var sampledPercent = Math.Max(101.0, standardPercent + (Random.Shared.NextDouble() * 2 - 1) * jitter);
        var requestedDouble = payloadBytes == 0 ? 0 : Math.Ceiling(payloadBytes * sampledPercent / 100.0);
        var desired = requestedDouble >= ulong.MaxValue ? ulong.MaxValue : (ulong)Math.Max(0, requestedDouble);
        var targetPadding = desired > plan.BaseBeforeTail + fixedTail
            ? desired - plan.BaseBeforeTail - fixedTail
            : 0;
        var paddingLength = Math.Max(minimumPadding, targetPadding);
        var totalSize = checked(plan.BaseBeforeTail + fixedTail + paddingLength);
        var totalWork = Math.Max(1UL, payloadBytes + paddingLength);
        var targetRatio = payloadBytes > 0 ? (double)totalSize / payloadBytes * 100.0 : (double?)null;
        var totalItems = plan.Planned.Count;
        progress?.Report(meter.Snapshot(
            0,
            totalWork,
            $"清单完成：{totalItems} 项，准备开膨…",
            0,
            totalItems,
            targetRatio,
            0.08));

        CheckFreeSpace(destination, totalSize);
        var finalPath = UniqueZipPath(source, destination);
        var tempPath = Path.Combine(destination, $".nocompress-{Guid.NewGuid():N}.tmp");
        FileStream? output = null;

        try
        {
            output = new FileStream(
                tempPath,
                FileMode.CreateNew,
                FileAccess.ReadWrite,
                FileShare.None,
                bufferSize: 1024 * 1024,
                FileOptions.SequentialScan);

            var buffer = new byte[CopyChunkSize];
            ulong workDone = 0;
            ulong inputDone = 0;
            var itemsDone = 0;
            var lastReport = Stopwatch.StartNew();

            for (var index = 0; index < plan.Planned.Count; index++)
            {
                control?.Checkpoint();
                var item = plan.Planned[index];
                if ((ulong)output.Position != item.LocalOffset)
                    throw new NoCompressException("内部偏移不一致，已停止写入。");

                var (dosTime, dosDate) = DosDateTime(item.Entry.Modified);
                var header = BuildLocalHeader(item, dosTime, dosDate, 0);
                output.Write(header);

                uint crc = 0;
                if (item.Entry.Kind == EntryKind.RegularFile)
                {
                    using var input = new FileStream(
                        item.Entry.SourcePath,
                        FileMode.Open,
                        FileAccess.Read,
                        FileShare.Read,
                        bufferSize: 1024 * 1024,
                        FileOptions.SequentialScan);
                    ulong remaining = item.Size;
                    while (remaining > 0)
                    {
                        control?.Checkpoint();
                        var wanted = (int)Math.Min((ulong)buffer.Length, remaining);
                        var read = input.Read(buffer, 0, wanted);
                        if (read <= 0)
                            throw new NoCompressException($"复制时文件发生了变化：{item.Entry.SourcePath}");
                        output.Write(buffer, 0, read);
                        crc = Crc32.Update(crc, buffer.AsSpan(0, read));
                        remaining -= (ulong)read;
                        inputDone += (ulong)read;
                        workDone += (ulong)read;

                        if (lastReport.ElapsedMilliseconds >= 80 || remaining == 0)
                        {
                            lastReport.Restart();
                            var inputNow = inputDone;
                            var ratio = inputNow > 0 ? (double)output.Position / inputNow * 100.0 : targetRatio;
                            progress?.Report(meter.Snapshot(
                                workDone,
                                totalWork,
                                $"正在搬运 {item.Entry.ArchiveName} · {index + 1}/{totalItems}",
                                itemsDone,
                                totalItems,
                                ratio));
                        }
                    }
                    if (input.ReadByte() != -1)
                        throw new NoCompressException($"复制时文件发生了变化：{item.Entry.SourcePath}");
                }

                var crcBytes = new byte[4];
                BinaryPrimitives.WriteUInt32LittleEndian(crcBytes, crc);
                output.Position = (long)(item.LocalOffset + 14);
                output.Write(crcBytes);
                output.Position = output.Length;
                item.Crc = crc;

                itemsDone++;
                var ratioNow = inputDone > 0 ? (double)output.Position / inputDone * 100.0 : targetRatio;
                progress?.Report(meter.Snapshot(
                    workDone,
                    totalWork,
                    $"已处理 {itemsDone}/{totalItems} 项 · {item.Entry.ArchiveName}",
                    itemsDone,
                    totalItems,
                    ratioNow));
            }

            if ((ulong)output.Position != plan.CentralOffset)
                throw new NoCompressException("写入长度和计划不一致，已停止。");

            for (var index = 0; index < plan.Planned.Count; index++)
            {
                var item = plan.Planned[index];
                var (dosTime, dosDate) = DosDateTime(item.Entry.Modified);
                output.Write(BuildCentralHeader(item, item.Crc, dosTime, dosDate));
            }

            if ((ulong)output.Position != plan.BaseBeforeTail)
                throw new NoCompressException("中央目录长度异常，已停止。");

            var z64Offset = (ulong)output.Position;
            WriteZip64Record(output, z64Offset, plan, (ulong)totalItems, paddingLength, fixedPrefix: true);
            var locator = BuildLocator(z64Offset);
            var eocd = BuildEndRecord();
            var embeddedTail = new byte[locator.Length + eocd.Length];
            Buffer.BlockCopy(locator, 0, embeddedTail, 0, locator.Length);
            Buffer.BlockCopy(eocd, 0, embeddedTail, locator.Length, eocd.Length);
            if ((ulong)embeddedTail.Length > paddingLength)
                throw new NoCompressException("膨胀区长度不足。");
            output.Write(embeddedTail);
            var remainingPadding = paddingLength - (ulong)embeddedTail.Length;
            WritePadding(output, remainingPadding, control, written =>
            {
                var work = workDone + (ulong)embeddedTail.Length + written;
                var completedWork = Math.Min(work, totalWork);
                var cappedFraction = totalWork > 0
                    ? Math.Min(0.995, (double)completedWork / totalWork)
                    : 0.995;
                var ratio = payloadBytes > 0 ? (double)output.Position / payloadBytes * 100.0 : targetRatio;
                progress?.Report(meter.Snapshot(
                    completedWork,
                    totalWork,
                    $"正在灌入膨胀区 · 已浪费 {ByteFormat.Bytes((ulong)Math.Max(0, output.Position - (long)plan.BaseBeforeTail))}",
                    totalItems,
                    totalItems,
                    ratio,
                    cappedFraction));
            });

            control?.Checkpoint();
            output.Write(locator);
            output.Write(eocd);
            if ((ulong)output.Position != totalSize)
                throw new NoCompressException($"最终文件大小异常：{(ulong)output.Position} ≠ {totalSize}");
            output.Flush(flushToDisk: true);
            output.Dispose();
            output = null;

            try
            {
                File.Move(tempPath, finalPath, overwrite: false);
            }
            catch (IOException) when (File.Exists(finalPath))
            {
                finalPath = UniqueZipPath(source, destination);
                File.Move(tempPath, finalPath, overwrite: false);
            }

            var finalRatio = payloadBytes > 0 ? (double)totalSize / payloadBytes * 100.0 : (double?)null;
            progress?.Report(meter.Snapshot(
                totalWork,
                totalWork,
                "膨胀完成，包内没多塞任何东西。",
                totalItems,
                totalItems,
                finalRatio,
                1.0));
            return new InflationResult(
                source,
                finalPath,
                payloadBytes,
                totalSize,
                totalItems,
                0,
                started.Elapsed);
        }
        catch
        {
            output?.Dispose();
            TryDelete(tempPath);
            throw;
        }
    }

    private static void Collect(
        string path,
        string archiveName,
        List<ArchiveEntry> entries,
        ref ulong payloadBytes,
        OperationControl? control)
    {
        control?.Checkpoint();
        var attributes = File.GetAttributes(path);
        if ((attributes & FileAttributes.ReparsePoint) != 0)
            throw new NoCompressException($"暂不支持符号链接或重解析点：{path}");

        if ((attributes & FileAttributes.Directory) != 0)
        {
            entries.Add(new ArchiveEntry(
                path,
                archiveName + "/",
                EntryKind.Directory,
                0,
                0x41ED,
                Directory.GetLastWriteTime(path)));
            foreach (var child in Directory.EnumerateFileSystemEntries(path)
                         .OrderBy(value => value, StringComparer.Ordinal))
            {
                Collect(
                    child,
                    archiveName + "/" + Path.GetFileName(child),
                    entries,
                    ref payloadBytes,
                    control);
            }
        }
        else
        {
            var size = (ulong)new FileInfo(path).Length;
            entries.Add(new ArchiveEntry(
                path,
                archiveName,
                EntryKind.RegularFile,
                size,
                0x81A4,
                File.GetLastWriteTime(path)));
            payloadBytes = checked(payloadBytes + size);
        }
    }

    private static ArchivePlan MakePlan(IReadOnlyList<ArchiveEntry> entries, ulong payloadBytes)
    {
        var planned = new List<PlannedEntry>(entries.Count);
        ulong localOffset = 0;
        foreach (var entry in entries)
        {
            var name = Encoding.UTF8.GetBytes(entry.ArchiveName);
            if (name.Length == 0 || name.Length > ushort.MaxValue)
                throw new NoCompressException($"文件名太长：{entry.ArchiveName}");
            var localZip64 = entry.Size >= Max32;
            var localExtra = localZip64 ? 20 : 0;
            var localHeader = (ulong)(30 + name.Length + localExtra);
            var next = checked(localOffset + localHeader + entry.Size);

            var zip64Fields = new List<ulong>();
            if (entry.Size >= Max32)
            {
                zip64Fields.Add(entry.Size);
                zip64Fields.Add(entry.Size);
            }
            if (localOffset >= Max32) zip64Fields.Add(localOffset);

            var item = new PlannedEntry
            {
                Entry = entry,
                NameBytes = name,
                Size = entry.Size,
                LocalOffset = localOffset,
                LocalZip64 = localZip64,
                CentralZip64Fields = zip64Fields,
            };
            planned.Add(item);
            localOffset = next;
        }

        var centralOffset = localOffset;
        ulong centralSize = 0;
        foreach (var item in planned)
        {
            centralSize = checked(centralSize + (ulong)(46 + item.NameBytes.Length + item.CentralExtraLength));
        }
        return new ArchivePlan(
            planned,
            payloadBytes,
            centralOffset,
            centralSize,
            checked(centralOffset + centralSize));
    }

    private static byte[] BuildLocalHeader(PlannedEntry item, ushort dosTime, ushort dosDate, uint crc)
    {
        using var stream = new MemoryStream(30 + item.NameBytes.Length + item.LocalExtraLength);
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write(0x04034b50u);
        writer.Write((ushort)(item.LocalZip64 ? 45 : 20));
        writer.Write((ushort)0x0800);
        writer.Write((ushort)0);
        writer.Write(dosTime);
        writer.Write(dosDate);
        writer.Write(crc);
        writer.Write(item.LocalZip64 ? uint.MaxValue : (uint)item.Size);
        writer.Write(item.LocalZip64 ? uint.MaxValue : (uint)item.Size);
        writer.Write((ushort)item.NameBytes.Length);
        writer.Write((ushort)item.LocalExtraLength);
        writer.Write(item.NameBytes);
        if (item.LocalZip64)
        {
            writer.Write((ushort)0x0001);
            writer.Write((ushort)16);
            writer.Write(item.Size);
            writer.Write(item.Size);
        }
        writer.Flush();
        return stream.ToArray();
    }

    private static byte[] BuildCentralHeader(
        PlannedEntry item,
        uint crc,
        ushort dosTime,
        ushort dosDate)
    {
        var needsSize64 = item.Size >= Max32;
        var needsOffset64 = item.LocalOffset >= Max32;
        var external = ((item.Entry.Mode & 0xFFFF) << 16)
            | (item.Entry.Kind == EntryKind.Directory ? 0x10u : 0u);
        using var stream = new MemoryStream(46 + item.NameBytes.Length + item.CentralExtraLength);
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write(0x02014b50u);
        writer.Write((ushort)((3 << 8) | 45));
        writer.Write((ushort)(item.LocalZip64 ? 45 : 20));
        writer.Write((ushort)0x0800);
        writer.Write((ushort)0);
        writer.Write(dosTime);
        writer.Write(dosDate);
        writer.Write(crc);
        writer.Write(needsSize64 ? uint.MaxValue : (uint)item.Size);
        writer.Write(needsSize64 ? uint.MaxValue : (uint)item.Size);
        writer.Write((ushort)item.NameBytes.Length);
        writer.Write((ushort)item.CentralExtraLength);
        writer.Write((ushort)0);
        writer.Write((ushort)0);
        writer.Write((ushort)0);
        writer.Write(external);
        writer.Write(needsOffset64 ? uint.MaxValue : (uint)item.LocalOffset);
        writer.Write(item.NameBytes);
        if (item.CentralZip64Fields.Count > 0)
        {
            writer.Write((ushort)0x0001);
            writer.Write((ushort)(item.CentralZip64Fields.Count * 8));
            foreach (var value in item.CentralZip64Fields) writer.Write(value);
        }
        writer.Flush();
        return stream.ToArray();
    }

    private static void WriteZip64Record(
        Stream output,
        ulong z64Offset,
        ArchivePlan plan,
        ulong entryCount,
        ulong paddingLength,
        bool fixedPrefix)
    {
        if (!fixedPrefix) return;
        using var stream = new MemoryStream(56);
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write(0x06064b50u);
        writer.Write(44UL + paddingLength);
        writer.Write((ushort)((3 << 8) | 45));
        writer.Write((ushort)45);
        writer.Write(0u);
        writer.Write(0u);
        writer.Write(entryCount);
        writer.Write(entryCount);
        writer.Write(plan.CentralSize);
        writer.Write(plan.CentralOffset);
        writer.Flush();
        output.Write(stream.GetBuffer(), 0, (int)stream.Length);
    }

    private static byte[] BuildLocator(ulong z64Offset)
    {
        var data = new byte[20];
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(0, 4), 0x07064b50u);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4, 4), 0u);
        BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(8, 8), z64Offset);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(16, 4), 1u);
        return data;
    }

    private static byte[] BuildEndRecord()
    {
        var data = new byte[22 + ArchiveComment.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(0, 4), 0x06054b50u);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(4, 2), 0);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(6, 2), 0);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(8, 2), ushort.MaxValue);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(10, 2), ushort.MaxValue);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(12, 4), uint.MaxValue);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(16, 4), uint.MaxValue);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(20, 2), (ushort)ArchiveComment.Length);
        ArchiveComment.CopyTo(data, 22);
        return data;
    }

    private static void WritePadding(
        Stream output,
        ulong byteCount,
        OperationControl? control,
        Action<ulong>? onProgress)
    {
        if (byteCount == 0) return;
        var repeats = Math.Max(1, 1024 * 1024 / PaddingPattern.Length);
        var block = new byte[repeats * PaddingPattern.Length];
        for (var i = 0; i < repeats; i++)
            PaddingPattern.CopyTo(block, i * PaddingPattern.Length);

        ulong written = 0;
        ulong nextReport = 0;
        while (written < byteCount)
        {
            control?.Checkpoint();
            var amount = (int)Math.Min((ulong)block.Length, byteCount - written);
            output.Write(block, 0, amount);
            written += (ulong)amount;
            if (written >= nextReport)
            {
                onProgress?.Invoke(written);
                nextReport = written + 2UL * 1024 * 1024;
            }
        }
        if (written > 0 && written < nextReport) onProgress?.Invoke(written);
    }

    private static (ushort Time, ushort Date) DosDateTime(DateTime value)
    {
        var local = value.Kind == DateTimeKind.Utc ? value.ToLocalTime() : value;
        var year = local.Year;
        if (year < 1980) return (0, (1 << 5) | 1);
        if (year > 2107) year = 2107;
        var month = Math.Clamp(local.Month, 1, 12);
        var day = Math.Clamp(local.Day, 1, 31);
        var hour = Math.Clamp(local.Hour, 0, 23);
        var minute = Math.Clamp(local.Minute, 0, 59);
        var second = Math.Clamp(local.Second, 0, 59) / 2;
        var date = (ushort)(((year - 1980) << 9) | (month << 5) | day);
        var time = (ushort)((hour << 11) | (minute << 5) | second);
        return (time, date);
    }

    private static string UniqueZipPath(string source, string destination)
    {
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(source));
        var extension = Path.GetExtension(name);
        var stem = string.IsNullOrEmpty(extension) || extension == name
            ? name
            : name[..^extension.Length];
        if (string.IsNullOrEmpty(stem)) stem = name;
        stem = TruncateUtf8(stem, 210);
        for (var index = 1; index <= 9999; index++)
        {
            var suffix = index == 1 ? ".zip" : $" ({index}).zip";
            var candidate = Path.Combine(destination, stem + suffix);
            if (!File.Exists(candidate) && !Directory.Exists(candidate)) return candidate;
        }
        throw new NoCompressException("找不到可用的输出文件名。");
    }

    private static string TruncateUtf8(string value, int maxBytes)
    {
        if (Encoding.UTF8.GetByteCount(value) <= maxBytes) return value;
        var length = value.Length;
        while (length > 0 && Encoding.UTF8.GetByteCount(value[..length]) > maxBytes) length--;
        if (length > 0 && char.IsHighSurrogate(value[length - 1])) length--;
        return length == 0 ? "未命名" : value[..length];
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
        catch { /* DriveInfo can be unavailable for virtual paths; continue. */ }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch { /* best effort */ }
    }
}

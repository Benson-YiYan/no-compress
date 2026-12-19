import Foundation
import Darwin
import zlib

enum InflateError: LocalizedError {
    case notFound(String)
    case unsupported(String)
    case changedDuringRead(String)
    case busy(String)
    case noSpace(needed: UInt64, available: UInt64)
    case tooManyEntries
    case cancelled
    case io(String)

    var errorDescription: String? {
        switch self {
        case .notFound(let path):
            return "找不到：\(path)"
        case .unsupported(let detail):
            return "这个项目暂时没法膨胀：\(detail)"
        case .changedDuringRead(let path):
            return "复制时文件发生了变化：\(path)"
        case .busy(let detail):
            return detail
        case .noSpace(let needed, let available):
            return "磁盘空间不够：需要 \(ByteFormat.string(needed))，可用 \(ByteFormat.string(available))"
        case .tooManyEntries:
            return "项目数量太多，超出了 ZIP 的计数范围。"
        case .cancelled:
            return "已取消。"
        case .io(let detail):
            return detail
        }
    }
}

struct InflationResult: Identifiable {
    let id = UUID()
    let sourceURL: URL
    let outputURL: URL
    let sourceBytes: UInt64
    let outputBytes: UInt64
    let entryCount: Int
    let addedEntryCount: Int
    let elapsed: TimeInterval

    var ratioPercent: Double? {
        guard sourceBytes > 0 else { return nil }
        return Double(outputBytes) / Double(sourceBytes) * 100.0
    }
}

enum ByteFormat {
    static func string(_ bytes: UInt64) -> String {
        let formatter = ByteCountFormatter()
        formatter.allowedUnits = [.useBytes, .useKB, .useMB, .useGB, .useTB]
        formatter.countStyle = .file
        formatter.includesUnit = true
        formatter.isAdaptive = true
        return formatter.string(fromByteCount: Int64(clamping: bytes))
    }

    static func ratio(_ percent: Double?) -> String {
        guard let percent else { return "∞" }
        let rounded = (percent * 100).rounded() / 100
        var text = String(format: "%.2f", rounded)
        while text.hasSuffix("0") { text.removeLast() }
        if text.hasSuffix(".") { text.removeLast() }
        return text + "%"
    }
}

private enum EntryKind {
    case directory
    case regularFile
    case symbolicLink
}

private struct ArchiveEntry {
    let sourcePath: String
    let archiveName: String
    let kind: EntryKind
    let size: UInt64
    let mode: UInt32
    let mtime: Int64
    let linkTarget: Data?
}

private struct PlannedEntry {
    let entry: ArchiveEntry
    let nameBytes: Data
    let size: UInt64
    let localOffset: UInt64
    let localZip64: Bool
    let centralZip64Fields: [UInt64]

    var localExtraLength: Int {
        localZip64 ? 20 : 0
    }

    var centralExtraLength: Int {
        centralZip64Fields.isEmpty ? 0 : 4 + centralZip64Fields.count * 8
    }
}

private struct ArchivePlan {
    let planned: [PlannedEntry]
    let payloadBytes: UInt64
    let localBytes: UInt64
    let centralOffset: UInt64
    let centralSize: UInt64
    let baseBeforeTail: UInt64
}

enum Inflater {
    static let archiveComment = "不压缩包：只膨胀，不添菜。解压后 100% 是原来的它。"
    private static let copyChunkSize = 4 * 1024 * 1024
    private static let max32 = UInt64(UInt32.max)

    static func inflate(
        sourceURL: URL,
        destinationDirectory: URL? = nil,
        expansionPercent: Double,
        jitterPercentagePoints: Double = 25.0,
        control: OperationControl? = nil,
        progress: ((OperationProgress) -> Void)? = nil
    ) throws -> InflationResult {
        let started = Date()
        let meter = ProgressMeter()
        let source = sourceURL.standardizedFileURL
        let sourcePath = source.path
        let destination = (destinationDirectory ?? source.deletingLastPathComponent()).standardizedFileURL
        var isDirectory: ObjCBool = false
        guard FileManager.default.fileExists(atPath: destination.path, isDirectory: &isDirectory),
              isDirectory.boolValue else {
            throw InflateError.notFound(destination.path)
        }
        var rootStat = stat()
        guard lstat(sourcePath, &rootStat) == 0 else {
            if errno == ENOENT {
                throw InflateError.notFound(sourcePath)
            }
            throw InflateError.io("读取 \(source.lastPathComponent) 失败：\(errnoText())")
        }

        try control?.checkpoint()
        progress?(meter.snapshot(
            completed: 0,
            total: 0,
            fractionOverride: 0.01,
            message: "正在清点要膨胀的东西…",
            completedItems: 0,
            totalItems: 0,
            ratioPercent: nil
        ))
        let rootName = source.lastPathComponent
        guard !rootName.isEmpty, rootName != "/" else {
            throw InflateError.unsupported("不能直接选择磁盘根目录")
        }

        var entries: [ArchiveEntry] = []
        var payloadBytes: UInt64 = 0
        try collect(
            path: sourcePath,
            archiveName: rootName,
            statInfo: rootStat,
            entries: &entries,
            payloadBytes: &payloadBytes,
            control: control
        )

        try control?.checkpoint()
        let plan = try makePlan(entries: entries, payloadBytes: payloadBytes)
        let comment = Data(archiveComment.utf8)
        let fixedTail = UInt64(56 + 20 + 22 + comment.count)
        let minimumPadding = UInt64(42 + comment.count)

        let jitter = max(0.0, jitterPercentagePoints)
        let sampledPercent = max(101.0, expansionPercent + Double.random(in: -jitter...jitter))
        let requested = ceil((Double(payloadBytes) * sampledPercent / 100.0).isFinite
                            ? Double(payloadBytes) * sampledPercent / 100.0
                            : Double(UInt64.max))
        let desired = requested >= Double(UInt64.max) ? UInt64.max : UInt64(max(0, requested))
        let targetPadding: UInt64
        if desired > plan.baseBeforeTail + fixedTail {
            targetPadding = desired - plan.baseBeforeTail - fixedTail
        } else {
            targetPadding = 0
        }
        let paddingLength = max(minimumPadding, targetPadding)
        let (finalSize, overflow) = plan.baseBeforeTail
            .addingReportingOverflow(fixedTail)
        let (totalSize, overflow2) = finalSize.addingReportingOverflow(paddingLength)
        guard !overflow, !overflow2, paddingLength >= minimumPadding else {
            throw InflateError.tooManyEntries
        }
        let totalWork = max(UInt64(1), payloadBytes + paddingLength)
        let targetRatio = payloadBytes > 0 ? Double(totalSize) / Double(payloadBytes) * 100.0 : nil
        let totalItems = plan.planned.count
        progress?(meter.snapshot(
            completed: 0,
            total: totalWork,
            fractionOverride: 0.08,
            message: "清单完成：\(totalItems) 项，准备开膨…",
            completedItems: 0,
            totalItems: totalItems,
            ratioPercent: targetRatio
        ))

        try checkFreeSpace(for: destination, needed: totalSize)
        guard let finalURL = uniqueOutputURL(for: source, in: destination) else {
            throw InflateError.io("没法在 \(destination.path) 里找到可用的文件名")
        }
        let tempURL = destination.appendingPathComponent(".不压缩包-\(UUID().uuidString).tmp")

        var writer: FileWriter?
        do {
            unlink(tempURL.path)
            let opened = try FileWriter(url: tempURL)
            writer = opened
            var workDone: UInt64 = 0
            var inputDone: UInt64 = 0
            var itemsDone = 0
            var lastReport = Date.distantPast

            var buffer = [UInt8](repeating: 0, count: copyChunkSize)
            var crcs: [UInt32] = []
            crcs.reserveCapacity(plan.planned.count)

            for (index, item) in plan.planned.enumerated() {
                try control?.checkpoint()
                guard opened.offset == item.localOffset else {
                    throw InflateError.io("内部偏移不一致，已停止写入。")
                }
                let dos = dosDateTime(item.entry.mtime)
                let localHeader = makeLocalHeader(
                    item: item,
                    dosTime: dos.time,
                    dosDate: dos.date,
                    crc32: 0
                )
                try opened.write(localHeader)

                let crc: UInt32
                switch item.entry.kind {
                case .directory:
                    crc = 0
                case .symbolicLink:
                    try control?.checkpoint()
                    let data = item.entry.linkTarget ?? Data()
                    guard UInt64(data.count) == item.size else {
                        throw InflateError.io("符号链接内容异常：\(item.entry.sourcePath)")
                    }
                    try opened.write(data)
                    workDone += item.size
                    inputDone += item.size
                    crc = data.withUnsafeBytes { raw in
                        UInt32(truncatingIfNeeded: crc32(0, raw.bindMemory(to: Bytef.self).baseAddress, uInt(data.count)))
                    }
                case .regularFile:
                    crc = try copyRegularFile(
                        item: item,
                        writer: opened,
                        buffer: &buffer,
                        control: control,
                        progress: { copied in
                            let now = Date()
                            guard copied == item.size || now.timeIntervalSince(lastReport) >= 0.08 else {
                                return
                            }
                            lastReport = now
                            let work = workDone + copied
                            let input = inputDone + copied
                            let ratio = input > 0 ? Double(opened.offset) / Double(input) * 100.0 : targetRatio
                            progress?(meter.snapshot(
                                completed: work,
                                total: totalWork,
                                message: "正在搬运 \(item.entry.archiveName) · \(index + 1)/\(totalItems)",
                                completedItems: itemsDone,
                                totalItems: totalItems,
                                ratioPercent: ratio
                            ))
                        }
                    )
                    workDone += item.size
                    inputDone += item.size
                }

                var crcLE = crc.littleEndian
                let crcData = Swift.withUnsafeBytes(of: &crcLE) { Data($0) }
                try opened.pwrite(crcData, at: item.localOffset + 14)
                crcs.append(crc)
                itemsDone += 1
                let ratio = inputDone > 0 ? Double(opened.offset) / Double(inputDone) * 100.0 : targetRatio
                progress?(meter.snapshot(
                    completed: workDone,
                    total: totalWork,
                    message: "已处理 \(itemsDone)/\(totalItems) 项 · \(item.entry.archiveName)",
                    completedItems: itemsDone,
                    totalItems: totalItems,
                    ratioPercent: ratio
                ))
            }

            guard opened.offset == plan.centralOffset else {
                throw InflateError.io("写入长度和计划不一致，已停止。")
            }
            try control?.checkpoint()
            for (index, item) in plan.planned.enumerated() {
                let dos = dosDateTime(item.entry.mtime)
                let central = makeCentralHeader(
                    item: item,
                    crc32: crcs[index],
                    dosTime: dos.time,
                    dosDate: dos.date
                )
                try opened.write(central)
            }
            guard opened.offset == plan.baseBeforeTail else {
                throw InflateError.io("中央目录长度异常，已停止。")
            }

            try control?.checkpoint()
            let z64Offset = opened.offset
            let entryCount = UInt64(plan.planned.count)
            var fixedRecord = Data()
            fixedRecord.ncAppendLE(UInt32(0x06064b50))
            fixedRecord.ncAppendLE(UInt64(44) + paddingLength)
            fixedRecord.ncAppendLE(UInt16((3 << 8) | 45))
            fixedRecord.ncAppendLE(UInt16(45))
            fixedRecord.ncAppendLE(UInt32(0))
            fixedRecord.ncAppendLE(UInt32(0))
            fixedRecord.ncAppendLE(entryCount)
            fixedRecord.ncAppendLE(entryCount)
            fixedRecord.ncAppendLE(plan.centralSize)
            fixedRecord.ncAppendLE(plan.centralOffset)
            try opened.write(fixedRecord)

            let locator = makeZip64Locator(z64Offset: z64Offset)
            let eocd = makeEndRecord(comment: comment)
            let embeddedTail = locator + eocd
            guard UInt64(embeddedTail.count) <= paddingLength else {
                throw InflateError.io("膨胀区长度不足。")
            }
            try opened.write(embeddedTail)

            let remainingPadding = paddingLength - UInt64(embeddedTail.count)
            try writePadding(
                remainingPadding,
                writer: opened,
                control: control,
                progress: { padded in
                    let now = Date()
                    let finished = padded == remainingPadding
                    guard finished || now.timeIntervalSince(lastReport) >= 0.08 else { return }
                    lastReport = now
                    let work = workDone + UInt64(embeddedTail.count) + padded
                    let ratio = payloadBytes > 0 ? Double(opened.offset) / Double(payloadBytes) * 100.0 : targetRatio
                    let completedWork = min(work, totalWork)
                    let cappedFraction = min(
                        0.995,
                        totalWork > 0 ? Double(completedWork) / Double(totalWork) : 0
                    )
                    progress?(meter.snapshot(
                        completed: completedWork,
                        total: totalWork,
                        fractionOverride: cappedFraction,
                        message: "正在灌入膨胀区 · 已浪费 \(ByteFormat.string(opened.offset > plan.baseBeforeTail ? opened.offset - plan.baseBeforeTail : 0))",
                        completedItems: totalItems,
                        totalItems: totalItems,
                        ratioPercent: ratio
                    ))
                }
            )

            try control?.checkpoint()
            try opened.write(locator)
            try opened.write(eocd)
            guard opened.offset == totalSize else {
                throw InflateError.io("最终文件大小异常：\(opened.offset) ≠ \(totalSize)")
            }
            try opened.fsync()
            try opened.close()
            writer = nil

            do {
                try FileManager.default.moveItem(at: tempURL, to: finalURL)
            } catch {
                guard let replacement = uniqueOutputURL(for: source, in: destination) else { throw error }
                try FileManager.default.moveItem(at: tempURL, to: replacement)
                return finishResult(
                    source: source,
                    output: replacement,
                    sourceBytes: payloadBytes,
                    outputBytes: totalSize,
                    entryCount: plan.planned.count,
                    elapsed: Date().timeIntervalSince(started)
                )
            }

            let finalRatio = payloadBytes > 0 ? Double(totalSize) / Double(payloadBytes) * 100.0 : nil
            progress?(meter.snapshot(
                completed: totalWork,
                total: totalWork,
                fractionOverride: 1.0,
                message: "膨胀完成，包内没多塞任何东西。",
                completedItems: totalItems,
                totalItems: totalItems,
                ratioPercent: finalRatio
            ))
            return finishResult(
                source: source,
                output: finalURL,
                sourceBytes: payloadBytes,
                outputBytes: totalSize,
                entryCount: plan.planned.count,
                elapsed: Date().timeIntervalSince(started)
            )
        } catch {
            writer?.closeQuietly()
            unlink(tempURL.path)
            throw error
        }
    }

    private static func finishResult(
        source: URL,
        output: URL,
        sourceBytes: UInt64,
        outputBytes: UInt64,
        entryCount: Int,
        elapsed: TimeInterval
    ) -> InflationResult {
        InflationResult(
            sourceURL: source,
            outputURL: output,
            sourceBytes: sourceBytes,
            outputBytes: outputBytes,
            entryCount: entryCount,
            addedEntryCount: 0,
            elapsed: elapsed
        )
    }

    private static func collect(
        path: String,
        archiveName: String,
        statInfo: stat,
        entries: inout [ArchiveEntry],
        payloadBytes: inout UInt64,
        control: OperationControl?
    ) throws {
        try control?.checkpoint()
        let mode = UInt32(statInfo.st_mode)
        let type = mode & 0o170000
        let mtime = Int64(statInfo.st_mtimespec.tv_sec)

        switch type {
        case 0o040000:
            entries.append(
                ArchiveEntry(
                    sourcePath: path,
                    archiveName: archiveName + "/",
                    kind: .directory,
                    size: 0,
                    mode: mode,
                    mtime: mtime,
                    linkTarget: nil
                )
            )
            let children: [String]
            do {
                children = try FileManager.default.contentsOfDirectory(atPath: path).sorted { $0 < $1 }
            } catch {
                throw InflateError.io("读不了文件夹 \(path)：\(error.localizedDescription)")
            }
            for child in children {
                let childPath = path.hasSuffix("/") ? path + child : path + "/" + child
                var childStat = stat()
                guard lstat(childPath, &childStat) == 0 else {
                    throw InflateError.io("读不了 \(childPath)：\(errnoText())")
                }
                try collect(
                    path: childPath,
                    archiveName: archiveName + "/" + child,
                    statInfo: childStat,
                    entries: &entries,
                    payloadBytes: &payloadBytes,
                    control: control
                )
            }

        case 0o100000:
            let size = UInt64(max(0, statInfo.st_size))
            entries.append(
                ArchiveEntry(
                    sourcePath: path,
                    archiveName: archiveName,
                    kind: .regularFile,
                    size: size,
                    mode: mode,
                    mtime: mtime,
                    linkTarget: nil
                )
            )
            let (sum, overflow) = payloadBytes.addingReportingOverflow(size)
            guard !overflow else { throw InflateError.tooManyEntries }
            payloadBytes = sum

        case 0o120000:
            let target = try readSymbolicLink(path)
            let data = Data(target.utf8)
            entries.append(
                ArchiveEntry(
                    sourcePath: path,
                    archiveName: archiveName,
                    kind: .symbolicLink,
                    size: UInt64(data.count),
                    mode: mode,
                    mtime: mtime,
                    linkTarget: data
                )
            )
            let (sum, overflow) = payloadBytes.addingReportingOverflow(UInt64(data.count))
            guard !overflow else { throw InflateError.tooManyEntries }
            payloadBytes = sum

        default:
            throw InflateError.unsupported("“\(archiveName)”不是普通文件、文件夹或符号链接（类型 \(String(type, radix: 8))）")
        }
    }

    private static func makePlan(entries: [ArchiveEntry], payloadBytes: UInt64) throws -> ArchivePlan {
        var planned: [PlannedEntry] = []
        planned.reserveCapacity(entries.count)
        var localOffset: UInt64 = 0

        for entry in entries {
            let nameBytes = Data(entry.archiveName.utf8)
            guard !nameBytes.isEmpty, nameBytes.count <= Int(UInt16.max) else {
                throw InflateError.unsupported("文件名太长：\(entry.archiveName)")
            }
            let localZip64 = entry.size >= max32
            let localExtra = localZip64 ? 20 : 0
            let localHeaderSize = UInt64(30 + nameBytes.count + localExtra)
            let (dataEnd, overflow1) = localOffset.addingReportingOverflow(localHeaderSize)
            let (nextOffset, overflow2) = dataEnd.addingReportingOverflow(entry.size)
            guard !overflow1, !overflow2 else { throw InflateError.tooManyEntries }

            let needsSize64 = entry.size >= max32
            let needsOffset64 = localOffset >= max32
            var zip64Fields: [UInt64] = []
            if needsSize64 {
                zip64Fields.append(entry.size)
                zip64Fields.append(entry.size)
            }
            if needsOffset64 {
                zip64Fields.append(localOffset)
            }

            planned.append(
                PlannedEntry(
                    entry: entry,
                    nameBytes: nameBytes,
                    size: entry.size,
                    localOffset: localOffset,
                    localZip64: localZip64,
                    centralZip64Fields: zip64Fields
                )
            )
            localOffset = nextOffset
        }

        let centralOffset = localOffset
        var centralSize: UInt64 = 0
        for item in planned {
            let header = UInt64(46 + item.nameBytes.count + item.centralExtraLength)
            let (sum, overflow) = centralSize.addingReportingOverflow(header)
            guard !overflow else { throw InflateError.tooManyEntries }
            centralSize = sum
        }
        let (base, overflow) = centralOffset.addingReportingOverflow(centralSize)
        guard !overflow else { throw InflateError.tooManyEntries }
        return ArchivePlan(
            planned: planned,
            payloadBytes: payloadBytes,
            localBytes: localOffset,
            centralOffset: centralOffset,
            centralSize: centralSize,
            baseBeforeTail: base
        )
    }

    private static func makeLocalHeader(
        item: PlannedEntry,
        dosTime: UInt16,
        dosDate: UInt16,
        crc32: UInt32
    ) -> Data {
        var data = Data(capacity: 30 + item.nameBytes.count + item.localExtraLength)
        data.ncAppendLE(UInt32(0x04034b50))
        data.ncAppendLE(UInt16(item.localZip64 ? 45 : 20))
        data.ncAppendLE(UInt16(0x0800))
        data.ncAppendLE(UInt16(0))
        data.ncAppendLE(dosTime)
        data.ncAppendLE(dosDate)
        data.ncAppendLE(crc32)
        data.ncAppendLE(item.localZip64 ? UInt32.max : UInt32(item.size))
        data.ncAppendLE(item.localZip64 ? UInt32.max : UInt32(item.size))
        data.ncAppendLE(UInt16(item.nameBytes.count))
        data.ncAppendLE(UInt16(item.localExtraLength))
        data.append(item.nameBytes)
        if item.localZip64 {
            data.ncAppendLE(UInt16(0x0001))
            data.ncAppendLE(UInt16(16))
            data.ncAppendLE(item.size)
            data.ncAppendLE(item.size)
        }
        return data
    }

    private static func makeCentralHeader(
        item: PlannedEntry,
        crc32: UInt32,
        dosTime: UInt16,
        dosDate: UInt16
    ) -> Data {
        let needsSize64 = item.size >= max32
        let needsOffset64 = item.localOffset >= max32
        let external: UInt32 = ((item.entry.mode & 0xFFFF) << 16)
            | (item.entry.kind == .directory ? 0x10 : 0)
        var data = Data(capacity: 46 + item.nameBytes.count + item.centralExtraLength)
        data.ncAppendLE(UInt32(0x02014b50))
        data.ncAppendLE(UInt16((3 << 8) | 45))
        data.ncAppendLE(UInt16(item.localZip64 ? 45 : 20))
        data.ncAppendLE(UInt16(0x0800))
        data.ncAppendLE(UInt16(0))
        data.ncAppendLE(dosTime)
        data.ncAppendLE(dosDate)
        data.ncAppendLE(crc32)
        data.ncAppendLE(needsSize64 ? UInt32.max : UInt32(item.size))
        data.ncAppendLE(needsSize64 ? UInt32.max : UInt32(item.size))
        data.ncAppendLE(UInt16(item.nameBytes.count))
        data.ncAppendLE(UInt16(item.centralExtraLength))
        data.ncAppendLE(UInt16(0))
        data.ncAppendLE(UInt16(0))
        data.ncAppendLE(UInt16(0))
        data.ncAppendLE(external)
        data.ncAppendLE(needsOffset64 ? UInt32.max : UInt32(item.localOffset))
        data.append(item.nameBytes)
        if !item.centralZip64Fields.isEmpty {
            data.ncAppendLE(UInt16(0x0001))
            data.ncAppendLE(UInt16(item.centralZip64Fields.count * 8))
            for value in item.centralZip64Fields {
                data.ncAppendLE(value)
            }
        }
        return data
    }

    private static func makeZip64Locator(z64Offset: UInt64) -> Data {
        var data = Data(capacity: 20)
        data.ncAppendLE(UInt32(0x07064b50))
        data.ncAppendLE(UInt32(0))
        data.ncAppendLE(z64Offset)
        data.ncAppendLE(UInt32(1))
        return data
    }

    private static func makeEndRecord(comment: Data) -> Data {
        var data = Data(capacity: 22 + comment.count)
        data.ncAppendLE(UInt32(0x06054b50))
        data.ncAppendLE(UInt16(0))
        data.ncAppendLE(UInt16(0))
        data.ncAppendLE(UInt16.max)
        data.ncAppendLE(UInt16.max)
        data.ncAppendLE(UInt32.max)
        data.ncAppendLE(UInt32.max)
        data.ncAppendLE(UInt16(comment.count))
        data.append(comment)
        return data
    }

    private static func writePadding(
        _ byteCount: UInt64,
        writer: FileWriter,
        control: OperationControl?,
        progress: ((UInt64) -> Void)?
    ) throws {
        guard byteCount > 0 else { return }
        let pattern = Array("不压缩包·只膨胀·不添菜·这里没有多塞文件·".utf8)
        let repeats = max(1, (1024 * 1024) / pattern.count)
        let blockCount = repeats * pattern.count
        var block = [UInt8]()
        block.reserveCapacity(blockCount)
        for _ in 0..<repeats {
            block.append(contentsOf: pattern)
        }
        let blockData = Data(block)
        var remaining = byteCount
        var written: UInt64 = 0
        var nextReport: UInt64 = 0

        while remaining > 0 {
            try control?.checkpoint()
            let amount = Int(min(UInt64(blockData.count), remaining))
            if amount == blockData.count {
                try writer.write(blockData)
            } else {
                try writer.write(Data(blockData.prefix(amount)))
            }
            remaining -= UInt64(amount)
            written += UInt64(amount)
            if written >= nextReport {
                progress?(written)
                nextReport = written + 2 * 1024 * 1024
            }
        }
        if written > 0, written < nextReport {
            progress?(written)
        }
    }

    private static func copyRegularFile(
        item: PlannedEntry,
        writer: FileWriter,
        buffer: inout [UInt8],
        control: OperationControl?,
        progress: ((UInt64) -> Void)?
    ) throws -> UInt32 {
        let fd = Darwin.open(item.entry.sourcePath, O_RDONLY)
        guard fd >= 0 else {
            throw InflateError.io("打不开 \(item.entry.sourcePath)：\(errnoText())")
        }
        defer { Darwin.close(fd) }

        var crc: uLong = crc32(0, nil, 0)
        var copied: UInt64 = 0
        var reported: UInt64 = 0
        let reportStep: UInt64 = 4 * 1024 * 1024

        while copied < item.size {
            try control?.checkpoint()
            let wanted = Int(min(UInt64(buffer.count), item.size - copied))
            let count = buffer.withUnsafeMutableBytes { raw -> Int in
                while true {
                    let result = Darwin.read(fd, raw.baseAddress, wanted)
                    if result < 0 && errno == EINTR { continue }
                    return result
                }
            }
            if count < 0 {
                throw InflateError.io("读取 \(item.entry.sourcePath) 失败：\(errnoText())")
            }
            if count == 0 {
                throw InflateError.changedDuringRead(item.entry.sourcePath)
            }
            let chunk = Data(buffer[0..<count])
            try writer.write(chunk)
            let crcValue: uLong = chunk.withUnsafeBytes { raw in
                crc32(crc, raw.bindMemory(to: Bytef.self).baseAddress, uInt(count))
            }
            crc = crcValue
            copied += UInt64(count)
            if copied - reported >= reportStep || copied == item.size {
                progress?(copied)
                reported = copied
            }
        }

        try control?.checkpoint()
        var extraByte: UInt8 = 0
        let extra = Darwin.read(fd, &extraByte, 1)
        if extra > 0 {
            throw InflateError.changedDuringRead(item.entry.sourcePath)
        }
        return UInt32(truncatingIfNeeded: crc)
    }

    private static func readSymbolicLink(_ path: String) throws -> String {
        let capacity = Int(PATH_MAX) + 1
        var buffer = [CChar](repeating: 0, count: capacity)
        let count = buffer.withUnsafeMutableBufferPointer { pointer -> Int in
            Darwin.readlink(path, pointer.baseAddress!, capacity - 1)
        }
        guard count >= 0 else {
            throw InflateError.io("读取符号链接 \(path) 失败：\(errnoText())")
        }
        let bytes = buffer[0..<count].map { UInt8(bitPattern: $0) }
        return String(decoding: bytes, as: UTF8.self)
    }

    private static func dosDateTime(_ unixTime: Int64) -> (time: UInt16, date: UInt16) {
        var raw = time_t(unixTime)
        var value = tm()
        localtime_r(&raw, &value)
        var year = value.tm_year + 1900
        if year < 1980 {
            return (0, UInt16((1 << 5) | 1))
        }
        if year > 2107 {
            year = 2107
        }
        let month = min(max(value.tm_mon + 1, 1), 12)
        let day = min(max(value.tm_mday, 1), 31)
        let hour = min(max(value.tm_hour, 0), 23)
        let minute = min(max(value.tm_min, 0), 59)
        let second = min(max(value.tm_sec, 0), 59) / 2
        let date = UInt16(((year - 1980) << 9) | (month << 5) | day)
        let time = UInt16((hour << 11) | (minute << 5) | second)
        return (time, date)
    }

    private static func uniqueOutputURL(for source: URL, in directory: URL) -> URL? {
        let name = source.lastPathComponent as NSString
        let stem = name.deletingPathExtension
        let base = truncatedFileName(stem.isEmpty ? source.lastPathComponent : stem)
        for index in 1...9999 {
            let suffix = index == 1 ? ".zip" : " (\(index)).zip"
            let candidate = directory.appendingPathComponent(base + suffix)
            if !FileManager.default.fileExists(atPath: candidate.path) {
                return candidate
            }
        }
        return nil
    }

    private static func truncatedFileName(_ name: String, maxBytes: Int = 210) -> String {
        guard name.utf8.count > maxBytes else { return name }
        var result = ""
        for character in name {
            let next = result + String(character)
            if next.utf8.count > maxBytes { break }
            result = next
        }
        return result.isEmpty ? "未命名" : result
    }

    private static func checkFreeSpace(for directory: URL, needed: UInt64) throws {
        let keys: Set<URLResourceKey> = [.volumeAvailableCapacityForImportantUsageKey]
        guard let values = try? directory.resourceValues(forKeys: keys),
              let capacity = values.volumeAvailableCapacityForImportantUsage,
              capacity > 0 else {
            return
        }
        let available = UInt64(max(0, capacity))
        let reserve: UInt64 = 16 * 1024 * 1024
        if needed > available || available - needed < reserve {
            throw InflateError.noSpace(needed: needed, available: available)
        }
    }

    private static func errnoText() -> String {
        String(cString: strerror(errno))
    }
}

private final class FileWriter {
    private var fd: Int32
    private(set) var offset: UInt64 = 0

    init(url: URL) throws {
        let descriptor = Darwin.open(url.path, O_WRONLY | O_CREAT | O_EXCL, 0o644)
        guard descriptor >= 0 else {
            throw InflateError.io("建不了临时文件 \(url.lastPathComponent)：\(String(cString: strerror(errno)))")
        }
        fd = descriptor
    }

    deinit {
        if fd >= 0 {
            Darwin.close(fd)
        }
    }

    func write(_ data: Data) throws {
        guard fd >= 0 else { throw InflateError.io("输出文件已经关闭。") }
        guard !data.isEmpty else { return }
        try data.withUnsafeBytes { raw in
            var sent = 0
            while sent < raw.count {
                let result = Darwin.write(fd, raw.baseAddress!.advanced(by: sent), raw.count - sent)
                if result < 0 {
                    if errno == EINTR { continue }
                    throw InflateError.io("写入失败：\(String(cString: strerror(errno)))")
                }
                sent += result
            }
        }
        offset += UInt64(data.count)
    }

    func pwrite(_ data: Data, at position: UInt64) throws {
        guard fd >= 0 else { throw InflateError.io("输出文件已经关闭。") }
        try data.withUnsafeBytes { raw in
            var sent = 0
            while sent < raw.count {
                let result = Darwin.pwrite(
                    fd,
                    raw.baseAddress!.advanced(by: sent),
                    raw.count - sent,
                    off_t(position + UInt64(sent))
                )
                if result < 0 {
                    if errno == EINTR { continue }
                    throw InflateError.io("回填 CRC 失败：\(String(cString: strerror(errno)))")
                }
                sent += result
            }
        }
    }

    func fsync() throws {
        guard fd >= 0 else { return }
        while Darwin.fsync(fd) != 0 {
            if errno == EINTR { continue }
            throw InflateError.io("同步到磁盘失败：\(String(cString: strerror(errno)))")
        }
    }

    func close() throws {
        guard fd >= 0 else { return }
        let descriptor = fd
        fd = -1
        if Darwin.close(descriptor) != 0 {
            throw InflateError.io("关闭输出文件失败：\(String(cString: strerror(errno)))")
        }
    }

    func closeQuietly() {
        if fd >= 0 {
            Darwin.close(fd)
            fd = -1
        }
    }
}

private extension Data {
    mutating func ncAppendLE(_ value: UInt16) {
        var little = value.littleEndian
        Swift.withUnsafeBytes(of: &little) { append(contentsOf: $0) }
    }

    mutating func ncAppendLE(_ value: UInt32) {
        var little = value.littleEndian
        Swift.withUnsafeBytes(of: &little) { append(contentsOf: $0) }
    }

    mutating func ncAppendLE(_ value: UInt64) {
        var little = value.littleEndian
        Swift.withUnsafeBytes(of: &little) { append(contentsOf: $0) }
    }
}

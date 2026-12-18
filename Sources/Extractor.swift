import Foundation
import Darwin
import zlib

struct ExtractionResult: Identifiable {
    let id = UUID()
    let sourceURL: URL
    let outputURLs: [URL]
    let archiveBytes: UInt64
    let extractedBytes: UInt64
    let entryCount: Int
    let elapsed: TimeInterval

    var ratioPercent: Double? {
        guard extractedBytes > 0 else { return nil }
        return Double(archiveBytes) / Double(extractedBytes) * 100.0
    }
}

private struct CentralEntry {
    let name: String
    let normalizedName: String
    let flags: UInt16
    let method: UInt16
    let crc: UInt32
    let compressedSize: UInt64
    let uncompressedSize: UInt64
    let localOffset: UInt64
    let externalAttributes: UInt32
    let dosTime: UInt16
    let dosDate: UInt16
    let kind: ExtractedKind

    var topLevelName: String {
        String(normalizedName.split(separator: "/", maxSplits: 1, omittingEmptySubsequences: false)[0])
    }
}

private enum ExtractedKind {
    case directory
    case regularFile
    case symbolicLink
}

private final class RandomAccessFile {
    let fd: Int32
    let size: UInt64
    let url: URL

    init(url: URL) throws {
        self.url = url
        let descriptor = Darwin.open(url.path, O_RDONLY)
        guard descriptor >= 0 else {
            throw InflateError.io("打不开 \(url.lastPathComponent)：\(String(cString: strerror(errno)))")
        }
        fd = descriptor
        var info = stat()
        guard fstat(descriptor, &info) == 0 else {
            let message = String(cString: strerror(errno))
            Darwin.close(descriptor)
            throw InflateError.io("读不了 \(url.lastPathComponent)：\(message)")
        }
        size = UInt64(max(0, info.st_size))
    }

    deinit {
        Darwin.close(fd)
    }

    func read(at position: UInt64, count: Int) throws -> Data {
        guard count >= 0, position <= size, UInt64(count) <= size - position else {
            throw InflateError.io("ZIP 被截断了：\(url.lastPathComponent)")
        }
        if count == 0 { return Data() }
        var data = Data(count: count)
        try data.withUnsafeMutableBytes { raw in
            var received = 0
            while received < count {
                let result = Darwin.pread(
                    fd,
                    raw.baseAddress!.advanced(by: received),
                    count - received,
                    off_t(position + UInt64(received))
                )
                if result < 0 {
                    if errno == EINTR { continue }
                    throw InflateError.io("读取 ZIP 失败：\(String(cString: strerror(errno)))")
                }
                if result == 0 {
                    throw InflateError.io("ZIP 意外结束：\(url.lastPathComponent)")
                }
                received += result
            }
        }
        return data
    }
}

private final class ZipArchiveReader {
    let file: RandomAccessFile
    let entries: [CentralEntry]
    let archiveBytes: UInt64

    init(url: URL) throws {
        let opened = try RandomAccessFile(url: url)
        file = opened
        archiveBytes = opened.size
        guard opened.size >= 22 else {
            throw InflateError.unsupported("\(url.lastPathComponent) 不是完整的 ZIP 文件")
        }

        let tailSize = Int(min(opened.size, 65_557))
        let tailStart = opened.size - UInt64(tailSize)
        let tail = try opened.read(at: tailStart, count: tailSize)
        var eocdIndex: Int?
        if tail.count >= 22 {
            for candidate in stride(from: tail.count - 22, through: 0, by: -1) {
                guard tail.le32(candidate) == 0x06054b50 else { continue }
                let commentLength = Int(tail.le16(candidate + 20))
                if candidate + 22 + commentLength == tail.count {
                    eocdIndex = candidate
                    break
                }
            }
        }
        guard let index = eocdIndex else {
            throw InflateError.unsupported("找不到 ZIP 的目录结尾；这个文件可能不是 ZIP 或已经损坏")
        }
        let eocdAbsolute = tailStart + UInt64(index)
        var entryCount = UInt64(tail.le16(index + 10))
        var directorySize = UInt64(tail.le32(index + 12))
        var directoryOffset = UInt64(tail.le32(index + 16))

        if eocdAbsolute >= 20 {
            let locator = try opened.read(at: eocdAbsolute - 20, count: 20)
            if locator.le32(0) == 0x07064b50 {
                let z64Offset = locator.le64(8)
                let record = try opened.read(at: z64Offset, count: 56)
                guard record.le32(0) == 0x06064b50 else {
                    throw InflateError.io("ZIP64 目录记录损坏")
                }
                let recordSize = record.le64(4)
                guard recordSize >= 44 else {
                    throw InflateError.io("ZIP64 目录记录长度异常")
                }
                entryCount = record.le64(32)
                directorySize = record.le64(40)
                directoryOffset = record.le64(48)
            }
        }

        guard directoryOffset <= opened.size,
              directorySize <= opened.size - directoryOffset,
              entryCount <= UInt64(Int.max) else {
            throw InflateError.io("ZIP 中央目录位置异常")
        }

        var parsed: [CentralEntry] = []
        parsed.reserveCapacity(Int(min(entryCount, 100_000)))
        var position = directoryOffset
        let directoryEnd = directoryOffset + directorySize
        var indexInDirectory: UInt64 = 0

        while indexInDirectory < entryCount {
            guard position + 46 <= directoryEnd else {
                throw InflateError.io("ZIP 中央目录提前结束")
            }
            let fixed = try opened.read(at: position, count: 46)
            guard fixed.le32(0) == 0x02014b50 else {
                throw InflateError.io("ZIP 中央目录签名异常（第 \(indexInDirectory + 1) 项）")
            }
            let flags = fixed.le16(8)
            let method = fixed.le16(10)
            let dosTime = fixed.le16(12)
            let dosDate = fixed.le16(14)
            let crc = fixed.le32(16)
            let compressed32 = fixed.le32(20)
            let uncompressed32 = fixed.le32(24)
            let nameLength = Int(fixed.le16(28))
            let extraLength = Int(fixed.le16(30))
            let commentLength = Int(fixed.le16(32))
            let external = fixed.le32(38)
            let local32 = fixed.le32(42)
            let variableLength = nameLength + extraLength + commentLength
            guard variableLength >= 0,
                  position + 46 + UInt64(variableLength) <= directoryEnd else {
                throw InflateError.io("ZIP 中央目录项长度异常")
            }
            let variable = try opened.read(at: position + 46, count: variableLength)
            let nameData = variable.prefix(nameLength)
            let extra = Data(variable.dropFirst(nameLength).prefix(extraLength))
            let decodedName = String(data: nameData, encoding: .utf8)
                ?? String(data: nameData, encoding: .isoLatin1)
                ?? ""
            guard !decodedName.isEmpty, !decodedName.utf8.contains(0) else {
                throw InflateError.io("ZIP 里有空文件名或非法文件名")
            }

            var compressed = UInt64(compressed32)
            var uncompressed = UInt64(uncompressed32)
            var localOffset = UInt64(local32)
            if compressed32 == UInt32.max || uncompressed32 == UInt32.max || local32 == UInt32.max {
                let values = try Self.parseZip64Extra(
                    extra,
                    needsUncompressed: uncompressed32 == UInt32.max,
                    needsCompressed: compressed32 == UInt32.max,
                    needsOffset: local32 == UInt32.max
                )
                var cursor = 0
                if uncompressed32 == UInt32.max {
                    uncompressed = values[cursor]
                    cursor += 1
                }
                if compressed32 == UInt32.max {
                    compressed = values[cursor]
                    cursor += 1
                }
                if local32 == UInt32.max {
                    localOffset = values[cursor]
                }
            }

            let normalized = try Extractor.normalizeArchivePath(decodedName)
            let unixMode = UInt16((external >> 16) & 0xFFFF)
            let type = UInt16(unixMode & 0o170000)
            let kind: ExtractedKind
            if decodedName.hasSuffix("/") || type == 0o040000 || ((external & 0x10) != 0 && type == 0) {
                kind = .directory
            } else if type == 0o120000 {
                kind = .symbolicLink
            } else {
                kind = .regularFile
            }

            parsed.append(
                CentralEntry(
                    name: decodedName,
                    normalizedName: normalized,
                    flags: flags,
                    method: method,
                    crc: crc,
                    compressedSize: compressed,
                    uncompressedSize: uncompressed,
                    localOffset: localOffset,
                    externalAttributes: external,
                    dosTime: dosTime,
                    dosDate: dosDate,
                    kind: kind
                )
            )
            position += UInt64(46 + variableLength)
            indexInDirectory += 1
        }
        entries = parsed
    }

    private static func parseZip64Extra(
        _ extra: Data,
        needsUncompressed: Bool,
        needsCompressed: Bool,
        needsOffset: Bool
    ) throws -> [UInt64] {
        var cursor = 0
        while cursor + 4 <= extra.count {
            let identifier = extra.le16(cursor)
            let size = Int(extra.le16(cursor + 2))
            cursor += 4
            guard cursor + size <= extra.count else { break }
            if identifier == 0x0001 {
                var valueCursor = cursor
                var result: [UInt64] = []
                for needed in [needsUncompressed, needsCompressed, needsOffset] where needed {
                    guard valueCursor + 8 <= cursor + size else {
                        throw InflateError.io("ZIP64 扩展字段长度不足")
                    }
                    result.append(extra.le64(valueCursor))
                    valueCursor += 8
                }
                return result
            }
            cursor += size
        }
        throw InflateError.io("ZIP64 条目缺少扩展字段")
    }
}

private struct DirectoryMetadata {
    let relativePath: String
    let permissions: UInt16
    let modificationDate: time_t
}

private struct DeferredLink {
    let relativePath: String
    let target: String
    let modificationDate: time_t
}

enum Extractor {
    private static let bufferSize = 1024 * 1024

    static func extract(
        archiveURL: URL,
        destinationDirectory: URL? = nil,
        control: OperationControl? = nil,
        progress: ((OperationProgress) -> Void)? = nil
    ) throws -> ExtractionResult {
        let started = Date()
        let meter = ProgressMeter()
        let archive = archiveURL.standardizedFileURL
        let destination = (destinationDirectory ?? archive.deletingLastPathComponent()).standardizedFileURL
        var isDirectory: ObjCBool = false
        guard FileManager.default.fileExists(atPath: destination.path, isDirectory: &isDirectory),
              isDirectory.boolValue else {
            throw InflateError.notFound(destination.path)
        }

        try control?.checkpoint()
        progress?(meter.snapshot(
            completed: 0,
            total: 0,
            fractionOverride: 0.01,
            message: "正在读取膨胀包的 ZIP 目录…",
            completedItems: 0,
            totalItems: 0,
            ratioPercent: nil
        ))

        let reader = try ZipArchiveReader(url: archive)
        guard !reader.entries.isEmpty else {
            throw InflateError.unsupported("这个 ZIP 里没有可解膨的项目")
        }

        var totalBytes: UInt64 = 0
        for entry in reader.entries {
            if entry.kind == .directory { continue }
            let (sum, overflow) = totalBytes.addingReportingOverflow(entry.uncompressedSize)
            guard !overflow else { throw InflateError.tooManyEntries }
            totalBytes = sum
        }
        let archiveRatio = totalBytes > 0
            ? Double(reader.archiveBytes) / Double(totalBytes) * 100.0
            : nil
        let totalItems = reader.entries.count
        try checkFreeSpace(for: destination, needed: totalBytes)

        let staging = destination.appendingPathComponent(".不压缩包解膨-\(UUID().uuidString).tmp")
        var stagingCreated = false
        var movedItems: [(from: URL, to: URL)] = []
        do {
            try FileManager.default.createDirectory(at: staging, withIntermediateDirectories: false, attributes: nil)
            stagingCreated = true
            let stagingPath = staging.path
            var directories: [DirectoryMetadata] = []
            var links: [DeferredLink] = []
            var topLevelOrder: [String] = []
            var topLevelSeen = Set<String>()
            for entry in reader.entries where !topLevelSeen.contains(entry.topLevelName) {
                topLevelSeen.insert(entry.topLevelName)
                topLevelOrder.append(entry.topLevelName)
            }

            var completedBytes: UInt64 = 0
            var completedItems = 0
            var linkPaths = Set<String>()

            progress?(meter.snapshot(
                completed: 0,
                total: totalBytes,
                fractionOverride: 0.05,
                message: "目录读完：共 \(totalItems) 项，开始解膨…",
                completedItems: 0,
                totalItems: totalItems,
                ratioPercent: archiveRatio
            ))

            for (index, entry) in reader.entries.enumerated() {
                try control?.checkpoint()
                guard !linkPaths.contains(where: { entry.normalizedName == $0 || entry.normalizedName.hasPrefix($0 + "/") }) else {
                    throw InflateError.unsupported("ZIP 里有一个符号链接下面还藏着文件，结构不安全：\(entry.normalizedName)")
                }
                let relative = entry.normalizedName
                let targetPath = stagingPath + "/" + relative
                let permissions = effectivePermissions(for: entry)
                let modificationDate = dateFromDOS(time: entry.dosTime, date: entry.dosDate)

                switch entry.kind {
                case .directory:
                    try ensureDirectory(targetPath, stagingRoot: stagingPath)
                    directories.append(
                        DirectoryMetadata(
                            relativePath: relative,
                            permissions: permissions,
                            modificationDate: modificationDate
                        )
                    )

                case .regularFile:
                    try ensureParentDirectories(for: targetPath, stagingRoot: stagingPath)
                    let descriptor = Darwin.open(targetPath, O_WRONLY | O_CREAT | O_EXCL, 0o600)
                    guard descriptor >= 0 else {
                        if errno == EEXIST {
                            throw InflateError.unsupported("ZIP 里有重名项目：\(relative)")
                        }
                        throw InflateError.io("建不了 \(relative)：\(String(cString: strerror(errno)))")
                    }
                    var fileClosed = false
                    do {
                        let crc = try streamEntry(
                            entry,
                            from: reader,
                            to: descriptor,
                            control: control,
                            progress: { added in
                                let done = completedBytes + added
                                let ratio = archiveRatio
                                progress?(meter.snapshot(
                                    completed: done,
                                    total: totalBytes,
                                    message: "正在解膨 \(relative) · \(index + 1)/\(totalItems)",
                                    completedItems: completedItems,
                                    totalItems: totalItems,
                                    ratioPercent: ratio
                                ))
                            }
                        )
                        guard crc == entry.crc else {
                            throw InflateError.io("CRC 校验失败：\(relative)")
                        }
                        Darwin.fchmod(descriptor, mode_t(permissions))
                        var times = [
                            timespec(tv_sec: modificationDate, tv_nsec: 0),
                            timespec(tv_sec: modificationDate, tv_nsec: 0)
                        ]
                        _ = Darwin.futimens(descriptor, &times)
                        let closeResult = Darwin.close(descriptor)
                        fileClosed = true
                        guard closeResult == 0 else {
                            throw InflateError.io("关闭 \(relative) 失败：\(String(cString: strerror(errno)))")
                        }
                    } catch {
                        if !fileClosed { Darwin.close(descriptor) }
                        unlink(targetPath)
                        throw error
                    }
                    completedBytes += entry.uncompressedSize

                case .symbolicLink:
                    guard entry.uncompressedSize <= 16 * 1024 * 1024 else {
                        throw InflateError.unsupported("符号链接目标长得离谱：\(relative)")
                    }
                    try ensureParentDirectories(for: targetPath, stagingRoot: stagingPath)
                    let payloadPath = stagingPath + "/.nocompress-link-\(UUID().uuidString)"
                    let descriptor = Darwin.open(payloadPath, O_WRONLY | O_CREAT | O_EXCL, 0o600)
                    guard descriptor >= 0 else {
                        throw InflateError.io("建不了符号链接临时文件：\(String(cString: strerror(errno)))")
                    }
                    defer { unlink(payloadPath) }
                    let crc = try streamEntry(
                        entry,
                        from: reader,
                        to: descriptor,
                        control: control,
                        progress: nil
                    )
                    Darwin.close(descriptor)
                    guard crc == entry.crc else {
                        throw InflateError.io("CRC 校验失败：\(relative)")
                    }
                    let payload = try Data(contentsOf: URL(fileURLWithPath: payloadPath))
                    guard let linkTarget = String(data: payload, encoding: .utf8), !linkTarget.isEmpty else {
                        throw InflateError.io("符号链接目标不是合法 UTF-8：\(relative)")
                    }
                    links.append(
                        DeferredLink(
                            relativePath: relative,
                            target: linkTarget,
                            modificationDate: modificationDate
                        )
                    )
                    linkPaths.insert(relative)
                    completedBytes += entry.uncompressedSize
                }

                completedItems += 1
                progress?(meter.snapshot(
                    completed: completedBytes,
                    total: totalBytes,
                    message: "已解膨 \(completedItems)/\(totalItems) 项 · \(relative)",
                    completedItems: completedItems,
                    totalItems: totalItems,
                    ratioPercent: archiveRatio
                ))
            }

            try control?.checkpoint()
            for link in links {
                let path = stagingPath + "/" + link.relativePath
                guard symlink(link.target, path) == 0 else {
                    throw InflateError.io("建不了符号链接 \(link.relativePath)：\(String(cString: strerror(errno)))")
                }
            }

            var mapping: [String: URL] = [:]
            for top in topLevelOrder {
                try control?.checkpoint()
                let source = staging.appendingPathComponent(top)
                guard FileManager.default.fileExists(atPath: source.path) else { continue }
                var destinationItem = uniqueItemURL(named: top, in: destination)
                if FileManager.default.fileExists(atPath: destinationItem.path) {
                    destinationItem = uniqueItemURL(named: top, in: destination)
                }
                do {
                    try FileManager.default.moveItem(at: source, to: destinationItem)
                } catch {
                    if FileManager.default.fileExists(atPath: destinationItem.path) {
                        destinationItem = uniqueItemURL(named: top, in: destination)
                        try FileManager.default.moveItem(at: source, to: destinationItem)
                    } else {
                        throw error
                    }
                }
                mapping[top] = destinationItem
                movedItems.append((source, destinationItem))
            }

            for directory in directories {
                guard let finalPath = mappedPath(relative: directory.relativePath, mapping: mapping) else { continue }
                _ = Darwin.chmod(finalPath, mode_t(directory.permissions))
                var times = [
                    timespec(tv_sec: directory.modificationDate, tv_nsec: 0),
                    timespec(tv_sec: directory.modificationDate, tv_nsec: 0)
                ]
                _ = Darwin.utimensat(AT_FDCWD, finalPath, &times, 0)
            }

            try? FileManager.default.removeItem(at: staging)
            stagingCreated = false
            let outputs = topLevelOrder.compactMap { mapping[$0] }
            progress?(meter.snapshot(
                completed: totalBytes,
                total: totalBytes,
                fractionOverride: 1.0,
                message: "解膨完成：\(outputs.count) 项，全部回到原来的样子。",
                completedItems: totalItems,
                totalItems: totalItems,
                ratioPercent: archiveRatio
            ))
            return ExtractionResult(
                sourceURL: archive,
                outputURLs: outputs,
                archiveBytes: reader.archiveBytes,
                extractedBytes: totalBytes,
                entryCount: totalItems,
                elapsed: Date().timeIntervalSince(started)
            )
        } catch {
            if stagingCreated {
                for moved in movedItems.reversed() {
                    if FileManager.default.fileExists(atPath: moved.to.path),
                       !FileManager.default.fileExists(atPath: moved.from.path) {
                        try? FileManager.default.moveItem(at: moved.to, to: moved.from)
                    }
                }
                try? FileManager.default.removeItem(at: staging)
            }
            throw error
        }
    }

    private static func streamEntry(
        _ entry: CentralEntry,
        from reader: ZipArchiveReader,
        to outputFD: Int32,
        control: OperationControl?,
        progress: ((UInt64) -> Void)?
    ) throws -> UInt32 {
        guard entry.flags & 0x0001 == 0 else {
            throw InflateError.unsupported("这个 ZIP 加密了，请先用正常解压工具输入密码：\(entry.normalizedName)")
        }
        guard entry.method == 0 || entry.method == 8 else {
            throw InflateError.unsupported("暂不支持压缩算法 \(entry.method)（\(entry.normalizedName)），请用正常解压工具")
        }
        guard entry.localOffset + 30 <= reader.file.size else {
            throw InflateError.io("本文件头超出 ZIP 范围：\(entry.normalizedName)")
        }
        let local = try reader.file.read(at: entry.localOffset, count: 30)
        guard local.le32(0) == 0x04034b50 else {
            throw InflateError.io("本文件头签名异常：\(entry.normalizedName)")
        }
        let nameLength = Int(local.le16(26))
        let extraLength = Int(local.le16(28))
        let dataStart = entry.localOffset + 30 + UInt64(nameLength + extraLength)
        guard dataStart <= reader.file.size,
              entry.compressedSize <= reader.file.size - dataStart else {
            throw InflateError.io("压缩数据超出 ZIP 范围：\(entry.normalizedName)")
        }

        if entry.method == 0 {
            guard entry.compressedSize == entry.uncompressedSize else {
                throw InflateError.io("存储条目大小不一致：\(entry.normalizedName)")
            }
            var crc: uLong = crc32(0, nil, 0)
            var copied: UInt64 = 0
            var chunkStart = dataStart
            while copied < entry.compressedSize {
                try control?.checkpoint()
                let amount = Int(min(UInt64(bufferSize), entry.compressedSize - copied))
                let chunk = try reader.file.read(at: chunkStart, count: amount)
                try writeAll(outputFD, data: chunk)
                crc = chunk.withUnsafeBytes { raw in
                    crc32(crc, raw.bindMemory(to: Bytef.self).baseAddress, uInt(amount))
                }
                copied += UInt64(amount)
                chunkStart += UInt64(amount)
                progress?(UInt64(amount))
            }
            return UInt32(truncatingIfNeeded: crc)
        }

        return try inflateDeflate(
            entry,
            from: reader,
            dataStart: dataStart,
            to: outputFD,
            control: control,
            progress: progress
        )
    }

    private static func inflateDeflate(
        _ entry: CentralEntry,
        from reader: ZipArchiveReader,
        dataStart: UInt64,
        to outputFD: Int32,
        control: OperationControl?,
        progress: ((UInt64) -> Void)?
    ) throws -> UInt32 {
        var stream = z_stream()
        let initResult = inflateInit2_(
            &stream,
            -MAX_WBITS,
            ZLIB_VERSION,
            Int32(MemoryLayout<z_stream>.size)
        )
        guard initResult == Z_OK else {
            throw InflateError.io("初始化 Deflate 解压器失败（\(initResult)）")
        }
        defer { inflateEnd(&stream) }

        guard let inputBuffer = malloc(bufferSize)?.assumingMemoryBound(to: UInt8.self),
              let outputBuffer = malloc(bufferSize)?.assumingMemoryBound(to: UInt8.self) else {
            throw InflateError.io("内存不足，开不了 Deflate 缓冲区")
        }
        defer {
            free(inputBuffer)
            free(outputBuffer)
        }

        var compressedRead: UInt64 = 0
        var producedTotal: UInt64 = 0
        var crc: uLong = crc32(0, nil, 0)
        var finished = false

        while !finished {
            try control?.checkpoint()
            if stream.avail_in == 0, compressedRead < entry.compressedSize {
                let amount = Int(min(UInt64(bufferSize), entry.compressedSize - compressedRead))
                let chunk = try reader.file.read(at: dataStart + compressedRead, count: amount)
                chunk.copyBytes(to: inputBuffer, count: amount)
                compressedRead += UInt64(amount)
                stream.next_in = inputBuffer
                stream.avail_in = uInt(amount)
            }

            stream.next_out = outputBuffer
            stream.avail_out = uInt(bufferSize)
            let status = inflate(&stream, Z_NO_FLUSH)
            let produced = bufferSize - Int(stream.avail_out)
            if produced > 0 {
                let produced64 = UInt64(produced)
                guard producedTotal <= entry.uncompressedSize,
                      produced64 <= entry.uncompressedSize - producedTotal else {
                    throw InflateError.io("Deflate 数据膨胀超过声明大小：\(entry.normalizedName)")
                }
                let chunk = Data(bytes: outputBuffer, count: produced)
                try writeAll(outputFD, data: chunk)
                crc = chunk.withUnsafeBytes { raw in
                    crc32(crc, raw.bindMemory(to: Bytef.self).baseAddress, uInt(produced))
                }
                producedTotal += produced64
                progress?(produced64)
            }

            if status == Z_STREAM_END {
                finished = true
            } else if status == Z_OK {
                if produced == 0, stream.avail_in == 0, compressedRead >= entry.compressedSize {
                    throw InflateError.io("Deflate 数据提前且无输出地停住了：\(entry.normalizedName)")
                }
            } else if status == Z_BUF_ERROR,
                      compressedRead >= entry.compressedSize,
                      stream.avail_in == 0,
                      produced == 0 {
                throw InflateError.io("Deflate 数据不完整：\(entry.normalizedName)")
            } else if status != Z_BUF_ERROR {
                throw InflateError.io("Deflate 解压失败（\(status)）：\(entry.normalizedName)")
            }
        }

        guard producedTotal == entry.uncompressedSize else {
            throw InflateError.io("解压后大小不符：\(entry.normalizedName)")
        }
        return UInt32(truncatingIfNeeded: crc)
    }

    private static func writeAll(_ fd: Int32, data: Data) throws {
        guard !data.isEmpty else { return }
        try data.withUnsafeBytes { raw in
            var sent = 0
            while sent < raw.count {
                let result = Darwin.write(fd, raw.baseAddress!.advanced(by: sent), raw.count - sent)
                if result < 0 {
                    if errno == EINTR { continue }
                    throw InflateError.io("写入解膨文件失败：\(String(cString: strerror(errno)))")
                }
                sent += result
            }
        }
    }

    private static func ensureDirectory(_ path: String, stagingRoot: String) throws {
        try ensureParentDirectories(for: path, stagingRoot: stagingRoot)
        if mkdir(path, 0o755) != 0 && errno != EEXIST {
            throw InflateError.io("建不了文件夹：\(String(cString: strerror(errno)))")
        }
        var isDirectory: ObjCBool = false
        guard FileManager.default.fileExists(atPath: path, isDirectory: &isDirectory),
              isDirectory.boolValue else {
            throw InflateError.unsupported("ZIP 里的文件夹和文件重名了")
        }
    }

    private static func ensureParentDirectories(for targetPath: String, stagingRoot: String) throws {
        let parent = (targetPath as NSString).deletingLastPathComponent
        guard parent.hasPrefix(stagingRoot) else {
            throw InflateError.unsupported("ZIP 里的路径想逃出解膨文件夹")
        }
        if FileManager.default.fileExists(atPath: parent) { return }
        try FileManager.default.createDirectory(
            atPath: parent,
            withIntermediateDirectories: true,
            attributes: [.posixPermissions: 0o755]
        )
    }

    fileprivate static func normalizeArchivePath(_ raw: String) throws -> String {
        let trimmed = raw.hasSuffix("/") ? String(raw.dropLast()) : raw
        guard !trimmed.isEmpty, !trimmed.hasPrefix("/") else {
            throw InflateError.unsupported("ZIP 里有不安全的绝对路径：\(raw)")
        }
        let parts = trimmed.split(separator: "/", omittingEmptySubsequences: false)
        guard !parts.isEmpty,
              parts.allSatisfy({ !$0.isEmpty && $0 != "." && $0 != ".." }) else {
            throw InflateError.unsupported("ZIP 里有越界路径：\(raw)")
        }
        return parts.joined(separator: "/")
    }

    private static func effectivePermissions(for entry: CentralEntry) -> UInt16 {
        let raw = UInt16((entry.externalAttributes >> 16) & 0xFFF)
        let permissions = raw & 0o777
        switch entry.kind {
        case .directory:
            return permissions == 0 ? 0o755 : permissions
        case .regularFile:
            return permissions == 0 ? 0o644 : permissions
        case .symbolicLink:
            return 0o755
        }
    }

    private static func dateFromDOS(time: UInt16, date: UInt16) -> time_t {
        var value = tm()
        value.tm_year = Int32((date >> 9) & 0x7F) + 80
        value.tm_mon = Int32((date >> 5) & 0x0F) - 1
        value.tm_mday = Int32(date & 0x1F)
        value.tm_hour = Int32((time >> 11) & 0x1F)
        value.tm_min = Int32((time >> 5) & 0x3F)
        value.tm_sec = Int32(time & 0x1F) * 2
        value.tm_isdst = -1
        let result = mktime(&value)
        return result == -1 ? time_t(Date().timeIntervalSince1970) : result
    }

    private static func mappedPath(relative: String, mapping: [String: URL]) -> String? {
        let parts = relative.split(separator: "/", maxSplits: 1, omittingEmptySubsequences: false)
        guard let first = parts.first, let base = mapping[String(first)] else { return nil }
        if parts.count == 1 { return base.path }
        return base.path + "/" + parts[1]
    }

    private static func uniqueItemURL(named name: String, in directory: URL) -> URL {
        let first = directory.appendingPathComponent(name)
        guard FileManager.default.fileExists(atPath: first.path) else { return first }
        let ns = name as NSString
        let ext = ns.pathExtension
        let stem = ns.deletingPathExtension
        for index in 2...9999 {
            let candidateName: String
            if ext.isEmpty {
                candidateName = "\(name) \(index)"
            } else if name.hasPrefix("."), stem.isEmpty {
                candidateName = "\(name) \(index)"
            } else {
                candidateName = "\(stem) \(index).\(ext)"
            }
            let candidate = directory.appendingPathComponent(candidateName)
            if !FileManager.default.fileExists(atPath: candidate.path) {
                return candidate
            }
        }
        return directory.appendingPathComponent(name + " \(UUID().uuidString.prefix(6))")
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
}

private extension Data {
    func le16(_ offset: Int) -> UInt16 {
        UInt16(self[offset]) | (UInt16(self[offset + 1]) << 8)
    }

    func le32(_ offset: Int) -> UInt32 {
        UInt32(self[offset])
            | (UInt32(self[offset + 1]) << 8)
            | (UInt32(self[offset + 2]) << 16)
            | (UInt32(self[offset + 3]) << 24)
    }

    func le64(_ offset: Int) -> UInt64 {
        var value: UInt64 = 0
        for index in 0..<8 {
            value |= UInt64(self[offset + index]) << UInt64(index * 8)
        }
        return value
    }
}

import Foundation
import AppKit
import Combine
import UniformTypeIdentifiers

enum InflationQuality: Int, CaseIterable, Identifiable {
    case fastest = 200
    case fast = 300
    case faster = 400
    case medium = 500
    case fairlyGood = 600
    case good = 700
    case veryGood = 800
    case best = 900
    case superQuality = 1000
    case overloaded = 2000
    case extreme = 10000

    var id: Int { rawValue }
    var percent: Int { rawValue }

    var name: String {
        switch self {
        case .fastest: return "最快"
        case .fast: return "快"
        case .faster: return "较快"
        case .medium: return "中"
        case .fairlyGood: return "较好"
        case .good: return "好"
        case .veryGood: return "很好"
        case .best: return "最好"
        case .superQuality: return "超级"
        case .overloaded: return "超载"
        case .extreme: return "极限"
        }
    }

    var jitter: Double {
        switch self {
        case .overloaded: return 200.0
        case .extreme: return 1000.0
        default: return 25.0
        }
    }

    var menuTitle: String {
        name
    }

    static func matching(percent: Int) -> InflationQuality {
        allCases.min(by: { abs($0.percent - percent) < abs($1.percent - percent) }) ?? .medium
    }
}

enum FinderRequestMode: String {
    case inflateTo = "inflate-to"
    case inflateHere = "inflate-here"
    case extractTo = "extract-to"
    case extractHere = "extract-here"
}

enum ActivityResult: Identifiable {
    case inflation(InflationResult)
    case extraction(ExtractionResult)

    var id: UUID {
        switch self {
        case .inflation(let result): return result.id
        case .extraction(let result): return result.id
        }
    }
}

struct ActiveTask: Identifiable {
    let id: UUID
    let kind: OperationKind
    let sourceName: String
    var progress: OperationProgress
    var paused: Bool
    var cancelling: Bool
}

final class AppModel: ObservableObject {
    static let shared = AppModel()
    static let qualityKey = "qualityPercent"

    @Published private(set) var quality: InflationQuality
    @Published private(set) var results: [ActivityResult] = []
    @Published private(set) var activeTask: ActiveTask?
    @Published private(set) var statusText = "把文件或文件夹丢进来，剩下的交给膨胀。"
    @Published var errorMessage: String?

    private enum Job {
        case inflate(source: URL, destination: URL, percent: Int, jitter: Double)
        case extract(source: URL, destination: URL)

        var sourceURL: URL {
            switch self {
            case .inflate(let source, _, _, _): return source
            case .extract(let source, _): return source
            }
        }

        var destination: URL {
            switch self {
            case .inflate(_, let destination, _, _): return destination
            case .extract(_, let destination): return destination
            }
        }

        var kind: OperationKind {
            switch self {
            case .inflate: return .inflate
            case .extract: return .extract
            }
        }
    }

    private var pending: [Job] = []
    private var batchOutputs: [URL] = []
    private var batchCreated = 0
    private var batchCancelled = false
    private var activeControl: OperationControl?

    private init() {
        let stored = UserDefaults.standard.integer(forKey: Self.qualityKey)
        quality = InflationQuality(rawValue: stored) ?? .medium
    }

    func setQuality(_ value: InflationQuality) {
        guard value != quality else { return }
        quality = value
        UserDefaults.standard.set(value.percent, forKey: Self.qualityKey)
    }

    func chooseZipToExtract() {
        let panel = NSOpenPanel()
        panel.title = "选择要解膨的 ZIP"
        panel.message = "选择膨胀包或其他标准 ZIP，再选择解膨到哪里。"
        panel.prompt = "下一步"
        panel.canChooseFiles = true
        panel.canChooseDirectories = false
        panel.allowsMultipleSelection = true
        panel.allowedContentTypes = [.zip]
        guard panel.runModal() == .OK else { return }
        chooseExtractDestination(panel.urls)
    }

    func extractInflatedResult(_ result: InflationResult) {
        chooseExtractDestination([result.outputURL])
    }

    func togglePause() {
        guard var task = activeTask, !task.cancelling, let control = activeControl else { return }
        if task.paused {
            control.resume()
            task.paused = false
        } else {
            control.pause()
            task.paused = true
        }
        activeTask = task
    }

    func cancelCurrent() {
        guard var task = activeTask, !task.cancelling else { return }
        pending.removeAll()
        batchCancelled = true
        task.cancelling = true
        task.paused = false
        activeTask = task
        activeControl?.cancel()
    }

    func enqueueInflate(
        _ urls: [URL],
        destinationDirectory: URL? = nil,
        quality overrideQuality: InflationQuality? = nil
    ) {
        dispatchPrecondition(condition: .onQueue(.main))
        let valid = urls.map { $0.standardizedFileURL }.filter {
            FileManager.default.fileExists(atPath: $0.path)
        }
        guard !valid.isEmpty else {
            errorMessage = "没有收到真实存在的文件或文件夹。"
            return
        }
        let chosen = overrideQuality ?? quality
        if let overrideQuality { setQuality(overrideQuality) }
        startNewBatchIfNeeded()
        var seen = Set(pendingKeys())
        for url in valid {
            let destination = (destinationDirectory ?? url.deletingLastPathComponent()).standardizedFileURL
            let key = "inflate|\(url.path)|\(destination.path)|\(chosen.percent)|\(chosen.jitter)"
            if seen.contains(key) { continue }
            seen.insert(key)
            pending.append(
                .inflate(
                    source: url,
                    destination: destination,
                    percent: chosen.percent,
                    jitter: chosen.jitter
                )
            )
        }
        if activeTask == nil { processNext() }
    }

    func enqueueExtract(_ urls: [URL], destinationDirectory: URL? = nil) {
        dispatchPrecondition(condition: .onQueue(.main))
        let valid = urls.map { $0.standardizedFileURL }.filter {
            FileManager.default.fileExists(atPath: $0.path)
        }
        let zips = valid.filter { $0.pathExtension.lowercased() == "zip" }
        guard zips.count == valid.count, !zips.isEmpty else {
            errorMessage = "“解膨”只接收 .zip 文件。其他文件可以拿去膨胀。"
            return
        }
        startNewBatchIfNeeded()
        var seen = Set(pendingKeys())
        for url in zips {
            let destination = (destinationDirectory ?? url.deletingLastPathComponent()).standardizedFileURL
            let key = "extract|\(url.path)|\(destination.path)"
            if seen.contains(key) { continue }
            seen.insert(key)
            pending.append(.extract(source: url, destination: destination))
        }
        if activeTask == nil { processNext() }
    }

    func presentFinderRequest(urls: [URL], mode: FinderRequestMode) {
        dispatchPrecondition(condition: .onQueue(.main))
        NSApp.activate(ignoringOtherApps: true)
        let valid = urls.map { $0.standardizedFileURL }.filter {
            FileManager.default.fileExists(atPath: $0.path)
        }
        guard !valid.isEmpty else {
            errorMessage = "Finder 没有把选中的文件或文件夹递过来。"
            return
        }
        switch mode {
        case .inflateHere:
            chooseQualityThenInflateHere(valid)
        case .inflateTo:
            chooseDestinationAndQuality(valid)
        case .extractHere:
            enqueueExtract(valid, destinationDirectory: nil)
        case .extractTo:
            chooseExtractDestination(valid)
        }
    }

    func reveal(_ result: ActivityResult) {
        switch result {
        case .inflation(let inflation):
            NSWorkspace.shared.activateFileViewerSelecting([inflation.outputURL])
        case .extraction(let extraction):
            NSWorkspace.shared.activateFileViewerSelecting(extraction.outputURLs)
        }
    }

    private func pendingKeys() -> [String] {
        pending.map { job in
            switch job {
            case .inflate(let source, let destination, let percent, let jitter):
                return "inflate|\(source.path)|\(destination.path)|\(percent)|\(jitter)"
            case .extract(let source, let destination):
                return "extract|\(source.path)|\(destination.path)"
            }
        }
    }

    private func startNewBatchIfNeeded() {
        if activeTask == nil, pending.isEmpty {
            batchOutputs.removeAll()
            batchCreated = 0
            batchCancelled = false
        }
    }

    private func chooseQualityThenInflateHere(_ urls: [URL]) {
        let alert = NSAlert()
        alert.alertStyle = .informational
        alert.messageText = "膨胀到当前文件夹"
        alert.informativeText = "选一个“膨胀质量”。膨胀包会直接生成在原文件或文件夹旁边。"
        alert.addButton(withTitle: "膨胀")
        alert.addButton(withTitle: "取消")
        let popup = makeQualityPopup()
        alert.accessoryView = popup
        guard alert.runModal() == .alertFirstButtonReturn else { return }
        enqueueInflate(urls, destinationDirectory: nil, quality: qualityFromPopup(popup))
    }

    private func chooseDestinationAndQuality(_ urls: [URL]) {
        let panel = NSOpenPanel()
        panel.title = "膨胀到……"
        panel.message = urls.count == 1
            ? "选择“\(urls[0].lastPathComponent)”的膨胀包保存到哪里，再选膨胀质量。"
            : "选择这 \(urls.count) 项的膨胀包保存到哪里，再选膨胀质量。"
        panel.prompt = "膨胀到这里"
        panel.canChooseFiles = false
        panel.canChooseDirectories = true
        panel.canCreateDirectories = true
        panel.allowsMultipleSelection = false
        panel.directoryURL = urls[0].deletingLastPathComponent()

        let container = NSView(frame: NSRect(x: 0, y: 0, width: 390, height: 70))
        let label = NSTextField(labelWithString: "膨胀质量")
        label.font = NSFont.systemFont(ofSize: 13, weight: .semibold)
        label.frame = NSRect(x: 0, y: 45, width: 390, height: 18)
        let popup = makeQualityPopup()
        popup.frame = NSRect(x: 0, y: 8, width: 390, height: 30)
        container.addSubview(label)
        container.addSubview(popup)
        panel.accessoryView = container

        guard panel.runModal() == .OK, let destination = panel.url else { return }
        enqueueInflate(urls, destinationDirectory: destination, quality: qualityFromPopup(popup))
    }

    private func chooseExtractDestination(_ urls: [URL]) {
        let panel = NSOpenPanel()
        panel.title = "解膨到……"
        panel.message = urls.count == 1
            ? "选择“\(urls[0].lastPathComponent)”解膨到哪里。"
            : "选择这 \(urls.count) 个 ZIP 解膨到哪里。"
        panel.prompt = "解膨到这里"
        panel.canChooseFiles = false
        panel.canChooseDirectories = true
        panel.canCreateDirectories = true
        panel.allowsMultipleSelection = false
        panel.directoryURL = urls[0].deletingLastPathComponent()
        guard panel.runModal() == .OK, let destination = panel.url else { return }
        enqueueExtract(urls, destinationDirectory: destination)
    }

    private func makeQualityPopup() -> NSPopUpButton {
        let popup = NSPopUpButton(frame: NSRect(x: 0, y: 0, width: 390, height: 30), pullsDown: false)
        for option in InflationQuality.allCases {
            popup.addItem(withTitle: option.menuTitle)
        }
        if let index = InflationQuality.allCases.firstIndex(of: quality) {
            popup.selectItem(at: index)
        }
        return popup
    }

    private func qualityFromPopup(_ popup: NSPopUpButton) -> InflationQuality {
        let options = InflationQuality.allCases
        let index = min(max(popup.indexOfSelectedItem, 0), options.count - 1)
        return options[index]
    }

    private func processNext() {
        dispatchPrecondition(condition: .onQueue(.main))
        guard !pending.isEmpty else {
            finishBatch()
            return
        }
        let job = pending.removeFirst()
        let taskID = UUID()
        let control = OperationControl()
        activeControl = control
        activeTask = ActiveTask(
            id: taskID,
            kind: job.kind,
            sourceName: job.sourceURL.lastPathComponent,
            progress: OperationProgress(
                fraction: 0,
                message: "准备\(job.kind.title)…",
                completedBytes: 0,
                totalBytes: 0,
                completedItems: 0,
                totalItems: 0,
                ratioPercent: nil,
                speedBytesPerSecond: nil,
                remainingTime: nil,
                elapsed: 0
            ),
            paused: false,
            cancelling: false
        )

        DispatchQueue.global(qos: .userInitiated).async { [weak self] in
            do {
                let result: ActivityResult
                switch job {
                case .inflate(let source, let destination, let percent, let jitter):
                    let inflated = try Inflater.inflate(
                        sourceURL: source,
                        destinationDirectory: destination,
                        expansionPercent: Double(percent),
                        jitterPercentagePoints: jitter,
                        control: control
                    ) { [weak self] snapshot in
                        self?.updateTask(taskID, progress: snapshot)
                    }
                    result = .inflation(inflated)
                case .extract(let source, let destination):
                    let extracted = try Extractor.extract(
                        archiveURL: source,
                        destinationDirectory: destination,
                        control: control
                    ) { [weak self] snapshot in
                        self?.updateTask(taskID, progress: snapshot)
                    }
                    result = .extraction(extracted)
                }
                DispatchQueue.main.async {
                    guard let self else { return }
                    self.results.insert(result, at: 0)
                    if self.results.count > 8 {
                        self.results.removeLast(self.results.count - 8)
                    }
                    switch result {
                    case .inflation(let inflation):
                        self.batchOutputs.append(inflation.outputURL)
                    case .extraction(let extraction):
                        self.batchOutputs.append(contentsOf: extraction.outputURLs)
                    }
                    self.batchCreated += 1
                    self.activeControl = nil
                    self.activeTask = nil
                    self.processNext()
                }
            } catch {
                DispatchQueue.main.async {
                    guard let self else { return }
                    self.activeControl = nil
                    self.activeTask = nil
                    if case InflateError.cancelled = error {
                        self.batchCancelled = true
                    } else {
                        self.errorMessage = error.localizedDescription
                    }
                    self.processNext()
                }
            }
        }
    }

    private func updateTask(_ id: UUID, progress: OperationProgress) {
        DispatchQueue.main.async { [weak self] in
            guard let self, var task = self.activeTask, task.id == id else { return }
            task.progress = progress
            self.activeTask = task
        }
    }

    private func finishBatch() {
        guard activeTask == nil else { return }
        activeControl = nil
        let outputs = batchOutputs
        let made = batchCreated
        let cancelled = batchCancelled
        batchOutputs.removeAll()
        batchCreated = 0
        batchCancelled = false

        if cancelled {
            statusText = made > 0
                ? "已取消；已经完成的 \(made) 个结果保留，未完成的临时文件已清理。"
                : "已取消。临时文件已经清理，你的原文件安然无恙。"
        } else if made > 0 {
            statusText = made == 1
                ? "任务完成！"
                : "已完成 \(made) 项任务。"
            _ = outputs
        } else if errorMessage == nil {
            statusText = "把文件或文件夹丢进来，剩下的交给膨胀。"
        }
    }
}

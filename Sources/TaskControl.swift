import Foundation

enum OperationKind: String {
    case inflate
    case extract

    var title: String {
        switch self {
        case .inflate: return "膨胀"
        case .extract: return "解膨"
        }
    }

    var verb: String {
        switch self {
        case .inflate: return "正在膨胀"
        case .extract: return "正在解膨"
        }
    }

    var symbolName: String {
        switch self {
        case .inflate: return "arrow.up.left.and.arrow.down.right.circle.fill"
        case .extract: return "arrow.down.right.and.arrow.up.left.circle.fill"
        }
    }
}

struct OperationProgress {
    let fraction: Double
    let message: String
    let completedBytes: UInt64
    let totalBytes: UInt64
    let completedItems: Int
    let totalItems: Int
    let ratioPercent: Double?
    let speedBytesPerSecond: Double?
    let remainingTime: TimeInterval?
    let elapsed: TimeInterval
}

final class ProgressMeter {
    private let started = Date()

    func snapshot(
        completed: UInt64,
        total: UInt64,
        fractionOverride: Double? = nil,
        message: String,
        completedItems: Int,
        totalItems: Int,
        ratioPercent: Double?
    ) -> OperationProgress {
        let now = Date()
        let elapsed = max(now.timeIntervalSince(started), 0.001)
        let fraction: Double
        if let fractionOverride {
            fraction = fractionOverride
        } else if total > 0 {
            fraction = min(max(Double(completed) / Double(total), 0), 1)
        } else if totalItems > 0 {
            fraction = min(max(Double(completedItems) / Double(totalItems), 0), 1)
        } else {
            fraction = 0
        }
        let speed = Double(completed) / elapsed
        let remaining: TimeInterval?
        if total > completed, speed > 0 {
            remaining = Double(total - completed) / speed
        } else if total > 0, completed >= total {
            remaining = 0
        } else {
            remaining = nil
        }
        return OperationProgress(
            fraction: fraction,
            message: message,
            completedBytes: completed,
            totalBytes: total,
            completedItems: completedItems,
            totalItems: totalItems,
            ratioPercent: ratioPercent,
            speedBytesPerSecond: completed > 0 ? speed : nil,
            remainingTime: remaining,
            elapsed: elapsed
        )
    }
}

final class OperationControl {
    private let condition = NSCondition()
    private var paused = false
    private var cancelled = false

    func pause() {
        condition.lock()
        paused = true
        condition.unlock()
    }

    func resume() {
        condition.lock()
        paused = false
        condition.broadcast()
        condition.unlock()
    }

    func cancel() {
        condition.lock()
        cancelled = true
        paused = false
        condition.broadcast()
        condition.unlock()
    }

    func checkpoint() throws {
        condition.lock()
        while paused && !cancelled {
            condition.wait()
        }
        let shouldCancel = cancelled
        condition.unlock()
        if shouldCancel {
            throw InflateError.cancelled
        }
    }
}

enum TimeText {
    static func eta(_ interval: TimeInterval?) -> String {
        guard let interval else { return "计算中" }
        if interval <= 0.5 { return "马上" }
        let total = Int(interval.rounded(.up))
        let hours = total / 3600
        let minutes = (total % 3600) / 60
        let seconds = total % 60
        if hours > 0 {
            return String(format: "%d:%02d:%02d", hours, minutes, seconds)
        }
        return String(format: "%02d:%02d", minutes, seconds)
    }

    static func elapsed(_ interval: TimeInterval) -> String {
        let total = max(0, Int(interval))
        let minutes = total / 60
        let seconds = total % 60
        return String(format: "%02d:%02d", minutes, seconds)
    }

    static func speed(_ bytesPerSecond: Double?) -> String {
        guard let bytesPerSecond, bytesPerSecond.isFinite, bytesPerSecond > 0 else {
            return "—"
        }
        return ByteFormat.string(UInt64(bytesPerSecond)) + "/秒"
    }
}

import SwiftUI
import AppKit

struct ContentView: View {
    @ObservedObject var model: AppModel

    var body: some View {
        VStack(spacing: 0) {
            header
            Divider()
            ScrollView {
                Group {
                    if let task = model.activeTask {
                        activeTaskView(task)
                    } else if let latest = model.results.first {
                        resultView(latest)
                    } else {
                        waitingView
                    }
                }
                .padding(22)
                .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .top)
            }
            .background(Color(nsColor: .controlBackgroundColor).opacity(0.42))
            Divider()
            footer
        }
        .frame(width: 780, height: 650)
        .background(Color(nsColor: .windowBackgroundColor))
        .alert(
            "操作没有完成",
            isPresented: Binding(
                get: { model.errorMessage != nil },
                set: { if !$0 { model.errorMessage = nil } }
            )
        ) {
            Button("好", role: .cancel) {}
        } message: {
            Text(model.errorMessage ?? "")
        }
    }

    private var header: some View {
        HStack(alignment: .center, spacing: 14) {
            Image(nsImage: NSApp.applicationIconImage)
                .resizable()
                .interpolation(.high)
                .frame(width: 54, height: 54)

            VStack(alignment: .leading, spacing: 2) {
                Text(headerTitle)
                    .font(.system(size: 24, weight: .semibold))
                Text(headerSubtitle)
                    .font(.system(size: 13))
                    .foregroundStyle(.secondary)
                    .lineLimit(1)
                    .truncationMode(.middle)
            }
            Spacer(minLength: 12)
            if let task = model.activeTask {
                if task.cancelling {
                    HeaderBadge(text: "正在取消", systemImage: "xmark.circle.fill", color: .red)
                } else if task.paused {
                    HeaderBadge(text: "已暂停", systemImage: "pause.circle.fill", color: .orange)
                } else {
                    HeaderBadge(text: "正在进行", systemImage: "gearshape.2.fill", color: .accentColor)
                }
            } else if model.results.first != nil {
                HeaderBadge(text: "已完成", systemImage: "checkmark.circle.fill", color: .green)
            } else {
                HeaderBadge(text: "等待 Finder", systemImage: "cursorarrow.click.2", color: .secondary)
            }
        }
        .padding(.horizontal, 22)
        .padding(.vertical, 16)
    }

    private var headerTitle: String {
        if let task = model.activeTask {
            return task.kind.verb
        }
        if let latest = model.results.first {
            switch latest {
            case .inflation: return "膨胀完成"
            case .extraction(let result):
                return result.archiveBytes > result.extractedBytes * 11 / 10 ? "解膨完成" : "解压完成"
            }
        }
        return "不压缩包"
    }

    private var headerSubtitle: String {
        if let task = model.activeTask {
            return task.sourceName
        }
        switch model.results.first {
        case .inflation(let result):
            return result.outputURL.lastPathComponent
        case .extraction(let result):
            return result.sourceURL.lastPathComponent
        case .none:
            return "从 Finder 右键菜单启动，不常驻、不占 Dock"
        }
    }

    private func activeTaskView(_ task: ActiveTask) -> some View {
        let progress = task.progress
        let percent = min(100, Int(progress.fraction * 100))
        return VStack(spacing: 16) {
            GroupBox {
                VStack(alignment: .leading, spacing: 11) {
                    HStack(alignment: .firstTextBaseline) {
                        Text(progress.message)
                            .font(.system(size: 13, weight: .medium))
                            .lineLimit(1)
                            .truncationMode(.middle)
                        Spacer(minLength: 12)
                        Text("\(percent)%")
                            .font(.system(size: 30, weight: .semibold))
                            .monospacedDigit()
                    }
                    ProgressView(value: min(max(progress.fraction, 0), 1))
                        .progressViewStyle(.linear)
                        .tint(task.kind == .inflate ? .accentColor : .green)
                        .transaction { transaction in
                            transaction.animation = nil
                        }
                    HStack {
                        Text("已处理 \(ByteFormat.string(progress.completedBytes))")
                        if progress.totalBytes > 0 {
                            Text("／ \(ByteFormat.string(progress.totalBytes))")
                        }
                        Spacer()
                        Text("项目 \(progress.completedItems) / \(max(progress.totalItems, progress.completedItems))")
                    }
                    .font(.system(size: 12))
                    .foregroundStyle(.secondary)
                    .monospacedDigit()
                }
                .padding(4)
            } label: {
                Label(task.kind == .inflate ? "进度" : "解膨进度", systemImage: "chart.bar.fill")
            }

            GroupBox {
                VStack(spacing: 0) {
                    DetailRow(
                        title: "当前压缩率",
                        systemImage: "percent",
                        value: ByteFormat.ratio(progress.ratioPercent),
                        valueColor: task.kind == .inflate ? .accentColor : .green
                    )
                    Divider()
                    DetailRow(
                        title: "剩余时间",
                        systemImage: "hourglass",
                        value: TimeText.eta(progress.remainingTime)
                    )
                    Divider()
                    DetailRow(
                        title: "已用时间",
                        systemImage: "clock",
                        value: TimeText.elapsed(progress.elapsed)
                    )
                    Divider()
                    DetailRow(
                        title: "处理速度",
                        systemImage: "speedometer",
                        value: TimeText.speed(progress.speedBytesPerSecond)
                    )
                    Divider()
                    DetailRow(
                        title: "额外塞入的文件",
                        systemImage: "doc.badge.plus",
                        value: "0 项",
                        valueColor: .green
                    )
                }
                .padding(.vertical, 2)
            } label: {
                Label("详细信息", systemImage: "info.circle")
            }

            if task.paused {
                Label("已暂停。进度、速度和剩余时间都已冻结；点“继续”接着跑。", systemImage: "pause.circle.fill")
                    .font(.system(size: 12.5, weight: .medium))
                    .foregroundStyle(.orange)
                    .frame(maxWidth: .infinity, alignment: .leading)
                    .padding(.horizontal, 12)
                    .padding(.vertical, 9)
                    .background(Color.orange.opacity(0.10), in: RoundedRectangle(cornerRadius: 8))
            }

            HStack(spacing: 10) {
                Button {
                    model.togglePause()
                } label: {
                    Label(task.paused ? "继续" : "暂停", systemImage: task.paused ? "play.fill" : "pause.fill")
                        .frame(minWidth: 74)
                }
                .buttonStyle(.borderedProminent)
                .tint(task.paused ? .green : .accentColor)
                .controlSize(.large)
                .disabled(task.cancelling)

                Button(role: .destructive) {
                    model.cancelCurrent()
                } label: {
                    Label(task.cancelling ? "正在取消…" : "取消", systemImage: "xmark")
                        .frame(minWidth: 74)
                }
                .buttonStyle(.bordered)
                .controlSize(.large)
                .disabled(task.cancelling)

                Spacer()
                Text("取消后会自动清理未完成的临时文件。")
                    .font(.system(size: 12))
                    .foregroundStyle(.secondary)
            }
        }
    }

    @ViewBuilder
    private func resultView(_ result: ActivityResult) -> some View {
        switch result {
        case .inflation(let inflation):
            inflationResultView(inflation)
        case .extraction(let extraction):
            extractionResultView(extraction)
        }
    }

    private func inflationResultView(_ result: InflationResult) -> some View {
        VStack(spacing: 15) {
            GroupBox {
                HStack(spacing: 14) {
                    Image(systemName: "checkmark.seal.fill")
                        .font(.system(size: 34))
                        .foregroundStyle(.green)
                    VStack(alignment: .leading, spacing: 2) {
                        Text("膨胀包已生成")
                            .font(.system(size: 16, weight: .semibold))
                        Text(result.outputURL.path)
                            .font(.system(size: 12))
                            .foregroundStyle(.secondary)
                            .lineLimit(1)
                            .truncationMode(.middle)
                    }
                    Spacer()
                    Text("新增文件 0")
                        .font(.system(size: 11.5, weight: .semibold))
                        .foregroundStyle(.green)
                        .padding(.horizontal, 9)
                        .padding(.vertical, 4)
                        .background(Color.green.opacity(0.12), in: Capsule())
                }
                .padding(3)
            }

            GroupBox {
                VStack(spacing: 0) {
                    DetailRow(title: "原数据", systemImage: "doc", value: ByteFormat.string(result.sourceBytes))
                    Divider()
                    DetailRow(title: "膨胀包", systemImage: "shippingbox", value: ByteFormat.string(result.outputBytes))
                    Divider()
                    DetailRow(
                        title: "压缩率",
                        systemImage: "percent",
                        value: ByteFormat.ratio(result.ratioPercent),
                        valueColor: .accentColor
                    )
                    Divider()
                    DetailRow(
                        title: "已浪费",
                        systemImage: "arrow.up.left.and.arrow.down.right",
                        value: ByteFormat.string(result.outputBytes > result.sourceBytes ? result.outputBytes - result.sourceBytes : 0)
                    )
                    Divider()
                    DetailRow(title: "ZIP 内项目", systemImage: "list.bullet.rectangle", value: "\(result.entryCount) 项（全部是原物）")
                    Divider()
                    DetailRow(title: "解膨还原", systemImage: "checkmark.circle", value: "100%", valueColor: .green)
                    Divider()
                    DetailRow(title: "用时", systemImage: "clock", value: TimeText.elapsed(result.elapsed))
                }
                .padding(.vertical, 2)
            } label: {
                Label("结果详情", systemImage: "doc.text.magnifyingglass")
            }

            HStack(spacing: 10) {
                Button {
                    model.reveal(.inflation(result))
                } label: {
                    Label("在 Finder 中显示", systemImage: "folder")
                }
                .buttonStyle(.borderedProminent)
                .controlSize(.large)

                Button {
                    model.extractInflatedResult(result)
                } label: {
                    Label("解膨这个包…", systemImage: "arrow.down.right.and.arrow.up.left")
                }
                .buttonStyle(.bordered)
                .controlSize(.large)

                Spacer()
            }
        }
    }

    private func extractionResultView(_ result: ExtractionResult) -> some View {
        let isInflated = result.archiveBytes > result.extractedBytes * 11 / 10
        let outputName: String = {
            if result.outputURLs.count == 1 {
                return result.outputURLs[0].lastPathComponent
            }
            return "\(result.outputURLs.first?.lastPathComponent ?? "结果") 等 \(result.outputURLs.count) 项"
        }()
        return VStack(spacing: 15) {
            GroupBox {
                HStack(spacing: 14) {
                    Image(systemName: "checkmark.seal.fill")
                        .font(.system(size: 34))
                        .foregroundStyle(.green)
                    VStack(alignment: .leading, spacing: 2) {
                        Text(isInflated ? "已经解膨，内容 100% 原样回来" : "已经解压，内容 100% 原样回来")
                            .font(.system(size: 16, weight: .semibold))
                        Text(outputName)
                            .font(.system(size: 12))
                            .foregroundStyle(.secondary)
                            .lineLimit(1)
                            .truncationMode(.middle)
                    }
                    Spacer()
                    Text("还原 100%")
                        .font(.system(size: 11.5, weight: .semibold))
                        .foregroundStyle(.green)
                        .padding(.horizontal, 9)
                        .padding(.vertical, 4)
                        .background(Color.green.opacity(0.12), in: Capsule())
                }
                .padding(3)
            }

            GroupBox {
                VStack(spacing: 0) {
                    DetailRow(title: "ZIP 包", systemImage: "shippingbox", value: ByteFormat.string(result.archiveBytes))
                    Divider()
                    DetailRow(title: "原样取回", systemImage: "doc.on.doc", value: ByteFormat.string(result.extractedBytes))
                    Divider()
                    DetailRow(
                        title: isInflated ? "原膨胀率" : "原压缩率",
                        systemImage: "percent",
                        value: ByteFormat.ratio(result.ratioPercent),
                        valueColor: .accentColor
                    )
                    Divider()
                    DetailRow(title: "解膨还原", systemImage: "checkmark.circle", value: "100%", valueColor: .green)
                    Divider()
                    DetailRow(title: "ZIP 内项目", systemImage: "list.bullet.rectangle", value: "\(result.entryCount) 项")
                    Divider()
                    DetailRow(title: "膨胀区额外解出的文件", systemImage: "doc.badge.plus", value: "0 项", valueColor: .green)
                    Divider()
                    DetailRow(title: "用时", systemImage: "clock", value: TimeText.elapsed(result.elapsed))
                }
                .padding(.vertical, 2)
            } label: {
                Label("结果详情", systemImage: "doc.text.magnifyingglass")
            }

            HStack(spacing: 10) {
                Button {
                    model.reveal(.extraction(result))
                } label: {
                    Label("在 Finder 中显示", systemImage: "folder")
                }
                .buttonStyle(.borderedProminent)
                .controlSize(.large)
                Spacer()
            }
        }
    }

    private var waitingView: some View {
        VStack(spacing: 14) {
            Image(systemName: "cursorarrow.click.2")
                .font(.system(size: 38, weight: .light))
                .foregroundStyle(.secondary)
            Text("请从 Finder 右键菜单启动")
                .font(.system(size: 17, weight: .semibold))
            Text("右键任意文件或文件夹，选择“膨胀到……”或“膨胀到当前文件夹”。")
                .font(.system(size: 13))
                .foregroundStyle(.secondary)
                .multilineTextAlignment(.center)
        }
        .frame(maxWidth: .infinity, minHeight: 360)
    }

    private var footer: some View {
        HStack(spacing: 12) {
            Label("仅右键唤起 · 无后台常驻 · 无 Dock 图标", systemImage: "hand.tap")
                .font(.system(size: 12))
                .foregroundStyle(.secondary)
            Spacer()
            Text("Designed by 不压缩包 in Guangzhou · Think inflated.")
                .font(.system(size: 11))
                .foregroundStyle(.tertiary)
            if model.activeTask == nil {
                Button("解膨 ZIP…") {
                    model.chooseZipToExtract()
                }
                .buttonStyle(.bordered)
                .controlSize(.small)

                Button("关闭") {
                    NSApp.keyWindow?.performClose(nil)
                }
                .buttonStyle(.bordered)
                .controlSize(.small)
                .keyboardShortcut(.cancelAction)
            }
        }
        .padding(.horizontal, 18)
        .padding(.vertical, 11)
        .background(Color(nsColor: .windowBackgroundColor))
    }
}

private struct HeaderBadge: View {
    let text: String
    let systemImage: String
    let color: Color

    var body: some View {
        Label(text, systemImage: systemImage)
            .font(.system(size: 12, weight: .medium))
            .foregroundStyle(color)
            .padding(.horizontal, 10)
            .padding(.vertical, 5)
            .background(color.opacity(0.11), in: Capsule())
    }
}

private struct DetailRow: View {
    let title: String
    let systemImage: String
    let value: String
    var valueColor: Color = .primary

    var body: some View {
        HStack(spacing: 9) {
            Image(systemName: systemImage)
                .foregroundStyle(.secondary)
                .frame(width: 18)
            Text(title)
                .foregroundStyle(.primary)
            Spacer(minLength: 15)
            Text(value)
                .foregroundStyle(valueColor)
                .fontWeight(.medium)
                .monospacedDigit()
        }
        .font(.system(size: 13))
        .padding(.vertical, 8)
    }
}

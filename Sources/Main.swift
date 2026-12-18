import Foundation
import AppKit
import SwiftUI
import Combine

private let appVersion = "1.0.0"

final class AppDelegate: NSObject, NSApplicationDelegate {
    private var window: NSWindow?
    private var pendingRequestURLs: [URL] = []
    private var handledExternalRequest = false
    private var titleCancellable: AnyCancellable?

    func applicationDidFinishLaunching(_ notification: Notification) {
        buildMenu()
        for url in pendingRequestURLs {
            route(url)
        }
        pendingRequestURLs.removeAll()
        DispatchQueue.main.asyncAfter(deadline: .now() + 1.2) { [weak self] in
            guard let self, !self.handledExternalRequest else { return }
            NSApp.terminate(nil)
        }
    }

    func application(_ application: NSApplication, open urls: [URL]) {
        handledExternalRequest = true
        showWindow()
        for url in urls {
            route(url)
        }
    }

    func applicationShouldTerminateAfterLastWindowClosed(_ sender: NSApplication) -> Bool {
        true
    }

    @objc private func chooseZipFromMenu() {
        showWindow()
        AppModel.shared.chooseZipToExtract()
    }

    private func ensureWindow() {
        guard window == nil else { return }
        let content = ContentView(model: AppModel.shared)
        let hosting = NSHostingView(rootView: content)
        let created = NSWindow(
            contentRect: NSRect(x: 0, y: 0, width: 780, height: 650),
            styleMask: [.titled, .closable, .miniaturizable],
            backing: .buffered,
            defer: false
        )
        created.title = "正在膨胀"
        created.contentView = hosting
        created.setContentSize(NSSize(width: 780, height: 650))
        created.center()
        created.setFrameAutosaveName("NoCompressMainWindow")
        created.isReleasedWhenClosed = false
        window = created
        titleCancellable = AppModel.shared.$activeTask
            .receive(on: RunLoop.main)
            .sink { [weak self] task in
                guard let self else { return }
                if let task {
                    self.window?.title = task.kind.verb
                } else if let latest = AppModel.shared.results.first {
                    switch latest {
                    case .inflation:
                        self.window?.title = "膨胀完成"
                    case .extraction(let result):
                        self.window?.title = result.archiveBytes > result.extractedBytes * 11 / 10
                            ? "解膨完成"
                            : "解压完成"
                    }
                } else {
                    self.window?.title = "不压缩包"
                }
            }
    }

    private func showWindow() {
        ensureWindow()
        guard let window else { return }
        if window.isMiniaturized { window.deminiaturize(nil) }
        window.makeKeyAndOrderFront(nil)
        NSApp.activate(ignoringOtherApps: true)
    }

    private func buildMenu() {
        let mainMenu = NSMenu()
        let appItem = NSMenuItem()
        mainMenu.addItem(appItem)
        let appMenu = NSMenu()
        appMenu.addItem(
            withTitle: "关于不压缩包",
            action: #selector(NSApplication.orderFrontStandardAboutPanel(_:)),
            keyEquivalent: ""
        )
        appMenu.addItem(.separator())
        appMenu.addItem(
            withTitle: "隐藏不压缩包",
            action: #selector(NSApplication.hide(_:)),
            keyEquivalent: "h"
        )
        appMenu.addItem(
            withTitle: "隐藏其他",
            action: #selector(NSApplication.hideOtherApplications(_:)),
            keyEquivalent: "h"
        ).keyEquivalentModifierMask = [.command, .option]
        appMenu.addItem(
            withTitle: "显示全部",
            action: #selector(NSApplication.unhideAllApplications(_:)),
            keyEquivalent: ""
        )
        appMenu.addItem(.separator())
        appMenu.addItem(
            withTitle: "退出不压缩包",
            action: #selector(NSApplication.terminate(_:)),
            keyEquivalent: "q"
        )
        appItem.submenu = appMenu

        let fileItem = NSMenuItem()
        mainMenu.addItem(fileItem)
        let fileMenu = NSMenu(title: "文件")
        let extractItem = NSMenuItem(
            title: "解膨 ZIP…",
            action: #selector(chooseZipFromMenu),
            keyEquivalent: "o"
        )
        extractItem.target = self
        fileMenu.addItem(extractItem)
        fileMenu.addItem(.separator())
        fileMenu.addItem(
            withTitle: "关闭窗口",
            action: #selector(NSWindow.performClose(_:)),
            keyEquivalent: "w"
        )
        fileItem.submenu = fileMenu

        let windowItem = NSMenuItem()
        mainMenu.addItem(windowItem)
        let windowMenu = NSMenu(title: "窗口")
        windowMenu.addItem(
            withTitle: "最小化",
            action: #selector(NSWindow.performMiniaturize(_:)),
            keyEquivalent: "m"
        )
        windowMenu.addItem(
            withTitle: "关闭窗口",
            action: #selector(NSWindow.performClose(_:)),
            keyEquivalent: "w"
        )
        windowItem.submenu = windowMenu
        NSApp.mainMenu = mainMenu
        NSApp.windowsMenu = windowMenu
    }

    private func route(_ url: URL) {
        showWindow()
        if url.scheme?.lowercased() == "nocompress" {
            handleNoCompressURL(url)
        } else if url.isFileURL {
            AppModel.shared.enqueueInflate([url])
        }
    }

    private func handleNoCompressURL(_ url: URL) {
        guard let components = URLComponents(url: url, resolvingAgainstBaseURL: false),
              let requestPath = components.queryItems?.first(where: { $0.name == "request" })?.value else {
            return
        }
        let requestURL = URL(fileURLWithPath: requestPath)
        do {
            let data = try Data(contentsOf: requestURL)
            try? FileManager.default.removeItem(at: requestURL)
            guard let payload = try JSONSerialization.jsonObject(with: data) as? [String: Any],
                  let modeRaw = payload["mode"] as? String,
                  let mode = FinderRequestMode(rawValue: modeRaw),
                  let paths = payload["paths"] as? [String] else {
                return
            }
            let urls = paths.map { URL(fileURLWithPath: $0) }
            DispatchQueue.main.async {
                AppModel.shared.presentFinderRequest(urls: urls, mode: mode)
            }
        } catch {
            DispatchQueue.main.async {
                AppModel.shared.errorMessage = "Finder 菜单的请求没有读成功：\(error.localizedDescription)"
            }
        }
    }
}

@main
enum NoCompressMain {
    static func main() {
        let arguments = Array(CommandLine.arguments.dropFirst())
        if arguments.contains("--cli") {
            exit(runCLI(arguments.filter { $0 != "--cli" }))
        }
        if arguments.contains("--help") || arguments.contains("-h") {
            printHelp()
            exit(0)
        }
        if arguments.contains("--version") {
            print("不压缩包 \(appVersion)")
            exit(0)
        }
        let application = NSApplication.shared
        let delegate = AppDelegate()
        application.delegate = delegate
        application.setActivationPolicy(.accessory)
        application.run()
    }
}

private func printHelp() {
    print(
        """
        不压缩包 \(appVersion) — 只膨胀，不添菜

        图形界面：
          不压缩包

        命令行：
          不压缩包 --cli [--percent 160] [--to 输出目录] 文件或文件夹...
          不压缩包 --cli --extract [--to 输出目录] 膨胀包.zip...

        膨胀质量：最快 · 较快 · 中 · 高 · 极高 · 最高
        每次真实压缩率会按该质量的误差范围随机浮动。
        """
    )
}

private func runCLI(_ arguments: [String]) -> Int32 {
    if arguments.contains("--help") || arguments.contains("-h") {
        printHelp()
        return 0
    }
    if arguments.contains("--version") {
        print("不压缩包 \(appVersion)")
        return 0
    }

    var extractMode = false
    var percent = InflationQuality.medium.percent
    var destination: URL?
    var paths: [String] = []
    var index = 0
    while index < arguments.count {
        let argument = arguments[index]
        switch argument {
        case "--extract":
            extractMode = true
        case "--percent":
            index += 1
            guard index < arguments.count, let value = Int(arguments[index]) else {
                fputs("错误：--percent 后面要跟一个整数。\n", stderr)
                return 2
            }
            percent = min(max(value, 101), 1000)
        case "--to":
            index += 1
            guard index < arguments.count else {
                fputs("错误：--to 后面要跟一个目录。\n", stderr)
                return 2
            }
            destination = URL(fileURLWithPath: arguments[index])
        default:
            if argument.hasPrefix("-") {
                fputs("未知选项：\(argument)\n", stderr)
                return 2
            }
            paths.append(argument)
        }
        index += 1
    }

    guard !paths.isEmpty else {
        fputs("没有给文件路径。运行 `不压缩包 --help` 看用法。\n", stderr)
        return 2
    }

    var exitCode: Int32 = 0
    for path in paths {
        let input = URL(fileURLWithPath: path)
        do {
            if extractMode {
                let result = try Extractor.extract(
                    archiveURL: input,
                    destinationDirectory: destination
                )
                let names = result.outputURLs.map { $0.lastPathComponent }.joined(separator: "、")
                print("✅ 解膨成功：\(result.sourceURL.lastPathComponent) → \(names)")
                print(
                    "   膨胀包 \(ByteFormat.string(result.archiveBytes)) → 原样取回 \(ByteFormat.string(result.extractedBytes))"
                        + " ｜ 解膨还原 100% ｜ 原膨胀率 \(ByteFormat.ratio(result.ratioPercent))"
                        + " ｜ \(result.entryCount) 项 ｜ 新增 0 项 ｜ \(String(format: "%.2f", result.elapsed)) 秒"
                )
            } else {
                let jitter = InflationQuality.allCases
                    .first(where: { $0.percent == percent })?.jitter ?? 5.0
                let result = try Inflater.inflate(
                    sourceURL: input,
                    destinationDirectory: destination,
                    expansionPercent: Double(percent),
                    jitterPercentagePoints: jitter
                )
                print("✅ 膨胀成功：\(result.sourceURL.lastPathComponent) → \(result.outputURL.lastPathComponent)")
                print(
                    "   原数据 \(ByteFormat.string(result.sourceBytes)) → 膨胀包 \(ByteFormat.string(result.outputBytes))"
                        + " ｜ 压缩率 \(ByteFormat.ratio(result.ratioPercent))"
                        + " ｜ ZIP 内 \(result.entryCount) 项 ｜ 新增 0 项 ｜ \(String(format: "%.2f", result.elapsed)) 秒"
                )
            }
        } catch {
            fputs("❌ \(input.lastPathComponent)：\(error.localizedDescription)\n", stderr)
            exitCode = 1
        }
    }
    return exitCode
}

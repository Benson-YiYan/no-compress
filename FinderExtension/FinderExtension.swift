import Cocoa
import FinderSync

@objc(FinderSync)
final class FinderSync: FIFinderSync {
    override init() {
        super.init()
        FIFinderSyncController.default().directoryURLs = [URL(fileURLWithPath: "/")]
    }

    override func menu(for menuKind: FIMenuKind) -> NSMenu? {
        guard menuKind == .contextualMenuForItems else { return nil }
        let selected = FIFinderSyncController.default().selectedItemURLs() ?? []
        guard !selected.isEmpty else { return nil }

        let menu = NSMenu(title: "")
        let inflateTo = NSMenuItem(
            title: "膨胀到……",
            action: #selector(inflateTo(_:)),
            keyEquivalent: ""
        )
        inflateTo.target = self
        inflateTo.image = NSImage(
            systemSymbolName: "arrow.up.left.and.arrow.down.right.circle",
            accessibilityDescription: nil
        )
        menu.addItem(inflateTo)

        let inflateHere = NSMenuItem(
            title: "膨胀到当前文件夹",
            action: #selector(inflateHere(_:)),
            keyEquivalent: ""
        )
        inflateHere.target = self
        inflateHere.image = NSImage(
            systemSymbolName: "folder.badge.plus",
            accessibilityDescription: nil
        )
        menu.addItem(inflateHere)

        let allZIP = selected.allSatisfy { $0.pathExtension.lowercased() == "zip" }
        if allZIP {
            menu.addItem(.separator())
            let extractTo = NSMenuItem(
                title: "解膨到……",
                action: #selector(extractTo(_:)),
                keyEquivalent: ""
            )
            extractTo.target = self
            extractTo.image = NSImage(
                systemSymbolName: "arrow.down.right.and.arrow.up.left.circle",
                accessibilityDescription: nil
            )
            menu.addItem(extractTo)

            let extractHere = NSMenuItem(
                title: "解膨到当前文件夹",
                action: #selector(extractHere(_:)),
                keyEquivalent: ""
            )
            extractHere.target = self
            extractHere.image = NSImage(
                systemSymbolName: "shippingbox.and.arrow.backward",
                accessibilityDescription: nil
            )
            menu.addItem(extractHere)
        }
        return menu
    }

    @objc private func inflateTo(_ sender: Any?) {
        send(mode: .inflateTo)
    }

    @objc private func inflateHere(_ sender: Any?) {
        send(mode: .inflateHere)
    }

    @objc private func extractTo(_ sender: Any?) {
        send(mode: .extractTo)
    }

    @objc private func extractHere(_ sender: Any?) {
        send(mode: .extractHere)
    }

    private func send(mode: FinderRequestModeWire) {
        let urls = FIFinderSyncController.default().selectedItemURLs() ?? []
        guard !urls.isEmpty else { return }
        let payload: [String: Any] = [
            "mode": mode.rawValue,
            "paths": urls.map { $0.path }
        ]
        do {
            let data = try JSONSerialization.data(withJSONObject: payload, options: [])
            let requestURL = FileManager.default.temporaryDirectory
                .appendingPathComponent("nocompress-\(UUID().uuidString).json")
            try data.write(to: requestURL, options: .atomic)
            var components = URLComponents()
            components.scheme = "nocompress"
            components.host = "inflate"
            components.queryItems = [URLQueryItem(name: "request", value: requestURL.path)]
            guard let deepLink = components.url else {
                throw CocoaError(.coderInvalidValue)
            }
            if !NSWorkspace.shared.open(deepLink) {
                NSLog("不压缩包：打不开主应用回调链接")
            }
        } catch {
            NSLog("不压缩包 Finder 扩展发送请求失败：%@", error.localizedDescription)
        }
    }
}

private enum FinderRequestModeWire: String {
    case inflateTo = "inflate-to"
    case inflateHere = "inflate-here"
    case extractTo = "extract-to"
    case extractHere = "extract-here"
}

import AppKit
import Carbon.HIToolbox
import ScreenCaptureKit

/// Menu bar app: ⌃⌥⌘A (or the menu, or `open -a Annotate-to-Agent --args --capture`) freezes the
/// screen under the pointer for marking. Saved annotations that could not be sent are retried on
/// launch, every 3 minutes and after wake.
final class AppDelegate: NSObject, NSApplicationDelegate {
    private var statusItem: NSStatusItem!
    private var editor: Editor?
    private var hotKey: EventHotKeyRef?
    private var flushing = false
    private let pendingItem = NSMenuItem(title: "Send saved annotations now", action: #selector(flush), keyEquivalent: "")

    func applicationDidFinishLaunching(_ notification: Notification) {
        statusItem = NSStatusBar.system.statusItem(withLength: NSStatusItem.variableLength)
        statusItem.button?.image = NSImage(systemSymbolName: "pencil.tip.crop.circle", accessibilityDescription: "Annotate-to-Agent")
        let menu = NSMenu()
        let annotateItem = NSMenuItem(title: "Annotate screen", action: #selector(annotate), keyEquivalent: "a")
        annotateItem.keyEquivalentModifierMask = [.control, .option, .command]
        menu.addItem(annotateItem)
        menu.addItem(pendingItem)
        menu.addItem(NSMenuItem(title: "Open exports folder", action: #selector(openExports), keyEquivalent: ""))
        menu.addItem(.separator())
        menu.addItem(NSMenuItem(title: "Quit", action: #selector(NSApplication.terminate(_:)), keyEquivalent: "q"))
        for item in menu.items { item.target = item.action == #selector(NSApplication.terminate(_:)) ? nil : self }
        statusItem.menu = menu
        registerHotKey()
        NSWorkspace.shared.notificationCenter.addObserver(self, selector: #selector(flush),
                                                          name: NSWorkspace.didWakeNotification, object: nil)
        Timer.scheduledTimer(withTimeInterval: 180, repeats: true) { [weak self] _ in self?.flush() }
        flush()
        if CommandLine.arguments.contains("--capture") { annotate() }
    }

    func application(_ application: NSApplication, open urls: [URL]) {}

    private func registerHotKey() {
        var spec = EventTypeSpec(eventClass: OSType(kEventClassKeyboard), eventKind: UInt32(kEventHotKeyPressed))
        InstallEventHandler(GetApplicationEventTarget(), { _, _, user in
            let me = Unmanaged<AppDelegate>.fromOpaque(user!).takeUnretainedValue()
            DispatchQueue.main.async { me.annotate() }
            return noErr
        }, 1, &spec, Unmanaged.passUnretained(self).toOpaque(), nil)
        let id = EventHotKeyID(signature: OSType(0x4154_4147), id: 1) // "ATAG"
        RegisterEventHotKey(UInt32(kVK_ANSI_A), UInt32(controlKey | optionKey | cmdKey), id,
                            GetApplicationEventTarget(), 0, &hotKey)
    }

    @objc func annotate() {
        if let editor { editor.show(); return }
        guard CGPreflightScreenCaptureAccess() else {
            CGRequestScreenCaptureAccess()
            let alert = NSAlert()
            alert.messageText = "Annotate-to-Agent needs Screen Recording permission"
            alert.informativeText = "Turn it on in System Settings → Privacy & Security → Screen & System Audio Recording, then quit and reopen Annotate-to-Agent."
            NSApp.activate(ignoringOtherApps: true)
            alert.runModal()
            return
        }
        let mouse = NSEvent.mouseLocation
        let screen = NSScreen.screens.first { NSMouseInRect(mouse, $0.frame, false) } ?? NSScreen.main!
        Task { @MainActor [weak self] in
            guard let self else { return }
            do {
                let image = try await Self.capture(screen)
                let editor = Editor(image: image, screen: screen, handoff: Handoff.load())
                editor.onClose = { [weak self] in self?.editor = nil }
                self.editor = editor
                editor.show()
            } catch {
                let alert = NSAlert()
                alert.messageText = "Could not capture the screen"
                alert.informativeText = error.localizedDescription
                NSApp.activate(ignoringOtherApps: true)
                alert.runModal()
            }
        }
    }

    static func capture(_ screen: NSScreen) async throws -> CGImage {
        let number = screen.deviceDescription[NSDeviceDescriptionKey("NSScreenNumber")] as? NSNumber
        let content = try await SCShareableContent.excludingDesktopWindows(false, onScreenWindowsOnly: true)
        guard let display = content.displays.first(where: { $0.displayID == number?.uint32Value }) ?? content.displays.first else {
            throw NSError(domain: "AnnotateToAgent", code: 1, userInfo: [NSLocalizedDescriptionKey: "No display to capture."])
        }
        let filter = SCContentFilter(display: display, excludingWindows: [])
        let config = SCStreamConfiguration()
        config.width = Int(CGFloat(display.width) * screen.backingScaleFactor)
        config.height = Int(CGFloat(display.height) * screen.backingScaleFactor)
        config.showsCursor = false
        config.captureResolution = .best
        return try await SCScreenshotManager.captureImage(contentFilter: filter, configuration: config)
    }

    @objc func flush() {
        guard !flushing else { return }
        flushing = true
        DispatchQueue.global().async {
            let (sent, failed) = Outbox.sendPending()
            DispatchQueue.main.async {
                self.flushing = false
                if sent > 0 || failed > 0 {
                    self.statusItem.button?.toolTip = "Annotate-to-Agent: sent \(sent), refused \(failed)"
                }
            }
        }
    }

    @objc func openExports() {
        try? FileManager.default.createDirectory(at: AppPaths.exports, withIntermediateDirectories: true)
        NSWorkspace.shared.open(AppPaths.exports)
    }
}

// Headless check of the real delivery code: `Annotate-to-Agent --send-test dots|bot [--dry]`.
if let i = CommandLine.arguments.firstIndex(of: "--send-test") {
    let agent = CommandLine.arguments.count > i + 1 ? CommandLine.arguments[i + 1] : "dots"
    let rep = NSBitmapImageRep(bitmapDataPlanes: nil, pixelsWide: 320, pixelsHigh: 200, bitsPerSample: 8,
                               samplesPerPixel: 4, hasAlpha: true, isPlanar: false, colorSpaceName: .deviceRGB,
                               bytesPerRow: 0, bitsPerPixel: 0)!
    let png = rep.representation(using: .png, properties: [:])!
    let notes = [NoteRecord(number: 1, text: "Send test from the Mac app, ignore", color: "red", x: 10, y: 10, mark: nil)]
    do {
        let export = try Export.save(png: png, width: 320, height: 200, notes: notes)
        try Outbox.enqueue(Handoff.load(), export: export, notes: notes, agent: agent)
        if CommandLine.arguments.contains("--dry") {
            print("export \(export.id) queued for \(Handoff.name(agent)); payload:")
            print(Outbox.read(export.folder)!.payload)
            exit(0)
        }
        let (result, message) = Outbox.trySend(export.folder)
        print("\(result): \(message) (export \(export.id))")
        exit(result == .sent ? 0 : 1)
    } catch {
        print("error: \((error as? DeliveryError)?.message ?? error.localizedDescription)")
        exit(1)
    }
}

let app = NSApplication.shared
let delegate = AppDelegate()
app.delegate = delegate
app.setActivationPolicy(.accessory)
app.run()

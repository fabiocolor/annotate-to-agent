import AppKit
import Carbon.HIToolbox
import ScreenCaptureKit
import UniformTypeIdentifiers

/// Menu bar app: ⌃⌥⌘A (or the menu, or `open -a Annotate-to-Agent --args --capture`) freezes the
/// screen under the pointer for marking. Saved annotations that could not be sent are retried on
/// launch, every 3 minutes and after wake.
final class AppDelegate: NSObject, NSApplicationDelegate, NSMenuDelegate {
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
        menu.addItem(NSMenuItem(title: "Review image…", action: #selector(reviewImage), keyEquivalent: ""))
        menu.addItem(reviewSeparator)
        menu.addItem(pendingItem)
        menu.addItem(NSMenuItem(title: "Open exports folder", action: #selector(openExports), keyEquivalent: ""))
        menu.addItem(.separator())
        menu.addItem(NSMenuItem(title: "Quit", action: #selector(NSApplication.terminate(_:)), keyEquivalent: "q"))
        for item in menu.items { item.target = item.action == #selector(NSApplication.terminate(_:)) ? nil : self }
        menu.delegate = self
        statusItem.menu = menu
        registerHotKey()
        NSWorkspace.shared.notificationCenter.addObserver(self, selector: #selector(flush),
                                                          name: NSWorkspace.didWakeNotification, object: nil)
        Timer.scheduledTimer(withTimeInterval: 180, repeats: true) { [weak self] _ in self?.flush() }
        flush()
        let args = CommandLine.arguments
        if let i = args.firstIndex(of: "--image"), i + 1 < args.count { openImage(URL(fileURLWithPath: args[i + 1])) }
        else if let i = args.firstIndex(of: "--project"), i + 1 < args.count { openProject(URL(fileURLWithPath: args[i + 1])) }
        else if args.contains("--capture") { annotate() }
    }

    /// Finder's Open With, or `open -a Annotate-to-Agent <file>`: an image opens for review; a review
    /// shortcut (.json) fetches its project image.
    func application(_ application: NSApplication, open urls: [URL]) {
        guard let url = urls.first else { return }
        if url.pathExtension.lowercased() == "json" { openProject(url) } else { openImage(url) }
    }

    // MARK: Image review

    private let reviewSeparator = NSMenuItem.separator()
    private var projectItems: [NSMenuItem] = []

    /// One "Review <name>" item per saved review shortcut, refreshed each time the menu opens.
    func menuNeedsUpdate(_ menu: NSMenu) {
        for item in projectItems { menu.removeItem(item) }
        projectItems = ReviewProject.all().map { project in
            let item = NSMenuItem(title: "Review \(project.name)", action: #selector(openProjectItem(_:)), keyEquivalent: "")
            item.target = self
            item.representedObject = project.path
            return item
        }
        var index = menu.index(of: reviewSeparator)
        for item in projectItems { index += 1; menu.insertItem(item, at: index) }
    }

    @objc private func openProjectItem(_ item: NSMenuItem) {
        if let path = item.representedObject as? URL { openProject(path) }
    }

    @objc func reviewImage() {
        let panel = NSOpenPanel()
        panel.allowedContentTypes = [.png, .jpeg]
        panel.message = "Choose an image to mark up"
        NSApp.activate(ignoringOtherApps: true)
        guard panel.runModal() == .OK, let url = panel.url else { return }
        openImage(url)
    }

    func openImage(_ url: URL) {
        do { openReview(try ReviewSource.open(url.path)) } catch { reviewFailed(error) }
    }

    /// Fetches the project's image over SSH (off the main thread), then opens it.
    func openProject(_ path: URL) {
        DispatchQueue.global().async {
            let result = Result { try ReviewProject.load(path).fetch() }
            DispatchQueue.main.async {
                switch result {
                case let .success(source): self.openReview(source)
                case let .failure(error): self.reviewFailed(error)
                }
            }
        }
    }

    private func openReview(_ source: ReviewSource) {
        if let editor {
            editor.show()
            editor.setStatus("Finish or close this annotation first, then open the image again.", error: true)
            return
        }
        if offerDraft(for: source) { return }
        let mouse = NSEvent.mouseLocation
        let screen = NSScreen.screens.first { NSMouseInRect(mouse, $0.frame, false) } ?? NSScreen.main!
        start(Editor(image: source.image, screen: screen, handoff: Handoff.load(), review: source))
    }

    private func reviewFailed(_ error: Error) {
        let alert = NSAlert()
        alert.messageText = "Open in Annotate"
        alert.informativeText = (error as? DeliveryError)?.message ?? "Could not open the image for review."
        NSApp.activate(ignoringOtherApps: true)
        alert.runModal()
    }

    private func start(_ editor: Editor) {
        editor.onClose = { [weak self] in self?.editor = nil }
        self.editor = editor
        editor.show()
    }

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
        if offerDraft() { return }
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
                    self.start(Editor(image: image, screen: screen, handoff: Handoff.load()))
            } catch {
                let alert = NSAlert()
                alert.messageText = "Could not capture the screen"
                alert.informativeText = error.localizedDescription
                NSApp.activate(ignoringOtherApps: true)
                alert.runModal()
            }
        }
    }

    /// Offers the latest unfinished annotation (for a review, only one of that same image), as on
    /// Windows. True if it was reopened.
    private func offerDraft(for review: ReviewSource? = nil) -> Bool {
        guard let draft = AnnotationDraft.latest(for: review) else { return false }
        let alert = NSAlert()
        alert.messageText = "Recover annotation"
        alert.informativeText = "An unfinished annotation was saved. Reopen it? Choose No to start a new annotation and keep the draft."
        alert.addButton(withTitle: "Yes")
        alert.addButton(withTitle: "No")
        NSApp.activate(ignoringOtherApps: true)
        guard alert.runModal() == .alertFirstButtonReturn else { return false }
        do {
            let (image, state) = try draft.load()
            // The screen it was drawn on if it is still connected (same pixel size), else the one under the pointer.
            let mouse = NSEvent.mouseLocation
            let screen = NSScreen.screens.first {
                Int($0.frame.width * $0.backingScaleFactor) == image.width && Int($0.frame.height * $0.backingScaleFactor) == image.height
            } ?? NSScreen.screens.first { NSMouseInRect(mouse, $0.frame, false) } ?? NSScreen.main!
            let source = state.review.map {
                ReviewSource(name: $0.name, sourcePath: $0.sourcePath, sha256: $0.sha256, image: image, project: $0.project)
            }
            start(Editor(image: image, screen: screen, handoff: Handoff.load(), review: source, draft: draft, state: state))
            return true
        } catch {
            let failed = NSAlert()
            failed.messageText = "Could not open the saved draft"
            failed.informativeText = "Its files are still on this Mac, in \(draft.folder.path)."
            failed.runModal()
            return false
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
            // A dry run must not leave a queued export behind: the running app would send it.
            try? FileManager.default.removeItem(at: export.folder)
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

// Headless check of drafts, Move and image review: `Annotate-to-Agent --draft-test`.
if CommandLine.arguments.contains("--draft-test") {
    func check(_ ok: Bool, _ what: String) { print((ok ? "PASS " : "FAIL ") + what); if !ok { exit(1) } }
    let rep = NSBitmapImageRep(bitmapDataPlanes: nil, pixelsWide: 400, pixelsHigh: 300, bitsPerSample: 8,
                               samplesPerPixel: 4, hasAlpha: true, isPlanar: false, colorSpaceName: .deviceRGB,
                               bytesPerRow: 0, bitsPerPixel: 0)!
    let canvas = Canvas(image: rep.cgImage!, frame: NSRect(x: 0, y: 0, width: 400, height: 300))
    let now = Date()
    let state = DraftState(strokes: [
        DraftStroke(id: UUID(), points: [[50, 50], [80, 60]], ink: "red", width: 4, at: now, mark: 0),
        DraftStroke(id: UUID(), points: [[90, 70], [100, 90]], ink: "red", width: 4, at: now, mark: 0),
        DraftStroke(id: UUID(), points: [[300, 200], [320, 220]], ink: "green", width: 4, at: now, mark: 1)
    ], notes: [DraftNote(x: 150, y: 40, text: "make this bigger", ink: "red", mark: 0)], nextMark: 2)
    canvas.restore(state)
    check(canvas.draftState() == state, "restore rebuilds the same strokes, notes and marks")
    check(canvas.beginMove(at: CGPoint(x: 80, y: 60)), "Move picks up the mark under the pointer")
    canvas.move(to: CGPoint(x: 100, y: 90))
    check(canvas.endMove(), "the mark moved")
    let moved = canvas.draftState()
    check(moved.strokes[0].points[0] == [70, 80] && moved.strokes[1].points[0] == [110, 100], "all strokes of the mark move together")
    check(moved.strokes[2].points == state.strokes[2].points, "other marks stay put")
    check(canvas.records()[0].mark?["x"] == 68, "the linked note's badge follows the mark")
    check(canvas.beginMove(at: CGPoint(x: 300, y: 200)), "Move picks up the second mark")
    canvas.move(to: CGPoint(x: 900, y: 900))
    _ = canvas.endMove()
    check(canvas.draftState().strokes[2].points[1] == [398, 298], "a moved mark stays inside the image")
    canvas.undo(); canvas.undo()
    check(canvas.draftState() == state, "Undo reverts both moves")
    check(!canvas.beginMove(at: CGPoint(x: 220, y: 280)), "Move on empty space drags nothing")
    let folder = FileManager.default.temporaryDirectory.appendingPathComponent("ata-draft-\(UUID().uuidString)")
    let draft = AnnotationDraft(folder: folder)
    do {
        try draft.save(image: canvas.image, state: canvas.draftState())
        let (image, loaded) = try draft.load()
        check(loaded == state && image.width == 400 && image.height == 300, "a saved draft reloads exactly")
        try draft.delete()
        check(!FileManager.default.fileExists(atPath: folder.path), "deleting a draft removes its folder")
        // Image review: a local file, its draft identity, the letterboxed view and the hand-off text.
        let file = FileManager.default.temporaryDirectory.appendingPathComponent("ata-review-\(UUID().uuidString).png")
        try rep.representation(using: .png, properties: [:])!.write(to: file)
        let project = ReviewProject(host: "t3-host", sourcePath: "/srv/review/poster.png", reviewFolder: "/srv/review/marked")
        let review = try ReviewSource.open(file.path, project: project)
        try? FileManager.default.removeItem(at: file)
        check(review.name == "poster.png" && review.sha256.count == 64 && review.image.width == 400, "a review image opens with its project path and digest")
        var reviewed = state
        reviewed.review = review.draftInfo
        let reviewDraft = AnnotationDraft(folder: folder)
        try reviewDraft.save(image: review.image, state: reviewed)
        check(try reviewDraft.load().state.review == review.draftInfo, "a review draft remembers which image it belongs to")
        try reviewDraft.delete()
        let fit = Editor.fit(review.image, in: NSSize(width: 1000, height: 1000), review: true)
        check(fit == NSRect(x: 0, y: 125, width: 1000, height: 750), "a reviewed image keeps its proportions, centred")
        let payload = BotPayload.build(exportId: "x", notes: [], image: "h:/i.png", review: review).json
        check(payload.contains("It is a review of `/srv/review/poster.png` on t3-host"), "the hand-off says which image was reviewed")
    } catch {
        check(false, "draft round trip: \(error)")
    }
    exit(0)
}

let app = NSApplication.shared
let delegate = AppDelegate()
app.delegate = delegate
app.setActivationPolicy(.accessory)
app.run()

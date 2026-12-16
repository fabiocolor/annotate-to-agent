import AppKit

enum Ink: String, CaseIterable {
    case red, green, yellow
    var color: NSColor {
        switch self {
        case .red: return NSColor(srgbRed: 1, green: 0x3B / 255, blue: 0x30 / 255, alpha: 1)
        case .green: return NSColor(srgbRed: 0x34 / 255, green: 0xC7 / 255, blue: 0x59 / 255, alpha: 1)
        case .yellow: return NSColor(srgbRed: 1, green: 0xD6 / 255, blue: 0x0A / 255, alpha: 1)
        }
    }
}

struct Stroke {
    var id = UUID()
    var points: [CGPoint]   // image pixels
    var ink: Ink
    var width: CGFloat      // image pixels
    var at: Date
    var mark: Int
    var bounds: CGRect {
        guard let first = points.first else { return .zero }
        var r = CGRect(origin: first, size: .zero)
        for p in points { r = r.union(CGRect(origin: p, size: .zero)) }
        return r.insetBy(dx: -width / 2, dy: -width / 2)
    }
}

/// A note box on the frozen screen. Its origin is kept in image pixels.
final class NoteView: NSView {
    var number: Int { didSet { grip.stringValue = "⠿ \(number)" } }
    let ink: Ink
    var mark: Int?
    var origin: CGPoint
    let text = NSTextView()
    private let grip = NSTextField(labelWithString: "")
    private let close = NSButton(title: "✕", target: nil, action: nil)
    var onMove: (() -> Void)?
    var onDragEnd: (() -> Void)?
    var onEdit: (() -> Void)?
    var onDelete: ((NoteView) -> Void)?
    private var dragStart: (mouse: CGPoint, origin: CGPoint)?
    var pixelsPerPoint: CGFloat = 1
    /// With ✋ Move the whole box drags, not just its grip.
    var moveAnywhere = false { didSet { window?.invalidateCursorRects(for: self) } }

    static let size = NSSize(width: 280, height: 120)

    init(number: Int, ink: Ink, mark: Int?, origin: CGPoint) {
        self.number = number; self.ink = ink; self.mark = mark; self.origin = origin
        super.init(frame: NSRect(origin: .zero, size: NoteView.size))
        wantsLayer = true
        layer?.backgroundColor = NSColor(white: 0.08, alpha: 0.92).cgColor
        layer?.cornerRadius = 10
        layer?.borderWidth = 2
        layer?.borderColor = ink.color.cgColor
        grip.stringValue = "⠿ \(number)"
        grip.font = .boldSystemFont(ofSize: 13)
        grip.textColor = ink.color
        grip.frame = NSRect(x: 10, y: NoteView.size.height - 26, width: 200, height: 20)
        addSubview(grip)
        close.isBordered = false
        close.font = .systemFont(ofSize: 13)
        close.contentTintColor = .lightGray
        close.target = self; close.action = #selector(remove)
        close.frame = NSRect(x: NoteView.size.width - 30, y: NoteView.size.height - 28, width: 24, height: 24)
        addSubview(close)
        let scroll = NSScrollView(frame: NSRect(x: 8, y: 8, width: NoteView.size.width - 16, height: NoteView.size.height - 38))
        scroll.drawsBackground = false
        scroll.hasVerticalScroller = true
        scroll.autohidesScrollers = true
        text.frame = scroll.bounds
        text.autoresizingMask = [.width]
        text.isRichText = false
        text.drawsBackground = false
        text.textColor = .white
        text.insertionPointColor = .white
        text.font = .systemFont(ofSize: 15)
        text.isAutomaticQuoteSubstitutionEnabled = false
        scroll.documentView = text
        addSubview(scroll)
        NotificationCenter.default.addObserver(forName: NSText.didChangeNotification, object: text, queue: .main) { [weak self] _ in
            self?.onEdit?()
        }
    }

    /// The grip (and, in Move, the whole box) belongs to the note itself, so it drags; ✕ still works.
    override func hitTest(_ point: NSPoint) -> NSView? {
        guard frame.contains(point) else { return nil }
        let local = convert(point, from: superview)
        if close.frame.contains(local) { return super.hitTest(point) }
        if moveAnywhere || local.y >= bounds.height - 30 { return self }
        return super.hitTest(point)
    }

    required init?(coder: NSCoder) { fatalError() }

    @objc private func remove() { onDelete?(self) }

    override func mouseDown(with event: NSEvent) {
        dragStart = (event.locationInWindow, origin)
    }

    override func mouseDragged(with event: NSEvent) {
        guard let start = dragStart else { return }
        let dx = event.locationInWindow.x - start.mouse.x, dy = event.locationInWindow.y - start.mouse.y
        // Window coordinates are bottom-up, image pixels top-down.
        origin = CGPoint(x: start.origin.x + dx * pixelsPerPoint, y: start.origin.y - dy * pixelsPerPoint)
        onMove?()
    }

    override func mouseUp(with event: NSEvent) {
        guard let start = dragStart else { return }
        dragStart = nil
        if origin != start.origin { onDragEnd?() }
    }

    override func resetCursorRects() {
        addCursorRect(moveAnywhere ? bounds : NSRect(x: 0, y: bounds.height - 30, width: bounds.width - 32, height: 30), cursor: .openHand)
    }
}

/// The frozen screen, the strokes and the notes. Coordinates are image pixels; the view is flipped
/// and shows the image edge to edge, so one point is `pixelsPerPoint` image pixels.
final class Canvas: NSView {
    let image: CGImage
    var ink: Ink = .red
    var erasing = false
    var noteArmed = false { didSet { NSCursor.crosshair.set() } }
    /// ✋ Move: drag a mark (with the strokes of its note) or a whole note box.
    var moving = false {
        didSet {
            for n in notes { n.moveAnywhere = moving }
            if moving { NSCursor.openHand.set() } else { NSCursor.arrow.set() }
        }
    }
    private(set) var strokes: [Stroke] = []
    private(set) var notes: [NoteView] = []
    private enum UndoStep { case strokes(added: [Stroke], removed: [Stroke]), move(ids: Set<UUID>, by: CGVector) }
    private var undoStack: [UndoStep] = []
    private var inkDrag: (ids: Set<UUID>, start: CGPoint, bounds: CGRect, offset: CGVector)?
    /// Called after a Move drag lands, to go back to drawing.
    var moveDone: ((String) -> Void)?
    private var current: Stroke?
    private var downAt = Date(), downPoint = CGPoint.zero, moved = false
    private var holdTimer: Timer?
    private var nextMark = 0
    var changed: (() -> Void)?
    var status: ((String) -> Void)?

    static let markGap: TimeInterval = 3

    init(image: CGImage, frame: NSRect) {
        self.image = image
        super.init(frame: frame)
    }
    required init?(coder: NSCoder) { fatalError() }

    override var isFlipped: Bool { true }
    override var acceptsFirstResponder: Bool { true }
    override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }

    var pixelsPerPoint: CGFloat { CGFloat(image.width) / max(bounds.width, 1) }
    var hasMarks: Bool { !strokes.isEmpty || !notes.isEmpty }
    var canUndo: Bool { !undoStack.isEmpty }

    private func imagePoint(_ event: NSEvent) -> CGPoint {
        let p = convert(event.locationInWindow, from: nil)
        return CGPoint(x: p.x * pixelsPerPoint, y: p.y * pixelsPerPoint)
    }

    // MARK: Input

    override func mouseDown(with event: NSEvent) {
        window?.makeFirstResponder(self)
        let p = imagePoint(event)
        if moving { _ = beginMove(at: p); return }
        if noteArmed { noteArmed = false; placeNote(at: p); return }
        if erasing { erase(at: p); return }
        downAt = Date(); downPoint = p; moved = false
        current = Stroke(points: [p], ink: ink, width: 4 * pixelsPerPoint * pressureScale(event), at: Date(), mark: -1)
        holdTimer?.invalidate()
        holdTimer = Timer.scheduledTimer(withTimeInterval: 0.6, repeats: false) { [weak self] _ in
            guard let self, self.current != nil, !self.moved else { return }
            self.current = nil
            self.needsDisplay = true
            self.placeNote(at: self.downPoint)
        }
    }

    private func pressureScale(_ event: NSEvent) -> CGFloat {
        event.subtype == .tabletPoint && event.pressure > 0 ? CGFloat(0.6 + event.pressure * 0.8) : 1
    }

    override func mouseDragged(with event: NSEvent) {
        if inkDrag != nil { move(to: imagePoint(event)); return }
        if erasing { erase(at: imagePoint(event)); return }
        guard current != nil else { return }
        let p = imagePoint(event)
        if hypot(p.x - downPoint.x, p.y - downPoint.y) > 4 * pixelsPerPoint { moved = true }
        current!.points.append(p)
        needsDisplay = true
    }

    override func mouseUp(with event: NSEvent) {
        holdTimer?.invalidate()
        if inkDrag != nil {
            move(to: imagePoint(event))
            if endMove() { moveDone?("Mark moved. Back to drawing.") }
            return
        }
        guard var stroke = current else { return }
        current = nil
        if !moved {
            // A quick tap leaves nothing, unless it sits right beside fresh handwriting (the dot on an i).
            let near = strokes.last.map { Date().timeIntervalSince($0.at) < Canvas.markGap && $0.ink == stroke.ink
                && $0.bounds.insetBy(dx: -40 * pixelsPerPoint, dy: -40 * pixelsPerPoint).contains(downPoint) } ?? false
            guard near else { needsDisplay = true; return }
            stroke.points.append(CGPoint(x: downPoint.x + 0.5, y: downPoint.y + 0.5))
        }
        if let last = strokes.last, last.ink == stroke.ink, Date().timeIntervalSince(last.at) < Canvas.markGap {
            stroke.mark = last.mark
        } else {
            stroke.mark = nextMark; nextMark += 1
        }
        stroke.at = Date()
        strokes.append(stroke)
        undoStack.append(.strokes(added: [stroke], removed: []))
        needsDisplay = true
        changed?()
    }

    private func erase(at p: CGPoint) {
        let reach = 10 * pixelsPerPoint
        let hit = strokes.filter { s in
            s.bounds.insetBy(dx: -reach, dy: -reach).contains(p)
                && s.points.contains { hypot($0.x - p.x, $0.y - p.y) < reach + s.width }
        }
        guard !hit.isEmpty else { return }
        let ids = Set(hit.map(\.id))
        strokes.removeAll { ids.contains($0.id) }
        undoStack.append(.strokes(added: [], removed: hit))
        needsDisplay = true
        changed?()
    }

    func undo() {
        guard let step = undoStack.popLast() else { return }
        switch step {
        case let .strokes(added, removed):
            let ids = Set(added.map(\.id))
            strokes.removeAll { ids.contains($0.id) }
            strokes.append(contentsOf: removed)
            strokes.sort { $0.at < $1.at }
        case let .move(ids, by):
            translate(ids, by: CGVector(dx: -by.dx, dy: -by.dy))
        }
        needsDisplay = true
        changed?()
    }

    // MARK: Move

    /// Starts dragging the mark under `p`: every stroke of that mark moves together. False if none is near.
    func beginMove(at p: CGPoint) -> Bool {
        let reach = 24 * pixelsPerPoint
        guard let hit = strokes.last(where: { s in
            s.bounds.insetBy(dx: -reach, dy: -reach).contains(p)
                && s.points.contains { hypot($0.x - p.x, $0.y - p.y) < reach + s.width }
        }) else { return false }
        let group = strokes.filter { $0.mark == hit.mark }
        let bounds = group.dropFirst().reduce(group[0].bounds) { $0.union($1.bounds) }
        inkDrag = (Set(group.map(\.id)), p, bounds, .zero)
        return true
    }

    /// Moves the dragged mark so it follows `p`, kept inside the image.
    func move(to p: CGPoint) {
        guard var drag = inkDrag else { return }
        var dx = p.x - drag.start.x, dy = p.y - drag.start.y
        if drag.offset == .zero && hypot(dx, dy) < 3 * pixelsPerPoint { return }
        let w = CGFloat(image.width), h = CGFloat(image.height), b = drag.bounds
        dx = min(max(dx, min(0, -b.minX)), max(0, w - b.maxX))
        dy = min(max(dy, min(0, -b.minY)), max(0, h - b.maxY))
        translate(drag.ids, by: CGVector(dx: dx - drag.offset.dx, dy: dy - drag.offset.dy))
        drag.offset = CGVector(dx: dx, dy: dy)
        inkDrag = drag
        needsDisplay = true
    }

    /// Ends the drag. True if the mark moved (recorded for Undo).
    func endMove() -> Bool {
        guard let drag = inkDrag else { return false }
        inkDrag = nil
        guard drag.offset != .zero else { return false }
        undoStack.append(.move(ids: drag.ids, by: drag.offset))
        changed?()
        return true
    }

    private func translate(_ ids: Set<UUID>, by v: CGVector) {
        for i in strokes.indices where ids.contains(strokes[i].id) {
            strokes[i].points = strokes[i].points.map { CGPoint(x: $0.x + v.dx, y: $0.y + v.dy) }
        }
    }

    // MARK: Notes

    func markBounds(_ mark: Int) -> CGRect? {
        let rects = strokes.filter { $0.mark == mark }.map(\.bounds)
        guard let first = rects.first else { return nil }
        return rects.dropFirst().reduce(first) { $0.union($1) }
    }

    private func placeNote(at p: CGPoint) {
        // Link to the latest mark that has no note yet.
        let linked = Set(notes.compactMap(\.mark))
        let mark = strokes.reversed().first { !linked.contains($0.mark) }?.mark
        let ink = mark.flatMap { m in strokes.first { $0.mark == m }?.ink } ?? self.ink
        let note = addNote(origin: p, ink: ink, mark: mark, text: "")
        window?.makeFirstResponder(note.text)
        status?(mark == nil ? "Note \(note.number). Type or dictate (press fn twice)." :
                    "Note \(note.number), linked to the last mark. Type or dictate (press fn twice).")
        changed?()
    }

    @discardableResult
    private func addNote(origin: CGPoint, ink: Ink, mark: Int?, text: String) -> NoteView {
        let note = NoteView(number: notes.count + 1, ink: ink, mark: mark, origin: origin)
        note.text.string = text
        note.moveAnywhere = moving
        note.onMove = { [weak self] in self?.layoutNotes() }
        note.onDragEnd = { [weak self] in
            guard let self else { return }
            self.changed?()
            if self.moving { self.moveDone?("Note moved. Back to drawing.") }
        }
        note.onEdit = { [weak self] in self?.changed?() }
        note.onDelete = { [weak self] n in self?.deleteNote(n) }
        notes.append(note)
        addSubview(note)
        layoutNotes()
        return note
    }

    // MARK: Draft

    func draftState() -> DraftState {
        DraftState(
            strokes: strokes.map { s in
                DraftStroke(id: s.id, points: s.points.map { [Double($0.x), Double($0.y)] }, ink: s.ink.rawValue,
                            width: Double(s.width), at: s.at, mark: s.mark)
            },
            notes: notes.map { n in
                DraftNote(x: Double(n.origin.x), y: Double(n.origin.y), text: n.text.string, ink: n.ink.rawValue, mark: n.mark)
            },
            nextMark: nextMark)
    }

    func restore(_ state: DraftState) {
        strokes = state.strokes.map { d in
            Stroke(id: d.id, points: d.points.map { CGPoint(x: $0[0], y: $0[1]) }, ink: Ink(rawValue: d.ink) ?? .red,
                   width: CGFloat(d.width), at: d.at, mark: d.mark)
        }
        nextMark = max(state.nextMark, (strokes.map(\.mark).max() ?? -1) + 1)
        for d in state.notes {
            addNote(origin: CGPoint(x: d.x, y: d.y), ink: Ink(rawValue: d.ink) ?? .red, mark: d.mark, text: d.text)
        }
        needsDisplay = true
    }

    private func deleteNote(_ note: NoteView) {
        note.removeFromSuperview()
        notes.removeAll { $0 === note }
        for (i, n) in notes.enumerated() { n.number = i + 1 }
        layoutNotes()
        changed?()
    }

    func layoutNotes() {
        let ppp = pixelsPerPoint
        for n in notes {
            n.pixelsPerPoint = ppp
            var x = n.origin.x / ppp, y = n.origin.y / ppp
            x = min(max(x, 0), bounds.width - NoteView.size.width)
            y = min(max(y, 0), bounds.height - NoteView.size.height)
            n.frame = NSRect(x: x, y: y, width: NoteView.size.width, height: NoteView.size.height)
        }
        needsDisplay = true
    }

    func records() -> [NoteRecord] {
        notes.map { n in
            let box = noteBox(n)
            let mark = n.mark.flatMap(markBounds).map {
                ["x": Int($0.minX), "y": Int($0.minY), "width": Int($0.width), "height": Int($0.height)]
            }
            return NoteRecord(number: n.number, text: n.text.string, color: n.ink.rawValue,
                              x: Int(box.minX), y: Int(box.minY), mark: mark)
        }
    }

    /// The note's box in image pixels, as shown.
    func noteBox(_ n: NoteView) -> CGRect {
        let ppp = pixelsPerPoint
        return CGRect(x: n.frame.minX * ppp, y: n.frame.minY * ppp,
                      width: n.frame.width * ppp, height: n.frame.height * ppp)
    }

    // MARK: Drawing

    override func draw(_ dirtyRect: NSRect) {
        NSImage(cgImage: image, size: bounds.size).draw(in: bounds, from: .zero, operation: .copy, fraction: 1,
                                                        respectFlipped: true, hints: nil)
        guard let ctx = NSGraphicsContext.current?.cgContext else { return }
        ctx.saveGState()
        ctx.scaleBy(x: 1 / pixelsPerPoint, y: 1 / pixelsPerPoint)
        drawOverlay(ctx, includeNoteBoxes: false)
        ctx.restoreGState()
    }

    /// Strokes, mark badges and leader lines in image pixels; for export also the note boxes.
    func drawOverlay(_ ctx: CGContext, includeNoteBoxes: Bool) {
        let ppp = pixelsPerPoint
        ctx.setLineCap(.round); ctx.setLineJoin(.round)
        for s in strokes + (current.map { [$0] } ?? []) {
            ctx.setStrokeColor(s.ink.color.cgColor)
            ctx.setLineWidth(s.width)
            ctx.beginPath()
            ctx.addLines(between: s.points)
            ctx.strokePath()
        }
        for n in notes {
            let box = noteBox(n)
            if let m = n.mark, let r = markBounds(m) {
                let badge = CGPoint(x: r.minX, y: r.minY)
                let target = CGPoint(x: min(max(badge.x, box.minX), box.maxX), y: min(max(badge.y, box.minY), box.maxY))
                ctx.setStrokeColor(n.ink.color.cgColor)
                ctx.setLineWidth(2 * ppp)
                ctx.setLineDash(phase: 0, lengths: [6 * ppp, 5 * ppp])
                ctx.beginPath(); ctx.move(to: badge); ctx.addLine(to: target); ctx.strokePath()
                ctx.setLineDash(phase: 0, lengths: [])
                let radius = 12 * ppp
                ctx.setFillColor(n.ink.color.cgColor)
                ctx.fillEllipse(in: CGRect(x: badge.x - radius, y: badge.y - radius, width: radius * 2, height: radius * 2))
                drawText("\(n.number)", in: CGRect(x: badge.x - radius, y: badge.y - 9 * ppp, width: radius * 2, height: 18 * ppp),
                         size: 13 * ppp, color: .black, bold: true, centered: true, ctx: ctx)
            }
            if includeNoteBoxes {
                let path = CGPath(roundedRect: box, cornerWidth: 10 * ppp, cornerHeight: 10 * ppp, transform: nil)
                ctx.setFillColor(NSColor(white: 0.08, alpha: 0.92).cgColor)
                ctx.addPath(path); ctx.fillPath()
                ctx.setStrokeColor(n.ink.color.cgColor); ctx.setLineWidth(2 * ppp)
                ctx.addPath(path); ctx.strokePath()
                drawText("\(n.number)", in: CGRect(x: box.minX + 10 * ppp, y: box.minY + 6 * ppp, width: 40 * ppp, height: 20 * ppp),
                         size: 13 * ppp, color: n.ink.color, bold: true, centered: false, ctx: ctx)
                drawText(n.text.string, in: box.insetBy(dx: 10 * ppp, dy: 0).offsetBy(dx: 0, dy: 26 * ppp)
                            .intersection(box.insetBy(dx: 10 * ppp, dy: 8 * ppp)),
                         size: 15 * ppp, color: .white, bold: false, centered: false, ctx: ctx)
            }
        }
    }

    private func drawText(_ text: String, in rect: CGRect, size: CGFloat, color: NSColor, bold: Bool, centered: Bool, ctx: CGContext) {
        let style = NSMutableParagraphStyle()
        style.alignment = centered ? .center : .left
        style.lineBreakMode = .byWordWrapping
        let attributes: [NSAttributedString.Key: Any] = [
            .font: bold ? NSFont.boldSystemFont(ofSize: size) : NSFont.systemFont(ofSize: size),
            .foregroundColor: color, .paragraphStyle: style
        ]
        NSGraphicsContext.saveGraphicsState()
        NSGraphicsContext.current = NSGraphicsContext(cgContext: ctx, flipped: true)
        (text as NSString).draw(with: rect, options: [.usesLineFragmentOrigin, .truncatesLastVisibleLine], attributes: attributes)
        NSGraphicsContext.restoreGraphicsState()
    }

    /// The marked image at full resolution, notes included, as PNG.
    func renderPng() -> Data? {
        let w = image.width, h = image.height
        guard let ctx = CGContext(data: nil, width: w, height: h, bitsPerComponent: 8, bytesPerRow: 0,
                                  space: CGColorSpace(name: CGColorSpace.sRGB)!,
                                  bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue) else { return nil }
        ctx.draw(image, in: CGRect(x: 0, y: 0, width: w, height: h))
        ctx.translateBy(x: 0, y: CGFloat(h))
        ctx.scaleBy(x: 1, y: -1)
        drawOverlay(ctx, includeNoteBoxes: true)
        guard let out = ctx.makeImage() else { return nil }
        return NSBitmapImageRep(cgImage: out).representation(using: .png, properties: [:])
    }
}

final class EditorWindow: NSWindow {
    override var canBecomeKey: Bool { true }
    override var canBecomeMain: Bool { true }
    var onEscape: (() -> Void)?

    override func sendEvent(_ event: NSEvent) {
        if event.type == .keyDown, event.keyCode == 53 { onEscape?(); return }
        super.sendEvent(event)
    }
}

/// One annotation session: the frozen screen with its toolbar.
final class Editor: NSObject, NSWindowDelegate {
    let window: EditorWindow
    let canvas: Canvas
    private let handoff: Handoff
    private var agentIndex = 0
    private var busy = false
    private var exported = false
    private let draft: AnnotationDraft
    private var draftTimer: Timer?
    private var draftDirty = false
    private var revision = 0
    private let status = NSTextField(labelWithString: "")
    private let statusPanel = NSVisualEffectView()
    private var inkButtons: [Ink: NSButton] = [:]
    private let eraseButton = NSButton(title: "Erase", target: nil, action: nil)
    private let moveButton = NSButton(title: "✋ Move", target: nil, action: nil)
    private let undoButton = NSButton(title: "Undo", target: nil, action: nil)
    private let agentButton = NSButton(title: "", target: nil, action: nil)
    private let threadButton = NSButton(title: "New thread", target: nil, action: nil)
    private let saveButton = NSButton(title: "Save review", target: nil, action: nil)
    /// Set when reviewing an image instead of a frozen screen.
    let review: ReviewSource?
    private let toolbar = NSVisualEffectView()
    var onClose: (() -> Void)?

    static let hint = "Draw with the pen or mouse. Press and hold still, or tap ＋ Note, to add a note."

    /// `draft` and `state` reopen a saved draft; otherwise a new draft starts with the first mark.
    init(image: CGImage, screen: NSScreen, handoff: Handoff, review: ReviewSource? = nil,
         draft: AnnotationDraft? = nil, state: DraftState? = nil) {
        self.handoff = handoff
        self.review = review
        self.draft = draft ?? AnnotationDraft.create()
        window = EditorWindow(contentRect: screen.frame, styleMask: [.borderless], backing: .buffered, defer: false, screen: screen)
        canvas = Canvas(image: image, frame: Editor.fit(image, in: screen.frame.size, review: review != nil))
        super.init()
        window.level = .screenSaver
        window.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .stationary]
        window.isReleasedWhenClosed = false
        window.delegate = self
        window.backgroundColor = .black
        window.setFrame(screen.frame, display: false)
        window.onEscape = { [weak self] in self?.escape() }
        let root = NSView(frame: NSRect(origin: .zero, size: screen.frame.size))
        canvas.autoresizingMask = review == nil ? [.width, .height] : [.minXMargin, .maxXMargin, .minYMargin, .maxYMargin]
        if let review { window.title = "Annotate-to-Agent — \(review.name)" }
        root.addSubview(canvas)
        window.contentView = root
        canvas.status = { [weak self] in self?.setStatus($0) }
        canvas.moveDone = { [weak self] in self?.setMoving(false, status: $0) }
        buildToolbar(in: root)
        buildStatus(in: root)
        showAgent()
        setStatus(Editor.hint)
        if let state {
            canvas.restore(state)
            setStatus("Draft recovered. Keep drawing or export when ready.")
        }
        canvas.changed = { [weak self] in self?.markChanged() }
        refresh()
    }

    func show() {
        NSApp.activate(ignoringOtherApps: true)
        window.makeKeyAndOrderFront(nil)
        window.makeFirstResponder(canvas)
    }

    private func button(_ title: String, _ action: Selector, tip: String) -> NSButton {
        let b = NSButton(title: title, target: self, action: action)
        b.bezelStyle = .rounded
        b.controlSize = .large
        b.toolTip = tip
        return b
    }

    private func buildToolbar(in root: NSView) {
        var views: [NSView] = []
        for ink in Ink.allCases {
            let b = NSButton(title: "", target: self, action: #selector(pickInk(_:)))
            b.bezelStyle = .rounded
            b.controlSize = .large
            b.attributedTitle = NSAttributedString(string: "●", attributes: [.foregroundColor: ink.color, .font: NSFont.systemFont(ofSize: 20)])
            b.identifier = NSUserInterfaceItemIdentifier(ink.rawValue)
            b.toolTip = ["red": "Red: change this", "green": "Green: keep this", "yellow": "Yellow"][ink.rawValue]
            b.setButtonType(.pushOnPushOff)
            inkButtons[ink] = b
            views.append(b)
        }
        views.append(button("＋ Note", #selector(armNote), tip: "Add a note, then click where it goes (or press and hold)"))
        eraseButton.target = self; eraseButton.action = #selector(toggleErase)
        eraseButton.bezelStyle = .rounded; eraseButton.controlSize = .large; eraseButton.setButtonType(.pushOnPushOff)
        undoButton.target = self; undoButton.action = #selector(undo)
        undoButton.bezelStyle = .rounded; undoButton.controlSize = .large
        moveButton.target = self; moveButton.action = #selector(toggleMove)
        moveButton.bezelStyle = .rounded; moveButton.controlSize = .large; moveButton.setButtonType(.pushOnPushOff)
        moveButton.toolTip = "Drag a mark or note. Click again to draw."
        views += [moveButton, eraseButton, undoButton]
        let divider = NSBox(); divider.boxType = .separator
        views.append(divider)
        views.append(button("Copy", #selector(copyImage), tip: "Copy the marked image to paste into an agent"))
        agentButton.target = self; agentButton.action = #selector(nextAgent)
        agentButton.bezelStyle = .rounded; agentButton.controlSize = .large
        agentButton.toolTip = "Who starts the new thread. Click to change."
        agentButton.isHidden = handoff.agents.count < 2
        threadButton.target = self; threadButton.action = #selector(newThread)
        threadButton.bezelStyle = .rounded; threadButton.controlSize = .large; threadButton.keyEquivalent = ""
        saveButton.target = self; saveButton.action = #selector(saveReview)
        saveButton.bezelStyle = .rounded; saveButton.controlSize = .large
        saveButton.toolTip = "Upload the marked image and notes to the project's review folder"
        saveButton.isHidden = review?.project == nil
        views += [saveButton, agentButton, threadButton, button("✕", #selector(closeEditor), tip: "Close (Esc)")]
        let stack = NSStackView(views: views)
        stack.orientation = .horizontal
        stack.spacing = 6
        stack.edgeInsets = NSEdgeInsets(top: 8, left: 10, bottom: 8, right: 10)
        toolbar.material = .hudWindow
        toolbar.blendingMode = .withinWindow
        toolbar.state = .active
        toolbar.wantsLayer = true
        toolbar.layer?.cornerRadius = 12
        toolbar.translatesAutoresizingMaskIntoConstraints = false
        stack.translatesAutoresizingMaskIntoConstraints = false
        toolbar.addSubview(stack)
        root.addSubview(toolbar)
        let top = (window.screen?.safeAreaInsets.top ?? 0) + 10
        NSLayoutConstraint.activate([
            stack.leadingAnchor.constraint(equalTo: toolbar.leadingAnchor),
            stack.trailingAnchor.constraint(equalTo: toolbar.trailingAnchor),
            stack.topAnchor.constraint(equalTo: toolbar.topAnchor),
            stack.bottomAnchor.constraint(equalTo: toolbar.bottomAnchor),
            toolbar.centerXAnchor.constraint(equalTo: root.centerXAnchor),
            toolbar.topAnchor.constraint(equalTo: root.topAnchor, constant: top),
            divider.widthAnchor.constraint(equalToConstant: 1),
            divider.heightAnchor.constraint(equalToConstant: 24)
        ])
        pickInk(inkButtons[.red]!)
    }

    private func buildStatus(in root: NSView) {
        statusPanel.material = .hudWindow
        statusPanel.blendingMode = .withinWindow
        statusPanel.state = .active
        statusPanel.wantsLayer = true
        statusPanel.layer?.cornerRadius = 10
        statusPanel.translatesAutoresizingMaskIntoConstraints = false
        status.translatesAutoresizingMaskIntoConstraints = false
        status.textColor = NSColor(white: 0.85, alpha: 1)
        status.font = .systemFont(ofSize: 14)
        status.maximumNumberOfLines = 3
        status.preferredMaxLayoutWidth = 900
        statusPanel.addSubview(status)
        root.addSubview(statusPanel)
        NSLayoutConstraint.activate([
            status.leadingAnchor.constraint(equalTo: statusPanel.leadingAnchor, constant: 14),
            status.trailingAnchor.constraint(equalTo: statusPanel.trailingAnchor, constant: -14),
            status.topAnchor.constraint(equalTo: statusPanel.topAnchor, constant: 8),
            status.bottomAnchor.constraint(equalTo: statusPanel.bottomAnchor, constant: -8),
            statusPanel.centerXAnchor.constraint(equalTo: root.centerXAnchor),
            statusPanel.bottomAnchor.constraint(equalTo: root.bottomAnchor, constant: -16)
        ])
    }

    func setStatus(_ text: String, error: Bool = false) {
        status.stringValue = text
        status.textColor = error ? NSColor(srgbRed: 1, green: 168 / 255, blue: 161 / 255, alpha: 1) : NSColor(white: 0.85, alpha: 1)
    }

    private func refresh() {
        undoButton.isEnabled = canvas.canUndo
    }

    // MARK: Local recovery

    private func markChanged() {
        revision += 1
        exported = false
        draftDirty = true
        refresh()
        if draftTimer == nil {
            draftTimer = Timer.scheduledTimer(withTimeInterval: 0.2, repeats: false) { [weak self] _ in self?.saveDraft() }
        }
    }

    @discardableResult
    private func saveDraft() -> Bool {
        draftTimer?.invalidate(); draftTimer = nil
        guard draftDirty else { return true }
        do {
            if canvas.hasMarks {
                var state = canvas.draftState()
                state.review = review?.draftInfo
                try draft.save(image: canvas.image, state: state)
            } else { try draft.delete() }
            draftDirty = false
            return true
        } catch {
            setStatus("Could not save a local draft. Your marks are still open.", error: true)
            return false
        }
    }

    private func markExported(_ savedRevision: Int) {
        guard revision == savedRevision else { return }
        exported = true
        draftDirty = false
        draftTimer?.invalidate(); draftTimer = nil
        deleteDraft()
    }

    private func deleteDraft() {
        do { try draft.delete() } catch { setStatus("The local recovery draft could not be removed.", error: true) }
    }

    private var agent: String { handoff.agents[agentIndex % handoff.agents.count] }

    private func showAgent() {
        let name = Handoff.name(agent)
        agentButton.title = name
        threadButton.toolTip = "Send to \(name) to start a new thread from these notes"
    }

    @objc private func nextAgent() {
        agentIndex = (agentIndex + 1) % handoff.agents.count
        showAgent()
        setStatus("New thread goes to \(Handoff.name(agent)).")
    }

    @objc private func pickInk(_ sender: NSButton) {
        guard let ink = Ink(rawValue: sender.identifier?.rawValue ?? "") else { return }
        canvas.ink = ink
        canvas.erasing = false
        eraseButton.state = .off
        if canvas.moving { setMoving(false, status: Editor.hint) }
        for (k, b) in inkButtons { b.state = k == ink ? .on : .off }
        window.makeFirstResponder(canvas)
    }

    @objc private func armNote() {
        setMoving(false)
        canvas.noteArmed = true
        canvas.erasing = false
        eraseButton.state = .off
        setStatus("Click where the note goes.")
    }

    @objc private func toggleMove() { setMoving(moveButton.state == .on) }

    private func setMoving(_ on: Bool, status text: String? = nil) {
        if on { canvas.erasing = false; canvas.noteArmed = false; eraseButton.state = .off }
        canvas.moving = on
        moveButton.state = on ? .on : .off
        saveDraft()
        if let text { setStatus(text) }
        else if on { setStatus("Drag a mark or note. Click ✋ Move again or choose a colour to draw.") }
        else { setStatus(Editor.hint) }
        window.makeFirstResponder(canvas)
    }

    @objc private func toggleErase() {
        if eraseButton.state == .on { setMoving(false) }
        canvas.erasing = eraseButton.state == .on
        setStatus(canvas.erasing ? "Erase: click or drag over a stroke." : Editor.hint)
    }

    @objc private func undo() { canvas.undo() }

    @objc private func copyImage() {
        guard canvas.hasMarks else { setStatus("Draw a mark or add a note first.", error: true); return }
        guard let png = canvas.renderPng() else { setStatus("Could not render the image.", error: true); return }
        let board = NSPasteboard.general
        board.clearContents()
        board.setData(png, forType: .png)
        if let image = NSImage(data: png), let tiff = image.tiffRepresentation { board.setData(tiff, forType: .tiff) }
        markExported(revision)
        setStatus("Copied. Paste it into any agent.")
        closeSoon(0.7)
    }

    @objc private func newThread() {
        let notes = canvas.records()
        guard notes.contains(where: { !$0.text.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty }) else {
            setStatus("Add a note with what you want first — the new thread starts from your notes.", error: true)
            return
        }
        guard !busy, let png = canvas.renderPng() else { return }
        busy = true
        toolbar.alphaValue = 0.5
        let agent = self.agent, handoff = self.handoff, savedRevision = revision
        do {
            let export = try Export.save(png: png, width: canvas.image.width, height: canvas.image.height, notes: notes,
                                         source: review)
            try Outbox.enqueue(handoff, export: export, notes: notes, agent: agent, review: review)
            markExported(savedRevision) // saved durably; delivery continues in the background if this attempt cannot finish
            setStatus("Sending to \(Handoff.name(agent))…")
            DispatchQueue.global().async {
                let (result, message) = Outbox.trySend(export.folder)
                DispatchQueue.main.async {
                    self.busy = false
                    self.toolbar.alphaValue = 1
                    self.setStatus(message, error: result == .failed)
                    if result != .failed && self.revision == savedRevision { self.closeSoon(result == .sent ? 2.5 : 4) }
                }
            }
        } catch {
            busy = false
            toolbar.alphaValue = 1
            setStatus((error as? DeliveryError)?.message ?? "Could not save the annotation.", error: true)
        }
    }

    /// Closes after a successful export, unless something was drawn or typed since.
    /// A frozen screen fills the display. A reviewed image keeps its proportions, centred.
    static func fit(_ image: CGImage, in size: NSSize, review: Bool) -> NSRect {
        guard review else { return NSRect(origin: .zero, size: size) }
        let scale = min(size.width / CGFloat(image.width), size.height / CGFloat(image.height))
        let w = CGFloat(image.width) * scale, h = CGFloat(image.height) * scale
        return NSRect(x: (size.width - w) / 2, y: (size.height - h) / 2, width: w, height: h)
    }

    @objc private func saveReview() {
        guard let review, let project = review.project, !busy else { return }
        guard canvas.hasMarks else { setStatus("Draw a mark or add a note first.", error: true); return }
        guard let png = canvas.renderPng() else { setStatus("Could not render the image.", error: true); return }
        let notes = canvas.records(), savedRevision = revision
        busy = true
        toolbar.alphaValue = 0.5
        setStatus("Saving review…")
        do {
            let export = try Export.save(png: png, width: canvas.image.width, height: canvas.image.height, notes: notes,
                                         source: review)
            DispatchQueue.global().async {
                let error = Result { try project.deliver(export) }.failure
                DispatchQueue.main.async {
                    self.busy = false
                    self.toolbar.alphaValue = 1
                    if let error {
                        self.setStatus((error as? DeliveryError)?.message ?? "Could not save the review.", error: true)
                    } else {
                        self.markExported(savedRevision)
                        self.setStatus("Saved on \(project.host) and this Mac.")
                    }
                }
            }
        } catch {
            busy = false
            toolbar.alphaValue = 1
            setStatus((error as? DeliveryError)?.message ?? "Could not save the review.", error: true)
        }
    }

    private func closeSoon(_ delay: TimeInterval) {
        let savedRevision = revision
        DispatchQueue.main.asyncAfter(deadline: .now() + delay) { [weak self] in
            guard let self, self.revision == savedRevision else { return }
            self.finish()
        }
    }

    private func escape() {
        if canvas.moving { setMoving(false); return }
        if canvas.noteArmed { canvas.noteArmed = false; setStatus(Editor.hint); return }
        closeEditor()
    }

    @objc private func closeEditor() {
        guard !busy else { return }
        if !exported && canvas.hasMarks {
            window.level = .normal
            let alert = NSAlert()
            alert.messageText = "Discard these marks and notes?"
            alert.addButton(withTitle: "Discard")
            alert.addButton(withTitle: "Cancel")
            let answer = alert.runModal()
            window.level = .screenSaver
            guard answer == .alertFirstButtonReturn else { saveDraft(); window.makeKeyAndOrderFront(nil); return }
        }
        finish()
    }

    /// An explicit close (after export or Discard) removes the draft; only an unexpected exit keeps it.
    private func finish() {
        guard window.isVisible else { return }
        draftTimer?.invalidate(); draftTimer = nil
        deleteDraft()
        window.orderOut(nil)
        window.close()
        onClose?()
    }
}

private extension Result {
    var failure: Failure? { if case let .failure(error) = self { return error } else { return nil } }
}

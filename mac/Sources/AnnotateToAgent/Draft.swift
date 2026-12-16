import AppKit

struct DraftStroke: Codable, Equatable {
    var id: UUID
    var points: [[Double]]   // [x, y] in image pixels
    var ink: String
    var width: Double
    var at: Date
    var mark: Int
}

struct DraftNote: Codable, Equatable {
    var x: Double
    var y: Double
    var text: String
    var ink: String
    var mark: Int?
}

/// The reviewed image a draft belongs to; nil for a frozen screen.
struct DraftReview: Codable, Equatable {
    var name: String
    var sourcePath: String
    var sha256: String
    var project: ReviewProject?
}

struct DraftState: Codable, Equatable {
    var review: DraftReview? = nil
    var strokes: [DraftStroke]
    var notes: [DraftNote]
    var nextMark: Int
}

/// A local copy of the open annotation, saved as you work, so an unexpected close never loses it.
/// `drafts/<id>/source.png` is the frozen screen (written once); `state.json` holds the strokes and
/// notes and is replaced atomically. Export or an explicit close removes the folder.
final class AnnotationDraft {
    let folder: URL
    static var root: URL { AppPaths.root.appendingPathComponent("drafts", isDirectory: true) }
    private var statePath: URL { folder.appendingPathComponent("state.json") }
    private var imagePath: URL { folder.appendingPathComponent("source.png") }

    init(folder: URL) { self.folder = folder }

    static func create() -> AnnotationDraft {
        AnnotationDraft(folder: root.appendingPathComponent(UUID().uuidString.lowercased(), isDirectory: true))
    }

    /// The most recently saved draft that has both its image and its state. With `review`, only a
    /// draft of that same image (same file and contents) counts, as on Windows.
    static func latest(for review: ReviewSource? = nil) -> AnnotationDraft? {
        let fm = FileManager.default
        guard let folders = try? fm.contentsOfDirectory(at: root, includingPropertiesForKeys: nil) else { return nil }
        let saved = folders.compactMap { folder -> (URL, Date)? in
            guard fm.fileExists(atPath: folder.appendingPathComponent("source.png").path),
                  let date = (try? fm.attributesOfItem(atPath: folder.appendingPathComponent("state.json").path))?[.modificationDate] as? Date
            else { return nil }
            return (folder, date)
        }
        for (folder, _) in saved.sorted(by: { $0.1 > $1.1 }) {
            let draft = AnnotationDraft(folder: folder)
            guard let review else { return draft }
            if let state = try? JSONDecoder().decode(DraftState.self, from: Data(contentsOf: draft.statePath)),
               state.review == review.draftInfo { return draft }
        }
        return nil
    }

    func save(image: CGImage, state: DraftState) throws {
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        if !FileManager.default.fileExists(atPath: imagePath.path) {
            guard let png = NSBitmapImageRep(cgImage: image).representation(using: .png, properties: [:]) else {
                throw DeliveryError(message: "Could not encode the draft image.")
            }
            try png.write(to: imagePath, options: .atomic)
        }
        try JSONEncoder().encode(state).write(to: statePath, options: .atomic)
    }

    func load() throws -> (image: CGImage, state: DraftState) {
        guard let rep = NSBitmapImageRep(data: try Data(contentsOf: imagePath)), let image = rep.cgImage else {
            throw DeliveryError(message: "The draft image is unreadable.")
        }
        return (image, try JSONDecoder().decode(DraftState.self, from: Data(contentsOf: statePath)))
    }

    func delete() throws {
        guard FileManager.default.fileExists(atPath: folder.path) else { return }
        try FileManager.default.removeItem(at: folder)
    }
}

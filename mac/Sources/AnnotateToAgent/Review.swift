import AppKit
import CryptoKit

/// An image opened for review: a local PNG or JPEG, or the current copy of a project image fetched
/// over SSH. Marks and notes go on it like on a frozen screen.
struct ReviewSource {
    let name: String
    let sourcePath: String
    let sha256: String
    let image: CGImage
    let project: ReviewProject?

    static func open(_ path: String, project: ReviewProject? = nil) throws -> ReviewSource {
        let url = URL(fileURLWithPath: path)
        let data = try Data(contentsOf: url)
        guard let rep = NSBitmapImageRep(data: data), let image = rep.cgImage else {
            throw DeliveryError(message: "\(url.lastPathComponent) is not a PNG or JPEG image.")
        }
        let sourcePath = project?.sourcePath ?? url.standardizedFileURL.path
        let digest = SHA256.hash(data: data).map { String(format: "%02x", $0) }.joined()
        return ReviewSource(name: (sourcePath as NSString).lastPathComponent, sourcePath: sourcePath,
                            sha256: digest, image: image, project: project)
    }

    var draftInfo: DraftReview {
        DraftReview(name: name, sourcePath: sourcePath, sha256: sha256, project: project)
    }
}

/// A review shortcut: where the image lives (`host:sourcePath`) and where **Save review** puts the
/// marked copy (`host:reviewFolder`). Stored as JSON in Application Support/AnnotateToAgent/projects.
struct ReviewProject: Codable, Equatable {
    var host: String
    var sourcePath: String
    var reviewFolder: String

    static var folder: URL { AppPaths.root.appendingPathComponent("projects", isDirectory: true) }

    /// The saved shortcuts, by name (file name without .json).
    static func all() -> [(name: String, path: URL)] {
        let files = (try? FileManager.default.contentsOfDirectory(at: folder, includingPropertiesForKeys: nil)) ?? []
        return files.filter { $0.pathExtension == "json" }
            .map { ($0.deletingPathExtension().lastPathComponent, $0) }
            .sorted { $0.name.localizedStandardCompare($1.name) == .orderedAscending }
    }

    static func load(_ path: URL) throws -> ReviewProject {
        guard let project = try? JSONDecoder().decode(ReviewProject.self, from: Data(contentsOf: path)),
              Ssh.isHost(project.host), Ssh.isRemotePath(project.sourcePath), Ssh.isRemotePath(project.reviewFolder)
        else { throw DeliveryError(message: "The image review shortcut has an invalid SSH host or path.") }
        return project
    }

    /// Fetches the image as it is now on the host.
    func fetch() throws -> ReviewSource {
        let temporary = FileManager.default.temporaryDirectory
            .appendingPathComponent("annotate-source-\(UUID().uuidString)", isDirectory: true)
        try FileManager.default.createDirectory(at: temporary, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: temporary) }
        try Ssh.fetch(host: host, path: sourcePath, into: temporary, as: "source-image",
                      failure: "Could not fetch the image from \(host). Check the connection and open it again.")
        return try ReviewSource.open(temporary.appendingPathComponent("source-image").path, project: self)
    }

    func deliver(_ export: Export) throws {
        try Ssh.upload(host: host, folder: reviewFolder, export: export,
                       failure: "Saved on this Mac in \(export.folder.path). Click Save review to retry sending to \(host).")
    }
}

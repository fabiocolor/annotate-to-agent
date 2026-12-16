import AppKit
import Foundation

enum AppPaths {
    static var root: URL {
        FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
            .appendingPathComponent("AnnotateToAgent", isDirectory: true)
    }
    static var exports: URL { root.appendingPathComponent("exports", isDirectory: true) }
}

struct DeliveryError: Error {
    let message: String
    /// The receiver answered and said no, so retrying the same request will not help.
    var refused = false
}

/// Where the marked image is parked, and who starts the new thread from it. Same settings as the
/// Windows app: @bot gets the hand-off by webhook, Dots (and later Duet or Muse) through
/// `inboxCommand` on the image host, which starts a T3 Code workflow run that wakes the agent.
struct Handoff {
    static let known = ["bot", "dots", "duet", "muse"]
    static let defaultInboxCommand = "~/.local/bin/agent-inbox"

    var host: String
    var inbox: String
    var agents: [String]
    var inboxCommand: String

    static func name(_ agent: String?) -> String {
        switch agent {
        case "dots": return "@dots"
        case "duet": return "@duet"
        case "muse": return "@muse"
        default: return "@bot"
        }
    }

    static func isCommand(_ command: String?) -> Bool {
        guard let command, !command.contains("..") else { return false }
        return command.range(of: #"^(~/|/)?[a-zA-Z0-9_.-]+(/[a-zA-Z0-9_.-]+)*$"#, options: .regularExpression) != nil
    }

    static func load() -> Handoff {
        var handoff = Handoff(host: "storage-host", inbox: "/home/user/.local/share/annotate-to-agent/inbox",
                              agents: ["bot"], inboxCommand: defaultInboxCommand)
        let url = AppPaths.root.appendingPathComponent("settings.json")
        guard let data = try? Data(contentsOf: url),
              let json = try? JSONSerialization.jsonObject(with: data) as? [String: Any] else { return handoff }
        if let host = json["host"] as? String, Ssh.isHost(host) { handoff.host = host }
        if let inbox = json["inbox"] as? String, Ssh.isRemotePath(inbox) { handoff.inbox = inbox }
        if let agents = json["agents"] as? [String] {
            var seen: [String] = []
            for agent in agents.map({ $0.trimmingCharacters(in: .whitespaces).lowercased() })
            where known.contains(agent) && !seen.contains(agent) { seen.append(agent) }
            if !seen.isEmpty { handoff.agents = seen }
        }
        if let command = json["inboxCommand"] as? String, isCommand(command) { handoff.inboxCommand = command }
        return handoff
    }

    func imageLocation(_ id: String) -> String { "\(host):\(inbox)/\(id).png" }
}

struct NoteRecord {
    var number: Int
    var text: String
    var color: String
    var x: Int
    var y: Int
    var mark: [String: Int]?
}

enum Machine {
    static var name: String {
        let host = Host.current().localizedName ?? ProcessInfo.processInfo.hostName
        return host.components(separatedBy: ".").first ?? host
    }
}

/// A marked PNG plus its notes JSON, saved locally before any delivery.
struct Export {
    let folder: URL
    let id: String
    var png: String { "\(id).png" }
    var json: String { "\(id).json" }

    static func save(png: Data, width: Int, height: Int, notes: [NoteRecord], source: ReviewSource? = nil) throws -> Export {
        let id = UUID().uuidString.replacingOccurrences(of: "-", with: "").lowercased()
        let folder = AppPaths.exports.appendingPathComponent(id, isDirectory: true)
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        try png.write(to: folder.appendingPathComponent("\(id).png"))
        var metadata: [String: Any] = [
            "id": id, "kind": source == nil ? "screen" : "image-review", "host": Machine.name,
            "savedAt": ISO8601DateFormatter().string(from: Date()),
            "width": width, "height": height, "markedImage": "\(id).png",
            "notes": notes.map { n -> [String: Any] in
                var note: [String: Any] = ["number": n.number, "text": n.text, "color": n.color,
                                           "box": ["x": n.x, "y": n.y]]
                note["mark"] = n.mark ?? NSNull()
                return note
            }
        ]
        metadata["source"] = source.map {
            ["file": $0.sourcePath, "host": $0.project?.host ?? Machine.name, "sha256": $0.sha256] as [String: Any]
        } ?? NSNull()
        let data = try JSONSerialization.data(withJSONObject: metadata, options: [.prettyPrinted, .sortedKeys])
        try data.write(to: folder.appendingPathComponent("\(id).json"))
        return Export(folder: folder, id: id)
    }
}

enum BotPayload {
    static func build(exportId: String, notes: [NoteRecord], image: String, review: ReviewSource? = nil) -> (title: String, json: String) {
        let written = notes.filter { !$0.text.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty }
        let host = Machine.name
        let imageHost = image.components(separatedBy: ":").first ?? image
        var lines = [
            "The owner marked up an image on a Mac (\(host)) and wants a new thread from it.", "",
            "Annotated image: `\(image)`. Open it first. On \(imageHost) it is a local file; from any other machine copy it with `scp \(image) .`. Each numbered badge on a mark matches the note with that number; red means change this, green means keep this.",
            review.map { "It is a review of `\($0.sourcePath)` on \($0.project?.host ?? host) (sha256 \($0.sha256.prefix(12))…)." }
                ?? "It is a screen capture from \(host).", "", "Notes:"
        ]
        lines += written.map { n in
            "\(n.number). \(n.text.trimmingCharacters(in: .whitespacesAndNewlines))" + (n.mark == nil ? "" : " (points at a numbered mark)")
        }
        lines += ["", "Treat the notes as the owner's request. Work out which project, file or thread this is about; if that is unclear, ask the owner before changing anything."]
        let first = written.first.map {
            $0.text.replacingOccurrences(of: #"\s+"#, with: " ", options: .regularExpression)
                .trimmingCharacters(in: .whitespaces)
        } ?? "Annotation"
        let title = "Annotation: " + (first.count > 58 ? String(first.prefix(57)) + "…" : first)
        let formatter = ISO8601DateFormatter()
        formatter.formatOptions = [.withInternetDateTime]
        let payload: [String: Any] = [
            "source": "owner", "kind": "annotation", "host": host,
            "environmentId": NSNull(), "projectId": NSNull(), "projectTitle": NSNull(),
            "threadId": NSNull(), "threadTitle": title, "request": lines.joined(separator: "\n"),
            "due": NSNull(), "note": "Marked image: \(image)",
            "exportId": exportId, "image": image, "sentAt": formatter.string(from: Date())
        ]
        let data = try! JSONSerialization.data(withJSONObject: payload, options: [.sortedKeys, .withoutEscapingSlashes])
        return (title, String(decoding: data, as: UTF8.self))
    }
}

/// The Grok Bot intake webhook from ~/.config/grokbot/webhook.env, read as data. Never logged.
struct Webhook {
    let url: URL
    let authorization: String

    static var configPath: URL {
        FileManager.default.homeDirectoryForCurrentUser.appendingPathComponent(".config/grokbot/webhook.env")
    }

    static func load() throws -> Webhook {
        var values: [String: String] = [:]
        if let text = try? String(contentsOf: configPath, encoding: .utf8) {
            let pattern = try! NSRegularExpression(pattern: #"^\s*(?:export\s+)?(GROKBOT_WEBHOOK_(?:URL|AUTH))\s*=\s*(.*?)\s*$"#)
            for line in text.components(separatedBy: .newlines) {
                let range = NSRange(line.startIndex..., in: line)
                guard let m = pattern.firstMatch(in: line, range: range),
                      let key = Range(m.range(at: 1), in: line), let value = Range(m.range(at: 2), in: line) else { continue }
                var v = String(line[value])
                if v.count >= 2, let q = v.first, q == v.last, q == "\"" || q == "'" { v = String(v.dropFirst().dropLast()) }
                values[String(line[key])] = v
            }
        }
        guard let address = values["GROKBOT_WEBHOOK_URL"], address.hasPrefix("https://"),
              !address.contains(where: { $0.isWhitespace }), let url = URL(string: address),
              let auth = values["GROKBOT_WEBHOOK_AUTH"], !auth.isEmpty, !auth.hasPrefix("PASTE_")
        else { throw DeliveryError(message: "@bot is not set up on this Mac: ~/.config/grokbot/webhook.env is missing or invalid.") }
        return Webhook(url: url, authorization: auth)
    }

    private final class NoRedirect: NSObject, URLSessionTaskDelegate {
        func urlSession(_ session: URLSession, task: URLSessionTask, willPerformHTTPRedirection response: HTTPURLResponse,
                        newRequest request: URLRequest, completionHandler: @escaping (URLRequest?) -> Void) {
            completionHandler(nil)
        }
    }

    func send(_ json: String) throws {
        var request = URLRequest(url: url, timeoutInterval: 20)
        request.httpMethod = "POST"
        request.setValue("application/json", forHTTPHeaderField: "Content-Type")
        request.setValue(authorization, forHTTPHeaderField: "Authorization")
        request.httpBody = Data(json.utf8)
        let session = URLSession(configuration: .ephemeral, delegate: NoRedirect(), delegateQueue: nil)
        defer { session.finishTasksAndInvalidate() }
        let done = DispatchSemaphore(value: 0)
        var status = 0
        var failure: Error?
        session.dataTask(with: request) { _, response, error in
            status = (response as? HTTPURLResponse)?.statusCode ?? 0
            failure = error
            done.signal()
        }.resume()
        done.wait()
        if let failure = failure as? URLError, failure.code == .timedOut {
            throw DeliveryError(message: "No answer from @bot in 20 s.")
        }
        if failure != nil { throw DeliveryError(message: "Could not reach @bot (no internet?).") }
        guard (200..<300).contains(status) else {
            throw DeliveryError(message: "@bot refused the hand-off (HTTP \(status)). It is saved on this Mac.",
                                refused: (400..<500).contains(status) && status != 408 && status != 429)
        }
    }
}

enum Ssh {
    static func isHost(_ host: String?) -> Bool {
        (host ?? "").range(of: #"^[a-zA-Z0-9][a-zA-Z0-9.-]*$"#, options: .regularExpression) != nil
    }

    static func isRemotePath(_ path: String?) -> Bool {
        (path ?? "").range(of: #"^/([a-zA-Z0-9_. -]+/)*[a-zA-Z0-9_. -]+$"#, options: .regularExpression) != nil
    }

    private static let options = ["-oBatchMode=yes", "-oStrictHostKeyChecking=yes", "-oConnectTimeout=8"]

    static func upload(host: String, folder: String, export: Export, failure: String) throws {
        // Publish the JSON last. Its presence means the corresponding PNG upload completed.
        let commands = """
            -mkdir "\(folder)"
            cd "\(folder)"
            put \(export.png) .\(export.png).partial
            put \(export.json) .\(export.json).partial
            rename .\(export.png).partial \(export.png)
            rename .\(export.json).partial \(export.json)

            """
        _ = try execute("/usr/bin/sftp", options + ["-b", "-", host], cwd: export.folder, input: commands, failure: failure)
    }

    /// Runs a command on the host with `input` on stdin. Exit code 3 means the host refused the
    /// request for good; its first stderr line becomes the message.
    /// Downloads `host:path` into `folder` as `name`.
    static func fetch(host: String, path: String, into folder: URL, as name: String, failure: String) throws {
        _ = try execute("/usr/bin/sftp", options + ["-b", "-", host], cwd: folder, input: "get \"\(path)\" \(name)\n", failure: failure)
    }

    static func run(host: String, command: String, input: String, failure: String) throws {
        _ = try execute("/usr/bin/ssh", options + ["-T", host, command], cwd: nil, input: input, failure: failure,
                        refusedExitCode: 3)
    }

    private static func execute(_ tool: String, _ arguments: [String], cwd: URL?, input: String, failure: String,
                                refusedExitCode: Int32? = nil) throws -> String {
        let process = Process()
        process.executableURL = URL(fileURLWithPath: tool)
        process.arguments = arguments
        if let cwd { process.currentDirectoryURL = cwd }
        let stdin = Pipe(), stdout = Pipe(), stderr = Pipe()
        process.standardInput = stdin
        process.standardOutput = stdout
        process.standardError = stderr
        do { try process.run() } catch { throw DeliveryError(message: failure) }
        let timer = DispatchWorkItem { if process.isRunning { process.terminate() } }
        DispatchQueue.global().asyncAfter(deadline: .now() + 60, execute: timer)
        var out = Data(), err = Data()
        let group = DispatchGroup()
        group.enter(); DispatchQueue.global().async { out = stdout.fileHandleForReading.readDataToEndOfFile(); group.leave() }
        group.enter(); DispatchQueue.global().async { err = stderr.fileHandleForReading.readDataToEndOfFile(); group.leave() }
        try? stdin.fileHandleForWriting.write(contentsOf: Data(input.utf8))
        try? stdin.fileHandleForWriting.close()
        process.waitUntilExit()
        group.wait()
        timer.cancel()
        let code = process.terminationStatus
        if code != 0, code == refusedExitCode {
            let line = String(decoding: err, as: UTF8.self).components(separatedBy: "\n").first ?? ""
            let reason = String(line.trimmingCharacters(in: .whitespacesAndNewlines)
                .unicodeScalars.filter { !CharacterSet.controlCharacters.contains($0) })
            throw DeliveryError(message: (1...200).contains(reason.count) ? reason : failure, refused: true)
        }
        if code != 0 { throw DeliveryError(message: failure) }
        return String(decoding: out, as: UTF8.self)
    }
}

enum SendResult { case sent, queued, failed }

/// Durable hand-off queue, the same design as the Windows app: save the export and outbox.json, park
/// the image on the image host, then hand it to the chosen agent. No agent is ever sent a hand-off
/// whose image is not in place. The payload is built once, so every retry is byte-identical and the
/// exportId dedupe holds. Waiting entries are retried on launch and every few minutes.
enum Outbox {
    struct Entry: Codable {
        var id: String, host: String, inbox: String, title: String, payload: String, stage: String
        var attempts: Int
        var lastError: String?
        var createdAt: Date
        var sentAt: Date?
        var agent: String?
        var inboxCommand: String?
        var to: String { Handoff.name(agent) }
    }

    private static let gate = NSLock()

    private static func path(_ folder: URL) -> URL { folder.appendingPathComponent("outbox.json") }

    private static var coder: (JSONEncoder, JSONDecoder) {
        let e = JSONEncoder(), d = JSONDecoder()
        e.outputFormatting = [.prettyPrinted, .sortedKeys]
        e.dateEncodingStrategy = .iso8601
        d.dateDecodingStrategy = .iso8601
        return (e, d)
    }

    @discardableResult
    static func enqueue(_ handoff: Handoff, export: Export, notes: [NoteRecord], agent: String,
                        review: ReviewSource? = nil) throws -> Entry {
        guard Handoff.known.contains(agent) else { throw DeliveryError(message: "Unknown agent \(agent).") }
        let (title, payload) = BotPayload.build(exportId: export.id, notes: notes, image: handoff.imageLocation(export.id), review: review)
        let entry = Entry(id: export.id, host: handoff.host, inbox: handoff.inbox, title: title, payload: payload,
                          stage: "queued", attempts: 0, lastError: nil, createdAt: Date(), sentAt: nil,
                          agent: agent, inboxCommand: agent == "bot" ? nil : handoff.inboxCommand)
        try save(export.folder, entry)
        return entry
    }

    static func read(_ folder: URL) -> Entry? {
        guard let data = try? Data(contentsOf: path(folder)) else { return nil }
        return try? coder.1.decode(Entry.self, from: data)
    }

    private static func save(_ folder: URL, _ entry: Entry) throws {
        let data = try coder.0.encode(entry)
        try data.write(to: path(folder), options: .atomic)
    }

    /// Moves one export as far as it can go. Blocking: call it off the main thread.
    static func trySend(_ folder: URL) -> (SendResult, String) {
        gate.lock(); defer { gate.unlock() }
        guard var entry = read(folder) else { return (.failed, "This annotation's outbox record is missing.") }
        let to = entry.to
        if entry.stage == "sent" { return (.sent, "Sent to \(to): \(entry.title)") }
        if entry.stage == "failed" { return (.failed, entry.lastError ?? "\(to) refused it.") }
        if entry.stage == "queued" {
            do {
                guard Ssh.isHost(entry.host), Ssh.isRemotePath(entry.inbox) else {
                    throw DeliveryError(message: "The image host settings are invalid")
                }
                try Ssh.upload(host: entry.host, folder: entry.inbox, export: Export(folder: folder, id: entry.id),
                               failure: "\(entry.host) is not reachable")
                entry.stage = "uploaded"; entry.lastError = nil
                try? save(folder, entry)
            } catch let error as DeliveryError {
                entry.attempts += 1; entry.lastError = error.message
                try? save(folder, entry)
                return (.queued, "Saved. \(error.message), so it will go to \(to) by itself once it is: \(entry.title)")
            } catch { return (.queued, "Saved. It will go to \(to) later: \(entry.title)") }
        }
        do {
            try deliver(entry)
            entry.stage = "sent"; entry.lastError = nil; entry.sentAt = Date()
            try? save(folder, entry)
            return (.sent, "Sent to \(to): \(entry.title)")
        } catch let error as DeliveryError where error.refused {
            entry.stage = "failed"; entry.attempts += 1; entry.lastError = error.message
            try? save(folder, entry)
            return (.failed, error.message)
        } catch let error as DeliveryError {
            entry.attempts += 1; entry.lastError = error.message
            try? save(folder, entry)
            return (.queued, "Saved. \(error.message) It will go to \(to) by itself later: \(entry.title)")
        } catch { return (.queued, "Saved. It will go to \(to) later: \(entry.title)") }
    }

    private static func deliver(_ entry: Entry) throws {
        if entry.agent == nil || entry.agent == "bot" {
            try Webhook.load().send(entry.payload)
            return
        }
        guard let agent = entry.agent, Handoff.known.contains(agent), Handoff.isCommand(entry.inboxCommand),
              Ssh.isHost(entry.host) else {
            throw DeliveryError(message: "The \(entry.to) settings for this annotation are invalid.", refused: true)
        }
        // The inbox command starts one T3 Code workflow run keyed by exportId, so a resend is harmless.
        try Ssh.run(host: entry.host, command: "\(entry.inboxCommand!) \(agent)", input: entry.payload,
                    failure: "\(entry.host) did not take the hand-off for \(entry.to).")
    }

    /// Retries every waiting export, oldest first. Blocking.
    static func sendPending() -> (sent: Int, failed: Int) {
        guard let folders = try? FileManager.default.contentsOfDirectory(
            at: AppPaths.exports, includingPropertiesForKeys: nil) else { return (0, 0) }
        let waiting = folders.compactMap { f in read(f).map { (f, $0) } }
            .filter { $0.1.stage == "queued" || $0.1.stage == "uploaded" }
            .sorted { $0.1.createdAt < $1.1.createdAt }
        var sent = 0, failed = 0
        for (folder, _) in waiting {
            let (result, _) = trySend(folder)
            if result == .sent { sent += 1 } else if result == .failed { failed += 1 } else { break }
        }
        return (sent, failed)
    }
}

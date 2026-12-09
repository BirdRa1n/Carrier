import AppKit
import CryptoKit
import Foundation

/// Self-update from GitHub Releases using the Velopack feed (docs/UPDATES.md, D-018, D-020).
///
/// `vpk pack` adds `UpdateMac` and `sq.version` to the bundle. This class does what the Velopack
/// SDK does on the app side: read `releases.<channel>.json` from the newest releases, download the
/// newest full package, check its SHA-256, and hand it to `UpdateMac apply`, which swaps the bundle
/// atomically. Delta packages are ignored: the macOS package is a few MB.
@MainActor
final class Updater: ObservableObject {
    static let shared = Updater()
    nonisolated static let repository = "BirdRa1n/Carrier"

    enum State: Equatable {
        case unavailable(String)
        case idle
        case checking
        case upToDate(Date)
        case downloading(String)
        case ready(String)
        case failed(String)
    }

    @Published private(set) var state: State = .idle
    @Published var automatic = UserDefaults.standard.object(forKey: "updates.auto") as? Bool ?? true {
        didSet { UserDefaults.standard.set(automatic, forKey: "updates.auto") }
    }

    let install: Install?
    private var staged: URL?
    private var timer: Timer?

    /// The installed copy, as `vpk pack` left it. `nil` for development builds.
    struct Install {
        var updateExe: URL
        var id: String
        var version: SemVer
        var channel: String
        var packages: URL

        init?(bundle: URL) {
            let macos = bundle.appendingPathComponent("Contents/MacOS")
            let manifest = bundle.appendingPathComponent("Contents/Resources/sq.version")
            let updateExe = macos.appendingPathComponent("UpdateMac")
            guard bundle.pathExtension == "app",
                  FileManager.default.isExecutableFile(atPath: updateExe.path),
                  let xml = try? String(contentsOf: manifest, encoding: .utf8),
                  let id = Self.tag("id", in: xml),
                  let versionText = Self.tag("version", in: xml),
                  let version = SemVer(versionText) else { return nil }
            self.updateExe = updateExe
            self.id = id
            self.version = version
            channel = Self.tag("channel", in: xml) ?? "osx"
            packages = FileManager.default.homeDirectoryForCurrentUser
                .appendingPathComponent("Library/Caches/velopack/\(id)/packages")
        }

        private static func tag(_ name: String, in xml: String) -> String? {
            guard let open = xml.range(of: "<\(name)>"), let close = xml.range(of: "</\(name)>", range: open.upperBound..<xml.endIndex) else { return nil }
            let value = xml[open.upperBound..<close.lowerBound].trimmingCharacters(in: .whitespacesAndNewlines)
            return value.isEmpty ? nil : value
        }
    }

    private init() {
        install = Install(bundle: Bundle.main.bundleURL)
        if install == nil { state = .unavailable("Cópia de desenvolvimento: as atualizações só funcionam na versão instalada.") }
    }

    /// The version the user sees: the full SemVer from the package, or the bundle's.
    var currentVersion: String {
        install?.version.description
            ?? Bundle.main.object(forInfoDictionaryKey: "CarrierVersion") as? String
            ?? "dev"
    }

    func releasePage(_ version: String) -> URL {
        URL(string: "https://github.com/\(Self.repository)/releases/tag/v\(version)")!
    }

    // MARK: Schedule

    /// 20 s after start, then every 6 h, as on Windows.
    func start() {
        guard install != nil else { return }
        Task {
            try? await Task.sleep(for: .seconds(20))
            if automatic { await check(download: true) }
        }
        timer = Timer.scheduledTimer(withTimeInterval: 6 * 3600, repeats: true) { _ in
            Task { @MainActor in
                if Updater.shared.automatic { await Updater.shared.check(download: true) }
            }
        }
    }

    // MARK: Check and download

    func check(download: Bool = true) async {
        guard let install else { return }
        switch state {
        case .checking, .downloading, .ready: return
        default: break
        }
        state = .checking
        do {
            let feed = try await Feed.load(channel: install.channel)
            let newest = feed.assets
                .filter { $0.type == "Full" && $0.packageId == install.id }
                .compactMap { asset in SemVer(asset.version).map { ($0, asset) } }
                .max { $0.0 < $1.0 }
            guard let (version, asset) = newest, version > install.version else {
                state = .upToDate(Date())
                return
            }
            state = .downloading(version.description)
            let file = try await feed.download(asset, into: install.packages)
            staged = file
            state = .ready(version.description)
        } catch {
            // No internet is normal for Carrier: report it quietly and try again later.
            state = .failed(error.localizedDescription)
        }
    }

    // MARK: Apply

    /// Closes the app and lets `UpdateMac` swap the bundle; with `restart`, it reopens Carrier.
    func applyAndRestart() {
        guard launchUpdater(restart: true) else { return }
        NSApp.terminate(nil)
    }

    /// Called when the app quits with an update staged: install it without reopening.
    func applyOnQuit() {
        if case .ready = state { _ = launchUpdater(restart: false) }
    }

    private func launchUpdater(restart: Bool) -> Bool {
        guard let install, let staged else { return false }
        let process = Process()
        process.executableURL = install.updateExe
        var args = ["apply", "--waitPid", String(ProcessInfo.processInfo.processIdentifier), "--package", staged.path]
        if !restart { args.append("--norestart") }
        process.arguments = args
        do {
            try process.run()
            self.staged = nil
            state = .idle
            return true
        } catch {
            state = .failed("Não foi possível iniciar o instalador: \(error.localizedDescription)")
            return false
        }
    }
}

// MARK: - Feed

/// One entry of `releases.<channel>.json` (Velopack's `VelopackAsset`).
struct FeedAsset: Decodable {
    var packageId: String
    var version: String
    var type: String
    var fileName: String
    var sha256: String?
    var size: Int64?

    enum CodingKeys: String, CodingKey {
        case packageId = "PackageId", version = "Version", type = "Type", fileName = "FileName", sha256 = "SHA256", size = "Size"
    }
}

enum UpdateError: LocalizedError {
    case noFeed, badChecksum, notFound(String), http(Int)

    var errorDescription: String? {
        switch self {
        case .noFeed: "Nenhuma versão publicada para este Mac."
        case .badChecksum: "O pacote baixado está corrompido (SHA-256 não confere)."
        case let .notFound(name): "Arquivo \(name) não encontrado na versão publicada."
        case let .http(code): "O GitHub respondeu com o código \(code)."
        }
    }
}

/// Where packages come from: GitHub releases (pre-releases included, as in the beta), or the
/// folder or URL in `CARRIER_UPDATE_URL` for testing the updater without publishing.
struct Feed {
    var assets: [FeedAsset]
    private var urls: [String: URL]

    private static var session: URLSession {
        let config = URLSessionConfiguration.ephemeral
        config.timeoutIntervalForRequest = 30
        config.httpAdditionalHeaders = ["User-Agent": "Carrier-Updater"]
        return URLSession(configuration: config)
    }

    static func load(channel: String) async throws -> Feed {
        let feedName = "releases.\(channel).json"
        if let override = ProcessInfo.processInfo.environment["CARRIER_UPDATE_URL"], !override.isEmpty {
            let base = override.contains("://") ? URL(string: override)! : URL(fileURLWithPath: override, isDirectory: true)
            let data = try await fetch(base.appendingPathComponent(feedName))
            let assets = try JSONDecoder().decode(AssetList.self, from: data).assets
            return Feed(assets: assets, urls: Dictionary(assets.map { ($0.fileName, base.appendingPathComponent($0.fileName)) }) { a, _ in a })
        }

        var request = URLRequest(url: URL(string: "https://api.github.com/repos/\(Updater.repository)/releases?per_page=10&page=1")!)
        request.setValue("application/vnd.github+json", forHTTPHeaderField: "Accept")
        let (data, response) = try await session.data(for: request)
        if let code = (response as? HTTPURLResponse)?.statusCode, code != 200 { throw UpdateError.http(code) }
        let decoder = JSONDecoder()
        decoder.dateDecodingStrategy = .iso8601
        let releases = try decoder.decode([Release].self, from: data).sorted { ($0.published_at ?? .distantPast) > ($1.published_at ?? .distantPast) }

        var assets: [FeedAsset] = []
        var urls: [String: URL] = [:]
        for release in releases {
            for asset in release.assets where urls[asset.name] == nil { urls[asset.name] = asset.browser_download_url }
            guard let feedURL = release.assets.first(where: { $0.name.caseInsensitiveCompare(feedName) == .orderedSame })?.browser_download_url,
                  let feedData = try? await fetch(feedURL),
                  let list = try? JSONDecoder().decode(AssetList.self, from: feedData) else { continue }
            assets += list.assets
        }
        guard !assets.isEmpty else { throw UpdateError.noFeed }
        return Feed(assets: assets, urls: urls)
    }

    /// Downloads the package (or reuses a verified copy) and checks its SHA-256.
    func download(_ asset: FeedAsset, into folder: URL) async throws -> URL {
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        let target = folder.appendingPathComponent(asset.fileName)
        if FileManager.default.fileExists(atPath: target.path), Self.matches(target, asset.sha256) { return target }
        guard let url = urls[asset.fileName] else { throw UpdateError.notFound(asset.fileName) }
        let temp: URL
        if url.isFileURL {
            temp = folder.appendingPathComponent(asset.fileName + ".partial")
            try? FileManager.default.removeItem(at: temp)
            try FileManager.default.copyItem(at: url, to: temp)
        } else {
            let (downloaded, response) = try await Self.session.download(from: url)
            if let code = (response as? HTTPURLResponse)?.statusCode, code != 200 { throw UpdateError.http(code) }
            temp = downloaded
        }
        guard Self.matches(temp, asset.sha256) else {
            try? FileManager.default.removeItem(at: temp)
            throw UpdateError.badChecksum
        }
        try? FileManager.default.removeItem(at: target)
        try FileManager.default.moveItem(at: temp, to: target)
        return target
    }

    private static func matches(_ file: URL, _ expected: String?) -> Bool {
        guard let expected, let data = try? Data(contentsOf: file, options: .mappedIfSafe) else { return false }
        return SHA256.hash(data: data).map { String(format: "%02x", $0) }.joined() == expected.lowercased()
    }

    private static func fetch(_ url: URL) async throws -> Data {
        if url.isFileURL { return try Data(contentsOf: url) }
        let (data, response) = try await session.data(from: url)
        if let code = (response as? HTTPURLResponse)?.statusCode, code != 200 { throw UpdateError.http(code) }
        return data
    }

    private struct AssetList: Decodable {
        var assets: [FeedAsset]
        enum CodingKeys: String, CodingKey { case assets = "Assets" }
    }

    private struct Release: Decodable {
        var published_at: Date?
        var assets: [ReleaseAsset]
    }

    private struct ReleaseAsset: Decodable {
        var name: String
        var browser_download_url: URL
    }
}

// MARK: - SemVer

/// `MAJOR.MINOR.PATCH[-pre][+build]`, ordered by SemVer 2 precedence.
struct SemVer: Comparable, CustomStringConvertible {
    var core: [Int]
    var pre: [String]
    let description: String

    init?(_ text: String) {
        let noBuild = text.split(separator: "+", maxSplits: 1).first.map(String.init) ?? text
        let parts = noBuild.split(separator: "-", maxSplits: 1).map(String.init)
        let numbers = parts[0].split(separator: ".").compactMap { Int($0) }
        guard numbers.count == 3 else { return nil }
        core = numbers
        pre = parts.count > 1 ? parts[1].split(separator: ".").map(String.init) : []
        description = noBuild
    }

    static func < (a: SemVer, b: SemVer) -> Bool {
        if a.core != b.core { return a.core.lexicographicallyPrecedes(b.core) }
        if a.pre.isEmpty != b.pre.isEmpty { return !a.pre.isEmpty } // a pre-release comes before the release
        for (x, y) in zip(a.pre, b.pre) where x != y {
            switch (Int(x), Int(y)) {
            case let (i?, j?): return i < j
            case (_?, nil): return true
            case (nil, _?): return false
            default: return x < y
            }
        }
        return a.pre.count < b.pre.count
    }

    static func == (a: SemVer, b: SemVer) -> Bool { a.core == b.core && a.pre == b.pre }
}

import AppKit
import CryptoKit
import Darwin
import Foundation

enum MacUpdatePackage {
  static let repo = "newskool4d-sketch/orbit"
  struct Asset {
    let tag: String
    let name: String
    let bytes: Int64
    let hash: String
    var address: URL { URL(string: "https://github.com/\(repo)/releases/download/\(tag)/\(name)")! }
  }
  struct Release: Decodable {
    let tag_name: String
    let draft: Bool
    let assets: [File]
    struct File: Decodable {
      let name: String
      let size: Int64
      let digest: String?
      let browser_download_url: String
    }
  }
  struct Invalid: Error {}
  static func order(_ tag: String) -> [Int]? {
    guard tag.range(of: #"^macos-[0-9]{4}\.[0-9]{2}\.[0-9]{2}(-[1-9][0-9]{0,6})?$"#, options: .regularExpression) != nil else { return nil }
    var numbers = tag.dropFirst(6).split(whereSeparator: { $0 == "-" || $0 == "." }).compactMap { Int($0) }
    if numbers.count == 3 { numbers.append(0) }
    guard numbers.count == 4 else { return nil }
    var cal = Calendar(identifier: .gregorian)
    cal.timeZone = TimeZone(secondsFromGMT: 0)!
    let parts = DateComponents(year: numbers[0], month: numbers[1], day: numbers[2])
    guard let date = cal.date(from: parts), cal.component(.year,from:date) == numbers[0],
      cal.component(.month,from:date) == numbers[1], cal.component(.day,from:date) == numbers[2] else { return nil }
    return numbers
  }
  static func installed(_ app: URL) -> String? {
    guard let data = try? Data(contentsOf: app.appendingPathComponent("Contents/Resources/BUILD-INFO.json")),
      let info = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any],
      info["workingTreeDirty"] as? Bool == false, info["architecture"] as? String == "arm64",
      let tag = info["releaseTag"] as? String, order(tag) != nil else { return nil }
    return tag
  }
  static func select(_ releases: [Release], current: String) throws -> Asset? {
    guard let from = order(current) else { throw Invalid() }
    let sorted = releases.compactMap { release -> (Release, [Int])? in
      guard !release.draft, let rank = order(release.tag_name), from.lexicographicallyPrecedes(rank) else { return nil }
      return (release, rank)
    }.sorted { $1.1.lexicographicallyPrecedes($0.1) }
    guard let release = sorted.first?.0 else { return nil }
    let files = release.assets.filter { $0.name.range(of: #"^Orbit\.macOS-[0-9]{8}-[0-9]{6}\.dmg$"#, options: .regularExpression) != nil }
    guard files.count == 1, let file = files.first, let digest = file.digest,
      digest.range(of: #"^sha256:[0-9a-f]{64}$"#, options: .regularExpression) != nil,
      (1...192*1024*1024).contains(file.size) else { throw Invalid() }
    let asset = Asset(tag: release.tag_name, name: file.name, bytes: file.size, hash: String(digest.dropFirst(7)))
    guard file.browser_download_url == asset.address.absoluteString else { throw Invalid() }
    return asset
  }

  static func run(_ binary: String, _ args: [String]) throws {
    let process = Process()
    process.executableURL = URL(fileURLWithPath: binary)
    process.arguments = args
    process.standardInput = FileHandle.nullDevice
    process.standardOutput = FileHandle.nullDevice
    process.standardError = FileHandle.nullDevice
    try process.run()
    process.waitUntilExit()
    guard process.terminationStatus == 0 else { throw Invalid() }
  }
  static func stage(_ dmg: URL, asset: Asset, root: URL) throws {
    let fm = FileManager.default
    let size = try dmg.resourceValues(forKeys: [.fileSizeKey]).fileSize
    guard let size, Int64(size) == asset.bytes, order(asset.tag) != nil else { throw Invalid() }
    let input = try FileHandle(forReadingFrom: dmg)
    defer { try? input.close() }
    var hash = SHA256()
    while let chunk = try input.read(upToCount: 1024*1024), !chunk.isEmpty { hash.update(data: chunk) }
    guard hash.finalize().map({ String(format: "%02x", $0) }).joined() == asset.hash else { throw Invalid() }
    try fm.createDirectory(at: root, withIntermediateDirectories: true)
    let stage = root.appendingPathComponent(".stage-" + UUID().uuidString)
    let mount = fm.temporaryDirectory.appendingPathComponent("orbit-mount-" + UUID().uuidString)
    try fm.createDirectory(at: stage, withIntermediateDirectories: false)
    defer { try? fm.removeItem(at: stage) }
    try fm.createDirectory(at: mount, withIntermediateDirectories: false)
    // rmdir only removes an empty directory, including when detach fails.
    defer { _ = rmdir(mount.path) }
    try run("/usr/bin/hdiutil", ["attach","-readonly","-nobrowse","-noautoopen","-mountpoint",mount.path,dmg.path])
    defer { try? run("/usr/bin/hdiutil", ["detach",mount.path]) }
    let original = mount.appendingPathComponent("Orbit.app")
    guard try original.resourceValues(forKeys: [.isSymbolicLinkKey]).isSymbolicLink != true else { throw Invalid() }
    let app = stage.appendingPathComponent("Orbit.app")
    try run("/usr/bin/ditto", [original.path, app.path])
    try run("/usr/bin/codesign", ["--verify","--deep","--strict","-R",#"=identifier "local.orbit.dashboard""#, app.path])
    guard installed(app) == asset.tag, Bundle(url: app)?.bundleIdentifier == "local.orbit.dashboard" else { throw Invalid() }
    let destination = root.appendingPathComponent(asset.tag)
    do { try fm.moveItem(at: stage, to: destination) }
    catch { if installed(destination.appendingPathComponent("Orbit.app")) != asset.tag { throw error } }
  }
}

private final class UpdateRedirects: NSObject, URLSessionTaskDelegate {
  func urlSession(_ session: URLSession, task: URLSessionTask, willPerformHTTPRedirection response: HTTPURLResponse,
    newRequest request: URLRequest, completionHandler: @escaping (URLRequest?) -> Void) {
    let url = request.url
    let hosts = ["api.github.com","github.com","release-assets.githubusercontent.com","objects.githubusercontent.com"]
    let allowed = url?.scheme == "https" && (url?.port == nil || url?.port == 443) && url?.user == nil &&
      url?.password == nil && hosts.contains(url?.host ?? "")
    completionHandler(allowed ? request : nil)
  }
}

@MainActor final class MacUpdater {
  let root: URL
  let app: URL
  let current: String?
  var busy = false
  var message = "새 버전을 확인할 수 있습니다."
  var ready: String?
  var enabled: Bool {
    get { UserDefaults.standard.object(forKey: "autoDownloadUpdates") as? Bool ?? true }
    set { UserDefaults.standard.set(newValue, forKey: "autoDownloadUpdates") }
  }
  init(app: URL = Bundle.main.bundleURL, root: URL? = nil) {
    self.app = app.standardizedFileURL
    self.root = root ?? FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
      .appendingPathComponent("Orbit/Updates")
    current = MacUpdatePackage.installed(app)
  }
  func candidate() -> String? {
    guard let current, let from = MacUpdatePackage.order(current) else { return nil }
    let fm = FileManager.default
    let tags = (try? fm.contentsOfDirectory(atPath: root.path)) ?? []
    return tags.compactMap { tag -> (String,[Int])? in
      let dir = root.appendingPathComponent(tag)
      guard let rank = MacUpdatePackage.order(tag), from.lexicographicallyPrecedes(rank),
        !fm.fileExists(atPath: dir.appendingPathComponent("attempted").path) || fm.fileExists(atPath: dir.appendingPathComponent("healthy").path),
        MacUpdatePackage.installed(dir.appendingPathComponent("Orbit.app")) == tag else { return nil }
      return (tag,rank)
    }.max { $0.1.lexicographicallyPrecedes($1.1) }?.0
  }
  func markHealthy() {
    guard let current else { return }
    let dir = root.appendingPathComponent(current)
    guard app.path == dir.appendingPathComponent("Orbit.app").path else { return }
    try? Data().write(to: dir.appendingPathComponent("healthy"))
  }
  func claim() throws -> URL? {
    guard let tag = candidate() else { return nil }
    let dir = root.appendingPathComponent(tag)
    if !FileManager.default.fileExists(atPath: dir.appendingPathComponent("healthy").path) {
      try Data().write(to: dir.appendingPathComponent("attempted"), options: .withoutOverwriting)
    }
    return dir.appendingPathComponent("Orbit.app")
  }
  func startNewer(background: Bool = false) -> Bool {
    do {
      guard let target = try claim() else { return false }
      var args = ["-n",target.path,"--args","--wait-update",String(getpid())]
      if background { args.append("--background") }
      let launcher = Process()
      launcher.executableURL = URL(fileURLWithPath: "/usr/bin/open")
      launcher.arguments = args
      try launcher.run()
      return true
    } catch { return false }
  }
  func check(changed: () -> Void) async {
    guard let current, !busy else { return }
    busy = true; message = "새 버전을 확인하는 중입니다."; changed()
    defer { busy = false; changed() }
    let config = URLSessionConfiguration.ephemeral
    config.httpAdditionalHeaders = ["User-Agent":"Orbit-Updater/1.0"]
    config.timeoutIntervalForResource = 300
    let session = URLSession(configuration: config, delegate: UpdateRedirects(), delegateQueue: nil)
    defer { session.finishTasksAndInvalidate() }
    do {
      var latest: MacUpdatePackage.Asset?
      var page = 1
      while true {
        let url = URL(string:"https://api.github.com/repos/\(MacUpdatePackage.repo)/releases?per_page=100&page=\(page)")!
        let (data,response) = try await session.data(from: url)
        guard data.count <= 8*1024*1024, (response as? HTTPURLResponse)?.statusCode == 200 else { throw MacUpdatePackage.Invalid() }
        let releases=try JSONDecoder().decode([MacUpdatePackage.Release].self,from:data)
        latest=try MacUpdatePackage.select(releases,current:latest?.tag ?? current) ?? latest
        if releases.count < 100 {break}
        page += 1
      }
      guard let asset=latest else { message="최신 버전입니다.";return }
      if !FileManager.default.fileExists(atPath: root.appendingPathComponent(asset.tag).path) {
        message="업데이트를 내려받아 검증하고 있습니다.";changed()
        let (file,response) = try await session.download(from: asset.address)
        defer { try? FileManager.default.removeItem(at: file) }
        guard (response as? HTTPURLResponse)?.statusCode == 200 else { throw MacUpdatePackage.Invalid() }
        let destination = root
        try await Task.detached { try MacUpdatePackage.stage(file,asset:asset,root:destination) }.value
      }
      ready = candidate()
      message = ready == nil ? "이 버전의 실행에 실패했습니다. 기존 버전을 유지합니다." : "다음 실행 때 새 버전을 적용합니다."
    } catch { message="업데이트를 확인하거나 검증하지 못했습니다. 다시 시도하세요." }
  }
}

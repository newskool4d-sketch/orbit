import Foundation
import SQLite3

enum SelfTests {
  @MainActor static func run() async -> Bool {
    var passed = 0
    var failures = [String]()
    func check(_ name: String, _ result: Bool) {
      if result { passed += 1 } else { failures.append(name) }
    }
    func rejects(_ work: () throws -> Void) -> Bool {
      do {
        try work()
        return false
      } catch { return true }
    }
    UpdateSelfTests.feed(check)
    let ddayRoot = FileManager.default.temporaryDirectory
      .appendingPathComponent("Orbit-dday-fixture-" + UUID().uuidString, isDirectory: true)
    let ddayURL = ddayRoot.appendingPathComponent("ddays.json")
    do {
      // Only this uniquely created fixture directory is removed; production data is never opened.
      try FileManager.default.createDirectory(at: ddayRoot, withIntermediateDirectories: false)
      defer { try? FileManager.default.removeItem(at: ddayRoot) }
      let store = DdayStore(url: ddayURL)
      try store.add(title: "합성 날짜", targetDate: "2028-02-29", pinned: true)
      let id = store.items[0].id
      check("Dday disk reload", DdayStore(url: ddayURL).items.count == 1)
      try store.update(id: id, title: "합성 변경", targetDate: "2030-12-31", pinned: false)
      check("Dday edit persisted", DdayStore(url: ddayURL).items.first?.targetDate == "2030-12-31")
      try store.archive(id: id, value: true)
      check("Dday archive persisted", DdayStore(url: ddayURL).items.first?.archived == true)
      try store.archive(id: id, value: false)
      check("Dday restore persisted", DdayStore(url: ddayURL).items.first?.archived == false)
      for date in ["0000-01-01", "2027-02-29", "2026-04-31", "2026-1-01", "+026-01-01"] {
        check("Dday invalid date", rejects { try DdayStore.validDate(date) })
      }
      check("Dday title bound", rejects { _ = try DdayStore.validTitle(String(repeating: "😀", count: 61)) })
      try store.delete(id: id)
      check("Dday delete persisted", DdayStore(url: ddayURL).items.isEmpty)
      for damaged in ["{not-json", "{}", "{\"schemaVersion\":1}", "{\"schemaVersion\":2,\"items\":[]}"] {
        try Data(damaged.utf8).write(to: ddayURL)
        let blocked = DdayStore(url: ddayURL)
        check("Dday damaged file preserved", !blocked.loadError.isEmpty && rejects {
          try blocked.add(title: "fixture", targetDate: "2030-01-01", pinned: false)
        } && (try? Data(contentsOf: ddayURL)) == Data(damaged.utf8))
      }
      try FileManager.default.removeItem(at: ddayURL)
      let failing = DdayStore(url: ddayURL)
      try FileManager.default.createDirectory(at: ddayURL, withIntermediateDirectories: false)
      check("Dday failed save rollback", rejects {
        try failing.add(title: "fixture", targetDate: "2030-01-01", pinned: false)
      } && failing.items.isEmpty)
    } catch { check("Dday fixture setup", false) }
    check(
      "PKCE RFC7636 S256 vector",
      OAuthHelpers.challenge("dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk")
        == "E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM")
    check(
      "callback matching state",
      (try? OAuthHelpers.callbackCode(
        target: "/oauth/callback?code=good%2Bcode&state=known", state: "known")) == "good+code")
    check(
      "reject mismatched state",
      rejects {
        _ = try OAuthHelpers.callbackCode(
          target: "/oauth/callback?code=x&state=wrong", state: "known")
      })
    check(
      "reject duplicate code",
      rejects {
        _ = try OAuthHelpers.callbackCode(
          target: "/oauth/callback?code=a&code=b&state=known", state: "known")
      })
    check(
      "reject wrong callback path",
      rejects {
        _ = try OAuthHelpers.callbackCode(target: "/other?code=x&state=known", state: "known")
      })
    check(
      "reject duplicate state",
      rejects {
        _ = try OAuthHelpers.callbackCode(
          target: "/oauth/callback?code=x&state=known&state=evil", state: "known")
      })
    check(
      "OAuth cancellation",
      rejects {
        _ = try OAuthHelpers.callbackCode(
          target: "/oauth/callback?error=access_denied&state=known", state: "known")
      })
    check(
      "form escaping",
      String(data: OAuthHelpers.form(["a": "x+y&z=1"]), encoding: .utf8) == "a=x%2By%26z%3D1")
    check(
      "desktop client only",
      rejects {
        _ = try OAuthConfig.parse(
          Data("{\"web\":{\"client_id\":\"test.apps.googleusercontent.com\"}}".utf8))
      })
    check(
      "desktop client parsing",
      (try? OAuthConfig.parse(
        Data("{\"installed\":{\"client_id\":\"test.apps.googleusercontent.com\"}}".utf8)))?.clientID
        == "test.apps.googleusercontent.com")
    check(
      "untrusted link rejected",
      httpsURL("javascript:alert(1)") == nil && httpsURL("file:///tmp/a") == nil
        && httpsURL("https://user:password@example.com") == nil)
    check("https link accepted", httpsURL("https://meet.google.com/aaa-bbbb-ccc") != nil)
    let originalFile = FileEntry(id: "stable", name: "fixture.md", source: "drive", modified: 1, parent: "fixture", path: "/fixture/a.md")
    var refreshedFiles = LocalSnapshot(files: [
      FileEntry(id: "new", name: "fixture.md", source: "drive", modified: 2, parent: "fixture", path: "/fixture/a.md"),
      FileEntry(id: "other-source", name: "fixture.md", source: "obsidian", modified: 1, parent: "fixture", path: "/fixture/a.md"),
      FileEntry(id: "other-path", name: "fixture.md", source: "drive", modified: 1, parent: "fixture", path: "/fixture/b.md"),
    ])
    refreshedFiles.reuseFileIDs(from: LocalSnapshot(files: [originalFile]))
    check("file refresh retains opaque ID across metadata change", refreshedFiles.files[0].id == "stable")
    check("file refresh separates sources and paths", refreshedFiles.files[1].id == "other-source" && refreshedFiles.files[2].id == "other-path")
    let id = "12345678-1234-1234-1234-123456789abc"
    let claude: [[String: Any]] = [
      ["type": "user", "cwd": "/tmp/Project", "message": ["content": "검토 요청"]],
      ["type": "assistant", "message": ["stop_reason": "end_turn", "content": []]],
    ]
    let entry = LocalProviders.parseClaude(claude, id: id, modified: 1)
    check("Claude end turn is completed", entry?.status == "응답 완료" && entry?.title == "검토 요청")
    let toolUse: [[String: Any]] = [["type": "assistant", "message": ["stop_reason": "tool_use"]]]
    check(
      "Claude uncertain is not running",
      LocalProviders.parseClaude(toolUse, id: id, modified: Date().timeIntervalSince1970)?.status
        == "최근 기록")
    check(
      "reject malformed session",
      LocalProviders.parseClaude(claude, id: "$(whoami)", modified: 1) == nil)
    let renamed = claude + [["type": "custom-title", "customTitle": "새 이름"]]
    check(
      "Claude custom title",
      LocalProviders.parseClaude(renamed, id: id, modified: 1)?.title == "새 이름")
    let adversarial = AgentEntry(
      id: "x", sessionID: id, title: "", provider: "claude", updated: 0, status: "", project: "",
      cwd: "/tmp/a'$(touch nope)")
    check(
      "shell argument quoting",
      resumeCommand(adversarial, executable: "/bin/claude")?.contains("'/tmp/a'\\''$(touch nope)'")
        == true)
    var invalid = adversarial
    invalid.sessionID = "x;exit"
    check("reject resume injection", resumeCommand(invalid, executable: "/bin/claude") == nil)
    check("selected calendar included", GoogleClient.isSelectedCalendar(["selected": true]))
    check("unselected calendar excluded", !GoogleClient.isSelectedCalendar(["selected": false]))
    check("missing selected calendar excluded", !GoogleClient.isSelectedCalendar([:]))
    check("hidden selected calendar excluded", !GoogleClient.isSelectedCalendar(["selected": true, "hidden": true]))
    let event: [String: Any] = [
      "id": "event", "summary": "<script>test</script>",
      "start": ["dateTime": "2026-09-05T10:00:00+09:00"],
      "end": ["dateTime": "2026-09-05T11:00:00+09:00"], "hangoutLink": "javascript:bad",
    ]
    let e = GoogleClient.parseEvent(event, calendarID: "c", calendar: "Calendar")
    check("event timezone", e?.start == isoDate("2026-09-05T01:00:00Z")?.timeIntervalSince1970)
    check("event malicious meeting rejected", e?.meetingURL == "")
    let allDay = GoogleClient.parseEvent(
      ["id": "a", "start": ["date": "2026-09-05"], "end": ["date": "2026-09-06"]], calendarID: "c",
      calendar: "C")
    check("all day exclusive end", allDay?.allDay == true && (allDay!.end - allDay!.start) == 86400)
    var cancelled = event
    cancelled["status"] = "cancelled"
    check(
      "cancelled event omitted",
      GoogleClient.parseEvent(cancelled, calendarID: "c", calendar: "C") == nil)
    var declined = event
    declined["attendees"] = [["self": true, "responseStatus": "declined"]]
    check(
      "declined self omitted",
      GoogleClient.parseEvent(declined, calendarID: "c", calendar: "C") == nil)
    let task = GoogleClient.parseTask(
      ["id": "a", "title": "할 일", "due": "2026-09-05T00:00:00.000Z", "status": "completed"],
      listID: "l", list: "목록")
    check("Tasks due remains calendar date", task?.due == "2026-09-05" && task?.completed == true)
    check(
      "deleted task omitted",
      GoogleClient.parseTask(["id": "a", "deleted": true], listID: "l", list: "L") == nil)
    check(
      "hidden completed task kept",
      GoogleClient.parseTask(
        ["id": "a", "hidden": true, "status": "completed"], listID: "l", list: "L")?.completed == true)
    do {
      let client = GoogleClient(
        loadKeychain: false,
        transport: { req in
          guard req.httpMethod == "PATCH", req.url?.host == "www.googleapis.com",
            req.value(forHTTPHeaderField: "Authorization") == "Bearer test-only"
          else { throw OrbitError(message: "Bad request fixture") }
          let payload = try JSONSerialization.jsonObject(with: req.httpBody!) as! [String: Any]
          guard payload["status"] as? String == "needsAction", payload["completed"] is NSNull else {
            throw OrbitError(message: "Bad patch fixture")
          }
          return (
            Data("{}".utf8),
            HTTPURLResponse(url: req.url!, statusCode: 200, httpVersion: nil, headerFields: nil)!
          )
        })
      _ = try await client.authorizedRequest(
        path: "/tasks/v1/lists/l/tasks/t", method: "PATCH",
        body: ["status": "needsAction", "completed": NSNull()], token: "test-only")
      check("task reopen PATCH and no token URL", true)
      let fail = GoogleClient(
        loadKeychain: false,
        transport: { req in
          (
            Data(),
            HTTPURLResponse(url: req.url!, statusCode: 403, httpVersion: nil, headerFields: nil)!
          )
        })
      do {
        _ = try await fail.authorizedRequest(path: "/tasks/v1/test", token: "test-only")
        check("403 propagates", false)
      } catch { check("403 propagates", error.localizedDescription.contains("권한")) }
    } catch { check("HTTP fixtures", false) }
    do {
      let fm = FileManager.default
      let root = fm.temporaryDirectory.appendingPathComponent("orbit-test-" + UUID().uuidString)
      try fm.createDirectory(at: root, withIntermediateDirectories: true)
      defer { try? fm.removeItem(at: root) }
      try Data("fixture".utf8).write(to: root.appendingPathComponent("한글 문서.md"))
      try Data().write(to: root.appendingPathComponent("ignore.exe"))
      try fm.createSymbolicLink(
        at: root.appendingPathComponent("outside.md"),
        withDestinationURL: URL(fileURLWithPath: "/etc/hosts"))
      let files = try LocalProviders.recentFiles(path: root.path, source: "obsidian").0
      check(
        "metadata scan filters symlinks/extensions",
        files.count == 1 && files.first?.name == "한글 문서.md")
      let vaultDir = root.appendingPathComponent("vault")
      try fm.createDirectory(at: vaultDir, withIntermediateDirectories: true)
      for i in 0..<3 { try Data("fixture".utf8).write(to: vaultDir.appendingPathComponent("note-\(i).md")) }
      let unscoped = try LocalProviders.recentFiles(path: root.path, source: "drive").0
      let driveOnly = try LocalProviders.recentFiles(
        path: root.path, source: "drive", excluding: vaultDir.path
      ).0
      check("symlink file does not hide a sibling folder", unscoped.count == 4)
      check(
        "drive scan skips a vault inside the Drive folder",
        driveOnly.count == 1 && driveOnly.first?.name == "한글 문서.md")
      let missing = root.appendingPathComponent("missing").path
      let combined = LocalProviders.scan(
        drive: root.path, vault: vaultDir.path, codex: missing, claude: missing)
      check(
        "vault files are listed once as Obsidian",
        combined.files.count == 4 && Set(combined.files.map { $0.path }).count == 4
          && combined.files.filter { $0.source == "obsidian" }.count == 3)
      try fm.removeItem(at: vaultDir)
      let projectsDir = root.appendingPathComponent("claude-fixture/projects")
      let old = Date(timeIntervalSince1970: 1_000_000)
      var ordered = [URL]()
      for i in 0..<LocalProviders.claudeProjectLimit {
        let dir = projectsDir.appendingPathComponent(String(format: "a%03d", i))
        try fm.createDirectory(at: dir, withIntermediateDirectories: true)
        try fm.setAttributes([.modificationDate: old], ofItemAtPath: dir.path)
        ordered.append(dir)
      }
      let recentDir = projectsDir.appendingPathComponent("zzz-recent")
      try fm.createDirectory(at: recentDir, withIntermediateDirectories: true)
      let sessionID = "12345678-1234-1234-1234-123456789abd"
      try Data("{\"type\":\"user\",\"cwd\":\"/tmp/Recent\",\"message\":{\"content\":\"fixture\"}}\n".utf8)
        .write(to: recentDir.appendingPathComponent(sessionID + ".jsonl"))
      ordered.append(recentDir)
      let (newest, capped) = LocalProviders.newestDirectories(
        ordered, limit: LocalProviders.claudeProjectLimit)
      check(
        "project cap keeps the newest folder even when listed last",
        capped && newest.count == LocalProviders.claudeProjectLimit && newest.first == recentDir)
      let (sessions, limited) = try LocalProviders.claudeSessions(
        root: root.appendingPathComponent("claude-fixture").path)
      check(
        "Claude sessions report the folder cap and keep recent work",
        limited && sessions.contains { $0.sessionID == sessionID }
          && LocalProviders.claudeStatus(limited: limited).contains("일부"))
      try fm.removeItem(at: root.appendingPathComponent("claude-fixture"))
      let dbPath = root.appendingPathComponent("fixture.sqlite").path
      var db: OpaquePointer?
      sqlite3_open(dbPath, &db)
      sqlite3_exec(
        db, "CREATE TABLE items (name TEXT); INSERT INTO items VALUES ('한글');", nil, nil, nil)
      sqlite3_exec(db,"""
        CREATE TABLE threads (id TEXT,name TEXT,title TEXT,cwd TEXT,updated_at INTEGER,recency_at INTEGER,archived INTEGER,source TEXT,thread_source TEXT,agent_path TEXT);
        INSERT INTO threads VALUES ('user','Renamed','Original','/tmp',1,1,0,'vscode','user',NULL);
        INSERT INTO threads VALUES ('guardian',NULL,'Internal','/tmp',9,9,0,'exec','guardian_review',NULL);
        INSERT INTO threads VALUES ('child',NULL,'Child','/tmp',8,8,0,'exec','subagent',NULL);
        INSERT INTO threads VALUES ('archived',NULL,'Archived','/tmp',7,7,1,'vscode','user',NULL);
        INSERT INTO threads VALUES ('oldGuardian',NULL,'Internal','/tmp',6,6,0,'{"subagent":{"other":"guardian"}}',NULL,NULL);
        """,nil,nil,nil)
      sqlite3_close(db)
      let reader = try ReadDB(dbPath)
      check(
        "SQLite read-only Unicode", try reader.rows("SELECT name FROM items").first?["name"] == "한글"
      )
      check("SQLite writes rejected", rejects { _ = try reader.rows("DELETE FROM items") })
      let visible = try reader.rows(LocalProviders.codexQuery)
      check("hide internal and archived Codex sessions",visible.count==1 && visible.first?["id"]=="user")
      check("honor user-renamed Codex title",visible.first?["title"]=="Renamed")
    } catch { check("local fixture tests", false) }
    print("Orbit tests: \(passed) passed, \(failures.count) failed")
    for failure in failures { print("FAIL: \(failure)") }
    return failures.isEmpty
  }
}

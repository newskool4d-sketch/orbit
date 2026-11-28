import Foundation

@MainActor enum UpdateSelfTests {
  static func feed(_ check: (String,Bool)->Void) {
    let lower="macos-2099.01.01-2", higher="macos-2099.01.01-10", name="Orbit.macOS-20990101-010101.dmg"
    func release(_ tag: String, _ draft: Bool = false, _ url: String? = nil) -> [String:Any] {
      ["tag_name":tag,"draft":draft,"assets":[["name":name,"size":100,"digest":"sha256:"+String(repeating:"a",count:64),
        "browser_download_url":url ?? "https://github.com/newskool4d-sketch/orbit/releases/download/\(tag)/\(name)"]]]
    }
    do {
      let data=try JSONSerialization.data(withJSONObject:[release(lower),release(higher),release("windows-2100.01.01"),release("macos-2100.01.01",true)])
      let releases=try JSONDecoder().decode([MacUpdatePackage.Release].self,from:data)
      let next=try MacUpdatePackage.select(releases,current:"macos-2000.01.01")
      let same=try MacUpdatePackage.select(releases,current:higher)
      check("update channel and numeric tag order",next?.tag==higher && same==nil)
      check("update rejects invalid date",MacUpdatePackage.order("macos-2099.02.30")==nil)
      let bad=try JSONSerialization.data(withJSONObject:[release(higher,false,"https://example.org/file")])
      do { _ = try MacUpdatePackage.select(JSONDecoder().decode([MacUpdatePackage.Release].self,from:bad),current:lower);check("update origin",false) }
      catch {check("update origin",true)}
    } catch {check("update feed fixture",false)}
  }

  static func package(dmg: URL?,tag: String,sha: String = "") async throws {
    let fm=FileManager.default
    let work=fm.temporaryDirectory.appendingPathComponent("orbit-update-test-"+UUID().uuidString)
    let prior=work.appendingPathComponent("anchor.app")
    let resources=prior.appendingPathComponent("Contents/Resources")
    let cache=work.appendingPathComponent("updates")
    try fm.createDirectory(at:resources,withIntermediateDirectories:true)
    defer {try? fm.removeItem(at:work)}
    let old:[String:Any]=["architecture":"arm64","workingTreeDirty":false,"releaseTag":"macos-2000.01.01"]
    try JSONSerialization.data(withJSONObject:old).write(to: resources.appendingPathComponent("BUILD-INFO.json"))
    let updater=MacUpdater(app:prior,root:cache)
    if let dmg {
      let size=Int64(try dmg.resourceValues(forKeys:[.fileSizeKey]).fileSize!)
      let wrong=MacUpdatePackage.Asset(tag:tag,name:dmg.lastPathComponent,bytes:size,hash:String(repeating:"0",count:64))
      do {try MacUpdatePackage.stage(dmg,asset:wrong,root:cache);throw NSError(domain:"unexpected stage",code:1)}
      catch is MacUpdatePackage.Invalid {}
      guard updater.candidate()==nil else {throw MacUpdatePackage.Invalid()}
      try MacUpdatePackage.stage(dmg,asset:.init(tag:tag,name:dmg.lastPathComponent,bytes:size,hash:sha),root:cache)
    } else {
      await updater.check {}
      guard updater.ready==tag else {throw MacUpdatePackage.Invalid()}
    }
    guard let app=try updater.claim(), updater.candidate()==nil else {throw MacUpdatePackage.Invalid()}
    try MacUpdatePackage.run(app.appendingPathComponent("Contents/MacOS/Orbit").path,["--self-test"])
    MacUpdater(app:app,root:cache).markHealthy()
    guard updater.candidate()==tag else {throw MacUpdatePackage.Invalid()}
    print("PASS macOS release update stage, launch, fallback and promotion")
  }
}

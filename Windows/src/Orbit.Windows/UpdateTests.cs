using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;

namespace Orbit;

internal static class UpdateTests
{
    const string Old="windows-2000.01.01";
    const string Next="windows-2099.01.01-10";
    const string ZipName="Orbit.Windows-20990101-010101.zip";
    static string Info(string tag)=>JsonSerializer.Serialize(new{releaseTag=tag,runtime="win-x64",workingTreeDirty=false});
    static string Digest(string path){using var f=File.OpenRead(path);return Convert.ToHexString(SHA256.HashData(f)).ToLowerInvariant();}
    static OrbitUpdater Fixture(string root) {
        File.WriteAllText(Path.Combine(root,"BUILD-INFO.json"),Info(Old));
        return new(root,Path.Combine(root,"updates"));
    }
    public static void Run(Action<bool,string> check) {
        static object Release(string tag,bool draft=false,string? url=null)=>new{tag_name=tag,draft,assets=new[]{
            new{name=ZipName,size=100,digest="sha256:"+new string('a',64),
                browser_download_url=url??$"https://github.com/newskool4d-sketch/orbit/releases/download/{tag}/{ZipName}"}}};
        var feed=JsonSerializer.SerializeToElement(new[]{Release("windows-2099.01.01-2"),Release(Next),Release("macos-2100.01.01"),Release("windows-2100.01.01",true)});
        check(OrbitUpdater.Select(feed,Old)?.Tag==Next && OrbitUpdater.Select(feed,Next)==null,"update-channel-numeric-order-no-downgrade");
        check(OrbitUpdater.Order("windows-2099.02.30")==null,"update-rejects-invalid-tag");
        bool rejected=false;
        try {OrbitUpdater.Select(JsonSerializer.SerializeToElement(new[]{Release(Next,url:"https://example.org/file")}),Old);}catch(InvalidDataException){rejected=true;}
        check(rejected,"update-rejects-unexpected-download-origin");
        var root=Directory.CreateTempSubdirectory("Orbit-update-fixture-").FullName;
        try {
            var updater=Fixture(root);
            var zip=Path.Combine(root,ZipName);var prefix=Path.GetFileNameWithoutExtension(zip)+"/";
            using(var z=ZipFile.Open(zip,ZipArchiveMode.Create)) {
                using(var w=new StreamWriter(z.CreateEntry(prefix+"BUILD-INFO.json").Open()))w.Write(Info(Next));
                z.CreateEntry(prefix+"Orbit.Windows.exe");z.CreateEntry(prefix+"Resources/index.html");
            }
            var asset=new OrbitUpdater.Asset(Next,ZipName,new FileInfo(zip).Length,Digest(zip));
            rejected=false;try {updater.Stage(zip,asset with{Hash=new string('0',64)});}catch(InvalidDataException){rejected=true;}
            check(rejected && updater.Candidate()==null,"update-bad-hash-does-not-stage");
            updater.Stage(zip,asset);
            var target=updater.Claim();
            check(target!=null && updater.Candidate()==null,"update-failed-first-launch-falls-back");
            new OrbitUpdater(Path.GetDirectoryName(target)!,Path.Combine(root,"updates")).MarkHealthy();
            check(updater.Candidate()==Next,"update-healthy-first-launch-promotes-version");
            using(var z=ZipFile.Open(zip,ZipArchiveMode.Update))z.CreateEntry(prefix+"../outside.txt");
            rejected=false;
            try{updater.Stage(zip,asset with{Hash=Digest(zip),Size=new FileInfo(zip).Length});}catch(InvalidDataException){rejected=true;}
            check(rejected && updater.Candidate()==Next,"update-invalid-archive-preserves-working-version");
        } finally {Directory.Delete(root,true);}
    }
    static int VerifyCandidate(OrbitUpdater updater,string root,string tag) {
        var target=updater.Claim()??throw new InvalidDataException();
        if(updater.Candidate()!=null)throw new InvalidDataException();
        var start=new ProcessStartInfo(target){UseShellExecute=false,CreateNoWindow=true};
        start.ArgumentList.Add("--self-test");
        using var child=Process.Start(start)!;
        if(!child.WaitForExit(90000)||child.ExitCode!=0)return 1;
        new OrbitUpdater(Path.GetDirectoryName(target)!,Path.Combine(root,"updates")).MarkHealthy();
        if(updater.Candidate()!=tag)return 1;
        Console.WriteLine("PASS windows-release-update-stage-launch-fallback-promotion");return 0;
    }
    internal static async System.Threading.Tasks.Task<int> Published(string tag) {
        var root=Directory.CreateTempSubdirectory("Orbit-published-update-").FullName;
        try {
            var updater=Fixture(root);await updater.Check(()=>{});
            if(updater.Ready!=tag)throw new InvalidDataException("published-update");
            return VerifyCandidate(updater,root,tag);
        } catch {Console.WriteLine("FAIL published Windows update");return 1;}
        finally {Directory.Delete(root,true);}
    }
    public static int Package(string zip,string tag,string sha) {
        var root=Directory.CreateTempSubdirectory("Orbit-package-update-").FullName;
        try {
            var updater=Fixture(root);
            updater.Stage(zip,new(tag,Path.GetFileName(zip),new FileInfo(zip).Length,sha));
            return VerifyCandidate(updater,root,tag);
        } catch {Console.WriteLine("FAIL windows-release-update");return 1;}
        finally {Directory.Delete(root,true);}
    }
}

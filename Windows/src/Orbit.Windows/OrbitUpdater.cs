using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Orbit;

internal sealed class OrbitUpdater
{
    const string Repo="newskool4d-sketch/orbit";
    const long MaxAsset=192L*1024*1024;
    static readonly HttpClient Http=new(new HttpClientHandler{AllowAutoRedirect=false}){
        Timeout=TimeSpan.FromMinutes(4),DefaultRequestHeaders={UserAgent={new("Orbit-Updater","1.0")}}};
    static readonly Regex TagPattern=new(@"^windows-(\d{4})\.(\d{2})\.(\d{2})(?:-([1-9][0-9]{0,6}))?$",RegexOptions.CultureInvariant);
    internal sealed record Asset(string Tag,string Name,long Size,string Hash);
    readonly string root;
    readonly string appDir;
    public string? Current {get;}
    public bool Busy {get;private set;}
    public string Message {get;private set;}="새 버전을 확인할 수 있습니다.";
    public string? Ready {get;private set;}

    public OrbitUpdater(string? install=null,string? cache=null) {
        appDir=Path.TrimEndingDirectorySeparator(Path.GetFullPath(install??AppContext.BaseDirectory));
        root=cache??Path.Combine(Settings.DataRoot,"Updates");
        Current=InstalledTag(appDir);
    }
    internal static Version? Order(string tag) {
        var m=TagPattern.Match(tag);
        if(!m.Success||!DateOnly.TryParseExact(tag.Substring(8,10),"yyyy.MM.dd",System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.None,out var day))return null;
        return new Version(day.Year,day.Month,day.Day,m.Groups[4].Success?int.Parse(m.Groups[4].Value):0);
    }
    static string? InstalledTag(string path) {
        try {
            using var doc=JsonDocument.Parse(File.ReadAllText(Path.Combine(path,"BUILD-INFO.json")));
            var info=doc.RootElement;
            var tag=info.GetProperty("releaseTag").GetString();
            return tag!=null && Order(tag)!=null && info.GetProperty("runtime").GetString()=="win-x64" &&
                !info.GetProperty("workingTreeDirty").GetBoolean()?tag:null;
        }catch{return null;}
    }
    internal static Asset? Select(JsonElement releases,string current) {
        foreach(var r in releases.EnumerateArray().Where(r=>!r.GetProperty("draft").GetBoolean())
                    .Select(r=>(Release:r,Tag:r.GetProperty("tag_name").GetString()??""))
                    .Where(r=>Order(r.Tag)>Order(current)).OrderByDescending(r=>Order(r.Tag))) {
            var assets=r.Release.GetProperty("assets").EnumerateArray().Where(a=>
                Regex.IsMatch(a.GetProperty("name").GetString()??"",@"^Orbit\.Windows-[0-9]{8}-[0-9]{6}\.zip$")).ToArray();
            if(assets.Length!=1)throw new InvalidDataException("release-asset");
            var a=assets[0];var name=a.GetProperty("name").GetString()!;
            var hash=a.GetProperty("digest").GetString()??"";
            long size=a.GetProperty("size").GetInt64();
            if(!Regex.IsMatch(hash,"^sha256:[0-9a-f]{64}$")||size<=0||size>MaxAsset||
                a.GetProperty("browser_download_url").GetString()!=AssetUrl(r.Tag,name))throw new InvalidDataException("release-integrity");
            return new(r.Tag,name,size,hash[7..]);
        }
        return null;
    }
    static string AssetUrl(string tag,string name)=>$"https://github.com/{Repo}/releases/download/{tag}/{name}";
    static async Task<HttpResponseMessage> Get(string url,CancellationToken ct) {
        var uri=new Uri(url);
        for(int hop=0;hop<4;hop++) {
            if(uri.Scheme!="https"||!uri.IsDefaultPort||uri.UserInfo.Length!=0||
                uri.Host is not ("api.github.com" or "github.com" or "release-assets.githubusercontent.com" or "objects.githubusercontent.com"))
                throw new InvalidDataException("release-origin");
            var r=await Http.GetAsync(uri,HttpCompletionOption.ResponseHeadersRead,ct);
            if(r.IsSuccessStatusCode)return r;
            using(r) {
                if((int)r.StatusCode is >=300 and <400 && r.Headers.Location!=null){uri=new Uri(uri,r.Headers.Location);continue;}
                r.EnsureSuccessStatusCode();
            }
        }
        throw new InvalidDataException("release-redirect");
    }
    static async Task CopyBounded(Stream source,Stream target,long max,CancellationToken ct) {
        byte[] buffer=new byte[81920];long total=0;int read;
        while((read=await source.ReadAsync(buffer,ct))!=0) {
            if((total+=read)>max)throw new InvalidDataException("size-limit");
            await target.WriteAsync(buffer.AsMemory(0,read),ct);
        }
    }
    public async Task Check(Action changed) {
        if(Current==null||Busy)return;
        Busy=true;Message="새 버전을 확인하는 중입니다.";changed();
        string? stage=null;
        try {
            using var deadline=new CancellationTokenSource(TimeSpan.FromMinutes(5));
            var ct=deadline.Token;
            Asset? asset=null;
            for(int page=1;;page++) {
                using var listing=await Get($"https://api.github.com/repos/{Repo}/releases?per_page=100&page={page}",ct);
                using var json=new MemoryStream();
                await CopyBounded(await listing.Content.ReadAsStreamAsync(ct),json,8*1024*1024,ct);
                using var doc=JsonDocument.Parse(json.ToArray());
                asset=Select(doc.RootElement,asset?.Tag??Current)??asset;
                if(doc.RootElement.GetArrayLength()<100)break;
            }
            if(asset==null){Message="최신 버전입니다.";return;}
            var target=Path.Combine(root,asset.Tag);
            if(!Directory.Exists(target)) {
                Message="업데이트를 내려받아 검증하고 있습니다.";changed();
                Directory.CreateDirectory(root);
                stage=Directory.CreateTempSubdirectory("Orbit-download-").FullName;
                var zip=Path.Combine(stage,"package.zip");
                using(var response=await Get(AssetUrl(asset.Tag,asset.Name),ct))
                await using(var output=File.Create(zip))await CopyBounded(await response.Content.ReadAsStreamAsync(ct),output,asset.Size,ct);
                await Task.Run(()=>Stage(zip,asset),ct);
            }
            Ready=Candidate();
            Message=Ready==null?"이 버전의 실행에 실패했습니다. 기존 버전을 유지합니다.":"다음 실행 때 새 버전을 적용합니다.";
        }catch{Message="업데이트를 확인하거나 검증하지 못했습니다. 다시 시도하세요.";}
        finally{if(stage!=null)TryRemove(stage);Busy=false;changed();}
    }
    static void TryRemove(string ownStage){try{Directory.Delete(ownStage,true);}catch(IOException){}catch(UnauthorizedAccessException){}}
    internal void Stage(string zip,Asset asset) {
        if(Order(asset.Tag)==null)throw new InvalidDataException("package-tag");
        using var file=File.OpenRead(zip);
        if(file.Length!=asset.Size || !Convert.ToHexString(SHA256.HashData(file)).Equals(asset.Hash,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("package-hash");
        file.Position=0;
        Directory.CreateDirectory(root);
        var work=Directory.CreateDirectory(Path.Combine(root,".stage-"+Guid.NewGuid().ToString("N"))).FullName;
        try {
            using var archive=new ZipArchive(file,ZipArchiveMode.Read,true);
            var prefix=Path.GetFileNameWithoutExtension(asset.Name)+"/";
            if(archive.Entries.Count>4096)throw new InvalidDataException("package-entries");
            long expanded=0;
            foreach(var entry in archive.Entries) {
                var name=entry.FullName.Replace('\\','/');
                if(!name.StartsWith(prefix,StringComparison.Ordinal) || (expanded+=entry.Length)>1024L*1024*1024)
                    throw new InvalidDataException("package-layout");
                var relative=name[prefix.Length..].TrimEnd('/');
                if(relative.Length==0)continue;
                if(relative.Split('/').Any(p=>p.Length==0||p is "." or ".."||p.EndsWith('.')||p.EndsWith(' ')||
                    p.IndexOfAny(Path.GetInvalidFileNameChars())>=0||Regex.IsMatch(p,@"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(\.|$)",RegexOptions.IgnoreCase)))
                    throw new InvalidDataException("package-path");
                var dest=Path.Combine(work,"app",relative);
                if(name.EndsWith('/')){Directory.CreateDirectory(dest);continue;}
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                entry.ExtractToFile(dest,false);
            }
            var app=Path.Combine(work,"app");
            if(InstalledTag(app)!=asset.Tag||!File.Exists(Path.Combine(app,"Orbit.Windows.exe"))||
                !File.Exists(Path.Combine(app,"Resources","index.html")))throw new InvalidDataException("package-identity");
            var target=Path.Combine(root,asset.Tag);
            try {Directory.Move(work,target);}
            catch(IOException) when(InstalledTag(Path.Combine(target,"app"))==asset.Tag) { }
        } finally {if(Directory.Exists(work))TryRemove(work);}
    }
    internal string? Candidate() {
        if(Current==null||!Directory.Exists(root))return null;
        return Directory.EnumerateDirectories(root).Select(Path.GetFileName).OfType<string>()
            .Where(t=>Order(t)>Order(Current) && InstalledTag(Path.Combine(root,t,"app"))==t &&
                (!File.Exists(Path.Combine(root,t,"attempted"))||File.Exists(Path.Combine(root,t,"healthy"))))
            .OrderByDescending(t=>Order(t)).FirstOrDefault();
    }
    internal string? Claim() {
        var tag=Candidate();if(tag==null)return null;
        var dir=Path.Combine(root,tag);
        if(!File.Exists(Path.Combine(dir,"healthy")))using(File.Open(Path.Combine(dir,"attempted"),FileMode.CreateNew,FileAccess.Write,FileShare.None)){}
        return Path.Combine(dir,"app","Orbit.Windows.exe");
    }
    public bool StartNewer() {
        try {
            var exe=Claim();if(exe==null)return false;
            var launch=new ProcessStartInfo(exe){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(exe)!};
            launch.ArgumentList.Add("--wait-update");launch.ArgumentList.Add(Environment.ProcessId.ToString());
            using var started=Process.Start(launch);return started!=null;
        } catch {return false;}
    }
    public void MarkHealthy() {
        if(Current==null||!string.Equals(Path.Combine(root,Current,"app"),appDir,StringComparison.OrdinalIgnoreCase))return;
        try{File.WriteAllText(Path.Combine(root,Current,"healthy"),"");}catch(IOException){}catch(UnauthorizedAccessException){}
    }
}

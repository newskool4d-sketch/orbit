using System;
using System.IO;
using System.Text.Json;
namespace Orbit;
internal sealed class Settings
{
    public int SchemaVersion {get;set;}=1;
    public string Theme {get;set;}="cobalt";
    public string TextSize {get;set;}="normal";
    public bool AutoDownloadUpdates {get;set;}=true;
    public string Drive {get;set;}="";
    public string Vault {get;set;}="";
    public string Codex {get;set;}=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".codex");
    public string Claude {get;set;}=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".claude","projects");
    public static string DataRoot=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Orbit");
    static Settings? ReadSaved(string? dataRoot) {
        Settings? s;
        try {s=JsonSerializer.Deserialize<Settings>(File.ReadAllText(Path.Combine(dataRoot??DataRoot,"settings.json")));}
        catch(FileNotFoundException){return null;}
        catch(DirectoryNotFoundException){return null;}
        if(s?.SchemaVersion!=1)throw new InvalidDataException("settings-schema");
        if(s.Theme is not ("pearl" or "cobalt" or "sky" or "dusk"))s.Theme="cobalt";
        if(s.TextSize is not ("normal" or "large" or "xlarge"))s.TextSize="normal";
        s.Drive??="";s.Vault??="";s.Codex??="";s.Claude??="";
        return s;
    }
    public static Settings Load(string? dataRoot=null,bool discoverRoots=true) {
        Settings s;
        try {s=ReadSaved(dataRoot)??new();}
        catch {s=new();}
        if(discoverRoots)RootDiscovery.Fill(s);
        return s;
    }
    public void Save(string? dataRoot=null) {
        var root=dataRoot??DataRoot;Directory.CreateDirectory(root);var path=Path.Combine(root,"settings.json");var temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try {File.WriteAllText(temp,JsonSerializer.Serialize(this));File.Move(temp,path,true);}
        finally {if(File.Exists(temp))File.Delete(temp);}
    }
    public void Change(Action<Settings> change,string? dataRoot=null) {
        var next=ReadSaved(dataRoot)??(Settings)MemberwiseClone();
        if(dataRoot==null)RootDiscovery.Fill(next);
        change(next);
        next.Save(dataRoot);
        Theme=next.Theme;TextSize=next.TextSize;Drive=next.Drive;Vault=next.Vault;Codex=next.Codex;Claude=next.Claude;AutoDownloadUpdates=next.AutoDownloadUpdates;
    }
}

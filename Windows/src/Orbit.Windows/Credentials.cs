using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Linq;
using System.Security.Principal;
using System.Text;
using System.Threading;
namespace Orbit;
internal interface ISecrets { string? Read(string key); void Write(string key,string value); void Delete(string key); IEnumerable<string> ListKeys(); }
internal sealed class CredentialCleanupException(Exception cause) : IOException("이전 Google 자격증명을 모두 삭제하지 못했습니다. 새로고침하면 다시 시도합니다.",cause) { }
internal sealed class Credentials : ISecrets
{
    const string Prefix="Orbit.Windows/v1/";
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    struct Entry { public uint Flags,Type; public string TargetName,Comment; public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten; public uint Size; public IntPtr Blob; public uint Persist,Count; public IntPtr Attributes; public string Alias,User; }
    [DllImport("advapi32.dll",EntryPoint="CredReadW",CharSet=CharSet.Unicode,SetLastError=true)] static extern bool ReadNative(string name,uint type,uint flags,out IntPtr p);
    [DllImport("advapi32.dll",EntryPoint="CredWriteW",CharSet=CharSet.Unicode,SetLastError=true)] static extern bool WriteNative(ref Entry entry,uint flags);
    [DllImport("advapi32.dll",EntryPoint="CredDeleteW",CharSet=CharSet.Unicode,SetLastError=true)] static extern bool DeleteNative(string name,uint type,uint flags);
    [DllImport("advapi32.dll")] static extern void CredFree(IntPtr p);
    [DllImport("advapi32.dll",EntryPoint="CredEnumerateW",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern bool EnumerateNative(string filter,uint flags,out uint count,out IntPtr entries);
    public IEnumerable<string> ListKeys() {
        if(!EnumerateNative(Prefix+"*",0,out var count,out var entries)) {
            if(Marshal.GetLastWin32Error()==1168)return Array.Empty<string>();
            throw new InvalidOperationException("credential-list");
        }
        try {
            var keys=new List<string>();
            for(int i=0;i<count;i++) {
                var target=Marshal.PtrToStructure<Entry>(Marshal.ReadIntPtr(entries,i*IntPtr.Size)).TargetName;
                if(target.StartsWith(Prefix,StringComparison.Ordinal))keys.Add(target[Prefix.Length..]);
            }
            return keys;
        } finally {CredFree(entries);}
    }
    public static byte[] Encode(string value) { var bytes=Encoding.UTF8.GetBytes(value); if(bytes.Length>2560)throw new ArgumentOutOfRangeException(nameof(value));return bytes; }
    public string? Read(string key) {
        if(!ReadNative(Prefix+key,1,0,out var p)) { if(Marshal.GetLastWin32Error()==1168)return null;throw new InvalidOperationException("credential-read"); }
        try { var e=Marshal.PtrToStructure<Entry>(p);var b=new byte[e.Size];Marshal.Copy(e.Blob,b,0,b.Length);return Encoding.UTF8.GetString(b); } finally {CredFree(p);}
    }
    public void Write(string key,string value) {
        var b=Encode(value);var p=Marshal.AllocHGlobal(b.Length);
        try {Marshal.Copy(b,0,p,b.Length);var e=new Entry {Type=1,TargetName=Prefix+key,Comment="Orbit",Size=(uint)b.Length,Blob=p,Persist=2,Alias="",User="Orbit"};if(!WriteNative(ref e,0))throw new InvalidOperationException("credential-write");}
        finally { for(int i=0;i<b.Length;i++)Marshal.WriteByte(p,i,0);Marshal.FreeHGlobal(p);Array.Clear(b); }
    }
    public void Delete(string key) {if(!DeleteNative(Prefix+key,1,0)&&Marshal.GetLastWin32Error()!=1168)throw new InvalidOperationException("credential-delete");}
}
internal sealed class SecretSession(ISecrets store)
{
    internal static readonly string[] Keys=["clientId","clientSecret","access","refresh","expiry","calendarWrite"];
    public string? Get(string field) {var a=store.Read("active");return a==null?null:store.Read(a+"/"+field);}
    public Dictionary<string,string> Values() {var d=new Dictionary<string,string>();foreach(var key in Keys)if(Get(key) is string value)d[key]=value;return d;}
    static void UnderLock(Action action) {
        using var mutex=new Mutex(false,@"Global\Orbit.Windows.Secrets."+WindowsIdentity.GetCurrent().User!.Value);
        try {if(!mutex.WaitOne(TimeSpan.FromSeconds(3)))throw new TimeoutException();}
        catch(AbandonedMutexException) { /* The inactive generations are recovered below. */ }
        try {action();} finally {mutex.ReleaseMutex();}
    }
    void DeleteInactive() {
        var active=store.Read("active");
        foreach(var key in store.ListKeys()) {
            var parts=key.Split('/');
            if(parts.Length==2 && Guid.TryParseExact(parts[0],"N",out _) && parts[0]!=active && Keys.Contains(parts[1]))
                store.Delete(key);
        }
    }
    bool cleanupPending=true;
    public void RetryCleanup() {
        if(!cleanupPending)return;
        try {UnderLock(DeleteInactive);}
        catch(Exception error){throw new CredentialCleanupException(error);}
        cleanupPending=false;
    }
    public void Replace(Dictionary<string,string> values) {
        UnderLock(()=>{
            var next=Guid.NewGuid().ToString("N");
            cleanupPending=true;
            try {
                foreach(var (key,value) in values)store.Write(next+"/"+key,value);
                store.Write("active",next);
            } finally {
                // The pointer is the commit. Keep failed cleanup retryable, including after restart.
                try {DeleteInactive();cleanupPending=false;} catch {cleanupPending=true;}
            }
        });
    }
}

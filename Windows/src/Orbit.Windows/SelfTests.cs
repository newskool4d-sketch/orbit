using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
namespace Orbit;
internal sealed class MemorySecrets : ISecrets
{
    public readonly Dictionary<string,string> Data=new();
    public int FailAt=-1;int writes;
    public string? Read(string key)=>Data.GetValueOrDefault(key);
    public void Write(string key,string value){if(++writes==FailAt)throw new IOException("fixture");Credentials.Encode(value);Data[key]=value;}
    public string? FailDelete;
    public void Delete(string key){if(key==FailDelete)throw new IOException("fixture");Data.Remove(key);}
    public IEnumerable<string> ListKeys()=>Data.Keys.ToArray();
}
internal sealed class FakeHttp : HttpMessageHandler
{
    public bool LosePatch,FailGet,RejectPatch,LosePatchWithoutWrite,IncludeCalendar,FailCalendar,FailTasks,LosePost,RejectPost;
    public int Posts;public string LastPostPath="";
    public bool LoseEventPost,EventStored;public int EventPosts,EventReads;
    public int Patches,TaskReads;public string LastBody="",Status="needsAction",CalendarEvents="{\"items\":[]}";
    public string? TokenError,TaskRows,CalendarList;public int TokenRequests;
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
    {
        var path=request.RequestUri!.AbsolutePath;
        if(request.RequestUri!.Host=="oauth2.googleapis.com") {
            TokenRequests++;
            if(TokenError!=null)return new(HttpStatusCode.BadRequest){Content=new StringContent("{\"error\":\""+TokenError+"\",\"error_description\":\"fixture-detail\"}")};
            return new(HttpStatusCode.OK){Content=new StringContent("{\"access_token\":\"fixture\",\"expires_in\":3600}")};
        }
        string json;
        if(path.EndsWith("/calendarList")) {
            if(FailCalendar)return new(HttpStatusCode.Forbidden){Content=new StringContent("{}")};
            json=CalendarList??(IncludeCalendar?"{\"items\":[{\"id\":\"calendar\",\"summary\":\"fixture\",\"selected\":true}]}":"{\"items\":[]}");
        }
        else if(request.Method==HttpMethod.Post&&path.EndsWith("/events")) {
            EventPosts++;LastPostPath=path;LastBody=await request.Content!.ReadAsStringAsync(ct);
            if(LoseEventPost)throw new HttpRequestException("fixture");
            json="{\"id\":\"created\"}";
        }
        else if(path.Contains("/events/")) {
            EventReads++;if(!EventStored)return new(HttpStatusCode.NotFound){Content=new StringContent("{}")};
            json="{\"id\":\""+path[(path.LastIndexOf('/')+1)..]+"\"}";
        }
        else if(path.EndsWith("/events"))json=CalendarEvents;
        else if(path.EndsWith("/users/@me/lists")) {
            TaskReads++;if(FailTasks)return new(HttpStatusCode.Forbidden){Content=new StringContent("{}")};
            json="{\"items\":[{\"id\":\"list\",\"title\":\"fixture\"}]}";
        }
        else if(request.Method==HttpMethod.Post&&path.EndsWith("/tasks")) {
            Posts++;LastPostPath=path;LastBody=await request.Content!.ReadAsStringAsync(ct);
            if(RejectPost)return new(HttpStatusCode.Forbidden){Content=new StringContent("{}")};
            if(LosePost)throw new HttpRequestException("fixture");
            json="{\"id\":\"created\"}";
        }
        else if(path.EndsWith("/tasks"))json=TaskRows??"{\"items\":[{\"id\":\"task\",\"title\":\"fixture\",\"status\":\""+Status+"\"}]}";
        else if(request.Method==HttpMethod.Patch) {
            Patches++;LastBody=await request.Content!.ReadAsStringAsync(ct);
            if(RejectPatch)return new(HttpStatusCode.Forbidden){Content=new StringContent("{}")};
            if(LosePatchWithoutWrite)throw new HttpRequestException("fixture");
            Status=JsonNode.Parse(LastBody)!["status"]!.ToString();if(LosePatch)throw new HttpRequestException("fixture");json="{\"status\":\""+Status+"\"}";
        }
        else {if(FailGet)throw new HttpRequestException("fixture");json="{\"status\":\""+Status+"\"}";}
        return new(HttpStatusCode.OK){Content=new StringContent(json,Encoding.UTF8,"application/json")};
    }
}
internal static class SelfTests
{
    static int count;
    static void Check(bool pass,string name){if(!pass)throw new InvalidOperationException(name);count++;Console.WriteLine("PASS "+name);}
    public static async Task<int> Run()
    {
        try
        {
            Check(BridgePolicy.Trusted(BridgePolicy.Document,BridgePolicy.Document),"trusted-document");
            foreach(var bad in new[]{"https://orbit.invalid/","https://orbit.invalid/index.html?x=1","https://orbit.invalid/index.html#x","https://example.com/index.html","about:blank"})
                Check(!BridgePolicy.Trusted(bad,BridgePolicy.Document),"untrusted-document");
            Check(BridgePolicy.Validate("{\"action\":\"refresh\",\"request\":\"1\"}",out _),"valid-message");
            Check(BridgePolicy.Validate("{\"action\":\"textSize\",\"request\":\"1\",\"value\":\"large\"}",out _),"valid-text-size");
            Check(BridgePolicy.Validate("{\"action\":\"addDday\",\"request\":\"1\",\"title\":\"fixture\",\"targetDate\":\"2028-02-29\",\"pinned\":true}",out _),"valid-dday-message");
            foreach(var bad in new[]{"{\"action\":\"launchAtLogin\",\"request\":\"1\"}","{\"action\":\"pin\",\"request\":\"1\",\"value\":\"true\"}","{\"action\":\"refresh\",\"request\":\"1\",\"path\":\"fixture\"}","{\"action\":\"refresh\",\"action\":\"quit\",\"request\":\"1\"}","{\"action\":\"openFile\",\"request\":\"1\",\"id\":\"../fixture\"}","{\"action\":\"theme\",\"request\":\"1\",\"value\":\"unknown\"}","{\"action\":\"textSize\",\"request\":\"1\",\"value\":\"huge\"}"})
                Check(!BridgePolicy.Validate(bad,out _),"invalid-message");
            Check(!BridgePolicy.Validate("{\"action\":\"addDday\",\"request\":\"1\",\"title\":\"fixture\",\"targetDate\":\"2027-02-29\",\"pinned\":false}",out _),"invalid-dday-date");
            Check(BridgePolicy.Validate("{\"action\":\"addTask\",\"request\":\"1\",\"title\":\"fixture\",\"due\":\"2028-02-29\"}",out _)&&BridgePolicy.Validate("{\"action\":\"addTask\",\"request\":\"1\",\"title\":\"fixture\",\"due\":\"\"}",out _),"valid-task-message");
            foreach(var bad in new[]{"{\"action\":\"addTask\",\"request\":\"1\",\"title\":\"fixture\"}","{\"action\":\"addTask\",\"request\":\"1\",\"title\":\" \",\"due\":\"\"}","{\"action\":\"addTask\",\"request\":\"1\",\"title\":\"fixture\",\"due\":\"2027-02-29\"}","{\"action\":\"addTask\",\"request\":\"1\",\"title\":\"fixture\",\"due\":\"\",\"list\":\"x\"}","{\"action\":\"addTask\",\"request\":\"1\",\"title\":\""+new string('x',1025)+"\",\"due\":\"\"}"})
                Check(!BridgePolicy.Validate(bad,out _),"invalid-task-message");
            foreach(var good in new[]{"{\"action\":\"addEvent\",\"request\":\"1\",\"calendar\":\"\",\"title\":\"fixture\",\"date\":\"2030-01-02\",\"start\":\"\",\"end\":\"\"}","{\"action\":\"addEvent\",\"request\":\"1\",\"calendar\":\"\",\"title\":\"fixture\",\"date\":\"2030-01-02\",\"start\":\"09:00\",\"end\":\"\"}","{\"action\":\"addEvent\",\"request\":\"1\",\"calendar\":\"\",\"title\":\"fixture\",\"date\":\"2030-01-02\",\"start\":\"09:00\",\"end\":\"10:30\"}"})
                Check(BridgePolicy.Validate(good,out _),"valid-event-message");
            Check(BridgePolicy.Validate("{\"action\":\"addEvent\",\"request\":\"1\",\"calendar\":\"0123456789abcdef0123456789abcdef\",\"title\":\"fixture\",\"date\":\"2030-01-02\",\"start\":\"\",\"end\":\"\"}",out _),"valid-event-calendar");
            foreach(var bad in new[]{"{\"action\":\"addEvent\",\"request\":\"1\",\"title\":\"fixture\",\"date\":\"2030-01-02\",\"start\":\"\",\"end\":\"\"}","{\"action\":\"addEvent\",\"request\":\"1\",\"calendar\":\"primary\",\"title\":\"fixture\",\"date\":\"2030-01-02\",\"start\":\"\",\"end\":\"\"}"})
                Check(!BridgePolicy.Validate(bad,out _),"invalid-event-calendar");
            foreach(var bad in new[]{"{\"action\":\"addEvent\",\"request\":\"1\",\"calendar\":\"\",\"title\":\"fixture\",\"date\":\"2030-01-02\",\"start\":\"\"}","{\"action\":\"addEvent\",\"request\":\"1\",\"calendar\":\"\",\"title\":\"fixture\",\"date\":\"2030-01-02\",\"start\":\"\",\"end\":\"10:00\"}","{\"action\":\"addEvent\",\"request\":\"1\",\"calendar\":\"\",\"title\":\"fixture\",\"date\":\"2030-01-02\",\"start\":\"10:00\",\"end\":\"10:00\"}","{\"action\":\"addEvent\",\"request\":\"1\",\"calendar\":\"\",\"title\":\"fixture\",\"date\":\"2030-01-02\",\"start\":\"24:00\",\"end\":\"\"}","{\"action\":\"addEvent\",\"request\":\"1\",\"calendar\":\"\",\"title\":\"fixture\",\"date\":\"2030-01-02\",\"start\":\"9:00\",\"end\":\"\"}","{\"action\":\"addEvent\",\"request\":\"1\",\"calendar\":\"\",\"title\":\"fixture\",\"date\":\"2027-02-29\",\"start\":\"\",\"end\":\"\"}","{\"action\":\"addEvent\",\"request\":\"1\",\"calendar\":\"\",\"title\":\"fixture\",\"date\":\"9999-12-31\",\"start\":\"\",\"end\":\"\"}","{\"action\":\"addEvent\",\"request\":\"1\",\"calendar\":\"\",\"title\":\" \",\"date\":\"2030-01-02\",\"start\":\"\",\"end\":\"\"}"})
                Check(!BridgePolicy.Validate(bad,out _),"invalid-event-message");
            Check(!BridgePolicy.Validate(new string('x',65537),out _),"message-size");
            Check(OAuthPolicy.Challenge("dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk")=="E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM","pkce-vector");
            bool rejected=false;try{OAuthPolicy.Parameters("?state=a&state=b");}catch(InvalidDataException){rejected=true;}Check(rejected,"duplicate-state");
            Check(Credentials.Encode(new string('a',2560)).Length==2560,"credential-boundary");
            rejected=false;try{Credentials.Encode(new string('한',854));}catch(ArgumentOutOfRangeException){rejected=true;}Check(rejected,"credential-utf8-boundary");
            var memory=new MemorySecrets();var session=new SecretSession(memory);
            session.Replace(new(){{"clientId","old"}});memory.FailAt=4;
            try{session.Replace(new(){{"clientId","new"},{"clientSecret","new"}});}catch(IOException){}
            Check(session.Get("clientId")=="old","credential-atomic-failure");
            var retiring=new MemorySecrets();
            new SecretSession(retiring).Replace(new(){{"clientId","fixture"},{"refresh","fixture"}});
            retiring.FailDelete=retiring.Read("active")+"/refresh";
            using(var first=new Google(retiring,new FakeHttp())) {
                bool warned=false;
                try {await first.Disconnect();} catch(IOException){warned=true;}
                Check(warned && !first.Connected && retiring.Data.ContainsKey(retiring.FailDelete),"disconnect-reports-incomplete-secret-removal");
            }
            var orphan=retiring.FailDelete;retiring.FailDelete=null;
            using(var restarted=new Google(retiring,new FakeHttp())) {
                await restarted.Refresh();
                Check(!retiring.Data.ContainsKey(orphan) && !restarted.Connected && restarted.Configured,"disconnect-retries-cleanup-after-restart");
            }
            var store=new MemorySecrets();new SecretSession(store).Replace(new(){{"clientId","fixture"},{"clientSecret","fixture"},{"refresh","fixture"},{"access","fixture"},{"expiry",DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds().ToString()}});
            var fake=new FakeHttp();using var google=new Google(store,fake);await google.Refresh();
            Check(google.Tasks.Count==1&&google.Error==null,"google-read-fixture");
            fake.IncludeCalendar=true;fake.CalendarEvents="{\"items\":[{\"id\":\"event\",\"summary\":\"fixture\",\"start\":{\"dateTime\":\"2030-01-01T09:00:00Z\"},\"end\":{\"dateTime\":\"2030-01-01T10:00:00Z\"}}]}";await google.Refresh();
            var eventId=google.Events[0]["id"]!.ToString();await google.Refresh();
            Check(google.Events[0]["id"]!.ToString()==eventId,"event-refresh-preserves-opaque-id");
            var id=google.Tasks[0]["id"]!.ToString();await google.Complete(id,true,()=>{});
            Check(google.Tasks[0]["completed"]!.GetValue<bool>(),"task-complete");
            await google.Complete(id,false,()=>{});
            var body=JsonNode.Parse(fake.LastBody)!;
            Check(body["status"]!.ToString()=="needsAction"&&body.AsObject().ContainsKey("completed")&&body["completed"]==null,"task-reopen-null");
            fake.LosePatch=true;await google.Complete(id,true,()=>{});
            Check(google.Tasks[0]["completed"]!.GetValue<bool>()&&google.Tasks[0]["mutationState"]!.ToString()=="idle","lost-response-reconcile");
            fake.FailGet=true;try{await google.Complete(id,false,()=>{});}catch(InvalidOperationException){}
            Check(google.Tasks[0]["mutationState"]!.ToString()=="unknown","ambiguous-write-lock");
            var before=fake.Patches;try{await google.Complete(id,true,()=>{});}catch(InvalidOperationException){}
            Check(before==fake.Patches,"no-repeat-unknown-write");
            await google.Add(" fixture ","2030-01-02",()=>{});
            var added=JsonNode.Parse(fake.LastBody)!;
            Check(fake.Posts==1&&fake.LastPostPath.EndsWith("/lists/@default/tasks")&&added["title"]!.ToString()=="fixture"&&added["due"]!.ToString()=="2030-01-02T00:00:00.000Z","task-add-default-list");
            await google.Add("fixture","",()=>{});
            Check(fake.Posts==2&&!JsonNode.Parse(fake.LastBody)!.AsObject().ContainsKey("due"),"task-add-without-due");
            foreach(var lost in new[]{true,false}) {
                fake.LosePost=lost;fake.RejectPost=!lost;var posts=fake.Posts;var reads=fake.TaskReads;var unconfirmed=false;
                try{await google.Add("fixture","",()=>{});}catch(InvalidOperationException){unconfirmed=true;}
                Check(unconfirmed&&fake.Posts==posts+1&&fake.TaskReads==reads+1,lost?"task-add-lost-response-rereads-without-retry":"task-add-rejection-reported");
            }
            fake.LosePost=fake.RejectPost=false;
            var readOnly=false;try{await google.AddEvent("fixture","2030-01-02","","","",()=>{});}catch(InvalidOperationException){readOnly=true;}
            Check(readOnly&&!google.CalendarWritable&&fake.EventPosts==0,"event-add-requires-write-grant");
            google.SaveTokens(new JsonObject{["access_token"]="fixture",["refresh_token"]="fixture",["scope"]="https://www.googleapis.com/auth/calendar.readonly "+Google.CalendarWriteScope},true);
            Check(google.CalendarWritable,"event-write-grant-recorded");
            await google.AddEvent(" fixture ","2030-01-02","","","",()=>{});
            var allDay=JsonNode.Parse(fake.LastBody)!;
            Check(fake.EventPosts==1&&fake.LastPostPath.EndsWith("/calendars/primary/events")&&allDay["id"]!.ToString().Length==32&&allDay["summary"]!.ToString()=="fixture"&&allDay["start"]!["date"]!.ToString()=="2030-01-02"&&allDay["end"]!["date"]!.ToString()=="2030-01-03","event-add-all-day-primary");
            await google.AddEvent("fixture","2030-01-02","23:30","","",()=>{});
            var timed=JsonNode.Parse(fake.LastBody)!;
            Check(timed["start"]!["dateTime"]!.ToString().StartsWith("2030-01-02T23:30:00")&&timed["start"]!["dateTime"]!.ToString().Length==25&&timed["end"]!["dateTime"]!.ToString().StartsWith("2030-01-03T00:30:00"),"event-add-default-hour-with-offset");
            var span=Google.EventTimes("2030-01-02","09:00","10:30");
            Check(span.Start["dateTime"]!.ToString().StartsWith("2030-01-02T09:00:00")&&span.End["dateTime"]!.ToString().StartsWith("2030-01-02T10:30:00"),"event-add-explicit-end");
            fake.LoseEventPost=fake.EventStored=true;var eventPosts=fake.EventPosts;await google.AddEvent("fixture","2030-01-02","","","",()=>{});
            Check(fake.EventPosts==eventPosts+1&&fake.EventReads==1,"event-add-lost-response-confirmed-by-id");
            fake.EventStored=false;var unsettled=false;try{await google.AddEvent("fixture","2030-01-02","","","",()=>{});}catch(InvalidOperationException){unsettled=true;}
            Check(unsettled&&fake.EventPosts==eventPosts+2&&fake.EventReads==2,"event-add-unconfirmed-without-retry");
            fake.LoseEventPost=false;
            fake.CalendarList="{\"items\":[{\"id\":\"second\",\"summary\":\"b\",\"accessRole\":\"owner\",\"selected\":true},{\"id\":\"main\",\"summary\":\"a\",\"accessRole\":\"owner\",\"primary\":true},{\"id\":\"shared\",\"summary\":\"c\",\"accessRole\":\"writer\",\"selected\":true},{\"id\":\"unshown\",\"summary\":\"d\",\"accessRole\":\"owner\"}]}";
            await google.Refresh();
            Check(google.Calendars.Count==2&&google.Calendars[0]["primary"]!.GetValue<bool>()&&google.Calendars[0]["name"]!.ToString()=="a"&&google.Calendars[1]["name"]!.ToString()=="b","event-calendars-managed-and-shown");
            var chosen=google.Calendars[1]["id"]!.ToString();await google.Refresh();
            Check(google.Calendars[1]["id"]!.ToString()==chosen&&chosen!="second","event-calendar-refresh-preserves-opaque-id");
            await google.AddEvent("fixture","2030-01-02","","",chosen,()=>{});
            Check(fake.LastPostPath.EndsWith("/calendars/second/events"),"event-add-chosen-calendar");
            var stale=false;var sent=fake.EventPosts;try{await google.AddEvent("fixture","2030-01-02","","",Guid.NewGuid().ToString("N"),()=>{});}catch(InvalidOperationException){stale=true;}
            Check(stale&&fake.EventPosts==sent,"event-add-unknown-calendar-not-sent");
            fake.CalendarList=null;
            google.SaveTokens(new JsonObject{["access_token"]="fixture",["refresh_token"]="fixture",["scope"]="https://www.googleapis.com/auth/calendar.readonly"},true);
            Check(google.Connected&&!google.CalendarWritable,"event-write-grant-cleared-when-declined");
            await GoogleRegressionTests(store);
            Check(!PathPolicy.Https("file:///fixture")&&!PathPolicy.Https("https://user:pass@example.com"),"external-link-policy");

            DdaySelfTests.Run(Check);
            UpdateTests.Run(Check);
            var queue=new RefreshQueue();
            var unblock=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var scanned=new List<(string Root,bool Forced)>();
            var currentRoot="first";
            async Task Scan(bool force) {
                scanned.Add((currentRoot,force));
                if(scanned.Count==1)await unblock.Task;
            }
            var initialScan=queue.Run(false,Scan);
            currentRoot="second";var folderChange=queue.Run(true,Scan);
            currentRoot="third";var latestChange=queue.Run(true,Scan);
            unblock.SetResult();
            await Task.WhenAll(initialScan,folderChange,latestChange);
            Check(scanned.SequenceEqual(new[]{("first",false),("third",true)}),"folder-change-runs-coalesced-forced-scan-of-latest-root");
            SettingsRegressionTests.Run(Check);
            ClaudeFailureRegressionTests();
            LocalProviderRegressionTests();
            CrossPlatformParityRegressionTests();

            Check(ReparsePolicy.Cloud(0x9000001A)&&ReparsePolicy.Cloud(0x9000F01A)&&!ReparsePolicy.Cloud(0xA000000C),"cloud-tag-vs-symlink");
            var fixtureRoot=Path.Combine(Path.GetTempPath(),"Orbit-files-fixture-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(fixtureRoot);
            try {
                var document=Path.Combine(fixtureRoot,"한글 문서.md");File.WriteAllText(document,"fixture");
                File.WriteAllText(Path.Combine(fixtureRoot,"blocked.exe"),"fixture");
                Check(PathPolicy.Within(fixtureRoot,document),"file-root-boundary");
                Check(!PathPolicy.Within(fixtureRoot+"-other",document),"file-root-prefix-rejected");
                var files=LocalProviders.Read(new Settings{Drive=fixtureRoot,Vault="",Codex="",Claude=""});
                Check(files.Files.Count==1&&files.Files[0]["name"]!.ToString()=="한글 문서.md","file-metadata-filter");
                var reloadedFiles=LocalProviders.Read(new Settings{Drive=fixtureRoot,Vault="",Codex="",Claude=""},files);
                Check(reloadedFiles.Files[0]["id"]!.ToString()==files.Files[0]["id"]!.ToString(),"file-refresh-preserves-opaque-id");
                var original=new LocalSnapshot();var opaqueId=original.DisplayId("claude:fixture");
                var next=new LocalSnapshot(original);
                Check(next.DisplayId("claude:fixture")==opaqueId&&next.DisplayId("codex:fixture")!=opaqueId,"agent-refresh-preserves-source-specific-id");
            }finally{foreach(var p in Directory.GetFiles(fixtureRoot))File.Delete(p);Directory.Delete(fixtureRoot);}
Console.WriteLine($"RESULT passed={count} failed=0");return 0;
        }catch(Exception e){Console.WriteLine($"RESULT passed={count} failed=1 test={e.Message}");return 1;}
    }
    static void ClaudeFailureRegressionTests()
    {
        var root=Path.Combine(Path.GetTempPath(),"Orbit-claude-failure-"+Guid.NewGuid().ToString("N"));
        var project=Directory.CreateDirectory(Path.Combine(root,"project")).FullName;
        try {
            var blocked=Path.Combine(project,"blocked.jsonl");
            var good=Path.Combine(project,"good.jsonl");
            File.WriteAllText(blocked,"{}");
            File.WriteAllText(good,"{\"type\":\"user\",\"message\":{\"content\":\"fixture\"}}");
            File.SetLastWriteTimeUtc(good,DateTime.UtcNow.AddMinutes(-1));
            using(var held=new FileStream(blocked,FileMode.Open,FileAccess.ReadWrite,FileShare.None)) {
                var partial=new LocalSnapshot();
                LocalProviders.Claude(root,partial);
                Check(partial.Agents.Count==1&&partial.Statuses[0]["state"]!.ToString()=="connected"&&partial.Statuses[0]["limited"]!.GetValue<bool>(),"claude-locked-session-preserves-healthy-session");
            }
            File.WriteAllText(blocked,"{\"type\":\"user\",\"message\":42}");
            var malformed=new LocalSnapshot();LocalProviders.Claude(root,malformed);
            Check(malformed.Agents.Count==1&&malformed.Statuses[0]["limited"]!.GetValue<bool>(),"claude-malformed-session-preserves-healthy-session");
            var denied=Directory.CreateDirectory(Path.Combine(root,"denied"));
            var subtree=new LocalSnapshot();
            LocalProviders.Claude(root,subtree,folder=>folder==denied.FullName?throw new UnauthorizedAccessException("fixture"):Directory.EnumerateFiles(folder,"good.jsonl"));
            Check(subtree.Agents.Count==1&&subtree.Statuses[0]["state"]!.ToString()=="connected"&&subtree.Statuses[0]["limited"]!.GetValue<bool>(),"claude-denied-project-preserves-healthy-project");
            Directory.Delete(denied.FullName);
            File.WriteAllText(blocked,"{\"type\":\"user\",\"message\":{\"content\":\"recovered\"}}");
            var recovered=new LocalSnapshot();LocalProviders.Claude(root,recovered);
            Check(recovered.Agents.Count==2&&!recovered.Statuses[0]["limited"]!.GetValue<bool>(),"claude-partial-status-clears-after-recovery");
            File.Delete(blocked);
            for(int i=0;i<24;i++)
                File.WriteAllText(Path.Combine(project,$"side-{i}.jsonl"),"{\"isSidechain\":true}");
            var eligible=new LocalSnapshot();LocalProviders.Claude(root,eligible);
            Check(eligible.Agents.Count==1 && eligible.Agents[0]["title"]!.ToString()=="fixture" &&
                !eligible.Statuses[0]["limited"]!.GetValue<bool>(),"claude-fills-visible-list-past-24-newer-sidechains");
        } finally {
            foreach(var file in Directory.GetFiles(project))File.Delete(file);
            Directory.Delete(project);Directory.Delete(root);
        }
    }
    static void LocalProviderRegressionTests()
    {
        var snapshot=new LocalSnapshot();
        snapshot.Files.Add(new(){["source"]="drive",["modified"]=10L});
        snapshot.Files.Add(new(){["source"]="obsidian",["modified"]=30L});
        snapshot.Files.Add(new(){["source"]="drive",["modified"]=20L});
        snapshot.Agents.Add(new(){["provider"]="claude",["updated"]=10L});
        snapshot.Agents.Add(new(){["provider"]="codex",["updated"]=30L});
        snapshot.Agents.Add(new(){["provider"]="claude",["updated"]=20L});
        snapshot.SortByRecency();
        Check(snapshot.Files.Select(x=>x["modified"]!.GetValue<long>()).SequenceEqual(new long[]{30,20,10}),"mixed-source-files-latest-first");
        Check(snapshot.Agents.Select(x=>x["updated"]!.GetValue<long>()).SequenceEqual(new long[]{30,20,10}),"mixed-provider-agents-latest-first");
        var root=Path.Combine(Path.GetTempPath(),"Orbit-scan-fixture-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try {
            var kept=Path.Combine(root,"kept.md");File.WriteAllText(kept,"fixture");
            foreach(var name in new[]{".trash","node_modules","build","dist","vendor","hidden"}) {
                var folder=Path.Combine(root,name);Directory.CreateDirectory(folder);
                File.WriteAllText(Path.Combine(folder,"ignored.md"),"fixture");
                if(name=="hidden")File.SetAttributes(folder,File.GetAttributes(folder)|FileAttributes.Hidden);
            }
            var regular=Path.Combine(root,"regular");Directory.CreateDirectory(regular);
            var newest=Path.Combine(regular,"newest.md");File.WriteAllText(newest,"fixture");
            File.SetLastWriteTimeUtc(kept,new DateTime(2020,1,1,0,0,0,DateTimeKind.Utc));
            File.SetLastWriteTimeUtc(newest,new DateTime(2030,1,1,0,0,0,DateTimeKind.Utc));
            Check(PathPolicy.Within(Path.GetPathRoot(kept)!,kept),"drive-root-descendant-allowed");
            Check(PathPolicy.Within(root+Path.DirectorySeparatorChar,kept),"trailing-separator-descendant-allowed");
            Check(!PathPolicy.Within(root,root)&&!PathPolicy.Within(root,Path.Combine(root,"..","outside.md"))&&!PathPolicy.Within(root,root+"-sibling/fixture.md"),"path-self-parent-and-prefix-rejected");
            var filtered=new LocalSnapshot();LocalProviders.Files(root,"drive",filtered);
            Check(filtered.Files.Count==2&&filtered.Files[0]["name"]!.ToString()=="newest.md","excluded-folders-and-hidden-entries-omitted");
            Check(filtered.Statuses[0]["limited"]!.GetValue<bool>()==false,"intentional-exclusions-are-not-partial-failures");
            var denied=Path.Combine(root,"denied");Directory.CreateDirectory(denied);
            IEnumerable<string> Entries(string folder) {
                if(folder==denied)throw new UnauthorizedAccessException("fixture");
                return Directory.EnumerateFileSystemEntries(folder);
            }
            var partial=new LocalSnapshot();LocalProviders.Files(root,"drive",partial,Entries);
            Check(partial.Files.Count==2&&partial.Statuses[0]["state"]!.ToString()=="connected"&&partial.Statuses[0]["limited"]!.GetValue<bool>(),"denied-child-preserves-sibling-results-with-partial-status");
            IEnumerable<string> LateFailure(string folder) {
                yield return kept;
                throw new IOException("fixture");
            }
            var rootFailure=new LocalSnapshot();LocalProviders.Files(root,"drive",rootFailure,LateFailure);
            Check(rootFailure.Files.Count==1&&rootFailure.Statuses[0]["state"]!.ToString()=="error"&&rootFailure.Statuses[0]["limited"]!.GetValue<bool>(),"lazy-root-failure-keeps-collected-file-and-reports-error");
            for(int i=0;i<35;i++)File.WriteAllText(Path.Combine(regular,$"fixture-{i}.md"),"fixture");
            var capped=new LocalSnapshot();LocalProviders.Files(root,"drive",capped);
            Check(capped.Files.Count==30,"per-source-thirty-file-cap-preserved");
        }finally{Directory.Delete(root,true);}
    }
    static void CrossPlatformParityRegressionTests()
    {
        var root=Path.Combine(Path.GetTempPath(),"Orbit-parity-fixture-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try {
            var types=Path.Combine(root,"types");Directory.CreateDirectory(types);
            foreach(var name in new[]{"doc.gdoc","sheet.gsheet","slides.gslides","page.html","image.png","photo.jpg"})File.WriteAllText(Path.Combine(types,name),"fixture");
            var typed=new LocalSnapshot();LocalProviders.Files(types,"drive",typed);
            var names=typed.Files.Select(f=>f["name"]!.ToString()).OrderBy(n=>n,StringComparer.Ordinal).ToArray();
            Check(names.SequenceEqual(new[]{"doc.gdoc","page.html","sheet.gsheet","slides.gslides"}),"file-extensions-match-macos-and-design");

            var drive=Path.Combine(root,"drive");var vault=Path.Combine(drive,"vault");Directory.CreateDirectory(vault);
            File.WriteAllText(Path.Combine(drive,"drive.md"),"fixture");File.WriteAllText(Path.Combine(vault,"note.md"),"fixture");
            var scoped=new LocalSnapshot();LocalProviders.Files(drive,"drive",scoped,null,vault+Path.DirectorySeparatorChar);
            Check(scoped.Files.Count==1&&scoped.Files[0]["name"]!.ToString()=="drive.md"&&!scoped.Statuses[0]["limited"]!.GetValue<bool>(),"drive-scan-skips-vault-inside-drive");
            var both=LocalProviders.Read(new Settings{Drive=drive,Vault=vault,Codex="",Claude=""});
            Check(both.Files.Count==2&&both.Files.Count(f=>f["source"]!.ToString()=="obsidian")==1,"vault-files-listed-once-as-obsidian");

            var claude=Path.Combine(root,"claude");
            for(int i=0;i<LocalProviders.ClaudeProjectLimit;i++)Directory.CreateDirectory(Path.Combine(claude,$"a{i:000}")).LastWriteTimeUtc=new DateTime(2001,1,1,0,0,0,DateTimeKind.Utc);
            var recent=Directory.CreateDirectory(Path.Combine(claude,"zzz-recent"));
            File.WriteAllText(Path.Combine(recent.FullName,"12345678-1234-1234-1234-123456789abd.jsonl"),"{\"type\":\"user\",\"cwd\":\"/tmp/Recent\",\"message\":{\"content\":\"recent fixture\"}}\n");
            recent.LastWriteTimeUtc=DateTime.UtcNow;
            var sessions=new LocalSnapshot();LocalProviders.Claude(claude,sessions);
            Check(sessions.Agents.Any(a=>a["title"]!.ToString()=="recent fixture")&&sessions.Statuses[0]["limited"]!.GetValue<bool>(),"claude-project-cap-keeps-newest-folder-and-reports-partial");
        }finally{Directory.Delete(root,true);}
    }
    static JsonObject CalendarEvent(string title="fixture")=>new()
    {
        ["id"]="event",["summary"]=title,["htmlLink"]="https://example.com/event",
        ["start"]=new JsonObject{["dateTime"]="2030-01-02T09:00:00Z"},
        ["end"]=new JsonObject{["dateTime"]="2030-01-02T10:00:00Z"}
    };
    static string CalendarRows(params JsonObject[] events)=>new JsonObject{["items"]=new JsonArray(events.Select(e=>(JsonNode)e.DeepClone()).ToArray())}.ToJsonString();
    static async Task GoogleRegressionTests(MemorySecrets store)
    {
        var denied=new FakeHttp{RejectPatch=true};using var deniedClient=new Google(store,denied);
        await deniedClient.Refresh();var id=deniedClient.Tasks[0]["id"]!.ToString();
        bool rejected=false;try{await deniedClient.Complete(id,true,()=>{});}catch(InvalidOperationException){rejected=true;}
        Check(rejected&&!deniedClient.Tasks[0]["completed"]!.GetValue<bool>()&&deniedClient.Tasks[0]["mutationState"]!.ToString()=="idle","rejected-complete-reports-failure-and-server-state");
        denied.Status="completed";await deniedClient.Refresh();
        rejected=false;try{await deniedClient.Complete(id,false,()=>{});}catch(InvalidOperationException){rejected=true;}
        Check(rejected&&deniedClient.Tasks[0]["completed"]!.GetValue<bool>()&&deniedClient.Tasks[0]["mutationState"]!.ToString()=="idle","rejected-reopen-reports-failure-and-server-state");
        denied.RejectPatch=false;await deniedClient.Complete(id,false,()=>{});
        Check(!deniedClient.Tasks[0]["completed"]!.GetValue<bool>(),"retry-after-confirmed-write-failure");
        denied.LosePatchWithoutWrite=true;
        rejected=false;try{await deniedClient.Complete(id,true,()=>{});}catch(InvalidOperationException){rejected=true;}
        Check(rejected&&!deniedClient.Tasks[0]["completed"]!.GetValue<bool>()&&deniedClient.Tasks[0]["mutationState"]!.ToString()=="idle","lost-request-with-unchanged-server-is-not-success");

        var partial=new FakeHttp{IncludeCalendar=true,CalendarEvents=CalendarRows(CalendarEvent("before"))};
        using var partialClient=new Google(store,partial);await partialClient.Refresh();
        var oldTaskUpdated=partialClient.TasksUpdated;var oldTaskId=partialClient.Tasks[0]["id"]!.ToString();
        partial.FailTasks=true;partial.CalendarEvents=CalendarRows(CalendarEvent("after"));
        var published=new List<bool>();await partialClient.Refresh(()=>published.Add(partialClient.Events[0]["title"]!.ToString()=="after"&&partialClient.EventMap.ContainsKey(partialClient.Events[0]["id"]!.ToString())));
        Check(published.Count==2&&published.All(fresh=>fresh),"partial-refresh-publishes-matching-event-and-link-state");
        Check(partialClient.Events[0]["title"]!.ToString()=="after"&&partialClient.CalendarError==null&&partialClient.TasksError!=null,"tasks-failure-does-not-block-calendar");
        Check(partialClient.CalendarUpdated>0&&partialClient.TasksUpdated==oldTaskUpdated&&partialClient.Tasks[0]["id"]!.ToString()==oldTaskId,"tasks-failure-keeps-last-data-and-success-time");
        Check(partialClient.EventMap.ContainsKey(partialClient.Events[0]["id"]!.ToString()),"calendar-link-map-updates-on-partial-success");
        var oldEventId=partialClient.Events[0]["id"]!.ToString();var oldCalendarUpdated=partialClient.CalendarUpdated;
        partial.FailTasks=false;partial.FailCalendar=true;partial.Status="completed";await partialClient.Refresh();
        Check(partialClient.Tasks[0]["completed"]!.GetValue<bool>()&&partialClient.TasksError==null&&partialClient.CalendarError!=null,"calendar-failure-does-not-block-tasks");
        Check(partialClient.CalendarUpdated==oldCalendarUpdated&&partialClient.Events[0]["id"]!.ToString()==oldEventId&&partialClient.EventMap.ContainsKey(oldEventId),"calendar-failure-keeps-last-data-links-and-success-time");
        await partialClient.Complete(oldTaskId,false,()=>{});
        Check(!partialClient.Tasks[0]["completed"]!.GetValue<bool>(),"task-id-map-remains-usable-during-calendar-failure");
        partial.FailCalendar=false;await partialClient.Refresh();
        Check(partialClient.CalendarError==null&&partialClient.TasksError==null,"source-errors-clear-after-recovery");
        var firstTasksFail=new FakeHttp{IncludeCalendar=true,FailTasks=true,CalendarEvents=CalendarRows(CalendarEvent())};
        using var firstTasksClient=new Google(store,firstTasksFail);await firstTasksClient.Refresh();
        Check(firstTasksClient.Events.Count==1&&firstTasksClient.Tasks.Count==0&&firstTasksClient.CalendarUpdated>0&&firstTasksClient.TasksUpdated==0,"first-refresh-tasks-failure-keeps-calendar");
        var firstCalendarFail=new FakeHttp{FailCalendar=true};using var firstCalendarClient=new Google(store,firstCalendarFail);await firstCalendarClient.Refresh();
        Check(firstCalendarFail.TaskReads==1&&firstCalendarClient.Tasks.Count==1&&firstCalendarClient.CalendarUpdated==0&&firstCalendarClient.TasksUpdated>0,"first-refresh-calendar-failure-still-reads-tasks");

        var culture=CultureInfo.CurrentCulture;
        var expectedDay=new DateTimeOffset(new DateTime(2030,1,2,0,0,0,DateTimeKind.Local)).ToUnixTimeSeconds();
        var expectedTime=new DateTimeOffset(2030,1,2,0,0,0,TimeSpan.Zero).ToUnixTimeSeconds();
        try {
            foreach(var name in new[]{"ko-KR","th-TH","ar-SA"}) {
                CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo(name);
                Check(Google.TryStamp(JsonValue.Create("2030-01-02"),true,out var day)&&day==expectedDay,"all-day-date-culture-independent-"+name);
                Check(Google.TryStamp(JsonValue.Create("2030-01-02T09:00:00+09:00"),false,out var stamp)&&stamp==expectedTime,"event-offset-culture-independent-"+name);
            }
        }finally{CultureInfo.CurrentCulture=culture;}
        Check(!Google.TryStamp(JsonValue.Create("2030-02-30"),true,out _)&&!Google.TryStamp(JsonValue.Create("not-a-date"),false,out _),"invalid-calendar-dates-rejected");
        var invalid=CalendarEvent();invalid["start"]=new JsonObject{["date"]="2030-02-30"};invalid["end"]=new JsonObject{["date"]="2030-03-01"};
        partial.CalendarEvents=CalendarRows(invalid,CalendarEvent());await partialClient.Refresh();
        Check(partialClient.Events.Count==1&&partialClient.CalendarError==null,"invalid-event-date-does-not-render-epoch");

        foreach(var (url,allowed) in new[]{("https://example.com/video",true),("http://example.com/video",false),("javascript:bad",false),("https://user:pass@example.com/video",false)}) {
            var e=CalendarEvent();e["conferenceData"]=new JsonObject{["entryPoints"]=new JsonArray(new JsonObject{["entryPointType"]="phone",["uri"]="tel:+10000000000"},new JsonObject{["entryPointType"]="video",["uri"]=url})};
            partial.CalendarEvents=CalendarRows(e);await partialClient.Refresh();var current=partialClient.Events[0];
            Check(current["hasMeeting"]!.GetValue<bool>()==allowed&&partialClient.EventMap[current["id"]!.ToString()].Meeting==(allowed?url:""),"conference-entry-point-https-policy");
        }
        var preferred=CalendarEvent();preferred["hangoutLink"]="https://example.com/primary";
        preferred["conferenceData"]=new JsonObject{["entryPoints"]=new JsonArray(new JsonObject{["entryPointType"]="video",["uri"]="https://example.com/fallback"})};
        partial.CalendarEvents=CalendarRows(preferred);await partialClient.Refresh();
        Check(partialClient.EventMap[partialClient.Events[0]["id"]!.ToString()].Meeting=="https://example.com/primary","hangout-link-remains-preferred");
        partial.CalendarEvents=CalendarRows(CalendarEvent());await partialClient.Refresh();
        Check(!partialClient.Events[0]["hasMeeting"]!.GetValue<bool>(),"event-without-meeting-remains-calendar-only");

        var ordering=new FakeHttp{TaskRows="{\"items\":[{\"id\":\"none\",\"title\":\"none\",\"status\":\"needsAction\"},{\"id\":\"done\",\"title\":\"done\",\"status\":\"completed\",\"due\":\"2020-01-01T00:00:00.000Z\"},{\"id\":\"late\",\"title\":\"late\",\"status\":\"needsAction\",\"due\":\"2030-01-01T00:00:00.000Z\"},{\"id\":\"overdue\",\"title\":\"overdue\",\"status\":\"needsAction\",\"due\":\"2020-01-01T00:00:00.000Z\"}]}"};
        using var orderingClient=new Google(store,ordering);await orderingClient.Refresh();
        Check(orderingClient.Tasks.Select(t=>t["title"]!.ToString()).SequenceEqual(new[]{"overdue","late","none","done"}),"tasks-open-first-then-due-date");

        var expiredStore=new MemorySecrets();new SecretSession(expiredStore).Replace(new(){{"clientId","fixture"},{"clientSecret","fixture"},{"refresh","fixture"},{"access","fixture"},{"expiry","0"}});
        var revoked=new FakeHttp{TokenError="invalid_grant"};using var revokedClient=new Google(expiredStore,revoked);
        await revokedClient.Refresh();
        Check(revokedClient.CalendarError==Google.ReauthError&&revokedClient.TasksError==Google.ReauthError&&revoked.TokenRequests==1,"invalid-grant-asks-to-reconnect");
        await revokedClient.Refresh();
        Check(revoked.TokenRequests==1&&revokedClient.Connected&&!(revokedClient.Error??"").Contains("fixture-detail"),"invalid-grant-stops-repeated-refresh");
        var misconfigured=new FakeHttp{TokenError="invalid_client"};using var misconfiguredClient=new Google(expiredStore,misconfigured);
        await misconfiguredClient.Refresh();await misconfiguredClient.Refresh();
        Check(misconfigured.TokenRequests>=2&&misconfiguredClient.CalendarError!=Google.ReauthError,"other-token-errors-keep-retrying");
    }
    public static int CredentialProbe()
    {
        var store=new Credentials();var key="compat-"+Guid.NewGuid().ToString("N");
        try {store.Write(key,new string('a',2560));bool ok=store.Read(key)?.Length==2560;Console.WriteLine(ok?"PASS credential-native-roundtrip":"FAIL credential-native-roundtrip");return ok?0:1;}
        finally{store.Delete(key);}
    }
}

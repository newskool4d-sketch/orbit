using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
namespace Orbit;
internal sealed class Google : IDisposable
{
    readonly SecretSession secrets;
    readonly HttpClient http;
    readonly SemaphoreSlim gate=new(1);
    CancellationTokenSource? auth;
    readonly Dictionary<string,(string List,string Task)> ids=new();
    readonly Dictionary<(string Calendar,string Event),string> eventIds=new();
    readonly Dictionary<string,string> calendarIds=new();
    internal readonly Dictionary<string,(string Link,string Meeting)> EventMap=new();
    public List<JsonObject> Events {get;private set;}=[];
    public List<JsonObject> Calendars {get;private set;}=[];
    public List<JsonObject> Tasks {get;private set;}=[];
    public string? CalendarError {get;private set;}
    public string? TasksError {get;private set;}
    public double CalendarUpdated {get;private set;}
    public double TasksUpdated {get;private set;}
    public string? Error=>CalendarError??TasksError;
    const string SyncError="Google 동기화 실패 · 마지막 데이터 유지. 연결 상태를 확인하세요.";
    internal const string ReauthError="Google 로그인이 만료되었습니다. 설정에서 다시 연결하세요.";
    bool reauthRequired;
    public bool Authorizing=>auth!=null;
    public bool Configured=>secrets.Get("clientId")!=null;
    public bool Connected=>secrets.Get("refresh")!=null;
    // Event creation is an optional grant: sign-ins made before it existed, or that declined it, stay read-only.
    internal const string CalendarWriteScope="https://www.googleapis.com/auth/calendar.events.owned";
    public bool CalendarWritable=>Connected&&secrets.Get("calendarWrite")!=null;
    public Google(ISecrets? store=null,HttpMessageHandler? handler=null) {
        secrets=new(store??new Credentials());
        http=new(handler??new HttpClientHandler{AllowAutoRedirect=false}){Timeout=TimeSpan.FromSeconds(20)};
    }
    static string S(JsonNode? n)=>n is JsonValue v&&v.TryGetValue<string>(out var s)?s:"";
    void Clear(){Events=[];Tasks=[];Calendars=[];ids.Clear();eventIds.Clear();calendarIds.Clear();EventMap.Clear();CalendarUpdated=TasksUpdated=0;CalendarError=TasksError=null;reauthRequired=false;}
    public async Task Import(string path) {
        if(new FileInfo(path).Length>65536)throw new InvalidOperationException("OAuth JSON 파일 크기를 확인하세요.");
        var c=JsonNode.Parse(await File.ReadAllTextAsync(path))?["installed"];
        var id=S(c?["client_id"]);var secret=S(c?["client_secret"]);
        if(!id.EndsWith(".apps.googleusercontent.com",StringComparison.Ordinal)||string.IsNullOrWhiteSpace(secret))throw new InvalidOperationException("Desktop app OAuth JSON이 필요합니다.");
        await gate.WaitAsync();try{secrets.Replace(new(){{"clientId",id},{"clientSecret",secret}});Clear();}finally{gate.Release();}
    }
    public void Cancel()=>auth?.Cancel();
    public async Task Disconnect() {
        Cancel();await gate.WaitAsync();
        try{var values=secrets.Values();foreach(var key in new[]{"access","refresh","expiry","calendarWrite"})values.Remove(key);secrets.Replace(values);Clear();secrets.RetryCleanup();}
        finally{gate.Release();}
    }
    public async Task Connect(Action changed) {
        if(Authorizing)throw new InvalidOperationException("이미 로그인 중입니다.");
        await gate.WaitAsync();
        try {
            if(!Configured)throw new InvalidOperationException("OAuth JSON을 먼저 가져오세요.");
            auth=new(TimeSpan.FromSeconds(180));changed();var ct=auth.Token;
            var verifier=OAuthPolicy.Base64Url(RandomNumberGenerator.GetBytes(32));var state=OAuthPolicy.Base64Url(RandomNumberGenerator.GetBytes(32));
            var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();
            try {
                var port=((IPEndPoint)listener.LocalEndpoint).Port;var redirect=$"http://127.0.0.1:{port}/callback";
                var q=new Dictionary<string,string>{{"client_id",secrets.Get("clientId")!},{"redirect_uri",redirect},{"response_type","code"},{"scope","https://www.googleapis.com/auth/calendar.readonly https://www.googleapis.com/auth/tasks "+CalendarWriteScope},{"access_type","offline"},{"prompt","consent"},{"state",state},{"code_challenge",OAuthPolicy.Challenge(verifier)},{"code_challenge_method","S256"}};
                Open("https://accounts.google.com/o/oauth2/v2/auth?"+string.Join("&",q.Select(p=>Uri.EscapeDataString(p.Key)+"="+Uri.EscapeDataString(p.Value))));
                string? code=null;
                while(code==null) {
                    using var client=await listener.AcceptTcpClientAsync(ct);using var stream=client.GetStream();
                    using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);deadline.CancelAfter(TimeSpan.FromSeconds(5));
                    try {
                        var bytes=new List<byte>();var buffer=new byte[1024];bool ended=false;
                        while(bytes.Count<16384) {int n=await stream.ReadAsync(buffer,deadline.Token);if(n==0)break;bytes.AddRange(buffer.AsSpan(0,n).ToArray());if(Encoding.ASCII.GetString(bytes.ToArray()).Contains("\r\n\r\n")){ended=true;break;}}
                        var lines=Encoding.ASCII.GetString(bytes.ToArray()).Split("\r\n");var first=lines[0].Split(' ');
                        var hosts=lines.Where(l=>l.StartsWith("Host:",StringComparison.OrdinalIgnoreCase)).ToArray();
                        if(!ended||bytes.Count>16384||first.Length!=3||first[0]!="GET"||!first[1].StartsWith("/callback?",StringComparison.Ordinal)||hosts.Length!=1||hosts[0][5..].Trim()!=$"127.0.0.1:{port}")continue;
                        var parameters=OAuthPolicy.Parameters(first[1]["/callback".Length..]);
                        if(!parameters.TryGetValue("state",out var actual)||actual!=state)continue;
                        if(parameters.ContainsKey("error"))throw new InvalidOperationException("Google 로그인이 취소되었습니다.");
                        if(!parameters.TryGetValue("code",out var found)||string.IsNullOrWhiteSpace(found))continue;
                        code=found;const string body="Orbit authentication received. Return to Orbit.";
                        await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: text/plain\r\nConnection: close\r\nContent-Length: {body.Length}\r\n\r\n{body}"),ct);
                    }catch(OperationCanceledException)when(!ct.IsCancellationRequested){continue;}catch(InvalidDataException){continue;}catch(IOException){continue;}catch(SocketException){continue;}
                }
                var tokens=await Token(new(){{"grant_type","authorization_code"},{"code",code},{"redirect_uri",redirect},{"code_verifier",verifier}},ct);
                var scope=S(tokens["scope"]).Split(' ');
                if(!scope.Contains("https://www.googleapis.com/auth/tasks")||!scope.Contains("https://www.googleapis.com/auth/calendar.readonly"))throw new InvalidOperationException("필수 Google 권한이 승인되지 않았습니다.");
                SaveTokens(tokens,true);Clear();
            }finally{listener.Stop();}
        }finally{auth?.Dispose();auth=null;gate.Release();changed();}
    }
    async Task<JsonObject> Token(Dictionary<string,string> values,CancellationToken ct=default) {
        values["client_id"]=secrets.Get("clientId")!;values["client_secret"]=secrets.Get("clientSecret")!;
        using var response=await http.PostAsync("https://oauth2.googleapis.com/token",new FormUrlEncodedContent(values),ct);
        if(!response.IsSuccessStatusCode) {
            // Only the invalid_grant code is read from the body; the body itself is never surfaced.
            if(response.StatusCode==HttpStatusCode.BadRequest) {
                string? error=null;
                try{error=S((JsonNode.Parse(await response.Content.ReadAsStringAsync(ct)) as JsonObject)?["error"]);}catch{}
                if(error=="invalid_grant")throw new GoogleReauthRequiredException();
            }
            throw new InvalidOperationException("Google 인증을 갱신하지 못했습니다. 다시 연결하세요.");
        }
        return JsonNode.Parse(await response.Content.ReadAsStringAsync(ct)) as JsonObject??throw new InvalidDataException();
    }
    internal void SaveTokens(JsonObject tokens,bool fresh) {
        var values=secrets.Values();var refresh=S(tokens["refresh_token"]);var access=S(tokens["access_token"]);
        if(access.Length==0||fresh&&refresh.Length==0)throw new InvalidOperationException("Google 토큰 응답이 불완전합니다.");
        values["access"]=access;if(refresh.Length>0)values["refresh"]=refresh;
        if(fresh){if(S(tokens["scope"]).Split(' ').Contains(CalendarWriteScope))values["calendarWrite"]="1";else values.Remove("calendarWrite");}
        values["expiry"]=(DateTimeOffset.UtcNow.ToUnixTimeSeconds()+(tokens["expires_in"]?.GetValue<int>()??3600)).ToString(System.Globalization.CultureInfo.InvariantCulture);
        secrets.Replace(values);
    }
    async Task<JsonObject> Api(string path,HttpMethod? method=null,JsonObject? body=null) {
        if(!long.TryParse(secrets.Get("expiry"),out var expiry)||expiry<DateTimeOffset.UtcNow.ToUnixTimeSeconds()+60) {
            // A revoked or expired refresh token cannot succeed until the user signs in again.
            if(reauthRequired)throw new GoogleReauthRequiredException();
            try{SaveTokens(await Token(new(){{"grant_type","refresh_token"},{"refresh_token",secrets.Get("refresh")??throw new InvalidOperationException("Google 연결이 필요합니다.")}}),false);}
            catch(GoogleReauthRequiredException){reauthRequired=true;throw;}
        }
        using var request=new HttpRequestMessage(method??HttpMethod.Get,"https://www.googleapis.com/"+path);
        request.Headers.Authorization=new("Bearer",secrets.Get("access"));
        if(body!=null)request.Content=new StringContent(body.ToJsonString(),Encoding.UTF8,"application/json");
        using var response=await http.SendAsync(request);
        if(!response.IsSuccessStatusCode)throw new InvalidOperationException($"Google 요청 실패 ({(int)response.StatusCode}).");
        return JsonNode.Parse(await response.Content.ReadAsStringAsync()) as JsonObject??new();
    }
    async Task<List<JsonObject>> Pages(string path) {
        var items=new List<JsonObject>();var seen=new HashSet<string>();string? token=null;
        for(int page=0;page<100;page++) {
            var data=await Api(path+(path.Contains('?')?"&":"?")+"maxResults=100"+(token==null?"":"&pageToken="+Uri.EscapeDataString(token)));
            if(data["items"] is JsonArray array)items.AddRange(array.OfType<JsonObject>());
            token=S(data["nextPageToken"]);if(token.Length==0)return items;if(!seen.Add(token))throw new InvalidOperationException("Google 페이지 반복 오류");
        }
        throw new InvalidOperationException("Google 조회 범위 초과");
    }
    internal static bool TryStamp(JsonNode? value,bool allDay,out double stamp)
    {
        stamp=0;
        var text=S(value);
        if(allDay) {
            if(!DateOnly.TryParseExact(text,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var day)
                || day.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture)!=text)return false;
            var midnight=day.ToDateTime(TimeOnly.MinValue);
            try {stamp=new DateTimeOffset(midnight,TimeZoneInfo.Local.GetUtcOffset(midnight)).ToUnixTimeSeconds();return true;}
            catch(ArgumentException){return false;}
        }
        if(!DateTimeOffset.TryParse(text,CultureInfo.InvariantCulture,DateTimeStyles.None,out var date))return false;
        stamp=date.ToUnixTimeSeconds();return true;
    }
    public async Task Refresh(Action? changed=null) {
        if(Authorizing)return;
        await gate.WaitAsync();
        try {
            secrets.RetryCleanup();
            if(!Connected){Clear();return;}
            try {await RefreshCalendar();CalendarUpdated=DateTimeOffset.UtcNow.ToUnixTimeSeconds();CalendarError=null;}
            catch(GoogleReauthRequiredException){CalendarError=ReauthError;}
            catch {CalendarError=SyncError;}
            finally {changed?.Invoke();}
            try {await RefreshTasks();TasksUpdated=DateTimeOffset.UtcNow.ToUnixTimeSeconds();TasksError=null;}
            catch(GoogleReauthRequiredException){TasksError=ReauthError;}
            catch {TasksError=SyncError;}
            finally {changed?.Invoke();}
        }catch(CredentialCleanupException error){CalendarError=TasksError=error.Message;}
        catch{CalendarError=TasksError=SyncError;}finally{gate.Release();}
    }
    async Task RefreshCalendar()
    {
        var events=new List<JsonObject>();var links=new Dictionary<string,(string,string)>();var nextEventIds=new Dictionary<(string,string),string>();
        var listed=await Pages("calendar/v3/users/me/calendarList");
        // Event targets: calendars this account manages that Google Calendar shows, plus the primary one. Google does not
        // document how the events.owned grant maps to accessRole, so a refused calendar surfaces as a failed add.
        var targets=new List<JsonObject>();var nextCalendarIds=new Dictionary<string,string>();
        foreach(var entry in listed.Where(c=>S(c["accessRole"])=="owner"&&(c["selected"]?.GetValue<bool>()==true||c["primary"]?.GetValue<bool>()==true))) {
            var real=S(entry["id"]);var id=calendarIds.FirstOrDefault(p=>p.Value==real).Key??Guid.NewGuid().ToString("N");nextCalendarIds[id]=real;
            targets.Add(new(){["id"]=id,["name"]=S(entry["summary"]),["primary"]=entry["primary"]?.GetValue<bool>()==true});
        }
        foreach(var calendar in listed.Where(c=>c["selected"]?.GetValue<bool>()==true)) {
            var start=Uri.EscapeDataString(new DateTimeOffset(DateTime.Today).ToString("o"));var end=Uri.EscapeDataString(new DateTimeOffset(DateTime.Today.AddDays(7)).ToString("o"));
            foreach(var e in await Pages($"calendar/v3/calendars/{Uri.EscapeDataString(S(calendar["id"]))}/events?singleEvents=true&orderBy=startTime&timeMin={start}&timeMax={end}")) {
                if(S(e["status"])=="cancelled")continue;
                if(e["attendees"] is JsonArray attendees&&attendees.OfType<JsonObject>().Any(a=>a["self"]?.GetValue<bool>()==true&&S(a["responseStatus"])=="declined"))continue;
                var allDay=e["start"]?["date"]!=null;
                if(!TryStamp(e["start"]?[allDay?"date":"dateTime"],allDay,out var eventStart)
                    || !TryStamp(e["end"]?[allDay?"date":"dateTime"],allDay,out var eventEnd))continue;
                var eventKey=(S(calendar["id"]),S(e["id"]));var id=eventIds.TryGetValue(eventKey,out var oldId)?oldId:Guid.NewGuid().ToString("N");nextEventIds[eventKey]=id;var meeting=S(e["hangoutLink"]);
                if(meeting.Length==0&&e["conferenceData"]?["entryPoints"] is JsonArray entryPoints)
                    meeting=S(entryPoints.OfType<JsonObject>().FirstOrDefault(p=>S(p["entryPointType"])=="video")?["uri"]);
                if(!PathPolicy.Https(meeting))meeting="";
                links[id]=(S(e["htmlLink"]),meeting);
                events.Add(new(){["id"]=id,["title"]=S(e["summary"]),["calendar"]=S(calendar["summary"]),["start"]=eventStart,["end"]=eventEnd,["allDay"]=allDay,["hasMeeting"]=meeting.Length>0});
            }
        }
        Events=events.OrderBy(e=>e["start"]!.GetValue<double>()).ToList();
        eventIds.Clear();foreach(var (key,id) in nextEventIds)eventIds[key]=id;
        Calendars=targets.OrderByDescending(c=>c["primary"]!.GetValue<bool>()).ThenBy(c=>S(c["name"]),StringComparer.Ordinal).ToList();
        calendarIds.Clear();foreach(var (id,real) in nextCalendarIds)calendarIds[id]=real;
        EventMap.Clear();foreach(var (id,link) in links)EventMap[id]=link;
    }
    async Task RefreshTasks()
    {
        var tasks=new List<JsonObject>();var map=new Dictionary<string,(string,string)>();
        foreach(var list in await Pages("tasks/v1/users/@me/lists"))
        foreach(var task in await Pages($"tasks/v1/lists/{Uri.EscapeDataString(S(list["id"]))}/tasks?showCompleted=true&showHidden=true")) {
            if(task["deleted"]?.GetValue<bool>()==true)continue;
            var key=(S(list["id"]),S(task["id"]));var id=ids.FirstOrDefault(p=>p.Value==key).Key??Guid.NewGuid().ToString("N");map[id]=key;var due=S(task["due"]);
            tasks.Add(new(){["id"]=id,["title"]=S(task["title"]),["list"]=S(list["title"]),["due"]=due.Length>=10?due[..10]:"",["completed"]=S(task["status"])=="completed",["mutationState"]="idle"});
        }
        // Same order as macOS: open tasks first, then by due date with undated tasks last.
        Tasks=tasks.OrderBy(t=>t["completed"]!.GetValue<bool>()).ThenBy(t=>{var due=S(t["due"]);return due.Length>0?due:"9999";},StringComparer.Ordinal).ToList();
        ids.Clear();foreach(var (id,key) in map)ids[id]=key;
    }
    public async Task Complete(string id,bool completed,Action changed) {
        if(Authorizing)throw new InvalidOperationException("로그인 중에는 변경할 수 없습니다.");
        await gate.WaitAsync();
        try {
            if(reauthRequired)throw new GoogleReauthRequiredException();
            if(!ids.TryGetValue(id,out var key))throw new InvalidOperationException("목록을 새로고침하세요.");
            var task=Tasks.First(t=>S(t["id"])==id);if(S(task["mutationState"]) is "pending" or "unknown")throw new InvalidOperationException("서버 반영 여부를 먼저 확인하세요.");
            task["mutationState"]="pending";changed();var path=$"tasks/v1/lists/{Uri.EscapeDataString(key.List)}/tasks/{Uri.EscapeDataString(key.Task)}";
            try {
                JsonObject result;
                try{result=await Api(path,HttpMethod.Patch,completed?new(){["status"]="completed"}:new(){["status"]="needsAction",["completed"]=null});}
                catch(GoogleReauthRequiredException){throw;}
                catch{result=await Api(path);}
                if(S(result["status"]) is not ("completed" or "needsAction"))throw new InvalidDataException();
                task["completed"]=S(result["status"])=="completed";task["mutationState"]="idle";
            }catch(GoogleReauthRequiredException){task["mutationState"]="idle";throw;}
            catch{task["mutationState"]="unknown";throw new InvalidOperationException("반영 여부 확인 중입니다. 새로고침하세요.");}finally{changed();}
            if(task["completed"]!.GetValue<bool>()!=completed)throw new InvalidOperationException("Google Tasks에 변경을 저장하지 못했습니다. 연결 상태를 확인하고 다시 시도하세요.");
        }finally{gate.Release();}
    }
    // Adds to the account's default list. A lost response may still have created the task, so a
    // failure re-reads the list instead of retrying, which could duplicate it.
    public async Task Add(string title,string due,Action changed) {
        if(Authorizing)throw new InvalidOperationException("로그인 중에는 변경할 수 없습니다.");
        await gate.WaitAsync();
        try {
            if(reauthRequired)throw new GoogleReauthRequiredException();
            if(!Connected)throw new InvalidOperationException("Google 연결이 필요합니다.");
            var body=new JsonObject{["title"]=title.Trim()};
            if(due.Length>0)body["due"]=due+"T00:00:00.000Z";
            var saved=false;
            try{saved=S((await Api("tasks/v1/lists/@default/tasks",HttpMethod.Post,body))["id"]).Length>0;}
            catch(GoogleReauthRequiredException){throw;}
            catch{}
            try{await RefreshTasks();TasksUpdated=DateTimeOffset.UtcNow.ToUnixTimeSeconds();TasksError=null;}
            catch(GoogleReauthRequiredException){TasksError=ReauthError;}
            catch{TasksError=SyncError;}
            finally{changed();}
            if(!saved)throw new InvalidOperationException("할 일 추가를 확인하지 못했습니다. 목록에 없으면 다시 시도하세요.");
        }finally{gate.Release();}
    }
    internal static (JsonObject Start,JsonObject End) EventTimes(string date,string start,string end) {
        var day=DateOnly.ParseExact(date,"yyyy-MM-dd",CultureInfo.InvariantCulture);
        // An all-day event ends on the following date because Google treats the end as exclusive.
        if(start.Length==0)return (new JsonObject{["date"]=date},new JsonObject{["date"]=day.AddDays(1).ToString("yyyy-MM-dd",CultureInfo.InvariantCulture)});
        static JsonObject At(DateTime local)=>new JsonObject{["dateTime"]=new DateTimeOffset(local,TimeZoneInfo.Local.GetUtcOffset(local)).ToString("yyyy-MM-dd'T'HH:mm:sszzz",CultureInfo.InvariantCulture)};
        var begin=day.ToDateTime(TimeOnly.ParseExact(start,"HH:mm",CultureInfo.InvariantCulture));
        return (At(begin),At(end.Length==0?begin.AddHours(1):day.ToDateTime(TimeOnly.ParseExact(end,"HH:mm",CultureInfo.InvariantCulture))));
    }
    // Adds to the chosen calendar (primary when none is given) under a client-chosen id, so a lost response is settled by
    // reading that id back instead of posting again, which could duplicate the event.
    public async Task AddEvent(string title,string date,string start,string end,string calendar,Action changed) {
        if(Authorizing)throw new InvalidOperationException("로그인 중에는 변경할 수 없습니다.");
        await gate.WaitAsync();
        try {
            if(reauthRequired)throw new GoogleReauthRequiredException();
            if(!CalendarWritable)throw new InvalidOperationException("일정을 추가하려면 Google을 다시 연결하세요.");
            var id=Guid.NewGuid().ToString("N");var times=EventTimes(date,start,end);
            var body=new JsonObject{["id"]=id,["summary"]=title.Trim(),["start"]=times.Start,["end"]=times.End};
            var target=calendar.Length==0?"primary":calendarIds.GetValueOrDefault(calendar)??throw new InvalidOperationException("캘린더 목록을 새로고침하세요.");
            var path="calendar/v3/calendars/"+Uri.EscapeDataString(target)+"/events";var saved=false;
            try{saved=S((await Api(path,HttpMethod.Post,body))["id"]).Length>0;}
            catch(GoogleReauthRequiredException){throw;}
            catch{try{saved=S((await Api(path+"/"+id))["id"])==id;}catch(GoogleReauthRequiredException){throw;}catch{}}
            try{await RefreshCalendar();CalendarUpdated=DateTimeOffset.UtcNow.ToUnixTimeSeconds();CalendarError=null;}
            catch(GoogleReauthRequiredException){CalendarError=ReauthError;}
            catch{CalendarError=SyncError;}
            finally{changed();}
            if(!saved)throw new InvalidOperationException("일정 추가를 확인하지 못했습니다. 캘린더에 없으면 다시 시도하세요.");
        }finally{gate.Release();}
    }
    public static void Open(string url) {
        if(!PathPolicy.Https(url))throw new InvalidOperationException("허용되지 않은 링크입니다.");
        Process.Start(new ProcessStartInfo(url){UseShellExecute=true});
    }
    public void Dispose(){Cancel();http.Dispose();}
}
/// The token endpoint rejected the stored refresh token; the request was never sent.
internal sealed class GoogleReauthRequiredException : InvalidOperationException
{
    public GoogleReauthRequiredException() : base(Google.ReauthError) {}
}

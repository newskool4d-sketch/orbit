using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace Orbit;

internal static class BridgePolicy
{
    public const string Document = "https://orbit.invalid/index.html";
    private static readonly Dictionary<string, string[]> Fields = new()
    {
        ["ready"]=[], ["refresh"]=[], ["close"]=[], ["quit"]=[],
        ["checkUpdate"]=[], ["restartUpdate"]=[], ["autoUpdate"]=["value"],
        ["theme"]=["value"], ["textSize"]=["value"], ["pin"]=["value"], ["openFile"]=["id"],
        ["openAgent"]=["id","mode"], ["openEvent"]=["id","meeting"],
        ["completeTask"]=["id","value"], ["addTask"]=["title","due"], ["addEvent"]=["title","date","start","end","calendar"], ["openCalendar"]=[], ["openTasks"]=[],
        ["addDday"]=["title","targetDate","pinned"],
        ["updateDday"]=["id","title","targetDate","pinned"],
        ["archiveDday"]=["id","value"], ["deleteDday"]=["id"],
        ["chooseDrive"]=[], ["chooseVault"]=[], ["chooseCodex"]=[], ["chooseClaude"]=[],
        ["importGoogle"]=[], ["connectGoogle"]=[], ["cancelGoogle"]=[],
        ["disconnectGoogle"]=[], ["googleHelp"]=[]
    };
    public static bool Trusted(string sender, string current) => sender == Document && current == Document;
    public static bool Validate(string json, out JsonElement message)
    {
        message = default;
        if (Encoding.UTF8.GetByteCount(json) > 65536) return false;
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth=8 });
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;
            var names = root.EnumerateObject().Select(p=>p.Name).ToArray();
            if (names.Distinct().Count()!=names.Length) return false;
            if (!root.TryGetProperty("action",out var a) || a.ValueKind!=JsonValueKind.String ||
                !Fields.TryGetValue(a.GetString()!,out var fields)) return false;
            if (!root.TryGetProperty("request",out var r) || r.ValueKind!=JsonValueKind.String || r.GetString()!.Length is <1 or >99) return false;
            if (names.Any(n=>n!="action" && n!="request" && !fields.Contains(n))) return false;
            foreach (var p in root.EnumerateObject())
            {
                if (p.Name=="id" && (p.Value.ValueKind!=JsonValueKind.String || !Guid.TryParseExact(p.Value.GetString(),"N",out _))) return false;
                if ((p.Name is "meeting" or "pinned" || p.Name=="value" && a.GetString() is not ("theme" or "textSize")) && p.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return false;
                if (p.Name=="mode" && (p.Value.ValueKind!=JsonValueKind.String || p.Value.GetString() is not ("default" or "fallback"))) return false;
            }
            if (fields.Contains("id") && !root.TryGetProperty("id",out _)) return false;
            if (fields.Contains("value") && !root.TryGetProperty("value",out _)) return false;
            if (a.GetString()=="theme" && (root.GetProperty("value").ValueKind!=JsonValueKind.String || root.GetProperty("value").GetString() is not ("pearl" or "cobalt" or "sky" or "dusk"))) return false;
            if (a.GetString()=="textSize" && (root.GetProperty("value").ValueKind!=JsonValueKind.String || root.GetProperty("value").GetString() is not ("normal" or "large" or "xlarge"))) return false;
            if (a.GetString() is "addDday" or "updateDday")
            {
                if (!root.TryGetProperty("title",out var title) || title.ValueKind!=JsonValueKind.String || title.GetString() is not string titleValue || titleValue.Trim().Length is <1 or >120 || titleValue.Any(char.IsControl)) return false;
                if (!root.TryGetProperty("targetDate",out var date) || date.ValueKind!=JsonValueKind.String || !root.TryGetProperty("pinned",out _)) return false;
                try { DdayStore.ValidDate(date.GetString()!); } catch (InvalidOperationException) { return false; }
            }
            if (a.GetString()=="addTask")
            {
                // 1024 is the Google Tasks title limit; due is empty or a real calendar date.
                if (!root.TryGetProperty("title",out var title) || title.ValueKind!=JsonValueKind.String || title.GetString() is not string titleValue || titleValue.Trim().Length is <1 or >1024 || titleValue.Any(char.IsControl)) return false;
                if (!root.TryGetProperty("due",out var due) || due.ValueKind!=JsonValueKind.String) return false;
                if (due.GetString()!.Length>0) try { DdayStore.ValidDate(due.GetString()!); } catch (InvalidOperationException) { return false; }
            }
            if (a.GetString()=="addEvent")
            {
                // start empty means all day; end needs a start and must be later on the same day; calendar empty means primary.
                if (!root.TryGetProperty("title",out var title) || title.ValueKind!=JsonValueKind.String || title.GetString() is not string titleValue || titleValue.Trim().Length is <1 or >1024 || titleValue.Any(char.IsControl)) return false;
                foreach (var name in new[]{"date","start","end","calendar"}) if (!root.TryGetProperty(name,out var text) || text.ValueKind!=JsonValueKind.String) return false;
                var date=root.GetProperty("date").GetString()!; var start=root.GetProperty("start").GetString()!; var end=root.GetProperty("end").GetString()!;
                try { DdayStore.ValidDate(date); } catch (InvalidOperationException) { return false; }
                if (string.CompareOrdinal(date,"9999-01-01")>=0) return false;
                foreach (var clock in new[]{start,end}) if (clock.Length>0 && (clock.Length!=5 || !TimeOnly.TryParseExact(clock,"HH:mm",System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.None,out _))) return false;
                if (end.Length>0 && (start.Length==0 || string.CompareOrdinal(end,start)<=0)) return false;
                var calendar=root.GetProperty("calendar").GetString()!;
                if (calendar.Length>0 && !Guid.TryParseExact(calendar,"N",out _)) return false;
            }
            message = root.Clone(); return true;
        } catch (JsonException) { return false; }
    }
}

internal static class PathPolicy
{
    public static bool Within(string root,string path)
    {
        try
        {
            root=Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
            path=Path.GetFullPath(path);
            var boundary=Path.EndsInDirectorySeparator(root)?root:root+Path.DirectorySeparatorChar;
            if (string.Equals(path,root,StringComparison.OrdinalIgnoreCase) || !path.StartsWith(boundary,StringComparison.OrdinalIgnoreCase)) return false;
            var cursor=path;
            while (!string.Equals(cursor,root,StringComparison.OrdinalIgnoreCase))
            {
                if (!ReparsePolicy.Safe(cursor)) return false;
                cursor=Path.GetDirectoryName(cursor)!;
                if (cursor==null) return false;
            }
            return ReparsePolicy.Safe(root);
        } catch { return false; }
    }
    public static bool Https(string value) => Uri.TryCreate(value,UriKind.Absolute,out var uri) && uri.Scheme=="https" && uri.UserInfo.Length==0;
}

internal static class OAuthPolicy
{
    public static string Base64Url(byte[] bytes)=>Convert.ToBase64String(bytes).TrimEnd('=').Replace('+','-').Replace('/','_');
    public static string Challenge(string verifier)=>Base64Url(System.Security.Cryptography.SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
    public static Dictionary<string,string> Parameters(string query)
    {
        var result=new Dictionary<string,string>();
        foreach(var pair in query.TrimStart('?').Split('&',StringSplitOptions.RemoveEmptyEntries))
        {
            var parts=pair.Split('=',2);
            var key=Uri.UnescapeDataString(parts[0].Replace('+',' '));
            if(!result.TryAdd(key,Uri.UnescapeDataString((parts.Length==2?parts[1]:"").Replace('+',' ')))) throw new InvalidDataException("duplicate-parameter");
        }
        return result;
    }
}
